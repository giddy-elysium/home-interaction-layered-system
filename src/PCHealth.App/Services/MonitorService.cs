using System.Windows.Threading;
using PCHealth.Core;
using PCHealth.Core.Models;
using PCHealth.Core.Monitoring;
using PCHealth.Core.Rules;
using PCHealth.Core.Settings;

namespace PCHealth.App.Services;

/// <summary>One consistent picture of the PC, shared by every screen.</summary>
public sealed record SystemState(
    IReadOnlyList<VolumeInfo> Volumes,
    HealthReport Report,
    IReadOnlyList<DiskStatus> Disks,
    MaintenanceStatus? Maintenance,
    PlacementAdvice? Placement,
    DateTimeOffset CheckedAt);

/// <summary>
/// Detects drives, reads health and maintenance status, scores everything, and tells the
/// screens. Runs on the UI thread's dispatcher; the slow work happens on background tasks.
/// Read-only: nothing here changes the PC.
/// </summary>
public sealed class MonitorService : IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaintenanceInterval = TimeSpan.FromMinutes(30);

    private readonly IDriveDetector _detector;
    private readonly DriveHealthMonitor _health;
    private readonly IMaintenanceChecks _maintenanceChecks;
    private readonly IElevatedHealthReader _elevated;
    private readonly DispatcherTimer _timer;
    private MaintenanceStatus? _maintenance;
    private DateTimeOffset _maintenanceCheckedAt = DateTimeOffset.MinValue;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public MonitorService(IDriveDetector detector, DriveHealthMonitor health, IMaintenanceChecks maintenance,
        IElevatedHealthReader elevated, HealthSettings settings)
    {
        _detector = detector;
        _health = health;
        _maintenanceChecks = maintenance;
        _elevated = elevated;
        Settings = settings;
        _timer = new DispatcherTimer { Interval = RefreshInterval };
        _timer.Tick += async (_, _) => await RefreshAsync();
    }

    public HealthSettings Settings { get; }
    public SystemState? State { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>Raised on the UI thread whenever <see cref="State"/> or <see cref="LastError"/> changes.</summary>
    public event EventHandler? Updated;

    public void Start()
    {
        _ = RefreshAsync();
        _timer.Start();
    }

    public async Task RefreshAsync()
    {
        if (!await _gate.WaitAsync(0)) return; // a refresh is already running
        try
        {
            var volumes = await _detector.DetectAsync();
            var disks = await _health.RefreshAsync(volumes, Settings);
            await PublishAsync(volumes, disks);
        }
        catch (Exception ex)
        {
            LastError = $"Couldn't read drive information: {ex.Message}";
            Updated?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Runs the elevated helper (UAC prompt) for full SMART data. Call only after the user agreed.</summary>
    public async Task<ElevatedHealthResult> ReadFullHealthAsync()
    {
        var result = await _elevated.ReadFullAsync();
        if (result.Outcome != ElevatedOutcome.Success) return result;

        await _gate.WaitAsync();
        try
        {
            var volumes = State?.Volumes ?? await _detector.DetectAsync();
            var disks = await _health.RecordFullAsync(volumes, result.Snapshots, Settings);
            await PublishAsync(volumes, disks);
        }
        finally
        {
            _gate.Release();
        }
        return result;
    }

    private async Task PublishAsync(IReadOnlyList<VolumeInfo> volumes, IReadOnlyList<DiskStatus> disks)
    {
        var now = DateTimeOffset.Now;
        if (now - _maintenanceCheckedAt > MaintenanceInterval || _maintenance is null)
        {
            try
            {
                _maintenance = await _maintenanceChecks.CheckAsync(disks.Select(d => d.Disk).ToList());
                _maintenanceCheckedAt = now;
            }
            catch (Exception)
            {
                // Maintenance status is a nice-to-have; keep the last known value.
            }
        }

        var placement = PlacementAdvisor.Evaluate(volumes);
        var extra = new List<Recommendation>(DriveHealthMonitor.ToRecommendations(disks));
        if (_maintenance is not null) extra.AddRange(MaintenanceRule.Evaluate(_maintenance, volumes));
        if (placement is not null)
        {
            extra.Add(new Recommendation(Severity.Info, placement.Title, placement.Explanation,
                "See \"Where Windows lives\" on the Drive health screen for a step-by-step guide. PC Health never moves Windows itself.",
                volumes.FirstOrDefault(v => v.IsBoot)?.DriveLetter, RecommendationCategory.Placement, true));
        }

        var report = HealthScorer.Evaluate(volumes, Settings, extra);
        State = new SystemState(volumes, report, disks, _maintenance, placement, now);
        LastError = null;
        Updated?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => _timer.Stop();
}
