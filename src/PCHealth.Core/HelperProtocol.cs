using System.Text.Json;
using PCHealth.Core.Cleanup;
using PCHealth.Core.Models;

namespace PCHealth.Core;

/// <summary>
/// Contract between the app and PCHealth.Helper.exe (the elevated helper).
/// The app starts the helper once ("session"), sends requests as JSON lines, and the helper
/// answers each with progress lines and one result. The helper runs only the commands listed
/// here, re-checks every argument itself, and exits when told to or after 10 idle minutes.
/// </summary>
public static class HelperProtocol
{
    public const string HelperExeName = "PCHealth.Helper.exe";
    public const string SessionArgument = "session";
    public const string PipePrefix = "PCHealth-";
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(10);

    // Read-only
    public const string ReadHealth = "read-health";
    public const string PreviewSystemCleanup = "preview-system-cleanup";
    public const string AnalyzeFragmentation = "analyze-fragmentation";
    public const string ChkdskScan = "chkdsk-scan";

    // Changes something (logged; some create a restore point first)
    public const string ApplySystemCleanup = "apply-system-cleanup";
    public const string CreateRestorePoint = "create-restore-point";
    public const string Retrim = "retrim";
    public const string OptimizeHdd = "optimize-hdd";
    public const string ScheduleBootCheck = "schedule-boot-check";
    public const string SetHibernation = "set-hibernation";
    public const string MovePagefile = "move-pagefile";
    public const string ResetPagefile = "reset-pagefile";

    // Session control
    public const string Cancel = "cancel";
    public const string Exit = "exit";

    public static readonly IReadOnlySet<string> AllowedCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        ReadHealth, PreviewSystemCleanup, AnalyzeFragmentation, ChkdskScan,
        ApplySystemCleanup, CreateRestorePoint, Retrim, OptimizeHdd, ScheduleBootCheck,
        SetHibernation, MovePagefile, ResetPagefile, Cancel, Exit,
    };

    /// <summary>Options accepted by <see cref="SetHibernation"/>.</summary>
    public static readonly IReadOnlySet<string> HibernationOptions = new HashSet<string>(StringComparer.Ordinal) { "off", "reduced", "full" };

    /// <summary>Pipe names must be "PCHealth-" + a GUID, so the helper can't be pointed at arbitrary pipes.</summary>
    public static bool IsValidPipeName(string? name) =>
        name is not null && name.StartsWith(PipePrefix, StringComparison.Ordinal)
        && Guid.TryParseExact(name[PipePrefix.Length..], "N", out _);

    public static bool IsValidVolume(char? v) => v is >= 'A' and <= 'Z';

    /// <summary>Both sides serialize one JSON object per line with these options.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    /// <summary>Changes that alter Windows' configuration always get a restore point first (the helper enforces this).</summary>
    public static bool AlwaysNeedsRestorePoint(string command) =>
        command is SetHibernation or MovePagefile or ResetPagefile;
}

public sealed record HelperRequest(
    string Command,
    char? Volume = null,
    IReadOnlyList<string>? Categories = null,
    string? Option = null,
    /// <summary>Create a restore point before changing anything.</summary>
    bool RestorePointFirst = false,
    /// <summary>The user agreed to continue if a restore point can't be made.</summary>
    bool AllowWithoutRestorePoint = false);

public enum RestorePointStatus
{
    Created,
    /// <summary>Windows allows one per 24 hours; a recent one already covers this change.</summary>
    RecentExists,
    Failed,
}

public sealed record RestorePointOutcome(RestorePointStatus Status, DateTimeOffset? At, string Message);

public sealed record ToolRun(string CommandLine, int ExitCode, string Output);

public sealed record HelperResult(
    bool Ok,
    string? Error = null,
    IReadOnlyList<DiskHealthSnapshot>? Snapshots = null,
    IReadOnlyList<CleanupPreview>? Previews = null,
    IReadOnlyList<CleanupOutcome>? Cleanup = null,
    ToolRun? Tool = null,
    RestorePointOutcome? RestorePoint = null,
    long? BytesFreed = null,
    /// <summary>The change only takes effect after a restart.</summary>
    bool RestartNeeded = false);

/// <summary>One line from the helper: either a progress note or the final result of a request.</summary>
public sealed record HelperMessage(string Type, string? Text = null, HelperResult? Result = null)
{
    public const string ProgressType = "progress";
    public const string ResultType = "result";
    public static HelperMessage Progress(string text) => new(ProgressType, text);
    public static HelperMessage Done(HelperResult result) => new(ResultType, Result: result);
}
