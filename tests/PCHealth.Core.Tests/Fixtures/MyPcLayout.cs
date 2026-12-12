using PCHealth.Core.Models;

namespace PCHealth.Core.Tests.Fixtures;

/// <summary>
/// The owner's real PC as detected on 2026-12-12 (byte values copied from WMI).
/// C: boot SATA SSD nearly full, D: SATA SSD, E: empty-ish NVMe, F: IronWolf HDD.
/// </summary>
public static class MyPcLayout
{
    public static readonly PhysicalDiskInfo Disk0IronWolf =
        new(0, "ST4000VN008-2DR166", MediaKind.Hdd, 4_000_787_030_016, DiskHealth.Healthy, "SC60");
    public static readonly PhysicalDiskInfo Disk1Sata =
        new(1, "SATA3 240GB SSD", MediaKind.SataSsd, 240_057_409_536, DiskHealth.Healthy, "S1120A0");
    public static readonly PhysicalDiskInfo Disk2Sata =
        new(2, "SATA3 240GB SSD", MediaKind.SataSsd, 240_057_409_536, DiskHealth.Healthy, "S1120A0");
    public static readonly PhysicalDiskInfo Disk3Nvme =
        new(3, "Samsung SSD 980 1TB", MediaKind.NvmeSsd, 1_000_204_886_016, DiskHealth.Healthy, "2B4QFXO7");

    public static VolumeInfo C => new('C', "Local Disk", "NTFS", 239_410_868_224, 15_791_271_936, IsBoot: true, Disk1Sata);
    public static VolumeInfo D => new('D', "New Volume", "NTFS", 240_055_742_464, 28_539_932_672, IsBoot: false, Disk2Sata);
    public static VolumeInfo E => new('E', "New Volume", "NTFS", 1_000_186_310_656, 797_674_782_720, IsBoot: false, Disk3Nvme);
    public static VolumeInfo F => new('F', "New Volume", "NTFS", 4_000_768_323_584, 2_815_676_522_496, IsBoot: false, Disk0IronWolf);

    public static IReadOnlyList<VolumeInfo> All => [F, C, E, D]; // deliberately unsorted

    /// <summary>A volume with the given capacity (GB) and free space (GB).</summary>
    public static VolumeInfo Volume(char letter, double capacityGb, double freeGb, bool boot = false, PhysicalDiskInfo? disk = null)
    {
        const double gb = 1024d * 1024 * 1024;
        return new VolumeInfo(letter, "Test", "NTFS", (long)(capacityGb * gb), (long)(freeGb * gb), boot, disk ?? Disk3Nvme);
    }
}
