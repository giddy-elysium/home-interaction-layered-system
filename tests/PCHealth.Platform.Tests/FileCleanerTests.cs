using System.Diagnostics;
using PCHealth.Core.Cleanup;
using PCHealth.Platform.Cleanup;

namespace PCHealth.Platform.Tests;

/// <summary>Real files in a throw-away folder: the cleaner must delete only what the rules allow.</summary>
public sealed class FileCleanerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pchealth-clean-" + Guid.NewGuid().ToString("N"));
    private readonly string _temp;      // what we clean
    private readonly string _personal;  // must survive
    private readonly PathGuard _guard;

    public FileCleanerTests()
    {
        _temp = Directory.CreateDirectory(Path.Combine(_root, "Temp")).FullName;
        _personal = Directory.CreateDirectory(Path.Combine(_root, "Documents")).FullName;
        _guard = new PathGuard([_personal]);
    }

    public void Dispose()
    {
        // Remove the junction first so the recursive delete can't walk into its target.
        foreach (var d in Directory.Exists(_temp) ? Directory.GetDirectories(_temp, "*", SearchOption.AllDirectories) : [])
            if (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(d);
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Write(string folder, string name, int bytes, DateTime? lastWriteUtc = null)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        File.WriteAllBytes(path, new byte[bytes]);
        if (lastWriteUtc is { } t) File.SetLastWriteTimeUtc(path, t);
        return path;
    }

    private static readonly DateTime Old = DateTime.UtcNow.AddDays(-3);

    [Fact]
    public void FindAndDelete_RemovesOldTempFiles_KeepsRecentOnes_AndEmptyFolders()
    {
        string oldFile = Write(Path.Combine(_temp, "sub"), "old.tmp", 1000, Old);
        string newFile = Write(_temp, "new.tmp", 500);
        var rules = new[] { new CleanupRule(_temp, MinAgeHours: 24) };

        var items = FileCleaner.Find(rules, _guard, DateTime.UtcNow);
        Assert.Equal([oldFile], items.Select(i => i.Path));
        Assert.Equal(1000, items[0].Bytes);

        var r = FileCleaner.Delete(items, rules, _guard);
        Assert.Equal(1, r.Deleted);
        Assert.Equal(1000, r.BytesFreed);
        Assert.False(File.Exists(oldFile));
        Assert.True(File.Exists(newFile));
        Assert.False(Directory.Exists(Path.Combine(_temp, "sub"))); // emptied sub-folder removed
        Assert.True(Directory.Exists(_temp));                      // the root itself stays
    }

    [Fact]
    public void Junction_InsideTemp_IsNeverFollowed()
    {
        string precious = Write(_personal, "thesis.docx", 2000, Old);
        string link = Path.Combine(_temp, "link-to-documents");
        var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{_personal}\"")
            { CreateNoWindow = true, UseShellExecute = false })!;
        mk.WaitForExit();
        Assert.True(Directory.Exists(link), "junction wasn't created");
        Write(_temp, "junk.tmp", 10, Old);

        var rules = new[] { new CleanupRule(_temp) };
        var items = FileCleaner.Find(rules, _guard, DateTime.UtcNow);
        Assert.DoesNotContain(items, i => i.Path.Contains("thesis", StringComparison.OrdinalIgnoreCase));

        // Even if a path through the junction were handed in directly, it must be refused.
        var forged = items.Append(new CleanupItem(Path.Combine(link, "thesis.docx"), 2000)).ToList();
        FileCleaner.Delete(forged, rules, _guard);
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public void Delete_RefusesItemsOutsideTheRules_EvenIfPreviewWasTamperedWith()
    {
        string precious = Write(_personal, "photo.jpg", 100, Old);
        string outside = Write(_root, "notes.txt", 100, Old);
        var rules = new[] { new CleanupRule(_temp) };

        var r = FileCleaner.Delete([new(precious, 100), new(outside, 100), new(Path.Combine(_temp, "..", "notes.txt"), 100)], rules, _guard);

        Assert.Equal(0, r.Deleted);
        Assert.Equal(3, r.Skipped);
        Assert.True(File.Exists(precious));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Delete_SkipsFilesInUse_AndCountsThem()
    {
        string busy = Write(_temp, "busy.tmp", 100, Old);
        string free = Write(_temp, "free.tmp", 100, Old);
        var rules = new[] { new CleanupRule(_temp) };
        var items = FileCleaner.Find(rules, _guard, DateTime.UtcNow);

        using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var r = FileCleaner.Delete(items, rules, _guard);
            Assert.Equal(1, r.Deleted);
            Assert.Equal(1, r.Skipped);
        }
        Assert.True(File.Exists(busy));
        Assert.False(File.Exists(free));
    }

    [Fact]
    public void Delete_OnlyRemovesWhatWasPreviewed()
    {
        Write(_temp, "a.tmp", 100, Old);
        var rules = new[] { new CleanupRule(_temp) };
        var items = FileCleaner.Find(rules, _guard, DateTime.UtcNow);
        string arrivedLater = Write(_temp, "b.tmp", 100, Old);

        FileCleaner.Delete(items, rules, _guard);
        Assert.True(File.Exists(arrivedLater));
    }

    [Fact]
    public void ReadOnlyFiles_AreRemoved()
    {
        string ro = Write(_temp, "ro.tmp", 100, Old);
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        var rules = new[] { new CleanupRule(_temp) };
        var r = FileCleaner.Delete(FileCleaner.Find(rules, _guard, DateTime.UtcNow), rules, _guard);
        Assert.Equal(1, r.Deleted);
    }

    [Fact]
    public void NonRecursivePatternRule_LeavesSubfoldersAndOtherFiles()
    {
        string thumb = Write(_temp, "thumbcache_256.db", 100);
        string other = Write(_temp, "iconcache_256.db", 100);
        string nested = Write(Path.Combine(_temp, "deep"), "thumbcache_32.db", 100);
        var rules = new[] { new CleanupRule(_temp, "thumbcache_*.db", Recursive: false) };

        var items = FileCleaner.Find(rules, _guard, DateTime.UtcNow);
        Assert.Equal([thumb], items.Select(i => i.Path));
        FileCleaner.Delete(items, rules, _guard);
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(nested));
    }
}
