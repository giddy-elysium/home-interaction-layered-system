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

public sealed record HealthSettings
{
    /// <summary>The Windows drive needs headroom for updates, the pagefile and temp files.</summary>
    public SpaceThresholds BootDrive { get; init; } = new(WarnPercent: 15, WarnFreeGb: 25, CriticalPercent: 10);

    /// <summary>Data drives can safely run fuller than the Windows drive.</summary>
    public SpaceThresholds DataDrive { get; init; } = new(WarnPercent: 10, WarnFreeGb: 0, CriticalPercent: 5);

    public static HealthSettings Default { get; } = new();
}
