using System.Runtime.InteropServices;
using Microsoft.Win32;
using PCHealth.Core.Space;

namespace PCHealth.Platform.Space;

/// <summary>Finds and measures the usual big movable folders (personal folders, game libraries).</summary>
public static class RelocationCandidates
{
    private static readonly Guid DownloadsFolderId = new("374DE290-123F-4565-9164-39C4925E467B");

    public static Task<IReadOnlyList<RelocationCandidate>> FindAsync(CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<RelocationCandidate>>(() =>
        {
            var list = new List<RelocationCandidate>();
            foreach (var (kind, path) in Locations())
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) continue;
                long bytes = FolderScanner.Measure(path, ct);
                if (bytes > 0) list.Add(new RelocationCandidate(kind, path, bytes));
            }
            return list;
        }, ct);

    private static IEnumerable<(RelocatableKind, string?)> Locations()
    {
        yield return (RelocatableKind.Downloads, KnownFolder(DownloadsFolderId));
        yield return (RelocatableKind.Videos, Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        yield return (RelocatableKind.Pictures, Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        yield return (RelocatableKind.Music, Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        yield return (RelocatableKind.Documents, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

        using (var steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
            if (steam?.GetValue("SteamPath") is string sp)
                yield return (RelocatableKind.SteamLibrary, Path.Combine(sp.Replace('/', '\\'), "steamapps", "common"));

        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return (RelocatableKind.EpicGames, Path.Combine(pf, "Epic Games"));
        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        yield return (RelocatableKind.XboxGames, Path.Combine(sysRoot, "XboxGames"));
    }

    private static string? KnownFolder(Guid id)
    {
        if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var ptr) != 0) return null;
        try { return Marshal.PtrToStringUni(ptr); }
        finally { Marshal.FreeCoTaskMem(ptr); }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
}
