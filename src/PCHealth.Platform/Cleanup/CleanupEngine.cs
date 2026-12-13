using System.Runtime.InteropServices;
using Microsoft.Win32;
using PCHealth.Core.Cleanup;
using PCHealth.Platform.Processes;

namespace PCHealth.Platform.Cleanup;

/// <summary>
/// Previews and applies cleanup categories. Apply only ever removes what the last preview of that
/// category listed (files that appeared since are left alone). The app uses it for user-scope
/// categories; the elevated helper uses it for machine-scope ones.
/// </summary>
public sealed class CleanupEngine(KnownPaths paths, PathGuard guard, CleanupScope scope)
{
    private readonly Dictionary<string, (CleanupCategory Category, List<CleanupItem> Items, IReadOnlyList<CleanupRule> Rules)> _previews = new();

    public IReadOnlyList<CleanupCategory> Categories { get; } =
        CleanupCatalog.All(paths).Where(c => c.Scope == scope).ToList();

    public async Task<CleanupPreview> PreviewAsync(string categoryId, CancellationToken ct = default)
    {
        var cat = Categories.FirstOrDefault(c => c.Id == categoryId)
                  ?? throw new ArgumentException($"Unknown or out-of-scope category '{categoryId}'.", nameof(categoryId));
        return await Task.Run(() => Preview(cat, ct), ct);
    }

