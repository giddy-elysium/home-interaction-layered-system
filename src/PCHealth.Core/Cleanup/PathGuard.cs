using System.IO.Enumeration;

namespace PCHealth.Core.Cleanup;

/// <summary>
/// The last line of defence before anything is deleted. A file may be deleted only if it
/// matches one of the category's rules exactly (inside the rule's folder, matching its file
/// pattern, and directly in that folder for non-recursive rules) AND is not inside any
/// protected folder. Checked again right before each delete, not just at preview time.
/// </summary>
public sealed class PathGuard
{
    private readonly IReadOnlyList<string> _protected;

    public PathGuard(IEnumerable<string> protectedFolders) =>
        _protected = protectedFolders.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Normalize).ToList();

    /// <summary>Personal folders that cleanup must never reach into, plus parts of Windows that must never be touched.</summary>
    public static PathGuard Default(KnownPaths p, IEnumerable<string>? extraProtected = null)
    {
        string[] personal =
        [
            "Desktop", "Documents", "Downloads", "Pictures", "Videos", "Music", "Favorites",
            "Contacts", "Links", "Saved Games", "Searches", "OneDrive", "3D Objects",
        ];
        var folders = personal.Select(f => Path.Combine(p.UserProfile, f))
            .Concat(extraProtected ?? [])
            .Concat(
            [
                Path.Combine(p.Windows, "System32"),
                Path.Combine(p.Windows, "SysWOW64"),
                Path.Combine(p.Windows, "WinSxS"),
            ]);
        return new PathGuard(folders);
    }

    public bool IsProtected(string path)
    {
        if (!TryNormalize(path, out var n)) return true;
        return _protected.Any(p => IsSameOrUnder(n, p));
    }

    /// <summary>True when <paramref name="filePath"/> matches one of <paramref name="rules"/> and is not protected.</summary>
    public bool MayDelete(string filePath, IEnumerable<CleanupRule> rules)
    {
        if (!TryNormalize(filePath, out var n) || IsProtected(n)) return false;
        return rules.Any(r => Matches(n, r));
    }

    /// <summary>May this (now empty) folder be removed? Only strictly inside a recursive rule's root, never the root itself.</summary>
    public bool MayRemoveFolder(string folderPath, IEnumerable<CleanupRule> rules)
    {
        if (!TryNormalize(folderPath, out var n) || IsProtected(n)) return false;
        return rules.Any(r => r.Recursive && TryNormalize(r.Root, out var root) && IsStrictlyUnder(n, root));
    }

    private static bool Matches(string normalizedFile, CleanupRule rule)
    {
        if (!TryNormalize(rule.Root, out var root)) return false;
        if (!IsStrictlyUnder(normalizedFile, root)) return false;
        if (!rule.Recursive && !string.Equals(Path.GetDirectoryName(normalizedFile), root, StringComparison.OrdinalIgnoreCase))
            return false;
        return FileSystemName.MatchesSimpleExpression(rule.Pattern, Path.GetFileName(normalizedFile), ignoreCase: true);
    }

    public static string Normalize(string path) =>
        // GetFullPath resolves "..", "." and mixed separators, so "C:\Temp\..\Users\…" can't sneak past.
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool TryNormalize(string path, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        try
        {
            normalized = Normalize(path);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsSameOrUnder(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase) || IsStrictlyUnder(path, folder);

    private static bool IsStrictlyUnder(string path, string folder) =>
        path.Length > folder.Length + 1
        && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
        && path[folder.Length] == Path.DirectorySeparatorChar;
}
