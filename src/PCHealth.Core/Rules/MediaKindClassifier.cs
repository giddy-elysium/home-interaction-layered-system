using PCHealth.Core.Models;

namespace PCHealth.Core.Rules;

/// <summary>Turns the raw numeric codes from MSFT_PhysicalDisk into friendly values.</summary>
public static class MediaKindClassifier
{
    // MSFT_PhysicalDisk.MediaType
    public const int MediaTypeUnspecified = 0;
    public const int MediaTypeHdd = 3;
    public const int MediaTypeSsd = 4;
    public const int MediaTypeScm = 5;

    // MSFT_PhysicalDisk.BusType
    public const int BusUsb = 7;
    public const int BusSata = 11;
    public const int BusNvme = 17;

    public static MediaKind Classify(int mediaType, int busType)
    {
        if (busType == BusUsb) return MediaKind.Usb;
        if (busType == BusNvme) return MediaKind.NvmeSsd;   // NVMe is always solid-state
        return mediaType switch
        {
            MediaTypeHdd => MediaKind.Hdd,
            MediaTypeSsd or MediaTypeScm => busType == BusSata ? MediaKind.SataSsd : MediaKind.OtherSsd,
            _ => MediaKind.Unknown,
        };
    }

    /// <summary>MSFT_PhysicalDisk.HealthStatus: 0 Healthy, 1 Warning, 2 Unhealthy, 5 Unknown.</summary>
    public static DiskHealth ClassifyHealth(int healthStatus) => healthStatus switch
    {
        0 => DiskHealth.Healthy,
        1 => DiskHealth.Warning,
        2 => DiskHealth.Unhealthy,
        _ => DiskHealth.Unknown,
    };
}
