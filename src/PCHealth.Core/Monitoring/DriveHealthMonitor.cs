using PCHealth.Core.Models;
using PCHealth.Core.Rules;
using PCHealth.Core.Settings;

namespace PCHealth.Core.Monitoring;

public sealed record TemperaturePoint(DateTimeOffset At, int Celsius);

/// <summary>Everything the UI needs to show for one physical disk.</summary>
public sealed record DiskStatus(
    PhysicalDiskInfo Disk,
    IReadOnlyList<VolumeInfo> Volumes,
    DriveHealthAssessment Assessment,
    DateTimeOffset? LastFullReadAt,
    IReadOnlyList<TemperaturePoint> TemperatureHistory,
    int? WearAtStartOfWindow)
{
    public DiskHealthSnapshot Current => Assessment.Snapshot;
    public string Letters => string.Join(", ", Volumes.Select(v => v.Root));
    public bool HoldsWindows => Volumes.Any(v => v.IsBoot);
}

/// <summary>
/// Combines live readings, the last full (elevated) reading, and stored history into one
/// status per disk. Saves to history at most once an hour per disk so the database stays small.
/// </summary>
public sealed class DriveHealthMonitor(IDiskHealthReader reader, IHealthHistory history, TimeProvider? clock = null)
{
    public static readonly TimeSpan SaveInterval = TimeSpan.FromHours(1);
    /// <summary>Counter rises stay flagged for at least this long.</summary>
    public static readonly TimeSpan ChangeWindow = TimeSpan.FromDays(7);
    public static readonly TimeSpan TrendWindow = TimeSpan.FromDays(30);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, DateTimeOffset> _lastSaved = new();

    /// <summary>Takes a fresh no-admin reading of every disk and evaluates it.</summary>
    public async Task<IReadOnlyList<DiskStatus>> RefreshAsync(
        IReadOnlyList<VolumeInfo> volumes, HealthSettings settings, CancellationToken ct = default)
    {
        var disks = DisksOf(volumes);
        var live = await reader.ReadAsync(disks, ct);
        await SaveThrottledAsync(live, ct);
        return await BuildAsync(volumes, disks, live, settings, ct);
    }

    /// <summary>Stores a full reading from the elevated helper (always saved) and evaluates it.</summary>
    public async Task<IReadOnlyList<DiskStatus>> RecordFullAsync(
        IReadOnlyList<VolumeInfo> volumes, IReadOnlyList<DiskHealthSnapshot> full, HealthSettings settings, CancellationToken ct = default)
    {
        await history.SaveAsync(full, ct);
        foreach (var s in full) _lastSaved[s.DiskKey] = s.TakenAt;
        return await BuildAsync(volumes, DisksOf(volumes), full, settings, ct);
    }

    private static List<PhysicalDiskInfo> DisksOf(IReadOnlyList<VolumeInfo> volumes) =>
        volumes.Where(v => v.Disk is not null).Select(v => v.Disk!).DistinctBy(d => d.DiskNumber).OrderBy(d => d.DiskNumber).ToList();

    private async Task SaveThrottledAsync(IReadOnlyList<DiskHealthSnapshot> live, CancellationToken ct)
    {
        var due = new List<DiskHealthSnapshot>();
        foreach (var s in live)
        {
            if (!_lastSaved.TryGetValue(s.DiskKey, out var last))
            {
                last = (await history.GetLatestAsync(s.DiskKey, null, ct))?.TakenAt ?? DateTimeOffset.MinValue;
                _lastSaved[s.DiskKey] = last;
            }
            if (s.TakenAt - last >= SaveInterval) due.Add(s);
        }
        if (due.Count == 0) return;
        await history.SaveAsync(due, ct);
        foreach (var s in due) _lastSaved[s.DiskKey] = s.TakenAt;
    }

    private async Task<IReadOnlyList<DiskStatus>> BuildAsync(IReadOnlyList<VolumeInfo> volumes, List<PhysicalDiskInfo> disks,
        IReadOnlyList<DiskHealthSnapshot> live, HealthSettings settings, CancellationToken ct)
    {
        var now = _clock.GetLocalNow();
        var result = new List<DiskStatus>();
        foreach (var disk in disks)
        {
            var reading = live.FirstOrDefault(s => s.DiskKey == disk.Key);
            if (reading is null) continue;

            // SATA SMART counters only come from full reads, so carry the last one forward.
            var lastFull = reading.IsFull ? reading : await history.GetLatestFullAsync(disk.Key, ct);
            var current = lastFull is null || ReferenceEquals(lastFull, reading) ? reading : reading.MergeMissingFrom(lastFull) with { IsFull = false };

            // Baseline: the newest snapshot at least ChangeWindow old, else the oldest we have.
            var cutoff = now - ChangeWindow;
            var baseAny = await history.GetLatestAsync(disk.Key, cutoff, ct) ?? await history.GetOldestAsync(disk.Key, false, ct);
            var baseFull = await history.GetLatestFullAsync(disk.Key, cutoff, ct) ?? await history.GetOldestAsync(disk.Key, true, ct);
            var baseline = baseAny is null ? baseFull : baseFull is null ? baseAny : baseAny.MergeMissingFrom(baseFull);

            var assessment = DriveHealthRule.Evaluate(current, baseline, settings);

            var trend = await history.GetHistoryAsync(disk.Key, now - TrendWindow, ct);
            var temps = trend.Where(s => s.TemperatureC is not null)
                             .Select(s => new TemperaturePoint(s.TakenAt, s.TemperatureC!.Value))
                             .ToList();
            if (current.TemperatureC is int t && (temps.Count == 0 || temps[^1].At < current.TakenAt))
                temps.Add(new TemperaturePoint(current.TakenAt, t));
            int? wearStart = trend.FirstOrDefault(s => s.WearPercent is not null)?.WearPercent;

            result.Add(new DiskStatus(disk,
                volumes.Where(v => v.Disk?.DiskNumber == disk.DiskNumber).OrderBy(v => v.DriveLetter).ToList(),
                assessment, lastFull?.TakenAt, temps, wearStart));
        }
        return result;
    }

    /// <summary>Turns each disk's findings into dashboard recommendations.</summary>
    public static IEnumerable<Recommendation> ToRecommendations(IEnumerable<DiskStatus> statuses) =>
        statuses.SelectMany(s => s.Assessment.Findings.Select(f => new Recommendation(
            f.Severity, f.Title, f.Explanation, f.Action,
            s.Volumes.FirstOrDefault()?.DriveLetter, RecommendationCategory.DriveHealth, s.HoldsWindows)));
}
