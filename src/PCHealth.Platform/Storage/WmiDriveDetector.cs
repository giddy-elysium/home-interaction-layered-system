using System.Management;
using PCHealth.Core;
using PCHealth.Core.Models;
using PCHealth.Core.Rules;

namespace PCHealth.Platform.Storage;

/// <summary>
/// Detects volumes with WMI (read-only, no admin needed):
/// Win32_Volume → MSFT_Partition (drive letter → disk number) → MSFT_PhysicalDisk.
/// </summary>
public sealed class WmiDriveDetector : IDriveDetector
{
    private const string StorageNamespace = @"root\Microsoft\Windows\Storage";

    public Task<IReadOnlyList<VolumeInfo>> DetectAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Detect(cancellationToken), cancellationToken);

    private static IReadOnlyList<VolumeInfo> Detect(CancellationToken ct)
    {
        var disks = QueryPhysicalDisks();
        ct.ThrowIfCancellationRequested();
        var letterToDisk = QueryPartitionLetters();
        ct.ThrowIfCancellationRequested();

        char bootLetter = char.ToUpperInvariant(Environment.SystemDirectory[0]);
        var result = new List<VolumeInfo>();

        using var searcher = new ManagementObjectSearcher(
            "SELECT DriveLetter, Label, FileSystem, Capacity, FreeSpace, DriveType FROM Win32_Volume WHERE DriveLetter IS NOT NULL");
        foreach (ManagementObject vol in searcher.Get())
        {
            using (vol)
            {
                // 2 = removable, 3 = local fixed disk. Skip optical (5), network (4), RAM disks (6).
                uint driveType = Convert.ToUInt32(vol["DriveType"] ?? 0u);
                if (driveType is not (2 or 3)) continue;

                string letterText = vol["DriveLetter"] as string ?? "";
                if (letterText.Length == 0) continue;
                char letter = char.ToUpperInvariant(letterText[0]);

                long capacity = Convert.ToInt64(vol["Capacity"] ?? 0UL);
                if (capacity <= 0) continue; // e.g. empty card reader slot

                PhysicalDiskInfo? disk = null;
                if (letterToDisk.TryGetValue(letter, out int diskNumber))
                    disks.TryGetValue(diskNumber, out disk);

                string label = vol["Label"] as string ?? "";
                result.Add(new VolumeInfo(
                    DriveLetter: letter,
                    Label: string.IsNullOrWhiteSpace(label) ? "Local Disk" : label,
                    FileSystem: vol["FileSystem"] as string ?? "",
                    CapacityBytes: capacity,
                    FreeBytes: Convert.ToInt64(vol["FreeSpace"] ?? 0UL),
                    IsBoot: letter == bootLetter,
                    Disk: disk));
            }
        }

        return result.OrderBy(v => v.DriveLetter).ToList();
    }

    /// <summary>Every physical disk, keyed by disk number (includes disks with no drive letter).</summary>
    public static Dictionary<int, PhysicalDiskInfo> QueryPhysicalDisks()
    {
        var disks = new Dictionary<int, PhysicalDiskInfo>();
        try
        {
            using var searcher = new ManagementObjectSearcher(StorageNamespace,
                "SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus, Size, FirmwareVersion, SerialNumber FROM MSFT_PhysicalDisk");
            foreach (ManagementObject d in searcher.Get())
            {
                using (d)
                {
                    if (!int.TryParse(d["DeviceId"] as string, out int number)) continue;
                    disks[number] = new PhysicalDiskInfo(
                        DiskNumber: number,
                        FriendlyName: (d["FriendlyName"] as string ?? $"Disk {number}").Trim(),
                        MediaKind: MediaKindClassifier.Classify(ToInt(d["MediaType"]), ToInt(d["BusType"])),
                        SizeBytes: Convert.ToInt64(d["Size"] ?? 0UL),
                        Health: MediaKindClassifier.ClassifyHealth(ToInt(d["HealthStatus"], 5)),
                        FirmwareVersion: (d["FirmwareVersion"] as string)?.Trim(),
                        SerialNumber: (d["SerialNumber"] as string)?.Trim());
                }
            }
        }
        catch (ManagementException)
        {
            // Storage WMI provider unavailable: cards still show, just without disk details.
        }
        return disks;
    }

    private static Dictionary<char, int> QueryPartitionLetters()
    {
        var map = new Dictionary<char, int>();
        try
        {
            using var searcher = new ManagementObjectSearcher(StorageNamespace,
                "SELECT DiskNumber, DriveLetter FROM MSFT_Partition");
            foreach (ManagementObject p in searcher.Get())
            {
                using (p)
                {
                    char letter = p["DriveLetter"] switch
                    {
                        char c => c,
                        ushort u => (char)u,
                        _ => '\0',
                    };
                    if (!char.IsLetter(letter)) continue;
                    map[char.ToUpperInvariant(letter)] = ToInt(p["DiskNumber"]);
                }
            }
        }
        catch (ManagementException)
        {
        }
        return map;
    }

    private static int ToInt(object? value, int fallback = 0) =>
        value is null ? fallback : Convert.ToInt32(value);
}
