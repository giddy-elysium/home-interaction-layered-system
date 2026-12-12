using System.Globalization;
using System.Windows;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.Rules;
using PCHealth.Core.Settings;

namespace PCHealth.App.ViewModels;

public sealed class VolumeCardViewModel
{
    public VolumeCardViewModel(SpaceAssessment assessment, HealthSettings settings, Core.Monitoring.DiskStatus? disk = null)
    {
        var v = assessment.Volume;
        var c = CultureInfo.CurrentCulture;

        Title = $"{v.Root}  {v.Label}";
        IsBoot = v.IsBoot;
        DiskLine = v.Disk is { } d
            ? $"{d.MediaKind.DisplayName()} · {d.FriendlyName} (Disk {d.DiskNumber})"
            : "Physical disk not identified";
        UsedPercent = v.UsedPercent;
        UsedWidth = new GridLength(Math.Max(v.UsedPercent, 0.5), GridUnitType.Star);
        FreeWidth = new GridLength(Math.Max(v.FreePercent, 0.5), GridUnitType.Star);
        UsageText = $"{ByteSize.Format(v.FreeBytes)} free of {ByteSize.Format(v.CapacityBytes)}  ·  {v.UsedPercent.ToString("0", c)}% used";
        Severity = assessment.Severity.ToString();

        SpaceStatus = assessment.Severity switch
        {
            Core.Rules.Severity.Critical => "Almost full",
            Core.Rules.Severity.Warning => "Getting full",
            _ => "Space OK",
        };

        (HealthText, HealthKind) = v.Disk?.Health switch
        {
            DiskHealth.Healthy => ("Drive healthy", "Ok"),
            DiskHealth.Warning => ("Drive warning", "Warning"),
            DiskHealth.Unhealthy => ("Drive unhealthy", "Critical"),
            _ => ("Health unknown", "Unknown"),
        };
        // SMART findings can be worse than Windows' own summary.
        if (disk?.Assessment.Severity is Core.Rules.Severity.Warning or Core.Rules.Severity.Critical)
            (HealthText, HealthKind) = disk.Assessment.Severity == Core.Rules.Severity.Critical
                ? ("Drive problem", "Critical")
                : ("Drive warning", "Warning");

        if (disk?.Current.TemperatureC is int tempC)
        {
            var limits = disk.Assessment.EffectiveTemperatureLimits;
            TemperatureText = $"{tempC} °C";
            TemperatureKind = tempC >= limits.CriticalC ? "Critical" : tempC >= limits.WarnC ? "Warning" : "Ok";
            TemperatureTip = $"Drive temperature. Comfortable below {limits.WarnC} °C; too hot at {limits.CriticalC} °C.";
        }
        else
        {
            TemperatureText = "Temp: n/a";
            TemperatureKind = "Unknown";
            TemperatureTip = disk?.Current.IsFull == true || disk?.LastFullReadAt is not null
                ? "This drive doesn't report its temperature to Windows."
                : "This drive only shares its temperature with administrator programs. Use \"Read full SMART data\" on the Drive health screen.";
        }

        var t = SpaceRule.ThresholdsFor(v, settings);
        TargetText = v.IsBoot
            ? $"Target for the Windows drive: at least {t.WarnPercent.ToString("0", c)}% or {t.WarnFreeGb.ToString("0", c)} GB free"
            : "";

        Explanation = assessment.Severity == Core.Rules.Severity.Ok
            ? assessment.Headline
            : $"{assessment.Headline}\n\n{assessment.Explanation}\n\nWhat to do: {assessment.Action}";
    }

    public string Title { get; }
    public bool IsBoot { get; }
    public string DiskLine { get; }
    public double UsedPercent { get; }
    public GridLength UsedWidth { get; }
    public GridLength FreeWidth { get; }
    public string UsageText { get; }
    /// <summary>"Ok" / "Warning" / "Critical" — drives colors in XAML.</summary>
    public string Severity { get; }
    public string SpaceStatus { get; }
    public string HealthText { get; }
    public string HealthKind { get; }
    public string TemperatureText { get; }
    public string TemperatureKind { get; }
    public string TemperatureTip { get; }
    public string TargetText { get; }
    public string Explanation { get; }
}
