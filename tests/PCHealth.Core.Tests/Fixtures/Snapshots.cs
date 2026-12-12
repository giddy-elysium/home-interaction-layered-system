using PCHealth.Core.Models;

namespace PCHealth.Core.Tests.Fixtures;

public static class Snapshots
{
    public static readonly DateTimeOffset Now = new(2026, 12, 12, 21, 0, 0, TimeSpan.Zero);

    /// <summary>A snapshot for one of the owner's disks with no readings filled in.</summary>
    public static DiskHealthSnapshot Empty(PhysicalDiskInfo disk, DateTimeOffset? at = null, bool full = false) => new()
    {
        TakenAt = at ?? Now,
        DiskKey = disk.Key,
        DiskNumber = disk.DiskNumber,
        Model = disk.FriendlyName,
        MediaKind = disk.MediaKind,
        IsFull = full,
    };

    /// <summary>The Samsung 980 as it really read on 2026-12-12 (no admin needed).</summary>
    public static DiskHealthSnapshot Samsung980(DateTimeOffset? at = null) => Empty(MyPcLayout.Disk3Nvme, at) with
    {
        TemperatureC = 33,
        DriveWarnTemperatureC = 82,
        DriveCritTemperatureC = 85,
        WearPercent = 0,
        AvailableSparePercent = 100,
        AvailableSpareThresholdPercent = 10,
        PowerOnHours = 3246,
        UnsafeShutdowns = 85,
        MediaErrors = 0,
        NvmeCriticalWarning = 0,
    };

    /// <summary>The IronWolf with a typical healthy full SMART read.</summary>
    public static DiskHealthSnapshot IronWolf(DateTimeOffset? at = null, bool full = true) => Empty(MyPcLayout.Disk0IronWolf, at, full) with
    {
        TemperatureC = 25,
        DriveWarnTemperatureC = 70,
        PowerOnHours = 20_000,
        ReallocatedSectors = full ? 0 : null,
        PendingSectors = full ? 0 : null,
        UncorrectableSectors = full ? 0 : null,
        CrcErrors = full ? 0 : null,
        SmartPredictsFailure = full ? false : null,
    };

    /// <summary>Builds a 512-byte NVMe health log.</summary>
    public static byte[] NvmeLog(int criticalWarning = 0, int kelvin = 306, int spare = 100, int spareThreshold = 10,
        int used = 0, long powerCycles = 900, long poh = 3246, long unsafeShutdowns = 85, long mediaErrors = 0)
    {
        var b = new byte[512];
        b[0] = (byte)criticalWarning;
        BitConverter.GetBytes((ushort)kelvin).CopyTo(b, 1);
        b[3] = (byte)spare;
        b[4] = (byte)spareThreshold;
        b[5] = (byte)used;
        BitConverter.GetBytes(powerCycles).CopyTo(b, 112);
        BitConverter.GetBytes(poh).CopyTo(b, 128);
        BitConverter.GetBytes(unsafeShutdowns).CopyTo(b, 144);
        BitConverter.GetBytes(mediaErrors).CopyTo(b, 160);
        return b;
    }

    /// <summary>Builds an ATA SMART data (or thresholds) buffer: 2-byte revision + 30 × 12-byte entries.</summary>
    public static byte[] AtaBlob(params (int Id, int Current, long Raw)[] attributes)
    {
        var b = new byte[512];
        for (int i = 0; i < attributes.Length; i++)
        {
            int o = 2 + i * 12;
            b[o] = (byte)attributes[i].Id;
            b[o + 3] = (byte)attributes[i].Current;
            b[o + 4] = (byte)attributes[i].Current;
            for (int k = 0; k < 6; k++) b[o + 5 + k] = (byte)(attributes[i].Raw >> (8 * k));
        }
        return b;
    }

    public static byte[] AtaThresholds(params (int Id, int Threshold)[] limits)
    {
        var b = new byte[512];
        for (int i = 0; i < limits.Length; i++)
        {
            b[2 + i * 12] = (byte)limits[i].Id;
            b[2 + i * 12 + 1] = (byte)limits[i].Threshold;
        }
        return b;
    }
}
