using System.Runtime.InteropServices;
using Microsoft.Win32;
using PCHealth.Core;
using PCHealth.Core.Models;
using PCHealth.Platform.Processes;

namespace PCHealth.Platform.Storage;

/// <summary>Read-only checks: is TRIM on, does each SSD support it, is "Optimize Drives" scheduled.</summary>
public sealed class MaintenanceChecks : IMaintenanceChecks
{
    public async Task<MaintenanceStatus> CheckAsync(IReadOnlyList<PhysicalDiskInfo> disks, CancellationToken cancellationToken = default)
    {
        var (ntfs, refs) = await QueryTrimAsync(cancellationToken);
        var schedule = await Task.Run(QueryOptimizeSchedule, cancellationToken);
        var support = await Task.Run(() =>
        {
            var map = new Dictionary<int, bool>();
            foreach (var d in disks.Where(d => d.MediaKind.IsSsd()))
            {
                using var h = DiskIoctl.Open(d.DiskNumber);
                if (h is not null && DiskIoctl.ReadTrimSupported(h) is bool ok) map[d.DiskNumber] = ok;
            }
            return map;
        }, cancellationToken);

        return new MaintenanceStatus(ntfs, refs, schedule, support);
    }

    /// <summary>"fsutil behavior query DisableDeleteNotify": 0 means TRIM is enabled.</summary>
    internal static async Task<(bool? Ntfs, bool? Refs)> QueryTrimAsync(CancellationToken ct)
    {
        try
        {
            var r = await ProcessRunner.RunAsync(ProcessRunner.System32("fsutil.exe"),
                ["behavior", "query", "DisableDeleteNotify"], TimeSpan.FromSeconds(15), ct);
            var parsed = Core.Parsing.FsutilParser.ParseTrim(r.Output);
            if (parsed.Ntfs is not null) return parsed;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }

        // Fallback: the same setting in the registry (readable without admin).
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem");
        return key?.GetValue("DisableDeleteNotification") is int v ? (v == 0, null) : (null, null);
    }

    /// <summary>Reads the built-in \Microsoft\Windows\Defrag\ScheduledDefrag task through the Task Scheduler COM API.</summary>
    internal static OptimizeScheduleStatus? QueryOptimizeSchedule()
    {
        object? service = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return null;
            service = Activator.CreateInstance(type);
            dynamic svc = service!;
            svc.Connect();
            dynamic folder = svc.GetFolder(@"\Microsoft\Windows\Defrag");
            dynamic task;
            try
            {
                task = folder.GetTask("ScheduledDefrag");
            }
            catch (COMException)
            {
                return new OptimizeScheduleStatus(false, false, null, null, null);
            }

            bool enabled = task.Enabled;
            DateTime last = task.LastRunTime;
            DateTime next = task.NextRunTime;
            int result = task.LastTaskResult;
            static DateTimeOffset? Valid(DateTime d) => d.Year > 2000 ? new DateTimeOffset(d) : null;
            return new OptimizeScheduleStatus(true, enabled, Valid(last), Valid(next), result);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null;
        }
        finally
        {
            if (service is not null && Marshal.IsComObject(service)) Marshal.ReleaseComObject(service);
        }
    }
}
