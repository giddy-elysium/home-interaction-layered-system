using System.Globalization;
using PCHealth.Core.Models;
using PCHealth.Core.Rules;
using PCHealth.Core.Settings;
using PCHealth.Core.Tests.Fixtures;

namespace PCHealth.Core.Tests;

public class PlacementAndMaintenanceTests
{
    public PlacementAndMaintenanceTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    [Fact]
    public void MyPc_RecommendsMovingWindowsToTheNvme()
    {
        var advice = PlacementAdvisor.Evaluate(MyPcLayout.All);

        Assert.NotNull(advice);
        Assert.Equal(3, advice.TargetDisk.DiskNumber);
        Assert.True(advice.IsFaster);
        Assert.True(advice.IsLarger);
        Assert.Equal("Windows is on a slower drive than your Samsung SSD 980 1TB (E:).", advice.Title);
        Assert.Contains("4 to 6 times faster", advice.Explanation);
        Assert.Contains("about 4× the size", advice.Explanation);
    }

    [Fact]
    public void MyPc_Guide_WarnsThatE_HoldsDataAndSuggestsParkingItOnF()
    {
        var advice = PlacementAdvisor.Evaluate(MyPcLayout.All)!;

        Assert.Equal(MyPcLayout.E.UsedBytes, advice.DataOnTargetBytes);
        var emptyStep = Assert.Single(advice.Steps, s => s.StartsWith("Empty E:"));
        Assert.Contains("will erase it", emptyStep);
        Assert.Contains("F: (2.6 TB free)", emptyStep);
        Assert.StartsWith("Back up first", advice.Steps[0]);
    }

    [Fact]
    public void BootAlreadyOnNvme_NoAdvice()
    {
        var c = MyPcLayout.C with { Disk = MyPcLayout.Disk3Nvme };
        var e = MyPcLayout.E with { Disk = MyPcLayout.Disk1Sata };
        Assert.Null(PlacementAdvisor.Evaluate([c, MyPcLayout.D, e, MyPcLayout.F]));
    }

    [Fact]
    public void BiggerHardDrive_IsNeverSuggestedOverAnSsd()
    {
        // Only C: (SATA SSD) and F: (4 TB HDD): F is larger but slower → no advice.
        Assert.Null(PlacementAdvisor.Evaluate([MyPcLayout.C, MyPcLayout.F]));
    }

    [Fact]
    public void SameSpeedButMuchLarger_IsSuggested()
    {
        var bigSata = new PhysicalDiskInfo(5, "Big SATA SSD", MediaKind.SataSsd, 2_000_000_000_000, DiskHealth.Healthy);
        var g = MyPcLayout.Volume('G', 1800, 1700, disk: bigSata);

        var advice = PlacementAdvisor.Evaluate([MyPcLayout.C, g]);

        Assert.NotNull(advice);
        Assert.False(advice.IsFaster);
        Assert.True(advice.IsLarger);
        Assert.StartsWith("Windows is on a smaller drive", advice.Title);
    }

    [Fact]
    public void UsbDrives_AreNeverSuggested()
    {
        var usb = new PhysicalDiskInfo(6, "USB NVMe enclosure", MediaKind.Usb, 2_000_000_000_000, DiskHealth.Healthy);
        Assert.Null(PlacementAdvisor.Evaluate([MyPcLayout.C, MyPcLayout.Volume('U', 1800, 1800, disk: usb)]));
    }

    [Fact]
    public void TargetTooSmallForWindows_NotSuggested()
    {
        var tinyNvme = new PhysicalDiskInfo(7, "Tiny NVMe", MediaKind.NvmeSsd, 128L * 1024 * 1024 * 1024, DiskHealth.Healthy);
        var c = MyPcLayout.C; // ~209 GB used
        Assert.Null(PlacementAdvisor.Evaluate([c, MyPcLayout.Volume('T', 119, 119, disk: tinyNvme)]));
    }

