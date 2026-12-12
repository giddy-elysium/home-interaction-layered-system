using System.Globalization;
using PCHealth.Core.Rules;
using PCHealth.Core.Settings;
using PCHealth.Core.Tests.Fixtures;

namespace PCHealth.Core.Tests;

public class DriveHealthRuleTests
{
    private static readonly HealthSettings Defaults = HealthSettings.Default;

    public DriveHealthRuleTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    [Fact]
    public void Samsung980_AsReadToday_IsHealthy()
    {
        var a = DriveHealthRule.Evaluate(Snapshots.Samsung980(), null, Defaults);
        Assert.Equal(Severity.Ok, a.Severity);
        Assert.Empty(a.Findings);
    }

    [Fact]
    public void IronWolf_FullRead_IsHealthy()
    {
        var a = DriveHealthRule.Evaluate(Snapshots.IronWolf(), null, Defaults);
        Assert.Equal(Severity.Ok, a.Severity);
    }

    [Fact]
    public void TemperatureLimits_UseTheStricterOfUserAndDrive()
    {
        // NVMe: user 70/80, drive reports 82/85 → 70/80.
        var nvme = DriveHealthRule.EffectiveLimits(Snapshots.Samsung980(), Defaults);
        Assert.Equal(new TemperatureLimits(70, 80), nvme);

        // IronWolf reports warn 70, no critical → user's 50/60 win.
        var hdd = DriveHealthRule.EffectiveLimits(Snapshots.IronWolf(), Defaults);
        Assert.Equal(new TemperatureLimits(50, 60), hdd);

        // A drive stricter than the user: warn 45 → used.
        var strict = Snapshots.IronWolf() with { DriveWarnTemperatureC = 45 };
        Assert.Equal(45, DriveHealthRule.EffectiveLimits(strict, Defaults).WarnC);

        // Nonsense values (e.g. -32768 for "not set") are ignored.
        var junk = Snapshots.IronWolf() with { DriveWarnTemperatureC = -32768, DriveCritTemperatureC = 0 };
        Assert.Equal(new TemperatureLimits(50, 60), DriveHealthRule.EffectiveLimits(junk, Defaults));
    }

    [Theory]
    [InlineData(49, Severity.Ok)]
    [InlineData(50, Severity.Warning)]
    [InlineData(59, Severity.Warning)]
    [InlineData(60, Severity.Critical)]
    public void HddTemperature(int celsius, Severity expected)
    {
        var a = DriveHealthRule.Evaluate(Snapshots.IronWolf() with { TemperatureC = celsius }, null, Defaults);
        Assert.Equal(expected, a.Severity);
    }

    [Fact]
    public void HotNvme_SaysTooHot_WithPlainAdvice()
    {
        var a = DriveHealthRule.Evaluate(Snapshots.Samsung980() with { TemperatureC = 81 }, null, Defaults);
        var f = Assert.Single(a.Findings);
        Assert.Equal(Severity.Critical, f.Severity);
        Assert.Contains("too hot: 81 °C", f.Title);
        Assert.Contains("heatsink", f.Action);
    }

    [Theory]
    [InlineData(79, Severity.Ok)]
    [InlineData(80, Severity.Warning)]
    [InlineData(100, Severity.Critical)]
    [InlineData(130, Severity.Critical)]
    public void Wear(int used, Severity expected)
    {
        var a = DriveHealthRule.Evaluate(Snapshots.Samsung980() with { WearPercent = used }, null, Defaults);
        Assert.Equal(expected, a.Severity);
    }

    [Fact]
    public void NvmeCriticalWarning_IsCritical_AndExplainsBits()
    {
        var a = DriveHealthRule.Evaluate(Snapshots.Samsung980() with { NvmeCriticalWarning = 0b100 }, null, Defaults);
        Assert.Equal(Severity.Critical, a.Severity);
        Assert.Contains("reliability is degraded", a.Findings[0].Explanation);
    }

