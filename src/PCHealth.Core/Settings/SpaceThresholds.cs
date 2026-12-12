using PCHealth.Core.Models;

namespace PCHealth.Core.Settings;

/// <summary>
/// Free-space limits for one class of drive. A drive is at Warning when it is below
/// <see cref="WarnPercent"/> OR below <see cref="WarnFreeGb"/>; Critical when below
/// <see cref="CriticalPercent"/> OR below <see cref="CriticalFreeGb"/>.
/// Set a GB value to 0 to turn that check off.
/// </summary>
public sealed record SpaceThresholds(
    double WarnPercent,
    double WarnFreeGb,
    double CriticalPercent,
    double CriticalFreeGb = 0);

/// <summary>Temperature limits in °C. The stricter of these and the drive's own reported limits is used.</summary>
public sealed record TemperatureLimits(int WarnC, int CriticalC);

public sealed record HealthSettings
{
    /// <summary>The Windows drive needs headroom for updates, the pagefile and temp files.</summary>
    public SpaceThresholds BootDrive { get; init; } = new(WarnPercent: 15, WarnFreeGb: 25, CriticalPercent: 10);

    /// <summary>Data drives can safely run fuller than the Windows drive.</summary>
    public SpaceThresholds DataDrive { get; init; } = new(WarnPercent: 10, WarnFreeGb: 0, CriticalPercent: 5);

    /// <summary>Hard drives last longest kept under ~50 °C.</summary>
    public TemperatureLimits HddTemperature { get; init; } = new(50, 60);
    public TemperatureLimits SataSsdTemperature { get; init; } = new(60, 70);
    /// <summary>NVMe drives run hotter by design and slow themselves down ("throttle") around 80 °C.</summary>
    public TemperatureLimits NvmeTemperature { get; init; } = new(70, 80);

    /// <summary>Percent of rated SSD endurance used before warning / flagging critical.</summary>
    public int WearWarnPercent { get; init; } = 80;
    public int WearCriticalPercent { get; init; } = 100;

    public TemperatureLimits TemperatureFor(MediaKind kind) => kind switch
    {
        MediaKind.Hdd => HddTemperature,
        MediaKind.NvmeSsd => NvmeTemperature,
        _ => SataSsdTemperature,
    };

    public static HealthSettings Default { get; } = new();
}
