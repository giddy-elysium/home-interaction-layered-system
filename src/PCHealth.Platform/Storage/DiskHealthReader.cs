using PCHealth.Core;
using PCHealth.Core.Models;

namespace PCHealth.Platform.Storage;

/// <summary>
/// The no-admin view of disk health: temperature on drives that report it, and the full
/// NVMe health log on NVMe drives. SATA SMART attributes need the elevated helper.
/// </summary>
public sealed class DiskHealthReader : IDiskHealthReader
{
    public Task<IReadOnlyList<DiskHealthSnapshot>> ReadAsync(
        IReadOnlyList<PhysicalDiskInfo> disks, CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<DiskHealthSnapshot>>(() =>
            disks.Select(d => Read(d, DateTimeOffset.Now)).ToList(), cancellationToken);

    internal static DiskHealthSnapshot Read(PhysicalDiskInfo disk, DateTimeOffset now)
    {
        var snap = new DiskHealthSnapshot
        {
            TakenAt = now,
            DiskKey = disk.Key,
            DiskNumber = disk.DiskNumber,
            Model = disk.FriendlyName,
            MediaKind = disk.MediaKind,
        };

        using var handle = DiskIoctl.Open(disk.DiskNumber);
        if (handle is null) return snap;

        var temp = DiskIoctl.ReadTemperature(handle);
        if (temp is not null)
        {
            snap = snap with
            {
                TemperatureC = temp.CurrentC,
                DriveWarnTemperatureC = temp.WarnC,
                DriveCritTemperatureC = temp.CritC,
            };
        }

        if (disk.MediaKind == MediaKind.NvmeSsd && DiskIoctl.ReadNvmeHealthLog(handle) is { } log)
        {
            snap = snap with
            {
                TemperatureC = snap.TemperatureC ?? (log.TemperatureC > 0 ? log.TemperatureC : null),
                NvmeCriticalWarning = log.CriticalWarning,
                AvailableSparePercent = log.AvailableSparePercent,
                AvailableSpareThresholdPercent = log.AvailableSpareThresholdPercent,
                WearPercent = log.PercentageUsed,
                PowerCycles = log.PowerCycles,
                PowerOnHours = log.PowerOnHours,
                UnsafeShutdowns = log.UnsafeShutdowns,
                MediaErrors = log.MediaErrors,
            };
        }

        return snap;
    }
}
