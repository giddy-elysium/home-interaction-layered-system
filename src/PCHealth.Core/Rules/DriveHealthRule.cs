using System.Globalization;
using PCHealth.Core.Models;
using PCHealth.Core.Parsing;
using PCHealth.Core.Settings;

namespace PCHealth.Core.Rules;

public sealed record DriveFinding(Severity Severity, string Title, string Explanation, string Action);

/// <summary>A counter that went up between two snapshots.</summary>
public sealed record CounterChange(string Name, long From, long To, Severity Severity, DateTimeOffset Since);

public sealed record DriveHealthAssessment(
    DiskHealthSnapshot Snapshot,
    Severity Severity,
    IReadOnlyList<DriveFinding> Findings,
    IReadOnlyList<CounterChange> Changes,
    TemperatureLimits EffectiveTemperatureLimits);

/// <summary>Reads a disk's SMART / reliability snapshot and says, in plain English, what's wrong (if anything).</summary>
public static class DriveHealthRule
{
    public static DriveHealthAssessment Evaluate(
        DiskHealthSnapshot current, DiskHealthSnapshot? previous, HealthSettings settings)
    {
        var c = CultureInfo.CurrentCulture;
        var findings = new List<DriveFinding>();
        var limits = EffectiveLimits(current, settings);
        string drive = current.Model;

        // 1. The drive's own verdicts come first.
        if (current.SmartPredictsFailure == true || current.FailingAttributes.Count > 0)
        {
            string which = current.FailingAttributes.Count > 0
                ? $" Failing: {string.Join(", ", current.FailingAttributes)}."
                : "";
            findings.Add(new(Severity.Critical,
                $"{drive} predicts it will fail.",
                "The drive's built-in self-monitoring (SMART) has crossed a failure threshold set by the manufacturer." + which,
                "Back up everything on this drive today and plan to replace it. Don't store anything new on it."));
        }

        if (current.NvmeCriticalWarning is int cw && cw != 0)
        {
            findings.Add(new(Severity.Critical,
                $"{drive} is reporting a critical warning.",
                "The drive says: " + string.Join("; ", NvmeHealthLog.Describe(cw)) + ".",
                "Back up this drive now. If the warning is only about temperature, improve airflow around it."));
        }
        else if (current.AvailableSparePercent is int spare && current.AvailableSpareThresholdPercent is int floor
                 && floor > 0 && spare < floor)
        {
            findings.Add(new(Severity.Critical,
                $"{drive} has almost no spare blocks left ({spare}%).",
                "SSDs keep spare blocks to replace worn-out ones. Once they run out, the drive can't repair itself.",
                "Back up this drive and plan to replace it."));
        }

        // 2. Wear.
        if (current.WearPercent is int wear)
        {
            if (wear >= settings.WearCriticalPercent)
                findings.Add(new(Severity.Critical,
                    $"{drive} has used {wear}% of its rated write endurance.",
                    "It has reached the amount of writing the manufacturer guarantees. Many drives keep working past this, but failure risk climbs.",
                    "Keep a current backup and plan a replacement."));
            else if (wear >= settings.WearWarnPercent)
                findings.Add(new(Severity.Warning,
                    $"{drive} has used {wear}% of its rated write endurance.",
                    "It's well into its rated life. It's fine for now, but it's worth planning ahead.",
                    "Make sure it's backed up, and budget for a replacement in the coming months."));
        }

        // 3. Temperature.
        if (current.TemperatureC is int t)
        {
            if (t >= limits.CriticalC)
                findings.Add(new(Severity.Critical,
                    $"{drive} is too hot: {t} °C (limit {limits.CriticalC} °C).",
                    "At this temperature drives slow themselves down to cool off, and sustained heat shortens their life.",
                    "Check that case fans are running and the drive isn't in a dead-air pocket. NVMe drives benefit from a heatsink."));
            else if (t >= limits.WarnC)
                findings.Add(new(Severity.Warning,
                    $"{drive} is running warm: {t} °C (comfortable below {limits.WarnC} °C).",
                    "It's within spec, but running this warm all the time wears drives faster.",
                    "Improve airflow over the drive if you can."));
        }

        // 4. Error counters: any non-zero bad-sector / uncorrected count is worth flagging.
        var changes = CompareCounters(previous, current);
        var changed = changes.Select(ch => ch.Name).ToHashSet();
        foreach (var ch in changes.Where(ch => ch.Severity >= Severity.Warning))
        {
            findings.Add(new(ch.Severity,
                $"{drive}: {ch.Name.ToLowerInvariant()} rose from {ch.From:N0} to {ch.To:N0}.",
                ExplainCounter(ch.Name) + $" It has gone up since {ch.Since.LocalDateTime.ToString("d", c)}.",
                ActionForCounter(ch.Name)));
        }

        void FlagNonZero(string name, long? value)
        {
            if (value is > 0 && !changed.Contains(name))
                findings.Add(new(Severity.Warning,
                    $"{drive}: {value:N0} {name.ToLowerInvariant()}.",
                    ExplainCounter(name),
                    ActionForCounter(name)));
        }
        FlagNonZero(Counter.Reallocated, current.ReallocatedSectors);
        FlagNonZero(Counter.Pending, current.PendingSectors);
        FlagNonZero(Counter.Uncorrectable, current.UncorrectableSectors);
        FlagNonZero(Counter.MediaErrors, current.MediaErrors);
        FlagNonZero(Counter.ReadUncorrected, current.ReadErrorsUncorrected);
        FlagNonZero(Counter.WriteUncorrected, current.WriteErrorsUncorrected);

        foreach (var ch in changes.Where(ch => ch.Severity == Severity.Info))
        {
            findings.Add(new(Severity.Info,
                $"{drive}: {ch.Name.ToLowerInvariant()} went from {ch.From:N0} to {ch.To:N0}.",
                ExplainCounter(ch.Name),
                ActionForCounter(ch.Name)));
        }

        var ordered = findings.OrderByDescending(f => f.Severity).ToList();
        var severity = ordered.Count == 0 ? Severity.Ok : ordered[0].Severity;
        return new DriveHealthAssessment(current, severity, ordered, changes, limits);
    }

