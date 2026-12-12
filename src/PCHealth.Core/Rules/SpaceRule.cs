using System.Globalization;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.Settings;

namespace PCHealth.Core.Rules;

/// <summary>Ordered: a higher value is more serious.</summary>
public enum Severity
{
    Ok,
    /// <summary>Worth knowing (e.g. a suggestion); never makes the overall score worse.</summary>
    Info,
    Warning,
    Critical,
}

/// <summary>The result of checking one volume's free space, in plain English.</summary>
public sealed record SpaceAssessment(
    VolumeInfo Volume,
    Severity Severity,
    string Headline,
    string Explanation,
    string Action,
    long BytesToFreeForOk);

public static class SpaceRule
{
    public static SpaceThresholds ThresholdsFor(VolumeInfo volume, HealthSettings settings) =>
        volume.IsBoot ? settings.BootDrive : settings.DataDrive;

    public static Severity Classify(VolumeInfo volume, SpaceThresholds t)
    {
        if (volume.CapacityBytes <= 0) return Severity.Ok;
        double freeGb = ByteSize.ToGb(volume.FreeBytes);
        double pct = volume.FreePercent;

        if (pct < t.CriticalPercent || (t.CriticalFreeGb > 0 && freeGb < t.CriticalFreeGb))
            return Severity.Critical;
        if (pct < t.WarnPercent || (t.WarnFreeGb > 0 && freeGb < t.WarnFreeGb))
            return Severity.Warning;
        return Severity.Ok;
    }

    /// <summary>How many bytes must be freed to clear the warning threshold (0 if already fine).</summary>
    public static long BytesToFreeForOk(VolumeInfo volume, SpaceThresholds t)
    {
        double neededForPct = volume.CapacityBytes * t.WarnPercent / 100.0;
        double neededForGb = t.WarnFreeGb * ByteSize.GB;
        double target = Math.Max(neededForPct, neededForGb);
        return Math.Max(0, (long)Math.Ceiling(target - volume.FreeBytes));
    }

    public static SpaceAssessment Evaluate(VolumeInfo volume, HealthSettings settings)
    {
        var t = ThresholdsFor(volume, settings);
        var severity = Classify(volume, t);
        long toFree = BytesToFreeForOk(volume, t);
        var c = CultureInfo.CurrentCulture;

        string free = $"{ByteSize.Format(volume.FreeBytes)} free ({volume.FreePercent.ToString("0.0", c)}%)";
        string name = volume.IsBoot ? $"{volume.Root} (Windows drive)" : volume.Root;

        if (severity == Severity.Ok)
        {
            return new SpaceAssessment(volume, severity,
                $"{name} has plenty of space: {free}.",
                "No action needed.",
                "",
                0);
        }

        string headline = severity == Severity.Critical
            ? $"{name} is almost full: {free}."
            : $"{name} is getting full: {free}.";

        string explanation;
        string action;
        if (volume.IsBoot)
        {
            explanation =
                "Windows needs free space on its own drive for updates, the page file, and temporary files. " +
                (severity == Severity.Critical
                    ? $"Below {t.CriticalPercent.ToString("0", c)}% free, Windows updates can fail to install and the PC can slow down or show low-disk errors."
                    : $"The recommended minimum is {t.WarnPercent.ToString("0", c)}% or {t.WarnFreeGb.ToString("0", c)} GB free, whichever is larger.");
            action =
                $"Free up about {ByteSize.Format(toFree)}. Start with the Recycle Bin and temp files, " +
                "then move large folders (Downloads, Videos, game libraries) to a bigger drive.";
        }
        else
        {
            string ssdNote = volume.Disk?.MediaKind.IsSsd() == true
                ? " SSDs also need some empty space to stay fast and wear evenly."
                : "";
            explanation =
                "When a drive fills up, new files can't be saved and programs that write to it can fail." + ssdNote;
            action =
                $"Free up about {ByteSize.Format(toFree)} by deleting or moving files you no longer need, " +
                "or move large folders to a drive with more room.";
        }

        return new SpaceAssessment(volume, severity, headline, explanation, action, toFree);
    }
}
