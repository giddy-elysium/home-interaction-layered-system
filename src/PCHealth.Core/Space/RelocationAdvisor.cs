using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.Rules;

namespace PCHealth.Core.Space;

public enum RelocatableKind
{
    Downloads,
    Videos,
    Pictures,
    Music,
    Documents,
    SteamLibrary,
    EpicGames,
    XboxGames,
}

public sealed record RelocationCandidate(RelocatableKind Kind, string Path, long Bytes);

public sealed record RelocationSuggestion(
    RelocationCandidate Candidate,
    VolumeInfo Target,
    string Title,
    string Why,
    IReadOnlyList<string> Steps);

/// <summary>
/// "Move this off C:" — finds big, movable folders on the Windows drive and says where they'd
/// fit best and how to move them with Windows' or the launcher's own tools. Guidance only.
/// </summary>
public static class RelocationAdvisor
{
    public const long MinimumBytes = 1L * 1024 * 1024 * 1024;
    private const long Headroom = 20L * 1024 * 1024 * 1024;

    public static bool IsGame(RelocatableKind k) => k is RelocatableKind.SteamLibrary or RelocatableKind.EpicGames or RelocatableKind.XboxGames;

    public static IReadOnlyList<RelocationSuggestion> Evaluate(IEnumerable<RelocationCandidate> candidates, IReadOnlyList<VolumeInfo> volumes)
    {
        var boot = volumes.FirstOrDefault(v => v.IsBoot);
        if (boot is null) return [];

        var list = new List<RelocationSuggestion>();
        foreach (var c in candidates.Where(c => c.Bytes >= MinimumBytes && char.ToUpperInvariant(c.Path[0]) == boot.DriveLetter)
                                    .OrderByDescending(c => c.Bytes))
        {
            var target = PickTarget(c, volumes);
            if (target is null) continue;
            list.Add(new RelocationSuggestion(c, target,
                $"{Name(c.Kind)} uses {ByteSize.Format(c.Bytes)} on {boot.Root}",
                Why(c, target),
                Steps(c, target)));
        }
        return list;
    }

    private static VolumeInfo? PickTarget(RelocationCandidate c, IReadOnlyList<VolumeInfo> volumes)
    {
        var others = volumes.Where(v => !v.IsBoot && v.Disk is not null && v.Disk.MediaKind != MediaKind.Usb
                                        && v.FreeBytes > c.Bytes + Headroom).ToList();
        // Games load faster from the quickest drive; photos, videos and downloads are fine on a big hard drive.
        return IsGame(c.Kind)
            ? others.OrderByDescending(v => PlacementAdvisor.SpeedRank(v.Disk!.MediaKind)).ThenByDescending(v => v.FreeBytes).FirstOrDefault()
            : others.OrderByDescending(v => v.Disk!.MediaKind == MediaKind.Hdd).ThenByDescending(v => v.FreeBytes).FirstOrDefault();
    }

    public static string Name(RelocatableKind k) => k switch
    {
        RelocatableKind.SteamLibrary => "Steam games",
        RelocatableKind.EpicGames => "Epic Games",
        RelocatableKind.XboxGames => "Xbox / Game Pass games",
        _ => k.ToString(),
    };

    private static string Why(RelocationCandidate c, VolumeInfo target)
    {
        string where = $"{target.Root} ({target.Disk!.MediaKind.DisplayName()}, {ByteSize.Format(target.FreeBytes)} free)";
        return IsGame(c.Kind)
            ? $"Games are big and don't need to live on the Windows drive. {where} has room, and is a good fit because games load quickly from it."
            : $"These are your own files and don't need to be on the Windows drive. {where} has plenty of room for them.";
    }

    private static IReadOnlyList<string> Steps(RelocationCandidate c, VolumeInfo target)
    {
        string t = target.Root;
        return c.Kind switch
        {
            RelocatableKind.SteamLibrary =>
            [
                $"Open Steam → Settings → Storage.",
                $"Use the drive menu to add a new library on {t}.",
                $"Back on the {c.Path[..2]} library, tick the games to move and click Move, then choose {t}.",
            ],
            RelocatableKind.EpicGames =>
            [
                "Close the Epic Games Launcher.",
                $"Move the game's folder from {c.Path} to a folder on {t}, for example {t}\\Epic Games.",
                $"In the launcher, click Install on the game and choose the folder on {t}. Epic checks the existing files instead of downloading them again.",
            ],
            RelocatableKind.XboxGames =>
            [
                $"Open the Xbox app → Settings → Install options, and set {t} as the default for new games.",
                $"For installed games: Windows Settings → Apps → Installed apps → the game → ⋯ → Move, and choose {t}.",
            ],
            _ =>
            [
                $"Open File Explorer, right-click {c.Kind} (under This PC or Quick access) and choose Properties.",
                $"On the Location tab, click Move… and pick or create a folder on {t}, for example {t}\\{c.Kind}.",
                "Click Apply, then Yes when Windows offers to move the existing files. Apps that save there will follow automatically.",
            ],
        };
    }
}
