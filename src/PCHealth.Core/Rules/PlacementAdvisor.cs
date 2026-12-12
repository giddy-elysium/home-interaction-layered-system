using PCHealth.Core.Formatting;
using PCHealth.Core.Models;

namespace PCHealth.Core.Rules;

public sealed record PlacementAdvice(
    PhysicalDiskInfo BootDisk,
    PhysicalDiskInfo TargetDisk,
    IReadOnlyList<VolumeInfo> TargetVolumes,
    bool IsFaster,
    bool IsLarger,
    long WindowsUsedBytes,
    long DataOnTargetBytes,
    string Title,
    string Explanation,
    IReadOnlyList<string> Steps);

/// <summary>
/// Spots when Windows sits on a slower or smaller drive than another installed drive.
/// It only advises: PC Health never clones, partitions, or migrates anything.
/// </summary>
public static class PlacementAdvisor
{
    /// <summary>Free space Windows should have on its new home after moving, on top of what it uses today.</summary>
    public const long HeadroomBytes = 50L * 1024 * 1024 * 1024;

    public static int SpeedRank(MediaKind kind) => kind switch
    {
        MediaKind.NvmeSsd => 3,
        MediaKind.SataSsd or MediaKind.OtherSsd => 2,
        MediaKind.Hdd => 1,
        _ => 0, // USB / unknown: never suggest
    };

    public static PlacementAdvice? Evaluate(IReadOnlyList<VolumeInfo> volumes)
    {
        var boot = volumes.FirstOrDefault(v => v.IsBoot);
        if (boot?.Disk is not { } bootDisk) return null;
        int bootRank = SpeedRank(bootDisk.MediaKind);

        var candidates = volumes
            .Where(v => v.Disk is not null && v.Disk.DiskNumber != bootDisk.DiskNumber)
            .GroupBy(v => v.Disk!.DiskNumber)
            .Select(g => (Disk: g.First().Disk!, Volumes: g.OrderBy(v => v.DriveLetter).ToList()))
            .Where(c => SpeedRank(c.Disk.MediaKind) > 0 && SpeedRank(c.Disk.MediaKind) >= bootRank)
            .Where(c => c.Disk.SizeBytes >= boot.UsedBytes + HeadroomBytes)
            .Select(c => (c.Disk, c.Volumes,
                Faster: SpeedRank(c.Disk.MediaKind) > bootRank,
                Larger: c.Disk.SizeBytes >= bootDisk.SizeBytes * 3 / 2))
            .Where(c => c.Faster || c.Larger)
            .OrderByDescending(c => SpeedRank(c.Disk.MediaKind))
            .ThenByDescending(c => c.Disk.SizeBytes)
            .ToList();

        if (candidates.Count == 0) return null;
        var best = candidates[0];
        var target = best.Disk;
        string letters = string.Join(", ", best.Volumes.Select(v => v.Root));
        long dataOnTarget = best.Volumes.Sum(v => v.UsedBytes);

        string title = best.Faster
            ? $"Windows is on a slower drive than your {target.FriendlyName} ({letters})."
            : $"Windows is on a smaller drive than your {target.FriendlyName} ({letters}).";

        var why = new List<string>
        {
            $"Windows runs from {boot.Root}, on {bootDisk.MediaKind.WithArticle()} ({bootDisk.FriendlyName}, {ByteSize.Format(bootDisk.SizeBytes)}).",
        };
        if (best.Faster)
            why.Add($"{letters} is on {target.MediaKind.WithArticle()}, {SpeedPhrase(bootDisk.MediaKind, target.MediaKind)}");
        if (best.Larger)
            why.Add($"It's also {Ratio(target.SizeBytes, bootDisk.SizeBytes)} the size ({ByteSize.Format(target.SizeBytes)}), so Windows would have room to grow.");
        why.Add(best.Faster
            ? "Moving Windows there would make startup, updates, and app launches noticeably quicker."
            : "Moving Windows there would end the low-space problems on the Windows drive.");

        var steps = BuildSteps(boot, bootDisk, target, letters, dataOnTarget, volumes);

        return new PlacementAdvice(bootDisk, target, best.Volumes, best.Faster, best.Larger,
            boot.UsedBytes, dataOnTarget, title, string.Join(" ", why), steps);
    }

    private static string SpeedPhrase(MediaKind from, MediaKind to) => (from, to) switch
    {
        (MediaKind.SataSsd or MediaKind.OtherSsd, MediaKind.NvmeSsd) =>
            "which is typically 4 to 6 times faster than a SATA SSD for large reads and writes.",
        (MediaKind.Hdd, MediaKind.NvmeSsd) => "which is dramatically faster than a hard drive (often 20× or more for everyday use).",
        (MediaKind.Hdd, _) => "which is far faster than a hard drive for everyday use.",
        _ => "which is faster.",
    };

    private static string Ratio(long a, long b)
    {
        double r = (double)a / b;
        return r >= 1.9 ? $"about {Math.Round(r):0}×" : "about 1.5×";
    }

    private static List<string> BuildSteps(VolumeInfo boot, PhysicalDiskInfo bootDisk, PhysicalDiskInfo target,
        string letters, long dataOnTarget, IReadOnlyList<VolumeInfo> all)
    {
        var steps = new List<string>
        {
            "Back up first. Copy your personal files somewhere safe, or make a full system image with a backup tool, before touching any drive.",
        };

        if (dataOnTarget > 0)
        {
            // Suggest the roomiest other drive to park the target's data on.
            var park = all
                .Where(v => v.Disk is not null && v.Disk.DiskNumber != target.DiskNumber && v.Disk.DiskNumber != bootDisk.DiskNumber)
                .Where(v => v.FreeBytes > dataOnTarget + HeadroomBytes)
                .OrderByDescending(v => v.FreeBytes)
                .FirstOrDefault();
            string where = park is null ? "another drive" : $"{park.Root} ({ByteSize.Format(park.FreeBytes)} free)";
            steps.Add($"Empty {letters}. It holds {ByteSize.Format(dataOnTarget)} of files, and moving Windows onto that drive will erase it. Copy those files to {where} and check they open.");
        }

        steps.Add($"Choose a method. Clone: disk-cloning software copies {boot.Root} and its small hidden boot partitions onto the {target.FriendlyName}, keeping all your apps and settings. " +
                  "Clean install: Microsoft's Media Creation Tool makes a USB installer, you install Windows fresh onto the new drive, then reinstall your apps. A clean install takes more work but leaves no old clutter behind.");
        steps.Add("In the motherboard settings (UEFI/BIOS, usually opened with Del or F2 while the PC starts), set the new drive as the first boot device.");
        steps.Add($"Start Windows and open PC Health: C: should now show as {target.MediaKind.WithArticle()}. Check your apps and files work.");
        steps.Add($"Keep the old {bootDisk.FriendlyName} untouched for a week or two as a fallback. After that, you can format it and use it for extra storage.");
        return steps;
    }
}
