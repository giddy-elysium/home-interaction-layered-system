using PCHealth.Core.Models;

namespace PCHealth.Core;

/// <summary>Finds the volumes on this PC and the physical disk behind each.</summary>
public interface IDriveDetector
{
    Task<IReadOnlyList<VolumeInfo>> DetectAsync(CancellationToken cancellationToken = default);
}

/// <summary>Takes one live CPU/RAM/disk/GPU reading. Call about once a second.</summary>
public interface IPerfSampler : IDisposable
{
    PerfSample Sample();
}

/// <summary>Reads whatever disk health data Windows shares with a normal (non-admin) process.</summary>
public interface IDiskHealthReader
{
    Task<IReadOnlyList<DiskHealthSnapshot>> ReadAsync(IReadOnlyList<PhysicalDiskInfo> disks, CancellationToken cancellationToken = default);
}

public enum ElevatedOutcome
{
    Success,
    /// <summary>The user said No at the UAC prompt. Not an error.</summary>
    Declined,
    Failed,
}

/// <summary>An open connection to the elevated helper. One UAC prompt per session.</summary>
public interface IElevatedSession : IAsyncDisposable
{
    bool IsAlive { get; }

    /// <summary>Runs one allow-listed request. Progress lines from the helper go to <paramref name="progress"/>.</summary>
    Task<HelperResult> RunAsync(HelperRequest request, IProgress<string>? progress = null, CancellationToken cancellationToken = default);
}

public sealed record ElevatedStart(ElevatedOutcome Outcome, IElevatedSession? Session, string? Message = null);

/// <summary>Starts the elevated helper (shows the UAC prompt).</summary>
public interface IElevatedSessionFactory
{
    Task<ElevatedStart> StartAsync(CancellationToken cancellationToken = default);
}

/// <summary>Stores disk health snapshots so trends and changes can be shown over weeks.</summary>
public interface IHealthHistory
{
    Task SaveAsync(IEnumerable<DiskHealthSnapshot> snapshots, CancellationToken cancellationToken = default);

    /// <summary>Most recent snapshot for a disk taken strictly before <paramref name="before"/> (or the latest if null).</summary>
    Task<DiskHealthSnapshot?> GetLatestAsync(string diskKey, DateTimeOffset? before = null, CancellationToken cancellationToken = default);

    /// <summary>Most recent snapshot taken by the elevated helper.</summary>
    Task<DiskHealthSnapshot?> GetLatestFullAsync(string diskKey, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DiskHealthSnapshot>> GetHistoryAsync(string diskKey, DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <summary>The first snapshot ever stored for a disk (optionally only full ones).</summary>
    Task<DiskHealthSnapshot?> GetOldestAsync(string diskKey, bool fullOnly = false, CancellationToken cancellationToken = default);

    /// <summary>Most recent full snapshot taken strictly before <paramref name="before"/>.</summary>
    Task<DiskHealthSnapshot?> GetLatestFullAsync(string diskKey, DateTimeOffset before, CancellationToken cancellationToken = default);
}

public sealed record OptimizeScheduleStatus(bool Exists, bool Enabled, DateTimeOffset? LastRun, DateTimeOffset? NextRun, int? LastResult);

public sealed record MaintenanceStatus(
    /// <summary>Windows sends TRIM for NTFS volumes (fsutil DisableDeleteNotify = 0). Null = couldn't tell.</summary>
    bool? TrimEnabledNtfs,
    bool? TrimEnabledRefs,
    OptimizeScheduleStatus? OptimizeSchedule,
    /// <summary>Per disk number: does the drive itself report TRIM support?</summary>
    IReadOnlyDictionary<int, bool> DriveSupportsTrim);

/// <summary>Read-only checks of Windows' drive-maintenance settings.</summary>
public interface IMaintenanceChecks
{
    Task<MaintenanceStatus> CheckAsync(IReadOnlyList<PhysicalDiskInfo> disks, CancellationToken cancellationToken = default);
}