    private CleanupPreview Preview(CleanupCategory cat, CancellationToken ct)
    {
        switch (cat.Kind)
        {
            case CleanupKind.Files:
            {
                var rules = ResolveRules(cat);
                var items = FileCleaner.Find(rules, guard, DateTime.UtcNow, ct);
                _previews[cat.Id] = (cat, items, rules);
                return CleanupPreviewBuilder.From(cat.Id, items, BrowserNote(cat.Id));
            }
            case CleanupKind.RecycleBin:
            {
                var items = new List<CleanupItem>();
                foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                {
                    var info = new ShQueryRbInfo { cbSize = Marshal.SizeOf<ShQueryRbInfo>() };
                    if (SHQueryRecycleBin(d.RootDirectory.FullName, ref info) == 0 && info.i64NumItems > 0)
                        items.Add(new CleanupItem(d.RootDirectory.FullName, info.i64Size)); // the drive root, e.g. "C:\"
                }
                _previews[cat.Id] = (cat, items, []);
                return new CleanupPreview(cat.Id, items.Sum(i => i.Bytes), items.Count, items);
            }
            case CleanupKind.DeliveryOptimization:
            {
                string cache = Path.Combine(paths.Windows, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache");
                long size = FolderSize(cache, out bool readable);
                _previews[cat.Id] = (cat, [], []);
                return readable
                    ? new CleanupPreview(cat.Id, size, size > 0 ? 1 : 0, size > 0 ? [new CleanupItem(cache, size)] : [])
                    : new CleanupPreview(cat.Id, 0, 0, [], SizeKnown: false, Note: "Windows didn't let PC Health measure this cache; it will be cleared with Windows' own tool.");
            }
            case CleanupKind.WindowsUpdateComponents:
                _previews[cat.Id] = (cat, [], []);
                return new CleanupPreview(cat.Id, 0, 0, [], SizeKnown: false,
                    Note: "Windows doesn't say in advance how much this frees. PC Health measures it when it runs (it takes a few minutes).");
            case CleanupKind.WindowsOld:
            {
                string old = Path.Combine(paths.SystemDrive, "Windows.old");
                if (!Directory.Exists(old))
                {
                    _previews[cat.Id] = (cat, [], []);
                    return new CleanupPreview(cat.Id, 0, 0, [], Note: "There's no previous Windows installation on this PC.");
                }
                long size = FolderSize(old, out _);
                _previews[cat.Id] = (cat, [new CleanupItem(old, size)], []);
                return new CleanupPreview(cat.Id, size, 1, [new CleanupItem(old, size)]);
            }
            default:
                throw new NotSupportedException(cat.Kind.ToString());
        }
    }

    public async Task<CleanupOutcome> ApplyAsync(string categoryId, Action<string>? progress = null, CancellationToken ct = default)
    {
        if (!_previews.TryGetValue(categoryId, out var p))
            return new CleanupOutcome(categoryId, false, 0, 0, 0, "This category wasn't previewed, so nothing was removed.");

        var cat = p.Category;
        switch (cat.Kind)
        {
            case CleanupKind.Files:
            {
                var r = await Task.Run(() => FileCleaner.Delete(p.Items, p.Rules, guard, ct), ct);
                _previews.Remove(categoryId);
                return new CleanupOutcome(cat.Id, true, r.BytesFreed, r.Deleted, r.Skipped,
                    r.Skipped > 0 ? $"{r.Skipped:N0} files were in use or already gone and were left alone." : null);
            }
            case CleanupKind.RecycleBin:
            {
                long freed = 0;
                int done = 0, failed = 0;
                foreach (var item in p.Items)
                {
                    int hr = SHEmptyRecycleBin(IntPtr.Zero, item.Path, SherbNoConfirmation | SherbNoProgressUi | SherbNoSound);
                    if (hr == 0) { freed += item.Bytes; done++; } else failed++;
                }
                _previews.Remove(categoryId);
                return new CleanupOutcome(cat.Id, failed == 0, freed, done, failed,
                    failed > 0 ? "Windows couldn't empty the Recycle Bin on some drives." : null);
            }
            case CleanupKind.DeliveryOptimization:
            {
                long before = FreeBytes(paths.SystemDrive);
                progress?.Invoke("Clearing the Delivery Optimization cache…");
                var r = await ProcessRunner.RunAsync(
                    Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                    ["-NoProfile", "-NonInteractive", "-Command", "Delete-DeliveryOptimizationCache -Force"],
                    TimeSpan.FromMinutes(10), ct);
                long freed = Math.Max(0, FreeBytes(paths.SystemDrive) - before);
                return new CleanupOutcome(cat.Id, r.ExitCode == 0, freed, r.ExitCode == 0 ? 1 : 0, 0,
                    r.ExitCode == 0 ? null : "Windows' Delivery Optimization tool reported an error: " + LastLine(r.Output + r.Error));
            }
            case CleanupKind.WindowsUpdateComponents:
            {
                long before = FreeBytes(paths.SystemDrive);
                progress?.Invoke("Removing old Windows Update files (this takes a few minutes)…");
                var r = await ProcessRunner.RunAsync(ProcessRunner.System32("Dism.exe"),
                    ["/Online", "/Cleanup-Image", "/StartComponentCleanup"], TimeSpan.FromMinutes(90),
                    line => { if (line.Contains('%')) progress?.Invoke("Windows Update cleanup: " + line.Trim(' ', '[', ']', '=')); }, ct);
                long freed = Math.Max(0, FreeBytes(paths.SystemDrive) - before);
                var summary = Core.Parsing.ToolOutput.ComponentCleanup(r.ExitCode, r.Output);
                return new CleanupOutcome(cat.Id, r.ExitCode == 0, freed, r.ExitCode == 0 ? 1 : 0, 0, summary.Headline + " " + summary.Explanation);
            }
            case CleanupKind.WindowsOld:
            {
                if (p.Items.Count == 0) return new CleanupOutcome(cat.Id, true, 0, 0, 0, "Nothing to remove.");
                long before = FreeBytes(paths.SystemDrive);
                progress?.Invoke("Removing Windows.old with Windows' Disk Cleanup (this can take a while)…");
                // Disk Cleanup's documented automation: tick only "Previous Installations" under a private profile number, then run it.
                const string handler = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Previous Installations";
                const string flag = "StateFlags4242";
                using (var key = Registry.LocalMachine.OpenSubKey(handler, writable: true))
                    key?.SetValue(flag, 2, RegistryValueKind.DWord);
                try
                {
                    await ProcessRunner.RunAsync(ProcessRunner.System32("cleanmgr.exe"), ["/sagerun:4242"], TimeSpan.FromMinutes(90), ct);
                }
                finally
                {
                    using var key = Registry.LocalMachine.OpenSubKey(handler, writable: true);
                    key?.DeleteValue(flag, throwOnMissingValue: false);
                }
                long freed = Math.Max(0, FreeBytes(paths.SystemDrive) - before);
                bool gone = !Directory.Exists(p.Items[0].Path);
                return new CleanupOutcome(cat.Id, gone, freed, gone ? 1 : 0, 0, gone ? null : "Windows.old is still there; Disk Cleanup may need a restart to finish.");
            }
            default:
                throw new NotSupportedException(cat.Kind.ToString());
        }
    }

    private IReadOnlyList<CleanupRule> ResolveRules(CleanupCategory cat)
    {
        var rules = cat.Rules.ToList();
        string? profiles = CleanupCatalog.BrowserProfileRoot(cat.Id, paths);
        if (profiles is not null && Directory.Exists(profiles))
        {
            var dirs = SafeDirectories(profiles);
            rules.AddRange(cat.Id == CleanupCatalog.FirefoxCache
                ? CleanupCatalog.ExpandFirefoxProfiles(dirs)
                : CleanupCatalog.ExpandChromiumProfiles(profiles, dirs.Where(d => CleanupCatalog.IsChromiumProfileName(Path.GetFileName(d)))));
        }
        return rules;
    }

    private static string? BrowserNote(string categoryId)
    {
        string? process = categoryId switch
        {
            CleanupCatalog.EdgeCache => "msedge",
            CleanupCatalog.ChromeCache => "chrome",
            CleanupCatalog.FirefoxCache => "firefox",
            _ => null,
        };
        if (process is null) return null;
        var running = System.Diagnostics.Process.GetProcessesByName(process);
        foreach (var r in running) r.Dispose();
        return running.Length > 0 ? "The browser is open, so files it's using will be skipped. Close it first to clear more." : null;
    }

    private static IEnumerable<string> SafeDirectories(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })
                .Select(d => d.FullName).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static long FolderSize(string folder, out bool readable)
    {
        readable = true;
        if (!Directory.Exists(folder)) return 0;
        try
        {
            Directory.EnumerateFileSystemEntries(folder).Take(1).ToList(); // probe access
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            readable = false;
            return 0;
        }
        try
        {
            return new DirectoryInfo(folder)
                .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return 0;
        }
    }

    private static long FreeBytes(string root)
    {
        try { return new DriveInfo(root).AvailableFreeSpace; }
        catch (Exception ex) when (ex is IOException or ArgumentException) { return 0; }
    }

    private static string LastLine(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";

    private const int SherbNoConfirmation = 0x1, SherbNoProgressUi = 0x2, SherbNoSound = 0x4;

    [StructLayout(LayoutKind.Sequential)] // natural (8-byte) packing on 64-bit Windows: cbSize = 24
    private struct ShQueryRbInfo
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string pszRootPath, ref ShQueryRbInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, int flags);
}
