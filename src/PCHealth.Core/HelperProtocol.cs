using PCHealth.Core.Models;

namespace PCHealth.Core;

/// <summary>
/// Contract between the app and PCHealth.Helper.exe (the elevated helper).
/// The helper only runs commands named here; anything else is refused.
/// </summary>
public static class HelperProtocol
{
    public const string HelperExeName = "PCHealth.Helper.exe";

    /// <summary>Read SMART + reliability counters for every disk. Read-only.</summary>
    public const string ReadHealth = "read-health";

    public static readonly IReadOnlySet<string> AllowedCommands = new HashSet<string>(StringComparer.Ordinal) { ReadHealth };

    /// <summary>Pipe names must look like "PCHealth-" + a GUID, so the helper can't be pointed at arbitrary pipes.</summary>
    public const string PipePrefix = "PCHealth-";

    public static bool IsValidPipeName(string? name) =>
        name is not null && name.StartsWith(PipePrefix, StringComparison.Ordinal)
        && Guid.TryParseExact(name[PipePrefix.Length..], "N", out _);
}

public sealed record HelperResponse(bool Ok, string? Error, IReadOnlyList<DiskHealthSnapshot> Snapshots);
