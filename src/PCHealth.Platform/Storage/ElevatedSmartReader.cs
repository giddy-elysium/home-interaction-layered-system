using System.Management;
using PCHealth.Core.Models;
using PCHealth.Core.Parsing;

namespace PCHealth.Platform.Storage;

/// <summary>
/// Full health read. Must run as administrator (it is used by PCHealth.Helper.exe):
/// MSFT_StorageReliabilityCounter for every disk, plus ATA SMART attributes from
/// root\wmi for SATA drives, on top of the no-admin readings. Read-only.
/// </summary>
public static class ElevatedSmartReader
{
    private const string StorageNamespace = @"root\Microsoft\Windows\Storage";

    public static IReadOnlyList<DiskHealthSnapshot> ReadAll()
    {
        var now = DateTimeOffset.Now;
        var disks = WmiDriveDetector.QueryPhysicalDisks().Values.OrderBy(d => d.DiskNumber).ToList();
        var reliability = ReadReliabilityCounters();
        var ata = ReadAtaSmart();

        var result = new List<DiskHealthSnapshot>();
        foreach (var disk in disks)
        {
            var snap = DiskHealthReader.Read(disk, now) with { IsFull = true };

            if (ata.TryGetValue(disk.DiskNumber, out var smart) && disk.MediaKind != MediaKind.NvmeSsd)
            {
                snap = AtaSmart.ApplyTo(snap, smart.Attributes) with { SmartPredictsFailure = smart.PredictFailure };
            }
            else if (ata.TryGetValue(disk.DiskNumber, out var nvmeStatus))
            {
                snap = snap with { SmartPredictsFailure = nvmeStatus.PredictFailure };
            }

            if (reliability.TryGetValue(disk.DiskNumber, out var rel))
                snap = snap.MergeMissingFrom(rel with { DiskKey = snap.DiskKey, Model = snap.Model, MediaKind = snap.MediaKind });

            result.Add(snap);
        }
        return result;
    }

    private static Dictionary<int, DiskHealthSnapshot> ReadReliabilityCounters()
    {
        var map = new Dictionary<int, DiskHealthSnapshot>();
        try
        {
            using var searcher = new ManagementObjectSearcher(StorageNamespace, "SELECT * FROM MSFT_PhysicalDisk");
            foreach (ManagementObject disk in searcher.Get())
            {
                using (disk)
                {
                    if (!int.TryParse(disk["DeviceId"] as string, out int number)) continue;
                    var kind = Core.Rules.MediaKindClassifier.Classify(
                        Convert.ToInt32(disk["MediaType"] ?? 0), Convert.ToInt32(disk["BusType"] ?? 0));

                    foreach (ManagementObject rc in disk.GetRelated("MSFT_StorageReliabilityCounter"))
                    {
                        using (rc)
                        {
                            int? temp = NonZeroInt(rc["Temperature"]);
                            // Wear is meaningless on a hard drive, and 0 there just means "not reported".
                            int? wear = kind == MediaKind.Hdd ? null : ToInt(rc["Wear"]);

                            map[number] = new DiskHealthSnapshot
                            {
                                TakenAt = DateTimeOffset.Now,
                                DiskKey = "",
                                DiskNumber = number,
                                Model = "",
                                MediaKind = kind,
                                IsFull = true,
                                TemperatureC = temp,
                                WearPercent = wear,
                                PowerOnHours = ToLong(rc["PowerOnHours"]),
                                PowerCycles = ToLong(rc["StartStopCycleCount"]),
                                ReadErrorsTotal = ToLong(rc["ReadErrorsTotal"]),
                                ReadErrorsUncorrected = ToLong(rc["ReadErrorsUncorrected"]),
                                WriteErrorsTotal = ToLong(rc["WriteErrorsTotal"]),
                                WriteErrorsUncorrected = ToLong(rc["WriteErrorsUncorrected"]),
                            };
                        }
                        break;
                    }
                }
            }
        }
        catch (ManagementException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return map;
    }

    private sealed record AtaSmartData(IReadOnlyList<AtaSmartAttribute> Attributes, bool? PredictFailure);

    private static Dictionary<int, AtaSmartData> ReadAtaSmart()
    {
        var result = new Dictionary<int, AtaSmartData>();
        try
        {
            // root\wmi keys drives by "InstanceName", which is the PnP device ID plus "_0".
            var pnpToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            using (var dd = new ManagementObjectSearcher("SELECT Index, PNPDeviceID FROM Win32_DiskDrive"))
            {
                foreach (ManagementObject d in dd.Get())
                    using (d)
                        if (d["PNPDeviceID"] is string pnp) pnpToIndex[pnp] = Convert.ToInt32(d["Index"]);
            }

            int? DiskFor(string? instance)
            {
                if (instance is null) return null;
                foreach (var (pnp, idx) in pnpToIndex)
                    if (instance.StartsWith(pnp, StringComparison.OrdinalIgnoreCase)) return idx;
                return null;
            }

            var data = ReadVendorBlobs("MSStorageDriver_FailurePredictData");
            var thresholds = ReadVendorBlobs("MSStorageDriver_FailurePredictThresholds");
            var status = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            using (var st = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus"))
            {
                foreach (ManagementObject o in st.Get())
                    using (o)
                        if (o["InstanceName"] is string n) status[n] = o["PredictFailure"] is true;
            }

            foreach (var instance in data.Keys.Union(status.Keys, StringComparer.OrdinalIgnoreCase))
            {
                if (DiskFor(instance) is not int disk) continue;
                var attrs = data.TryGetValue(instance, out var blob)
                    ? AtaSmart.Parse(blob, thresholds.TryGetValue(instance, out var t) ? t : default)
                    : [];
                result[disk] = new AtaSmartData(attrs, status.TryGetValue(instance, out bool pf) ? pf : null);
            }
        }
        catch (ManagementException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return result;
    }

    private static Dictionary<string, byte[]> ReadVendorBlobs(string wmiClass)
    {
        var map = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var s = new ManagementObjectSearcher(@"root\wmi", $"SELECT InstanceName, VendorSpecific FROM {wmiClass}");
            foreach (ManagementObject o in s.Get())
                using (o)
                    if (o["InstanceName"] is string n && o["VendorSpecific"] is byte[] b) map[n] = b;
        }
        catch (ManagementException)
        {
        }
        return map;
    }

    private static int? ToInt(object? v) => v is null ? null : Convert.ToInt32(v);
    private static int? NonZeroInt(object? v) => ToInt(v) is int i && i > 0 ? i : null;
    private static long? ToLong(object? v) => v is null ? null : Convert.ToInt64(v);
}
