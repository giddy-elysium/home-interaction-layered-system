using PCHealth.Core.Models;
using PCHealth.Core.Monitoring;
using PCHealth.Core.Rules;
using PCHealth.Core.Settings;
using PCHealth.Core.Tests.Fixtures;

namespace PCHealth.Core.Tests;

public class DriveHealthMonitorTests
{
    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    /// <summary>Returns whatever the test sets, stamped with the clock's time.</summary>
    private sealed class FakeReader(Clock clock) : IDiskHealthReader
    {
        public Func<PhysicalDiskInfo, DiskHealthSnapshot> Next { get; set; } = d => Snapshots.Empty(d);
        public Task<IReadOnlyList<DiskHealthSnapshot>> ReadAsync(IReadOnlyList<PhysicalDiskInfo> disks, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DiskHealthSnapshot>>(disks.Select(d => Next(d) with { TakenAt = clock.Now }).ToList());
    }

    private sealed class MemoryHistory : IHealthHistory
    {
        public List<DiskHealthSnapshot> Rows { get; } = [];
        private IEnumerable<DiskHealthSnapshot> For(string key) => Rows.Where(r => r.DiskKey == key).OrderBy(r => r.TakenAt);

        public Task SaveAsync(IEnumerable<DiskHealthSnapshot> s, CancellationToken ct = default) { Rows.AddRange(s); return Task.CompletedTask; }
        public Task<DiskHealthSnapshot?> GetLatestAsync(string key, DateTimeOffset? before = null, CancellationToken ct = default) =>
            Task.FromResult(For(key).LastOrDefault(r => before is null || r.TakenAt < before));
        public Task<DiskHealthSnapshot?> GetLatestFullAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(For(key).LastOrDefault(r => r.IsFull));
        public Task<DiskHealthSnapshot?> GetLatestFullAsync(string key, DateTimeOffset before, CancellationToken ct = default) =>
            Task.FromResult(For(key).LastOrDefault(r => r.IsFull && r.TakenAt < before));
        public Task<IReadOnlyList<DiskHealthSnapshot>> GetHistoryAsync(string key, DateTimeOffset since, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DiskHealthSnapshot>>(For(key).Where(r => r.TakenAt >= since).ToList());
        public Task<DiskHealthSnapshot?> GetOldestAsync(string key, bool fullOnly = false, CancellationToken ct = default) =>
            Task.FromResult(For(key).FirstOrDefault(r => !fullOnly || r.IsFull));
    }

    private readonly Clock _clock = new(Snapshots.Now);
    private readonly MemoryHistory _history = new();
    private readonly FakeReader _reader;
    private readonly DriveHealthMonitor _monitor;
    private static readonly HealthSettings Settings = HealthSettings.Default;

    public DriveHealthMonitorTests()
    {
        _reader = new FakeReader(_clock);
        _monitor = new DriveHealthMonitor(_reader, _history, _clock);
    }

    [Fact]
    public async Task OneStatusPerPhysicalDisk_WithItsVolumes()
    {
        var statuses = await _monitor.RefreshAsync(MyPcLayout.All, Settings);

        Assert.Equal([0, 1, 2, 3], statuses.Select(s => s.Disk.DiskNumber));
        Assert.True(statuses.Single(s => s.Disk.DiskNumber == 1).HoldsWindows);
        Assert.Equal("E:", statuses.Single(s => s.Disk.DiskNumber == 3).Letters);
    }

    [Fact]
    public async Task SavesAtMostOncePerHourPerDisk()
    {
        await _monitor.RefreshAsync(MyPcLayout.All, Settings);
        _clock.Now = _clock.Now.AddMinutes(30);
        await _monitor.RefreshAsync(MyPcLayout.All, Settings);
        Assert.Equal(4, _history.Rows.Count);

        _clock.Now = _clock.Now.AddMinutes(31);
        await _monitor.RefreshAsync(MyPcLayout.All, Settings);
        Assert.Equal(8, _history.Rows.Count);
    }

    [Fact]
    public async Task Throttle_RemembersSavesFromBeforeARestart()
    {
        await _monitor.RefreshAsync(MyPcLayout.All, Settings);
        var restarted = new DriveHealthMonitor(_reader, _history, _clock);
        _clock.Now = _clock.Now.AddMinutes(10);
        await restarted.RefreshAsync(MyPcLayout.All, Settings);
        Assert.Equal(4, _history.Rows.Count);
    }

