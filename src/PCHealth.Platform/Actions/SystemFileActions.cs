using Microsoft.Win32;
using PCHealth.Core;
using PCHealth.Core.Models;
using PCHealth.Core.Space;
using PCHealth.Platform.Processes;
using PCHealth.Platform.Storage;

namespace PCHealth.Platform.Actions;

/// <summary>Hibernation and pagefile changes (admin, system-level: a restore point is made first).</summary>
public static class SystemFileActions
{
    private const string MemoryManagement = @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management";

    public static async Task<HelperResult> SetHibernationAsync(string? option, Action<string> progress, CancellationToken ct)
    {
        if (option is null || !HelperProtocol.HibernationOptions.Contains(option))
            return new HelperResult(false, "Unknown hibernation option.");

        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        long before = new DriveInfo(sysRoot).AvailableFreeSpace;
        string powercfg = ProcessRunner.System32("powercfg.exe");

        string[][] steps = option switch
        {
            "off" => [["/hibernate", "off"]],
            "reduced" => [["/hibernate", "on"], ["/hibernate", "/type", "reduced"]],
            _ => [["/hibernate", "on"], ["/hibernate", "/type", "full"]],
        };

        var log = new List<string>();
        int exit = 0;
        foreach (var args in steps)
        {
            progress($"Running powercfg {string.Join(' ', args)}…");
            var r = await ProcessRunner.RunAsync(powercfg, args, TimeSpan.FromMinutes(2), ct);
            log.Add($"> powercfg {string.Join(' ', args)}{Environment.NewLine}{r.Output}{r.Error}".TrimEnd());
            exit = r.ExitCode;
            if (exit != 0) break;
        }

        long freed = Math.Max(0, new DriveInfo(sysRoot).AvailableFreeSpace - before);
        return new HelperResult(exit == 0, exit == 0 ? null : "powercfg reported an error.",
            Tool: new ToolRun("powercfg /hibernate " + option, exit, string.Join(Environment.NewLine, log)),
            BytesFreed: freed);
    }

    /// <summary>
    /// Moves most of the pagefile to <paramref name="target"/> (system-managed size there) and keeps a
    /// small fixed one on the Windows drive for crash information. Takes effect after a restart.
    /// </summary>
    public static async Task<HelperResult> MovePagefileAsync(char? target, CancellationToken ct)
    {
        if (!HelperProtocol.IsValidVolume(target)) return new HelperResult(false, "No valid target drive was given.");
        var volumes = await new WmiDriveDetector().DetectAsync(ct);
        var t = volumes.FirstOrDefault(v => v.DriveLetter == target);
        if (t is null || t.IsBoot || t.Disk?.MediaKind.IsSsd() != true || t.FreeBytes < 16L * 1024 * 1024 * 1024)
            return new HelperResult(false, $"{target}: isn't a suitable place for the pagefile (it must be an internal SSD, not the Windows drive, with at least 16 GB free).");

        char boot = char.ToUpperInvariant(Environment.SystemDirectory[0]);
        long smallMb = SystemFilesAdvisor.SmallBootPagefileBytes / (1024 * 1024);
        string[] value = [$"{boot}:\\pagefile.sys {smallMb} {smallMb}", $"{t.DriveLetter}:\\pagefile.sys 0 0"];
        using (var key = Registry.LocalMachine.OpenSubKey(MemoryManagement, writable: true))
        {
            if (key is null) return new HelperResult(false, "Couldn't open the pagefile settings.");
            key.SetValue("PagingFiles", value, RegistryValueKind.MultiString);
        }
        return new HelperResult(true,
            Tool: new ToolRun("PagingFiles = " + string.Join(" | ", value), 0, "Pagefile settings updated."),
            RestartNeeded: true);
    }

    /// <summary>Back to Windows' default: one system-managed pagefile on the Windows drive.</summary>
    public static HelperResult ResetPagefile()
    {
        using var key = Registry.LocalMachine.OpenSubKey(MemoryManagement, writable: true);
        if (key is null) return new HelperResult(false, "Couldn't open the pagefile settings.");
        key.SetValue("PagingFiles", new[] { "?:\\pagefile.sys" }, RegistryValueKind.MultiString);
        return new HelperResult(true, Tool: new ToolRun("PagingFiles = ?:\\pagefile.sys", 0, "Windows manages the pagefile again."), RestartNeeded: true);
    }
}
