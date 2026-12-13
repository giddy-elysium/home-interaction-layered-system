using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.Rules;
using PCHealth.Core.Settings;

namespace PCHealth.Core.Space;

public sealed record PagefileInfo(string Path, long AllocatedBytes, long CurrentUsageBytes, long PeakUsageBytes)
{
    public char DriveLetter => char.ToUpperInvariant(Path[0]);
}

public sealed record SystemFilesInfo(
    long? HiberfilBytes,
    bool HibernationEnabled,
    bool FastStartupEnabled,
    IReadOnlyList<PagefileInfo> Pagefiles,
    bool AutomaticPagefile,
    long TotalRamBytes);

public enum SystemFileAction
{
    HibernationOff,
    HibernationReduced,
    HibernationFull,
    MovePagefile,
    ResetPagefile,
}

public sealed record SystemFileOption(SystemFileAction Action, string Label, string Effect, long ApproxBytesFreed);

public sealed record SystemFileAdvice(
    string Id,
    Severity Severity,
    string Title,
    string Explanation,
    IReadOnlyList<SystemFileOption> Options,
    long PotentialBytes,
    char? TargetDrive = null);

/// <summary>Explains the big hidden files on the Windows drive and what can safely be done about them.</summary>
public static class SystemFilesAdvisor
{
    public const string HibernationId = "hibernation";
    public const string PagefileId = "pagefile";

    /// <summary>Keep this much pagefile on the Windows drive so Windows can still record why it crashed.</summary>
    public const long SmallBootPagefileBytes = 1024L * 1024 * 1024;

    public static IReadOnlyList<SystemFileAdvice> Evaluate(SystemFilesInfo info, IReadOnlyList<VolumeInfo> volumes, HealthSettings settings)
    {
        var list = new List<SystemFileAdvice>();
        var boot = volumes.FirstOrDefault(v => v.IsBoot);
        if (boot is null) return list;
        var bootSeverity = SpaceRule.Classify(boot, settings.BootDrive);
        bool bootTight = bootSeverity >= Severity.Warning;

        if (info.HibernationEnabled && info.HiberfilBytes is long hib && hib >= 1L * 1024 * 1024 * 1024)
        {
            long reducedSize = info.TotalRamBytes / 5; // "reduced" type is ~20% of RAM
            long reducedFrees = Math.Max(0, hib - reducedSize);
            var options = new List<SystemFileOption>
            {
                new(SystemFileAction.HibernationOff, "Turn off hibernation",
                    $"Frees {ByteSize.Format(hib)}. Hibernate and Fast Startup stop working; starting from fully off may take a few seconds longer. Sleep keeps working.",
                    hib),
            };
            if (reducedFrees >= 1L * 1024 * 1024 * 1024)
                options.Add(new(SystemFileAction.HibernationReduced, "Keep Fast Startup only",
                    $"Shrinks the file to about {ByteSize.Format(reducedSize)}, freeing about {ByteSize.Format(reducedFrees)}. Fast Startup keeps working; the Hibernate option goes away.",
                    reducedFrees));

            list.Add(new SystemFileAdvice(HibernationId,
                bootTight ? Severity.Warning : Severity.Info,
                $"The hibernation file takes {ByteSize.Format(hib)} on {boot.Root}",
                $"Windows reserves hiberfil.sys so it can save everything in memory to the drive and power off completely. " +
                $"It's sized from your {ByteSize.Format(info.TotalRamBytes)} of RAM, which is why it's so big. " +
                (info.FastStartupEnabled ? "Fast Startup also uses part of it. " : "") +
                "Most desktops use Sleep instead of Hibernate." +
                (bootTight ? $" With {boot.Root} this full, it's the single biggest thing you can safely reclaim." : ""),
                options, hib));
        }

        var bootPagefile = info.Pagefiles.FirstOrDefault(p => p.DriveLetter == boot.DriveLetter);
        var target = PagefileTarget(volumes, bootPagefile?.AllocatedBytes ?? 0);
        if (bootPagefile is not null && bootPagefile.AllocatedBytes > SmallBootPagefileBytes * 2 && target is not null)
        {
            long frees = bootPagefile.AllocatedBytes - SmallBootPagefileBytes;
            list.Add(new SystemFileAdvice(PagefileId,
                Severity.Info,
                $"The pagefile takes {ByteSize.Format(bootPagefile.AllocatedBytes)} on {boot.Root}",
                $"The pagefile is overflow space for memory. With {ByteSize.Format(info.TotalRamBytes)} of RAM, Windows barely uses it " +
                $"(currently {ByteSize.Format(bootPagefile.CurrentUsageBytes)}). Moving most of it to {target.Root} ({target.Disk!.MediaKind.DisplayName()}) frees space on {boot.Root}. " +
                $"A small {ByteSize.Format(SmallBootPagefileBytes)} pagefile stays on {boot.Root} so Windows can still record why it crashed, if it ever does. Takes effect after a restart.",
                [
                    new(SystemFileAction.MovePagefile, $"Move pagefile to {target.Root}",
                        $"Frees about {ByteSize.Format(frees)} on {boot.Root} after the next restart.", frees),
                ],
                frees, target.DriveLetter));
        }
        else if (!info.AutomaticPagefile && bootPagefile is not null && bootPagefile.AllocatedBytes <= SmallBootPagefileBytes * 2
                 && info.Pagefiles.Any(p => p.DriveLetter != boot.DriveLetter))
        {
            list.Add(new SystemFileAdvice(PagefileId, Severity.Ok,
                $"The pagefile has been moved off {boot.Root}",
                $"Most of the pagefile is on {string.Join(", ", info.Pagefiles.Where(p => p.DriveLetter != boot.DriveLetter).Select(p => p.DriveLetter + ":"))}, with a small one left on {boot.Root}.",
                [new(SystemFileAction.ResetPagefile, "Put it back to Windows' default", $"Windows manages the pagefile on {boot.Root} again after a restart.", 0)],
                0));
        }

        return list;
    }

    /// <summary>The best drive to hold the pagefile: a non-Windows SSD (fastest first) with plenty of room.</summary>
    public static VolumeInfo? PagefileTarget(IReadOnlyList<VolumeInfo> volumes, long pagefileBytes)
    {
        long needed = Math.Max(pagefileBytes * 2, 16L * 1024 * 1024 * 1024);
        return volumes
            .Where(v => !v.IsBoot && v.Disk is { } d && d.MediaKind.IsSsd() && v.FreeBytes > needed)
            .OrderByDescending(v => PlacementAdvisor.SpeedRank(v.Disk!.MediaKind))
            .ThenByDescending(v => v.FreeBytes)
            .FirstOrDefault();
    }

    /// <summary>Turns advice worth acting on into dashboard recommendations.</summary>
    public static IEnumerable<Recommendation> ToRecommendations(IEnumerable<SystemFileAdvice> advice, char bootLetter) =>
        advice.Where(a => a.Severity >= Severity.Info && a.Options.Count > 0 && a.PotentialBytes > 0)
              .Select(a => new Recommendation(a.Severity, a.Title, a.Explanation,
                  $"Open Space & cleanup → Big system files & moving. Best option: \"{a.Options[0].Label}\", which frees about {ByteSize.Format(a.Options[0].ApproxBytesFreed)}.",
                  bootLetter, RecommendationCategory.Space, true));
}
