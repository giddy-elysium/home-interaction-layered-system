using PCHealth.Core.Models;
using PCHealth.Core.Rules;
using PCHealth.Core.Settings;
using PCHealth.Core.Tests.Fixtures;

namespace PCHealth.Core.Tests;

public class HealthScorerTests
{
    private static readonly HealthSettings Defaults = HealthSettings.Default;

    [Fact]
    public void MyPc_OverallIsProblem_BecauseBootDriveIsCritical()
    {
        var report = HealthScorer.Evaluate(MyPcLayout.All, Defaults);

        Assert.Equal(OverallHealth.Problem, report.Overall);
        var top = Assert.Single(report.TopActions);
        Assert.Equal('C', top.DriveLetter);
        Assert.Equal(Severity.Critical, top.Severity);
    }

    [Fact]
    public void Volumes_AreReturnedInDriveLetterOrder()
    {
        var report = HealthScorer.Evaluate(MyPcLayout.All, Defaults);
        Assert.Equal("CDEF", new string(report.Volumes.Select(a => a.Volume.DriveLetter).ToArray()));
    }

    [Fact]
    public void AllHealthy_IsGood_WithNoActions()
    {
        var c = MyPcLayout.C with { FreeBytes = MyPcLayout.C.CapacityBytes / 2 };
        var report = HealthScorer.Evaluate([c, MyPcLayout.D, MyPcLayout.E, MyPcLayout.F], Defaults);

        Assert.Equal(OverallHealth.Good, report.Overall);
        Assert.Empty(report.Recommendations);
    }

    [Fact]
    public void OnlyWarnings_IsNeedsAttention()
    {
        var c = MyPcLayout.Volume('C', 223, 30, boot: true); // 13.5%
        var report = HealthScorer.Evaluate([c, MyPcLayout.E], Defaults);

        Assert.Equal(OverallHealth.NeedsAttention, report.Overall);
    }

    [Fact]
    public void UnhealthyDisk_RanksAboveFullBootDrive()
    {
        var badHdd = MyPcLayout.Disk0IronWolf with { Health = DiskHealth.Unhealthy };
        var f = MyPcLayout.F with { Disk = badHdd };
        var report = HealthScorer.Evaluate([MyPcLayout.C, MyPcLayout.D, MyPcLayout.E, f], Defaults);

        Assert.Equal(OverallHealth.Problem, report.Overall);
        Assert.Equal('F', report.TopActions[0].DriveLetter);
        Assert.Contains("unhealthy", report.TopActions[0].Title);
        Assert.Equal('C', report.TopActions[1].DriveLetter);
    }

    [Fact]
    public void DiskHealthWarning_AloneIsNeedsAttention()
    {
        var c = MyPcLayout.C with { FreeBytes = MyPcLayout.C.CapacityBytes / 2 };
        var worn = MyPcLayout.Disk3Nvme with { Health = DiskHealth.Warning };
        var report = HealthScorer.Evaluate([c, MyPcLayout.E with { Disk = worn }], Defaults);

        Assert.Equal(OverallHealth.NeedsAttention, report.Overall);
        Assert.Contains("Samsung SSD 980 1TB", report.TopActions[0].Title);
    }

    [Fact]
    public void DiskWithTwoVolumes_GivesOneHealthRecommendation()
    {
        var bad = MyPcLayout.Disk0IronWolf with { Health = DiskHealth.Unhealthy };
        var g = MyPcLayout.Volume('G', 2000, 1000, disk: bad);
        var h = MyPcLayout.Volume('H', 2000, 1000, disk: bad);
        var report = HealthScorer.Evaluate([g, h], Defaults);

        var rec = Assert.Single(report.Recommendations);
        Assert.Contains("G:, H:", rec.Title);
    }

    [Fact]
    public void TopActions_AreCappedAtThree()
    {
        var vols = "CDEFG".Select((l, i) => MyPcLayout.Volume(l, 1000, 10, boot: i == 0)).ToList();
        var report = HealthScorer.Evaluate(vols, Defaults);

        Assert.Equal(5, report.Recommendations.Count);
        Assert.Equal(3, report.TopActions.Count);
        Assert.Equal('C', report.TopActions[0].DriveLetter); // boot drive first
    }

    [Fact]
    public void VolumeWithoutDiskInfo_StillScored()
    {
        var v = MyPcLayout.C with { Disk = null };
        var report = HealthScorer.Evaluate([v], Defaults);
        Assert.Equal(OverallHealth.Problem, report.Overall);
    }
}
