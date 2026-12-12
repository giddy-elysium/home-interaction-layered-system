using System.Globalization;
using System.Windows;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.Rules;
using PCHealth.Core.Settings;

namespace PCHealth.App.ViewModels;

public sealed class VolumeCardViewModel
{
    public VolumeCardViewModel(SpaceAssessment assessment, HealthSettings settings)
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

        // Windows only exposes drive temperature to administrator processes.
        TemperatureText = "Temp: n/a";
        TemperatureTip = "Windows only shares drive temperature with admin processes. " +
                         "The Drive health screen (Phase 2) will collect it through a small elevated helper.";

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
    public string TemperatureTip { get; }
    public string TargetText { get; }
    public string Explanation { get; }
}