    /// <summary>The stricter of the user's limits and any limit the drive itself reports.</summary>
    public static TemperatureLimits EffectiveLimits(DiskHealthSnapshot s, HealthSettings settings)
    {
        var user = settings.TemperatureFor(s.MediaKind);
        static bool Plausible(int? v) => v is >= 30 and <= 150;
        int warn = Plausible(s.DriveWarnTemperatureC) ? Math.Min(user.WarnC, s.DriveWarnTemperatureC!.Value) : user.WarnC;
        int crit = Plausible(s.DriveCritTemperatureC) ? Math.Min(user.CriticalC, s.DriveCritTemperatureC!.Value) : user.CriticalC;
        return new TemperatureLimits(Math.Min(warn, crit), crit);
    }

    public static class Counter
    {
        public const string Reallocated = "Reallocated sectors";
        public const string Pending = "Pending sectors";
        public const string Uncorrectable = "Uncorrectable sectors";
        public const string MediaErrors = "Media errors";
        public const string ReadUncorrected = "Uncorrected read errors";
        public const string WriteUncorrected = "Uncorrected write errors";
        public const string Crc = "Cable (CRC) errors";
        public const string ReadTotal = "Read errors (all)";
        public const string WriteTotal = "Write errors (all)";
        public const string UnsafeShutdowns = "Unsafe shutdowns";
    }

    /// <summary>Finds every counter that increased since the previous snapshot. Counters only ever go up, so any rise is news.</summary>
    public static IReadOnlyList<CounterChange> CompareCounters(DiskHealthSnapshot? previous, DiskHealthSnapshot current)
    {
        var list = new List<CounterChange>();
        if (previous is null) return list;

        void Check(string name, long? before, long? now, Severity severity)
        {
            if (before is long b && now is long n && n > b)
                list.Add(new CounterChange(name, b, n, severity, previous.TakenAt));
        }

        Check(Counter.Reallocated, previous.ReallocatedSectors, current.ReallocatedSectors, Severity.Warning);
        Check(Counter.Pending, previous.PendingSectors, current.PendingSectors, Severity.Warning);
        Check(Counter.Uncorrectable, previous.UncorrectableSectors, current.UncorrectableSectors, Severity.Warning);
        Check(Counter.MediaErrors, previous.MediaErrors, current.MediaErrors, Severity.Warning);
        Check(Counter.ReadUncorrected, previous.ReadErrorsUncorrected, current.ReadErrorsUncorrected, Severity.Warning);
        Check(Counter.WriteUncorrected, previous.WriteErrorsUncorrected, current.WriteErrorsUncorrected, Severity.Warning);
        Check(Counter.Crc, previous.CrcErrors, current.CrcErrors, Severity.Warning);
        // Totals include errors the drive fixed by itself; a rise is worth noting, not alarming.
        Check(Counter.ReadTotal, previous.ReadErrorsTotal, current.ReadErrorsTotal, Severity.Info);
        Check(Counter.WriteTotal, previous.WriteErrorsTotal, current.WriteErrorsTotal, Severity.Info);
        Check(Counter.UnsafeShutdowns, previous.UnsafeShutdowns, current.UnsafeShutdowns, Severity.Info);
        return list;
    }

    private static string ExplainCounter(string name) => name switch
    {
        Counter.Reallocated => "The drive found sectors it couldn't trust and swapped in spares. A few can be normal; a growing number means the surface or memory is wearing out.",
        Counter.Pending => "These sectors couldn't be read reliably and are waiting to be checked. Data in them may already be unreadable.",
        Counter.Uncorrectable => "These sectors had errors the drive couldn't fix. Files stored there may be damaged.",
        Counter.MediaErrors => "The drive hit data errors it could not correct. Files may be damaged.",
        Counter.ReadUncorrected or Counter.WriteUncorrected => "Data couldn't be read or written correctly even after retrying.",
        Counter.Crc => "Data was garbled on its way between the drive and the motherboard. This is almost always the cable or connector, not the drive.",
        Counter.ReadTotal or Counter.WriteTotal => "Includes errors the drive fixed by itself, which happen in normal use. Only uncorrected errors are a concern.",
        Counter.UnsafeShutdowns => "The PC lost power or was switched off without shutting down properly (power cut, holding the power button, or a crash).",
        _ => "",
    };

    private static string ActionForCounter(string name) => name switch
    {
        Counter.Crc => "Reseat or replace the SATA cable for this drive, and try a different port on the motherboard.",
        Counter.ReadTotal or Counter.WriteTotal => "No action needed unless uncorrected errors also appear.",
        Counter.UnsafeShutdowns => "Use Start → Shut down instead of holding the power button. If the PC is switching off by itself, check for crashes or power problems.",
        _ => "Back up this drive now. If the number keeps rising, replace the drive.",
    };
}
