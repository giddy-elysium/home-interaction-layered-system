using PCHealth.Core.Cleanup;

namespace PCHealth.Core.Tests;

public class CleanupTests
{
    private static readonly KnownPaths Paths = new(
        UserProfile: @"C:\Users\pat",
        LocalAppData: @"C:\Users\pat\AppData\Local",
        Temp: @"C:\Users\pat\AppData\Local\Temp",
        Windows: @"C:\Windows",
        ProgramData: @"C:\ProgramData",
        SystemDrive: @"C:\");

    private static readonly PathGuard Guard = PathGuard.Default(Paths);
    private static readonly CleanupRule TempRule = new(Paths.Temp);

    [Theory]
    [InlineData(@"C:\Users\pat\AppData\Local\Temp\a.tmp", true)]
    [InlineData(@"C:\Users\pat\AppData\Local\Temp\sub\deep\b.log", true)]
    [InlineData(@"C:\Users\pat\AppData\Local\Temp", false)]                    // the root itself
    [InlineData(@"C:\Users\pat\AppData\Local\Temp\..\important.db", false)]    // traversal out of the root
    [InlineData(@"C:\Users\pat\AppData\Local\Temp\..\..\..\Documents\cv.docx", false)]
    [InlineData(@"C:\Users\pat\AppData\Local\TempOther\x.tmp", false)]          // prefix look-alike
    [InlineData(@"Temp\a.tmp", false)]                                         // relative
    [InlineData(@"\\?\C:\Users\pat\AppData\Local\Temp\a.tmp", false)]          // device path isn't a normal fully-qualified path match
    [InlineData("", false)]
    public void MayDelete_OnlyInsideTheRuleRoot(string path, bool allowed) =>
        Assert.Equal(allowed, Guard.MayDelete(path, [TempRule]));

    [Theory]
    [InlineData(@"C:\Users\pat\Documents\a.tmp")]
    [InlineData(@"C:\Users\pat\Desktop\x.log")]
    [InlineData(@"C:\Users\pat\Downloads\setup.exe")]
    [InlineData(@"C:\Users\pat\Pictures\cat.jpg")]
    [InlineData(@"C:\Users\pat\OneDrive\notes.txt")]
    [InlineData(@"C:\Windows\System32\kernel32.dll")]
    [InlineData(@"C:\Windows\WinSxS\x.dll")]
    public void ProtectedFolders_AreNeverDeletable_EvenByABroadRule(string path)
    {
        var everything = new CleanupRule(@"C:\");
        Assert.True(Guard.IsProtected(path));
        Assert.False(Guard.MayDelete(path, [everything]));
    }

    [Fact]
    public void NonRecursiveRule_MatchesOnlyFilesDirectlyInRoot_AndThePattern()
    {
        var memoryDump = new CleanupRule(@"C:\Windows", "MEMORY.DMP", Recursive: false);
        Assert.True(Guard.MayDelete(@"C:\Windows\MEMORY.DMP", [memoryDump]));
        Assert.True(Guard.MayDelete(@"C:\Windows\memory.dmp", [memoryDump]));
        Assert.False(Guard.MayDelete(@"C:\Windows\notepad.exe", [memoryDump]));
        Assert.False(Guard.MayDelete(@"C:\Windows\Logs\MEMORY.DMP", [memoryDump]));
    }

    [Fact]
    public void PatternRule_MatchesWildcards()
    {
        var thumbs = new CleanupRule(@"C:\Users\pat\AppData\Local\Microsoft\Windows\Explorer", "thumbcache_*.db", Recursive: false);
        Assert.True(Guard.MayDelete(@"C:\Users\pat\AppData\Local\Microsoft\Windows\Explorer\thumbcache_256.db", [thumbs]));
        Assert.False(Guard.MayDelete(@"C:\Users\pat\AppData\Local\Microsoft\Windows\Explorer\iconcache_256.db", [thumbs]));
    }

    [Fact]
    public void MayRemoveFolder_NeverTheRoot_AndOnlyForRecursiveRules()
    {
        Assert.True(Guard.MayRemoveFolder(@"C:\Users\pat\AppData\Local\Temp\sub", [TempRule]));
        Assert.False(Guard.MayRemoveFolder(@"C:\Users\pat\AppData\Local\Temp", [TempRule]));
        Assert.False(Guard.MayRemoveFolder(@"C:\Users\pat\AppData\Local\Temp\sub", [TempRule with { Recursive = false }]));
    }

    [Fact]
    public void Catalog_NoRuleReachesIntoAPersonalOrProtectedFolder()
    {
        foreach (var c in CleanupCatalog.All(Paths))
        foreach (var r in c.Rules)
        {
            Assert.False(Guard.IsProtected(r.Root), $"{c.Id} rule root {r.Root} is protected");
            Assert.True(Path.IsPathFullyQualified(r.Root), $"{c.Id} rule root {r.Root} isn't absolute");
            Assert.NotEqual(PathGuard.Normalize(Paths.UserProfile), PathGuard.Normalize(r.Root));
            Assert.NotEqual(PathGuard.Normalize(Paths.SystemDrive), PathGuard.Normalize(r.Root));
            // A rule at the Windows folder itself must be a single named file, never "everything".
            if (PathGuard.Normalize(r.Root).Equals(PathGuard.Normalize(Paths.Windows), StringComparison.OrdinalIgnoreCase))
                Assert.True(!r.Recursive && !r.Pattern.Contains('*'), $"{c.Id} has a broad rule on the Windows folder");
        }
    }

    [Fact]
    public void Catalog_IdsAreUnique_AndScopesSplitUserFromSystem()
    {
        var all = CleanupCatalog.All(Paths);
        Assert.Equal(all.Count, all.Select(c => c.Id).Distinct().Count());
        foreach (var c in all.Where(c => c.Scope == CleanupScope.User))
        foreach (var r in c.Rules)
            Assert.StartsWith(Paths.UserProfile, r.Root, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(all, c => c.Id == CleanupCatalog.WindowsTemp && c.Scope == CleanupScope.Machine);
    }

    [Fact]
    public void Catalog_RiskyCategories_AreOffByDefault_Warned_AndRestorePointed()
    {
        var all = CleanupCatalog.All(Paths).ToDictionary(c => c.Id);
        foreach (var id in new[] { CleanupCatalog.WindowsUpdate, CleanupCatalog.WindowsOld })
        {
            Assert.False(all[id].DefaultSelected);
            Assert.NotNull(all[id].Warning);
            Assert.True(all[id].NeedsRestorePoint);
        }
        Assert.False(all[CleanupCatalog.RecycleBin].DefaultSelected);
        Assert.NotNull(all[CleanupCatalog.RecycleBin].Warning);
    }

    [Fact]
    public void Catalog_TempCategories_KeepRecentFiles()
    {
        var all = CleanupCatalog.All(Paths).ToDictionary(c => c.Id);
        Assert.All(all[CleanupCatalog.UserTemp].Rules, r => Assert.True(r.MinAgeHours >= 24));
        Assert.All(all[CleanupCatalog.WindowsTemp].Rules, r => Assert.True(r.MinAgeHours >= 24));
    }

    [Fact]
    public void BrowserRules_AreCacheFoldersOnly()
    {
        string userData = @"C:\Users\pat\AppData\Local\Google\Chrome\User Data";
        var rules = CleanupCatalog.ExpandChromiumProfiles(userData, [userData + @"\Default", userData + @"\Profile 1"]).ToList();
        Assert.NotEmpty(rules);
        Assert.All(rules, r => Assert.Matches(@"\\(Default|Profile 1)\\(Cache|Code Cache|GPUCache|Dawn\w*)$", r.Root));
        Assert.DoesNotContain(rules, r => r.Root.EndsWith("Cookies") || r.Root.EndsWith("History") || r.Root.Contains("Login Data"));

        var ff = CleanupCatalog.ExpandFirefoxProfiles([@"C:\Users\pat\AppData\Local\Mozilla\Firefox\Profiles\abc.default"]).Single();
        Assert.EndsWith(@"abc.default\cache2", ff.Root);
    }

    [Theory]
    [InlineData("Default", true)]
    [InlineData("Profile 1", true)]
    [InlineData("Profile 12", true)]
    [InlineData("System Profile", false)]
    [InlineData("Guest Profile", true)]
    [InlineData("Crashpad", false)]
    public void ChromiumProfileNames(string name, bool isProfile) =>
        Assert.Equal(isProfile, CleanupCatalog.IsChromiumProfileName(name));

    [Fact]
    public void PreviewBuilder_KeepsTheLargestItems_AndTheTrueTotal()
    {
        var items = Enumerable.Range(1, 500).Select(i => new CleanupItem($@"C:\t\{i}", i)).ToList();
        var p = CleanupPreviewBuilder.From("x", items);
        Assert.Equal(500, p.ItemCount);
        Assert.Equal(items.Sum(i => i.Bytes), p.TotalBytes);
        Assert.Equal(CleanupPreview.MaxListedItems, p.Items.Count);
        Assert.Equal(500, p.Items[0].Bytes);
    }
}
