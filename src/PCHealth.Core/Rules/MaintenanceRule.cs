using PCHealth.Core.Models;

namespace PCHealth.Core.Rules;

/// <summary>Checks Windows is maintaining each drive the right way for its type.</summary>
public static class MaintenanceRule
{
    public static IReadOnlyList<Recommendation> Evaluate(MaintenanceStatus status, IReadOnlyList<VolumeInfo> volumes)
    {
        var recs = new List<Recommendation>();
        var ssdVolumes = volumes.Where(v => v.Disk?.MediaKind.IsSsd() == true).ToList();

        if (status.TrimEnabledNtfs == false && ssdVolumes.Count > 0)
        {
            recs.Add(new Recommendation(Severity.Warning,
                "TRIM is turned off in Windows.",
                "TRIM tells an SSD which blocks are no longer in use, so it can keep writes fast and wear even. Without it, SSDs slow down over time and wear faster.",
                "Turn it back on: run \"fsutil behavior set DisableDeleteNotify 0\" in an administrator Command Prompt. PC Health will offer a button for this in a later phase.",
                null, RecommendationCategory.Maintenance));
        }

        if (status.OptimizeSchedule is { } sched)
        {
            if (!sched.Exists || !sched.Enabled)
            {
                recs.Add(new Recommendation(Severity.Warning,
                    "Windows' automatic \"Optimize Drives\" schedule is off.",
                    "This weekly task sends TRIM to SSDs and defragments hard drives. Without it, SSDs miss their regular clean-up and the hard drive slowly fragments.",
                    "Open Start → \"Defragment and Optimize Drives\" → Change settings, and tick \"Run on a schedule\".",
                    null, RecommendationCategory.Maintenance));
            }
            else if (sched.LastRun is { } last && last < DateTimeOffset.Now.AddDays(-30) && last.Year > 2000)
            {
                recs.Add(new Recommendation(Severity.Info,
                    $"Drive optimization last ran on {last.LocalDateTime:d}.",
                    "The schedule is on, but it only runs when the PC is idle during Windows' maintenance window. If the PC is usually off or busy then, it gets skipped.",
                    "Leave the PC on and idle occasionally, or run \"Optimize Drives\" by hand.",
                    null, RecommendationCategory.Maintenance));
            }
        }

        foreach (var v in ssdVolumes.Where(v => status.DriveSupportsTrim.TryGetValue(v.Disk!.DiskNumber, out bool ok) && !ok)
                                    .GroupBy(v => v.Disk!.DiskNumber).Select(g => g.First()))
        {
            recs.Add(new Recommendation(Severity.Info,
                $"{v.Disk!.FriendlyName} ({v.Root}) doesn't report TRIM support.",
                "Windows asked the drive and it didn't confirm TRIM. Some drives behind RAID or USB adapters hide it. The drive still works, but may slow down as it fills.",
                "If it's connected through an adapter or RAID, consider connecting it directly to a SATA or M.2 port.",
                v.DriveLetter, RecommendationCategory.Maintenance, v.IsBoot));
        }

        return recs;
    }
}
