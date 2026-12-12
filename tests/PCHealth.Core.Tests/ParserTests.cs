using System.Globalization;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.Parsing;
using PCHealth.Core.Tests.Fixtures;

namespace PCHealth.Core.Tests;

public class ParserTests
{
    public ParserTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    [Fact]
    public void NvmeLog_ParsesTheSamsung980Reading()
    {
        var log = NvmeHealthLog.Parse(Snapshots.NvmeLog());

        Assert.Equal(0, log.CriticalWarning);
        Assert.Equal(33, log.TemperatureC);          // 306 K
        Assert.Equal(100, log.AvailableSparePercent);
        Assert.Equal(10, log.AvailableSpareThresholdPercent);
        Assert.Equal(0, log.PercentageUsed);
        Assert.Equal(3246, log.PowerOnHours);
        Assert.Equal(85, log.UnsafeShutdowns);
        Assert.Equal(0, log.MediaErrors);
        Assert.Equal(900, log.PowerCycles);
    }

    [Fact]
    public void NvmeLog_HugeCounter_IsClampedNotNegative()
    {
        var bytes = Snapshots.NvmeLog();
        bytes[144 + 8] = 1; // high 64 bits of unsafe shutdowns set
        Assert.Equal(long.MaxValue, NvmeHealthLog.Parse(bytes).UnsafeShutdowns);
    }

    [Fact]
    public void NvmeLog_TooShort_Throws() =>
        Assert.Throws<ArgumentException>(() => NvmeHealthLog.Parse(new byte[100]));

    [Fact]
    public void NvmeCriticalWarning_DescribesEachBit()
    {
        var text = NvmeHealthLog.Describe(0b1001).ToList();
        Assert.Equal(2, text.Count);
        Assert.Contains("spare blocks have run low", text);
        Assert.Contains("the drive has switched itself to read-only", text);
    }

    [Fact]
    public void AtaSmart_ParsesAttributesAndThresholds()
    {
        var data = Snapshots.AtaBlob((5, 100, 12), (9, 98, 0x0000_1234_0000_4E20), (194, 64, 0x0028_0012_0024));
        var limits = Snapshots.AtaThresholds((5, 36), (9, 0), (194, 0));

        var attrs = AtaSmart.Parse(data, limits);

        Assert.Equal(3, attrs.Count);
        var realloc = attrs.Single(a => a.Id == 5);
        Assert.Equal(12, realloc.Raw);
        Assert.Equal(36, realloc.Threshold);
        Assert.False(realloc.IsFailing);
        // Seagate packs extra data in the upper bytes of power-on hours and temperature.
        Assert.Equal(20_000, AtaSmart.Value(attrs.Single(a => a.Id == 9)));
        Assert.Equal(0x24, AtaSmart.Value(attrs.Single(a => a.Id == 194)));
    }

    [Fact]
    public void AtaSmart_AttributeAtThreshold_IsFailing()
    {
        var attrs = AtaSmart.Parse(Snapshots.AtaBlob((5, 36, 2000)), Snapshots.AtaThresholds((5, 36)));
        Assert.True(attrs[0].IsFailing);
    }

    [Fact]
    public void AtaSmart_ZeroThreshold_NeverFails()
    {
        var attrs = AtaSmart.Parse(Snapshots.AtaBlob((194, 0, 30)), Snapshots.AtaThresholds((194, 0)));
        Assert.False(attrs[0].IsFailing);
    }

    [Fact]
    public void AtaSmart_ApplyTo_FillsSnapshot_SsdUses174ForUnsafeShutdowns()
    {
        var attrs = AtaSmart.Parse(Snapshots.AtaBlob(
            (5, 100, 3), (9, 100, 15000), (12, 100, 700), (174, 100, 41), (192, 100, 99),
            (194, 70, 30), (197, 100, 1), (198, 100, 0), (199, 100, 7)));

        var s = AtaSmart.ApplyTo(Snapshots.Empty(MyPcLayout.Disk1Sata), attrs);

        Assert.Equal(3, s.ReallocatedSectors);
        Assert.Equal(15000, s.PowerOnHours);
        Assert.Equal(700, s.PowerCycles);
        Assert.Equal(41, s.UnsafeShutdowns);
        Assert.Equal(30, s.TemperatureC);
        Assert.Equal(1, s.PendingSectors);
        Assert.Equal(0, s.UncorrectableSectors);
        Assert.Equal(7, s.CrcErrors);
        Assert.Empty(s.FailingAttributes);
    }

    [Fact]
    public void AtaSmart_ApplyTo_HddUses192ForUnsafeShutdowns()
    {
        var attrs = AtaSmart.Parse(Snapshots.AtaBlob((174, 100, 41), (192, 100, 99)));
        var s = AtaSmart.ApplyTo(Snapshots.Empty(MyPcLayout.Disk0IronWolf), attrs);
        Assert.Equal(99, s.UnsafeShutdowns);
    }

    [Fact]
    public void AtaSmart_ApplyTo_KeepsLiveTemperature()
    {
        var live = Snapshots.Empty(MyPcLayout.Disk0IronWolf) with { TemperatureC = 26 };
        var s = AtaSmart.ApplyTo(live, AtaSmart.Parse(Snapshots.AtaBlob((194, 70, 40))));
        Assert.Equal(26, s.TemperatureC);
    }

    [Fact]
    public void AtaSmart_ApplyTo_ListsFailingAttributes()
    {
        var attrs = AtaSmart.Parse(Snapshots.AtaBlob((5, 30, 2000)), Snapshots.AtaThresholds((5, 36)));
        var s = AtaSmart.ApplyTo(Snapshots.Empty(MyPcLayout.Disk0IronWolf), attrs);
        Assert.Equal(["5 Reallocated sectors"], s.FailingAttributes);
    }

    [Theory]
    [InlineData("NTFS DisableDeleteNotify = 0  (Allows TRIM operations to be sent to the storage device)\r\nReFS DisableDeleteNotify = 0  (Allows TRIM operations to be sent to the storage device)", true, true)]
    [InlineData("NTFS DisableDeleteNotify = 1  (Disallows TRIM)\r\nReFS DisableDeleteNotify = 0", false, true)]
    [InlineData("DisableDeleteNotify = 0", true, null)]
    [InlineData("Error: Access is denied.", null, null)]
    public void Fsutil_ParsesTrimState(string output, bool? ntfs, bool? refs) =>
        Assert.Equal((ntfs, refs), FsutilParser.ParseTrim(output));

    [Theory]
    [InlineData(0, "0 hours")]
    [InlineData(1, "1 hour")]
    [InlineData(240, "240 hours (about 10 days of running time)")]
    [InlineData(3246, "3,246 hours (about 4.4 months of running time)")]
    [InlineData(20000, "20,000 hours (about 2.3 years of running time)")]
    public void Durations_PowerOnHours(long hours, string expected) =>
        Assert.Equal(expected, Durations.PowerOnHours(hours));

    [Fact]
    public void DiskKey_UsesSerial_SoIdenticalModelsDiffer()
    {
        var a = MyPcLayout.Disk1Sata with { SerialNumber = "2020031300038" };
        var b = MyPcLayout.Disk2Sata with { SerialNumber = "2020031300710" };
        Assert.NotEqual(a.Key, b.Key);
        Assert.Equal("SATA3 240GB SSD|2020031300038", a.Key);
        Assert.Equal("SATA3 240GB SSD#2", MyPcLayout.Disk2Sata with { SerialNumber = null } is var c ? c.Key : "");
    }
}