    [Fact]
    public void SpareBelowThreshold_WithoutWarningBit_IsCritical()
    {
        var s = Snapshots.Samsung980() with { AvailableSparePercent = 5, NvmeCriticalWarning = null };
        Assert.Equal(Severity.Critical, DriveHealthRule.Evaluate(s, null, Defaults).Severity);
    }

    [Fact]
    public void SmartPredictsFailure_IsCritical()
    {
        var s = Snapshots.IronWolf() with { SmartPredictsFailure = true, FailingAttributes = ["5 Reallocated sectors"] };
        var a = DriveHealthRule.Evaluate(s, null, Defaults);
        var f = a.Findings[0];
        Assert.Equal(Severity.Critical, f.Severity);
        Assert.Contains("predicts it will fail", f.Title);
        Assert.Contains("5 Reallocated sectors", f.Explanation);
        Assert.Contains("Back up", f.Action);
    }

    [Fact]
    public void ExistingReallocatedSectors_AreAWarning()
    {
        var a = DriveHealthRule.Evaluate(Snapshots.IronWolf() with { ReallocatedSectors = 8 }, null, Defaults);
        Assert.Equal(Severity.Warning, a.Severity);
        Assert.Contains("8 reallocated sectors", a.Findings[0].Title);
    }

    [Fact]
    public void RisingReallocatedSectors_ReportsTheChange_Once()
    {
        var before = Snapshots.IronWolf(Snapshots.Now.AddDays(-7)) with { ReallocatedSectors = 8 };
        var now = Snapshots.IronWolf() with { ReallocatedSectors = 24 };

        var a = DriveHealthRule.Evaluate(now, before, Defaults);

        var f = Assert.Single(a.Findings);
        Assert.Contains("rose from 8 to 24", f.Title);
        Assert.Single(a.Changes);
    }

    [Fact]
    public void RisingCrcErrors_PointsAtTheCable()
    {
        var before = Snapshots.IronWolf(Snapshots.Now.AddDays(-7)) with { CrcErrors = 0 };
        var now = Snapshots.IronWolf() with { CrcErrors = 12 };

        var a = DriveHealthRule.Evaluate(now, before, Defaults);

        Assert.Equal(Severity.Warning, a.Severity);
        Assert.Contains("cable", a.Findings[0].Action, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RisingUnsafeShutdowns_IsOnlyInfo()
    {
        var before = Snapshots.Samsung980(Snapshots.Now.AddDays(-7));
        var now = Snapshots.Samsung980() with { UnsafeShutdowns = 87 };

        var a = DriveHealthRule.Evaluate(now, before, Defaults);

        Assert.Equal(Severity.Info, a.Severity);
        Assert.Contains("85 to 87", a.Findings[0].Title);
    }

    [Fact]
    public void CompareCounters_IgnoresFieldsMissingOnEitherSide()
    {
        var before = Snapshots.IronWolf(full: false); // no SMART counters
        var now = Snapshots.IronWolf() with { ReallocatedSectors = 5 };
        Assert.Empty(DriveHealthRule.CompareCounters(before, now));
    }

    [Fact]
    public void CompareCounters_NoPrevious_NoChanges() =>
        Assert.Empty(DriveHealthRule.CompareCounters(null, Snapshots.IronWolf()));

    [Fact]
    public void FindingsAreOrderedMostSevereFirst()
    {
        var s = Snapshots.IronWolf() with { TemperatureC = 55, SmartPredictsFailure = true };
        var a = DriveHealthRule.Evaluate(s, null, Defaults);
        Assert.Equal([Severity.Critical, Severity.Warning], a.Findings.Select(f => f.Severity));
    }

    [Fact]
    public void Merge_KeepsLiveValues_FillsGapsFromFullRead()
    {
        var live = Snapshots.IronWolf(full: false) with { TemperatureC = 27 };
        var full = Snapshots.IronWolf(Snapshots.Now.AddDays(-2)) with { TemperatureC = 31, ReallocatedSectors = 3 };

        var merged = live.MergeMissingFrom(full);

        Assert.Equal(27, merged.TemperatureC);
        Assert.Equal(3, merged.ReallocatedSectors);
        Assert.Equal(live.TakenAt, merged.TakenAt);
    }
}
