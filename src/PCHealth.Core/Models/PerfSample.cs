namespace PCHealth.Core.Models;

/// <summary>One live performance reading. All values are percentages (0–100). Null = not available on this PC.</summary>
public sealed record PerfSample(
    DateTimeOffset Timestamp,
    double? CpuPercent,
    double? RamPercent,
    double? DiskActivePercent,
    double? GpuPercent,
    long RamUsedBytes,
    long RamTotalBytes);
