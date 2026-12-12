using System.Globalization;
using PCHealth.Core;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.Monitoring;
using PCHealth.Core.Rules;

namespace PCHealth.App.ViewModels;

/// <summary>One labelled reading on a disk card. Kind colours the dot ("Ok"/"Warning"/"Critical"/"Unknown").</summary>
public sealed record MetricRow(string Label, string Value, string Tip, string Kind = "Unknown");

/// <summary>One physical disk on the Drive health screen.</summary>
public sealed class DiskCardViewModel
{
    public DiskCardViewModel(DiskStatus s, MaintenanceStatus? maintenance, Core.Settings.HealthSettings settings)
    {
        var c = CultureInfo.CurrentCulture;
        var d = s.Disk;
        var cur = s.Current;
        var a = s.Assessment;

        Title = d.FriendlyName;
        HoldsWindows = s.HoldsWindows;
        Subtitle = $"{d.MediaKind.DisplayName()} · Disk {d.DiskNumber} · {ByteSize.Format(d.SizeBytes)}"
                   + (s.Volumes.Count > 0 ? $" · {s.Letters}" : "")
                   + (string.IsNullOrEmpty(d.FirmwareVersion) ? "" : $" · firmware {d.FirmwareVersion}");

        Severity = a.Severity switch
        {
            Core.Rules.Severity.Critical => "Critical",
            Core.Rules.Severity.Warning => "Warning",
            _ => "Ok",
        };
        StatusText = a.Severity switch
        {
            Core.Rules.Severity.Critical => "Problem",
            Core.Rules.Severity.Warning => "Needs attention",
            _ => "Healthy",
        };
        // Don't call a drive healthy when all we know is its temperature.
        bool hasHealthData = cur.IsFull || s.LastFullReadAt is not null || cur.NvmeCriticalWarning is not null;
        if (!hasHealthData && a.Severity < Core.Rules.Severity.Warning)
        {
            Severity = "Unknown";
            StatusText = "Not checked yet";
        }

        SourceText = cur.IsFull || s.LastFullReadAt is not null
            ? $"Full SMART data from {s.LastFullReadAt?.LocalDateTime.ToString("g", c) ?? "now"}; temperature is live."
            : d.MediaKind == MediaKind.NvmeSsd
                ? "Live data straight from the drive (no admin needed)."
                : "Basic data only. Use \"Read full SMART data\" for error counters.";

        var rows = new List<MetricRow>();
        var lim = a.EffectiveTemperatureLimits;
        if (cur.TemperatureC is int t)
            rows.Add(new("Temperature", $"{t} °C", $"Comfortable below {lim.WarnC} °C; too hot at {lim.CriticalC} °C.",
                t >= lim.CriticalC ? "Critical" : t >= lim.WarnC ? "Warning" : "Ok"));
        if (cur.WearPercent is int w)
            rows.Add(new("Endurance used", $"{w}%" + (s.WearAtStartOfWindow is int w0 && w0 != w ? $" (was {w0}% 30 days ago)" : ""),
                "How much of the manufacturer's rated write endurance has been used. 0% is new; 100% means rated life reached.",
                w >= settings.WearCriticalPercent ? "Critical" : w >= settings.WearWarnPercent ? "Warning" : "Ok"));
        if (cur.AvailableSparePercent is int sp)
            rows.Add(new("Spare blocks left", $"{sp}%" + (cur.AvailableSpareThresholdPercent is int th ? $" (minimum {th}%)" : ""),
                "Reserve blocks the SSD uses to replace worn-out ones.",
                cur.AvailableSpareThresholdPercent is int th2 && sp < th2 ? "Critical" : "Ok"));
        if (cur.PowerOnHours is long poh)
            rows.Add(new("Powered on", Durations.PowerOnHours(poh), "Total time this drive has been running."));
        if (cur.PowerCycles is long pc)
            rows.Add(new("Power cycles", pc.ToString("N0", c), "How many times the drive has been switched on."));
        if (cur.UnsafeShutdowns is long us)
            rows.Add(new("Unsafe shutdowns", us.ToString("N0", c),
                "Times power was cut without a proper shutdown (power cuts, holding the power button, crashes). Not an error count, but each one is a small risk to data being written at the time.",
                Changed(a, DriveHealthRule.Counter.UnsafeShutdowns) ? "Warning" : "Unknown"));

        void Err(string label, long? v, string counter, string tip)
        {
            if (v is long n)
                rows.Add(new(label, n.ToString("N0", c), tip, n > 0 || Changed(a, counter) ? "Warning" : "Ok"));
        }
        Err("Reallocated sectors", cur.ReallocatedSectors, DriveHealthRule.Counter.Reallocated, "Bad sectors the drive has swapped for spares.");
        Err("Pending sectors", cur.PendingSectors, DriveHealthRule.Counter.Pending, "Sectors waiting to be checked after a read failed.");
        Err("Uncorrectable sectors", cur.UncorrectableSectors, DriveHealthRule.Counter.Uncorrectable, "Sectors with errors the drive couldn't fix.");
        Err("Media errors", cur.MediaErrors, DriveHealthRule.Counter.MediaErrors, "Data errors the drive couldn't correct.");
        Err("Uncorrected read errors", cur.ReadErrorsUncorrected, DriveHealthRule.Counter.ReadUncorrected, "Reads that failed even after retries.");
        Err("Uncorrected write errors", cur.WriteErrorsUncorrected, DriveHealthRule.Counter.WriteUncorrected, "Writes that failed even after retries.");
        Err("Cable (CRC) errors", cur.CrcErrors, DriveHealthRule.Counter.Crc, "Data garbled between drive and motherboard. Usually the cable.");
        if (cur.ReadErrorsTotal is long rt)
            rows.Add(new("Read errors (incl. fixed)", rt.ToString("N0", c), "Includes errors the drive corrected itself, which is normal."));
        if (cur.WriteErrorsTotal is long wt)
            rows.Add(new("Write errors (incl. fixed)", wt.ToString("N0", c), "Includes errors the drive corrected itself, which is normal."));

        // Maintenance done the right way for the drive type.
        if (d.MediaKind.IsSsd())
        {
            bool? driveTrim = maintenance?.DriveSupportsTrim.TryGetValue(d.DiskNumber, out bool ok) == true ? ok : null;
            bool? winTrim = maintenance?.TrimEnabledNtfs;
            string value = (driveTrim, winTrim) switch
            {
                (true, true) => "On (drive supports it, Windows sends it)",
                (_, false) => "Off in Windows",
                (false, _) => "Drive doesn't report support",
                _ => "Couldn't check",
            };
            rows.Add(new("TRIM", value,
                "TRIM lets the SSD clean up deleted blocks in the background so it stays fast. SSDs should be retrimmed, never defragmented.",
                (driveTrim, winTrim) switch { (true, true) => "Ok", (_, false) => "Warning", _ => "Unknown" }));
        }
        else if (d.MediaKind == MediaKind.Hdd)
        {
            var sched = maintenance?.OptimizeSchedule;
            rows.Add(new("Defragmentation",
                sched is { Enabled: true } ? "Handled by Windows' weekly Optimize Drives" : "Not scheduled",
                "Hard drives slow down as files get scattered; Windows' Optimize Drives task defragments them weekly.",
                sched is { Enabled: true } ? "Ok" : "Warning"));
        }
        Metrics = rows;

        Findings = a.Findings.Select(f => new RecommendationItem(f.Severity.ToString(), f.Title, f.Explanation, f.Action)).ToList();
        HasFindings = Findings.Count > 0;

        var temps = s.TemperatureHistory;
        TemperatureValues = temps.Select(p => (double)p.Celsius).ToArray();
        TemperatureMax = Math.Max(lim.CriticalC, temps.Count > 0 ? temps.Max(p => p.Celsius) : 0) + 5;
        HasTemperature = temps.Count > 0;
        HasTemperatureTrend = temps.Count >= 3;
        TemperatureTrendText = temps.Count switch
        {
            0 => "",
            < 3 => "Temperature trend builds up as PC Health runs (one reading an hour while it's open).",
            _ => $"Last 30 days: {temps.Min(p => p.Celsius)}–{temps.Max(p => p.Celsius)} °C, average {temps.Average(p => p.Celsius):0} °C ({temps.Count} readings).",
        };
    }

    private static bool Changed(DriveHealthAssessment a, string counter) => a.Changes.Any(ch => ch.Name == counter);

    public string Title { get; }
    public string Subtitle { get; }
    public bool HoldsWindows { get; }
    public string Severity { get; private set; }
    public string StatusText { get; private set; }
    public string SourceText { get; }
    public IReadOnlyList<MetricRow> Metrics { get; }
    public IReadOnlyList<RecommendationItem> Findings { get; }
    public bool HasFindings { get; }
    public IReadOnlyList<double> TemperatureValues { get; }
    public double TemperatureMax { get; }
    public bool HasTemperature { get; }
    public bool HasTemperatureTrend { get; }
    public string TemperatureTrendText { get; }
}
