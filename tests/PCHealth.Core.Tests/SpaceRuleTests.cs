using System.Globalization;
using PCHealth.Core.Rules;
using PCHealth.Core.Settings;
using PCHealth.Core.Tests.Fixtures;

namespace PCHealth.Core.Tests;

public class SpaceRuleTests
{
    private static readonly HealthSettings Defaults = HealthSettings.Default;

    public SpaceRuleTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    [Fact]
    public void MyPc_BootDriveC_IsCritical()
    {
        var a = SpaceRule.Evaluate(MyPcLayout.C, Defaults);

        Assert.Equal(Severity.Critical, a.Severity);
        Assert.Contains("C: (Windows drive) is almost full", a.Headline);
        Assert.Contains("14.7 GB free (6.6%)", a.Headline);
    }

    [Fact]
    public void MyPc_BootDriveC_SaysHowMuchToFree()
    {
        // Target = max(15% of 223 GB, 25 GB) = 33.4 GB; free = 14.7 GB → about 18.7 GB to free.
        var a = SpaceRule.Evaluate(MyPcLayout.C, Defaults);

        Assert.InRange(a.BytesToFreeForOk / (1024d * 1024 * 1024), 18.6, 18.8);
        Assert.Contains("Free up about 18.7 GB", a.Action);
    }

    [Theory]
    [InlineData('D')]
    [InlineData('E')]
    [InlineData('F')]
    public void MyPc_DataDrives_AreOk(char letter)
    {
        var v = MyPcLayout.All.Single(x => x.DriveLetter == letter);
        Assert.Equal(Severity.Ok, SpaceRule.Evaluate(v, Defaults).Severity);
    }

    [Theory]
    [InlineData(500, 100, Severity.Ok)]        // 20%, 100 GB
    [InlineData(500, 75, Severity.Ok)]         // exactly 15%, 75 GB → not below → Ok
    [InlineData(500, 74, Severity.Warning)]    // 14.8%
    [InlineData(500, 50, Severity.Warning)]    // exactly 10% → not below critical
    [InlineData(500, 49, Severity.Critical)]   // 9.8%
    [InlineData(100, 20, Severity.Warning)]    // 20% but under 25 GB → GB rule triggers
    [InlineData(100, 25, Severity.Ok)]         // exactly 25 GB and 25%
    [InlineData(2000, 280, Severity.Warning)]  // 14% of a big drive, even with 280 GB free
    public void BootDrive_Thresholds(double capacityGb, double freeGb, Severity expected)
    {
        var v = MyPcLayout.Volume('C', capacityGb, freeGb, boot: true);
        Assert.Equal(expected, SpaceRule.Evaluate(v, Defaults).Severity);
    }

    [Theory]
    [InlineData(1000, 150, Severity.Ok)]
    [InlineData(1000, 99, Severity.Warning)]
    [InlineData(1000, 49, Severity.Critical)]
    [InlineData(100, 20, Severity.Ok)]         // no GB rule for data drives
    public void DataDrive_Thresholds(double capacityGb, double freeGb, Severity expected)
    {
        var v = MyPcLayout.Volume('D', capacityGb, freeGb);
        Assert.Equal(expected, SpaceRule.Evaluate(v, Defaults).Severity);
    }

    [Fact]
    public void Thresholds_AreConfigurable()
    {
        var strict = Defaults with { DataDrive = new SpaceThresholds(WarnPercent: 20, WarnFreeGb: 0, CriticalPercent: 15) };

        // D: is 11.9% free: fine by default, critical under the stricter setting.
        Assert.Equal(Severity.Ok, SpaceRule.Evaluate(MyPcLayout.D, Defaults).Severity);
        Assert.Equal(Severity.Critical, SpaceRule.Evaluate(MyPcLayout.D, strict).Severity);
    }

    [Fact]
    public void CriticalFreeGb_WhenSet_TriggersCritical()
    {
        var s = Defaults with { BootDrive = new SpaceThresholds(15, 25, 10, CriticalFreeGb: 10) };
        var v = MyPcLayout.Volume('C', 64, 8, boot: true); // 12.5% but only 8 GB
        Assert.Equal(Severity.Critical, SpaceRule.Evaluate(v, s).Severity);
    }

    [Fact]
    public void ZeroCapacity_IsOk_AndDoesNotThrow()
    {
        var v = MyPcLayout.Volume('Z', 0, 0);
        Assert.Equal(Severity.Ok, SpaceRule.Evaluate(v, Defaults).Severity);
    }

    [Fact]
    public void SsdDataDrive_ExplainsSsdNeedsSpace_HddDoesNot()
    {
        var ssd = MyPcLayout.Volume('D', 1000, 30, disk: MyPcLayout.Disk2Sata);
        var hdd = MyPcLayout.Volume('F', 1000, 30, disk: MyPcLayout.Disk0IronWolf);

        Assert.Contains("SSDs also need", SpaceRule.Evaluate(ssd, Defaults).Explanation);
        Assert.DoesNotContain("SSD", SpaceRule.Evaluate(hdd, Defaults).Explanation);
    }

    [Fact]
    public void EveryWarning_HasExplanationAndAction()
    {
        var v = MyPcLayout.Volume('D', 1000, 30);
        var a = SpaceRule.Evaluate(v, Defaults);
        Assert.False(string.IsNullOrWhiteSpace(a.Explanation));
        Assert.False(string.IsNullOrWhiteSpace(a.Action));
    }
}