    [Fact]
    public async Task LiveReading_IsMergedWithLastFullRead()
    {
        var full = Snapshots.IronWolf(_clock.Now.AddDays(-1)) with { ReallocatedSectors = 2 };
        await _history.SaveAsync([full]);
        _reader.Next = d => d.DiskNumber == 0 ? Snapshots.IronWolf(full: false) with { TemperatureC = 29 } : Snapshots.Empty(d);

        var hdd = (await _monitor.RefreshAsync(MyPcLayout.All, Settings)).Single(s => s.Disk.DiskNumber == 0);

        Assert.Equal(29, hdd.Current.TemperatureC);      // live
        Assert.Equal(2, hdd.Current.ReallocatedSectors); // from full read
        Assert.Equal(full.TakenAt, hdd.LastFullReadAt);
        Assert.Equal(Severity.Warning, hdd.Assessment.Severity);
    }

    [Fact]
    public async Task ErrorCountRise_StaysFlaggedForAWeek()
    {
        // Full read 10 days ago with 0 reallocated, today's full read with 4.
        await _history.SaveAsync([Snapshots.IronWolf(_clock.Now.AddDays(-10)) with { ReallocatedSectors = 0 }]);
        var today = Snapshots.IronWolf(_clock.Now) with { ReallocatedSectors = 4 };
        var hdd = (await _monitor.RecordFullAsync(MyPcLayout.All, [today], Settings)).Single(s => s.Disk.DiskNumber == 0);
        Assert.Contains(hdd.Assessment.Changes, c => c.Name == DriveHealthRule.Counter.Reallocated && c.From == 0 && c.To == 4);

        // Three days later, hourly saves have happened since, but the rise is still reported.
        _clock.Now = _clock.Now.AddDays(3);
        _reader.Next = d => d.DiskNumber == 0 ? Snapshots.IronWolf(full: false) : Snapshots.Empty(d);
        hdd = (await _monitor.RefreshAsync(MyPcLayout.All, Settings)).Single(s => s.Disk.DiskNumber == 0);
        Assert.Contains(hdd.Assessment.Changes, c => c.Name == DriveHealthRule.Counter.Reallocated);
    }

    [Fact]
    public async Task FirstEverRun_HasNoChanges()
    {
        _reader.Next = d => d.DiskNumber == 3 ? Snapshots.Samsung980() : Snapshots.Empty(d);
        var statuses = await _monitor.RefreshAsync(MyPcLayout.All, Settings);
        Assert.All(statuses, s => Assert.Empty(s.Assessment.Changes));
    }

    [Fact]
    public async Task TemperatureHistory_IncludesStoredAndLiveReadings()
    {
        for (int day = 20; day >= 1; day--)
            await _history.SaveAsync([Snapshots.Samsung980(_clock.Now.AddDays(-day)) with { TemperatureC = 30 + day % 5 }]);
        await _history.SaveAsync([Snapshots.Samsung980(_clock.Now.AddDays(-40))]); // outside the 30-day window

        _reader.Next = d => d.DiskNumber == 3 ? Snapshots.Samsung980() with { TemperatureC = 41 } : Snapshots.Empty(d);
        var nvme = (await _monitor.RefreshAsync(MyPcLayout.All, Settings)).Single(s => s.Disk.DiskNumber == 3);

        Assert.Equal(21, nvme.TemperatureHistory.Count);
        Assert.Equal(41, nvme.TemperatureHistory[^1].Celsius);
    }

    [Fact]
    public async Task ToRecommendations_CarriesDriveLetterAndBootFlag()
    {
        _reader.Next = d => d.DiskNumber == 3 ? Snapshots.Samsung980() with { TemperatureC = 75 } : Snapshots.Empty(d);
        var statuses = await _monitor.RefreshAsync(MyPcLayout.All, Settings);

        var rec = Assert.Single(DriveHealthMonitor.ToRecommendations(statuses));
        Assert.Equal('E', rec.DriveLetter);
        Assert.Equal(RecommendationCategory.DriveHealth, rec.Category);
        Assert.False(rec.IsBootDrive);
    }
}
