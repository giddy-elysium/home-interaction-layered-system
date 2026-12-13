namespace PCHealth.Core.Activity;

public enum ActivityResult
{
    Succeeded,
    PartlyDone,
    Failed,
    /// <summary>The user said no (confirmation or UAC prompt). Nothing was changed.</summary>
    Cancelled,
}

/// <summary>One line in the Activity history: what was done, when, how it went, and how much space it freed.</summary>
public sealed record ActivityEntry(
    DateTimeOffset At,
    string Area,
    string Action,
    ActivityResult Result,
    string? Target = null,
    long? BytesFreed = null,
    string? Details = null,
    bool Elevated = false,
    long Id = 0);

public static class ActivityAreas
{
    public const string Cleanup = "Cleanup";
    public const string DriveMaintenance = "Drive maintenance";
    public const string DriveHealth = "Drive health";
    public const string SystemFiles = "System files";
    public const string RestorePoint = "Restore point";
}

public interface IActivityLog
{
    Task<long> AddAsync(ActivityEntry entry, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ActivityEntry>> GetRecentAsync(int count = 500, CancellationToken cancellationToken = default);
}
