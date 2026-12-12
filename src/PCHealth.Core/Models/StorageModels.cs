namespace PCHealth.Core.Models;

/// <summary>What kind of storage device a physical disk is.</summary>
public enum MediaKind
{
    Unknown,
    Hdd,
    SataSsd,
    NvmeSsd,
    /// <summary>An SSD on a bus other than SATA/NVMe (e.g. SAS, RAID controller).</summary>
    OtherSsd,
    Usb,
}

/// <summary>Health status as Windows Storage reports it (MSFT_PhysicalDisk.HealthStatus).</summary>
public enum DiskHealth
{
    Unknown,
    Healthy,
    Warning,
    Unhealthy,
}

public sealed record PhysicalDiskInfo(
    int DiskNumber,
    string FriendlyName,
    MediaKind MediaKind,
    long SizeBytes,
    DiskHealth Health,
    string? FirmwareVersion = null,
    string? SerialNumber = null)
{
    /// <summary>
    /// Stable identity for history. Disk numbers can change when drives are added or moved,
    /// and two identical models (like two "SATA3 240GB SSD") only differ by serial number.
    /// </summary>
    public string Key => string.IsNullOrWhiteSpace(SerialNumber)
        ? $"{FriendlyName}#{DiskNumber}"
        : $"{FriendlyName}|{SerialNumber.Trim()}";
}

public sealed record VolumeInfo(
    char DriveLetter,
    string Label,
    string FileSystem,
    long CapacityBytes,
    long FreeBytes,
    bool IsBoot,
    PhysicalDiskInfo? Disk)
{
    public long UsedBytes => CapacityBytes - FreeBytes;

    public double FreePercent => CapacityBytes <= 0 ? 0 : FreeBytes * 100.0 / CapacityBytes;

    public double UsedPercent => CapacityBytes <= 0 ? 0 : 100.0 - FreePercent;

    public string Root => $"{DriveLetter}:";
}

public static class MediaKindExtensions
{
    public static string DisplayName(this MediaKind kind) => kind switch
    {
        MediaKind.Hdd => "HDD",
        MediaKind.SataSsd => "SATA SSD",
        MediaKind.NvmeSsd => "NVMe SSD",
        MediaKind.OtherSsd => "SSD",
        MediaKind.Usb => "USB drive",
        _ => "Unknown type",
    };

    /// <summary>With the right article for how it's said aloud: "an NVMe SSD", "a SATA SSD", "an HDD".</summary>
    public static string WithArticle(this MediaKind kind) => kind switch
    {
        MediaKind.Hdd => "an HDD",
        MediaKind.SataSsd => "a SATA SSD",
        MediaKind.NvmeSsd => "an NVMe SSD",
        MediaKind.OtherSsd => "an SSD",
        MediaKind.Usb => "a USB drive",
        _ => "an unknown type of drive",
    };

    public static bool IsSsd(this MediaKind kind) =>
        kind is MediaKind.SataSsd or MediaKind.NvmeSsd or MediaKind.OtherSsd;
}