    [Fact]
    public void EmptyTarget_HasNoEmptyFirstStep()
    {
        var e = MyPcLayout.E with { FreeBytes = MyPcLayout.E.CapacityBytes };
        var advice = PlacementAdvisor.Evaluate([MyPcLayout.C, e])!;
        Assert.DoesNotContain(advice.Steps, s => s.StartsWith("Empty"));
    }

    private static MaintenanceStatus Status(bool? trim = true, bool scheduled = true, DateTimeOffset? lastRun = null,
        Dictionary<int, bool>? support = null) =>
        new(trim, true, new OptimizeScheduleStatus(true, scheduled, lastRun ?? DateTimeOffset.Now.AddDays(-3), null, 0),
            support ?? new() { [1] = true, [2] = true, [3] = true });

    [Fact]
    public void Maintenance_AllGood_NoRecommendations() =>
        Assert.Empty(MaintenanceRule.Evaluate(Status(), MyPcLayout.All));

    [Fact]
    public void Maintenance_TrimOff_Warns()
    {
        var r = Assert.Single(MaintenanceRule.Evaluate(Status(trim: false), MyPcLayout.All));
        Assert.Equal(Severity.Warning, r.Severity);
        Assert.Contains("DisableDeleteNotify 0", r.Action);
    }

    [Fact]
    public void Maintenance_ScheduleOff_Warns()
    {
        var r = Assert.Single(MaintenanceRule.Evaluate(Status(scheduled: false), MyPcLayout.All));
        Assert.Contains("Optimize Drives", r.Title);
    }

    [Fact]
    public void Maintenance_NotRunFor30Days_IsInfo()
    {
        var r = Assert.Single(MaintenanceRule.Evaluate(Status(lastRun: DateTimeOffset.Now.AddDays(-45)), MyPcLayout.All));
        Assert.Equal(Severity.Info, r.Severity);
    }

    [Fact]
    public void Maintenance_SsdWithoutTrimSupport_IsInfo()
    {
        var r = Assert.Single(MaintenanceRule.Evaluate(Status(support: new() { [1] = true, [2] = false, [3] = true }), MyPcLayout.All));
        Assert.Equal('D', r.DriveLetter);
    }

    [Fact]
    public void Maintenance_HddTrimIsIrrelevant()
    {
        // Disk 0 (HDD) "not supporting" TRIM must not produce a recommendation.
        Assert.Empty(MaintenanceRule.Evaluate(Status(support: new() { [0] = false, [1] = true, [2] = true, [3] = true }), MyPcLayout.All));
    }

    [Fact]
    public void Scorer_InfoNeverWorsensOverall_AndRanksLast()
    {
        var c = MyPcLayout.C with { FreeBytes = MyPcLayout.C.CapacityBytes / 2 };
        var tip = new Recommendation(Severity.Info, "Tip", "", "", 'C', RecommendationCategory.Placement, true);
        var warm = new Recommendation(Severity.Warning, "Warm", "", "", 'E', RecommendationCategory.DriveHealth);

        var good = HealthScorer.Evaluate([c, MyPcLayout.E], HealthSettings.Default, [tip]);
        Assert.Equal(OverallHealth.Good, good.Overall);

        var mixed = HealthScorer.Evaluate([c, MyPcLayout.E], HealthSettings.Default, [tip, warm]);
        Assert.Equal(["Warm", "Tip"], mixed.Recommendations.Select(r => r.Title));
    }

    [Fact]
    public void Scorer_MyPc_FullPicture_TopActionsInOrder()
    {
        var placement = PlacementAdvisor.Evaluate(MyPcLayout.All)!;
        var extra = new[]
        {
            new Recommendation(Severity.Info, placement.Title, placement.Explanation, "", 'C', RecommendationCategory.Placement, true),
        };

        var report = HealthScorer.Evaluate(MyPcLayout.All, HealthSettings.Default, extra);

        Assert.Equal(OverallHealth.Problem, report.Overall);
        Assert.Equal('C', report.TopActions[0].DriveLetter);
        Assert.Equal(RecommendationCategory.Space, report.TopActions[0].Category);
        Assert.Equal(RecommendationCategory.Placement, report.TopActions[1].Category);
    }
}
