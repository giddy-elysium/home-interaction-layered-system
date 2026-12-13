using PCHealth.Core.Models;
using PCHealth.Core.Rules;
using PCHealth.Core.Settings;
using PCHealth.Core.Space;
using PCHealth.Core.Tests.Fixtures;

namespace PCHealth.Core.Tests;

public class SpaceTests
{
    private const long GB = 1024L * 1024 * 1024;

    /// <summary>This PC: 25.6 GB hiberfil, 4 GB system-managed pagefile, 64 GB RAM.</summary>
    private static SystemFilesInfo MyPc(bool hibernation = true, IReadOnlyList<PagefileInfo>? pagefiles = null, bool automatic = true) => new(
        HiberfilBytes: hibernation ? 27_450_941_440 : null,
        HibernationEnabled: hibernation,
        FastStartupEnabled: true,
        Pagefiles: pagefiles ?? [new PagefileInfo(@"C:\pagefile.sys", 4 * GB, 27L * 1024 * 1024, 300L * 1024 * 1024)],
        AutomaticPagefile: automatic,
        TotalRamBytes: 64 * GB);

    [Fact]
    public void MyPc_HibernationIsTheBigWin_AndWarnsBecauseCIsTight()
    {
        var advice = SystemFilesAdvisor.Evaluate(MyPc(), MyPcLayout.All, HealthSettings.Default);
        var hib = advice.Single(a => a.Id == SystemFilesAdvisor.HibernationId);

        Assert.Equal(Severity.Warning, hib.Severity);
        Assert.Contains("25.6 GB", hib.Title);
        Assert.Equal(SystemFileAction.HibernationOff, hib.Options[0].Action);
        Assert.Equal(27_450_941_440, hib.Options[0].ApproxBytesFreed);
        // Reduced (~20% of 64 GB = 12.8 GB) still frees > 1 GB, so it's offered too.
        var reduced = hib.Options.Single(o => o.Action == SystemFileAction.HibernationReduced);
        Assert.InRange(reduced.ApproxBytesFreed, 12 * GB, 13 * GB);
    }

    [Fact]
    public void MyPc_PagefileMovesToTheNvme_KeepingOneGbOnC()
    {
        var advice = SystemFilesAdvisor.Evaluate(MyPc(), MyPcLayout.All, HealthSettings.Default);
        var pf = advice.Single(a => a.Id == SystemFilesAdvisor.PagefileId);
        Assert.Equal('E', pf.TargetDrive);
        Assert.Equal(3 * GB, pf.PotentialBytes);
        Assert.Equal(SystemFileAction.MovePagefile, pf.Options.Single().Action);
    }

    [Fact]
    public void PagefileTarget_NeverAHardDrive_NeverTheBootDrive()
    {
        var onlyHdd = new[] { MyPcLayout.C, MyPcLayout.F };
        Assert.Null(SystemFilesAdvisor.PagefileTarget(onlyHdd, 4 * GB));
        Assert.Equal('E', SystemFilesAdvisor.PagefileTarget(MyPcLayout.All, 4 * GB)!.DriveLetter);
    }

    [Fact]
    public void AfterMoving_OffersResetInstead()
    {
        var moved = MyPc(pagefiles:
        [
            new PagefileInfo(@"C:\pagefile.sys", 1 * GB, 0, 0),
            new PagefileInfo(@"E:\pagefile.sys", 4 * GB, 0, 0),
        ], automatic: false);
        var pf = SystemFilesAdvisor.Evaluate(moved, MyPcLayout.All, HealthSettings.Default).Single(a => a.Id == SystemFilesAdvisor.PagefileId);
        Assert.Equal(Severity.Ok, pf.Severity);
        Assert.Equal(SystemFileAction.ResetPagefile, pf.Options.Single().Action);
    }

    [Fact]
    public void HibernationOff_NoHibernationAdvice()
    {
        var advice = SystemFilesAdvisor.Evaluate(MyPc(hibernation: false), MyPcLayout.All, HealthSettings.Default);
        Assert.DoesNotContain(advice, a => a.Id == SystemFilesAdvisor.HibernationId);
    }

    [Fact]
    public void Recommendations_OnlyActionableAdvice()
    {
        var advice = SystemFilesAdvisor.Evaluate(MyPc(), MyPcLayout.All, HealthSettings.Default);
        var recs = SystemFilesAdvisor.ToRecommendations(advice, 'C').ToList();
        Assert.Equal(2, recs.Count);
        Assert.All(recs, r => Assert.Equal(RecommendationCategory.Space, r.Category));
        Assert.Contains("\"Turn off hibernation\", which frees about 25.6 GB", recs[0].Action);
        Assert.Contains("\"Move pagefile to E:\", which frees about 3.0 GB", recs[1].Action);
    }

    [Fact]
    public void Relocation_GamesGoToTheNvme_PicturesToTheHdd_SmallFoldersIgnored()
    {
        RelocationCandidate[] found =
        [
            new(RelocatableKind.SteamLibrary, @"C:\Program Files (x86)\Steam\steamapps\common", 60 * GB),
            new(RelocatableKind.Pictures, @"C:\Users\pat\Pictures", 8 * GB),
            new(RelocatableKind.Music, @"C:\Users\pat\Music", GB / 2),
            new(RelocatableKind.Videos, @"E:\Videos", 50 * GB), // not on C:
        ];
        var s = RelocationAdvisor.Evaluate(found, MyPcLayout.All);

        Assert.Equal(2, s.Count);
        Assert.Equal(RelocatableKind.SteamLibrary, s[0].Candidate.Kind); // biggest first
        Assert.Equal('E', s[0].Target.DriveLetter);
        Assert.Equal('F', s[1].Target.DriveLetter);
        Assert.All(s, x => Assert.NotEmpty(x.Steps));
    }

    [Fact]
    public void Relocation_NeedsRoomOnTheTarget()
    {
        var tinyE = MyPcLayout.Volume('E', 100, 10, disk: MyPcLayout.Disk3Nvme);
        var s = RelocationAdvisor.Evaluate([new(RelocatableKind.SteamLibrary, @"C:\Steam", 60 * GB)], [MyPcLayout.C, tinyE]);
        Assert.Empty(s);
    }

    [Fact]
    public void FolderNode_Finish_TotalsAndSortsLargestFirst()
    {
        var root = new FolderNode(@"C:\", "C:");
        root.OwnFileBytes = 5;
        root.FileCount = 1;
        var a = new FolderNode(@"C:\a", "a") { OwnFileBytes = 10, FileCount = 2 };
        var b = new FolderNode(@"C:\b", "b") { OwnFileBytes = 1, FileCount = 1 };
        var bb = new FolderNode(@"C:\b\bb", "bb") { OwnFileBytes = 100, FileCount = 3 };
        b.Children.Add(bb);
        root.Children.Add(a);
        root.Children.Add(b);

        root.Finish();

        Assert.Equal(116, root.Bytes);
        Assert.Equal(7, root.FileCount);
        Assert.Equal(["b", "a"], root.Children.Select(c => c.Name));
        Assert.Equal(101, b.Bytes);
    }

    [Fact]
    public void TopFiles_KeepsOnlyTheLargest()
    {
        var top = new TopFiles(3);
        foreach (var n in new long[] { 5, 1, 9, 3, 7, 2 })
            top.Offer(new LargeFile($@"C:\{n}", n, DateTime.MinValue));
        Assert.Equal([9L, 7L, 5L], top.Result().Select(f => f.Bytes));
    }
}
