using PCHealth.Core.Cleanup;

namespace PCHealth.Platform.Cleanup;

/// <summary>
/// Finds and deletes files for <see cref="CleanupRule"/>s. Never follows junctions or symbolic
/// links (so a link inside a temp folder can't lead into personal files), re-checks every path
/// with <see cref="PathGuard"/> right before deleting, and skips files that are in use.
/// </summary>
public static class FileCleaner
{
    private static readonly EnumerationOptions TopLevel = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Win32,
    };

    public static List<CleanupItem> Find(IEnumerable<CleanupRule> rules, PathGuard guard, DateTime nowUtc, CancellationToken ct = default)
    {
        var rulesList = rules.ToList();
        var items = new List<CleanupItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rulesList)
        {
            if (!Directory.Exists(rule.Root) || IsReparsePoint(rule.Root)) continue;
            foreach (var file in Walk(rule.Root, rule.Pattern, rule.Recursive, ct))
            {
                if (rule.MinAgeHours > 0 && (nowUtc - file.LastWriteTimeUtc).TotalHours < rule.MinAgeHours) continue;
                if (!seen.Add(file.FullName)) continue;
                if (!guard.MayDelete(file.FullName, rulesList)) continue;
                items.Add(new CleanupItem(file.FullName, file.Length));
            }
        }
        return items;
    }

    /// <summary>Depth-first walk that never enters reparse points (junctions, symlinks, OneDrive placeholders).</summary>
    private static IEnumerable<FileInfo> Walk(string root, string pattern, bool recursive, CancellationToken ct)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = dir.EnumerateFileSystemInfos("*", TopLevel).ToList();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                continue;
            }

            foreach (var e in entries)
            {
                if (e is DirectoryInfo sub)
                {
                    if (recursive) pending.Push(sub);
                }
                else if (e is FileInfo f && System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, f.Name, ignoreCase: true))
                {
                    yield return f;
                }
            }
        }
    }

    public sealed record DeleteResult(long BytesFreed, int Deleted, int Skipped);

    /// <summary>Deletes exactly the previewed items that still pass the guard, then removes folders left empty.</summary>
    public static DeleteResult Delete(IEnumerable<CleanupItem> items, IReadOnlyList<CleanupRule> rules, PathGuard guard, CancellationToken ct = default)
    {
        long freed = 0;
        int deleted = 0, skipped = 0;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var fi = new FileInfo(item.Path);
                if (!fi.Exists) { skipped++; continue; }
                if (fi.Attributes.HasFlag(FileAttributes.ReparsePoint) || !guard.MayDelete(fi.FullName, rules)) { skipped++; continue; }
                // Also refuse if any folder between the rule root and the file became a link since the preview.
                if (HasLinkInPath(fi.FullName, rules)) { skipped++; continue; }

                long size = fi.Length;
                if (fi.IsReadOnly) fi.IsReadOnly = false;
                fi.Delete();
                freed += size;
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++; // in use or protected: leave it alone
            }
        }

        RemoveEmptyFolders(rules, guard);
        return new DeleteResult(freed, deleted, skipped);
    }

    private static bool HasLinkInPath(string file, IReadOnlyList<CleanupRule> rules)
    {
        var root = rules.Select(r => PathGuard.Normalize(r.Root))
            .Where(r => file.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Length).FirstOrDefault();
        if (root is null) return true;
        for (var dir = Path.GetDirectoryName(file); dir is not null && dir.Length > root.Length; dir = Path.GetDirectoryName(dir))
            if (IsReparsePoint(dir)) return true;
        return IsReparsePoint(root);
    }

    private static void RemoveEmptyFolders(IReadOnlyList<CleanupRule> rules, PathGuard guard)
    {
        foreach (var rule in rules.Where(r => r.Recursive && Directory.Exists(r.Root) && !IsReparsePoint(r.Root)))
            RemoveEmptyUnder(new DirectoryInfo(rule.Root), rules, guard);
    }

    private static void RemoveEmptyUnder(DirectoryInfo dir, IReadOnlyList<CleanupRule> rules, PathGuard guard)
    {
        IEnumerable<DirectoryInfo> subs;
        try
        {
            subs = dir.EnumerateDirectories("*", TopLevel).ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return;
        }
        foreach (var sub in subs)
        {
            RemoveEmptyUnder(sub, rules, guard);
            try
            {
                if (!sub.EnumerateFileSystemInfos().Any() && guard.MayRemoveFolder(sub.FullName, rules))
                    sub.Delete(recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public static bool IsReparsePoint(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // can't tell: treat as unsafe
        }
    }
}
