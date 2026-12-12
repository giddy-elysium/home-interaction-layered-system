using System.Buffers.Binary;

namespace PCHealth.Core.Parsing;

/// <summary>NVMe "SMART / Health Information" log page (log ID 02h, 512 bytes), per the NVMe base spec.</summary>
public sealed record NvmeHealthLog(
    int CriticalWarning,
    int TemperatureC,
    int AvailableSparePercent,
    int AvailableSpareThresholdPercent,
    int PercentageUsed,
    long PowerCycles,
    long PowerOnHours,
    long UnsafeShutdowns,
    long MediaErrors,
    long ErrorLogEntries)
{
    public const int Length = 512;

    [Flags]
    public enum Warning
    {
        None = 0,
        SpareBelowThreshold = 1 << 0,
        Temperature = 1 << 1,
        ReliabilityDegraded = 1 << 2,
        ReadOnly = 1 << 3,
        VolatileBackupFailed = 1 << 4,
        PersistentMemoryReadOnly = 1 << 5,
    }

    public static NvmeHealthLog Parse(ReadOnlySpan<byte> log)
    {
        if (log.Length < 192) throw new ArgumentException("NVMe health log must be at least 192 bytes.", nameof(log));

        int kelvin = BinaryPrimitives.ReadUInt16LittleEndian(log[1..]);
        return new NvmeHealthLog(
            CriticalWarning: log[0],
            TemperatureC: kelvin == 0 ? 0 : kelvin - 273,
            AvailableSparePercent: log[3],
            AvailableSpareThresholdPercent: log[4],
            PercentageUsed: log[5],
            PowerCycles: Read128(log, 112),
            PowerOnHours: Read128(log, 128),
            UnsafeShutdowns: Read128(log, 144),
            MediaErrors: Read128(log, 160),
            ErrorLogEntries: Read128(log, 176));
    }

    /// <summary>The counters are 128-bit; anything past long.MaxValue is clamped (no real drive gets there).</summary>
    private static long Read128(ReadOnlySpan<byte> log, int offset)
    {
        ulong low = BinaryPrimitives.ReadUInt64LittleEndian(log[offset..]);
        ulong high = BinaryPrimitives.ReadUInt64LittleEndian(log[(offset + 8)..]);
        return high != 0 || low > long.MaxValue ? long.MaxValue : (long)low;
    }

    public static IEnumerable<string> Describe(int criticalWarning)
    {
        var w = (Warning)criticalWarning;
        if (w.HasFlag(Warning.SpareBelowThreshold)) yield return "spare blocks have run low";
        if (w.HasFlag(Warning.Temperature)) yield return "temperature is outside its safe range";
        if (w.HasFlag(Warning.ReliabilityDegraded)) yield return "the drive reports its reliability is degraded";
        if (w.HasFlag(Warning.ReadOnly)) yield return "the drive has switched itself to read-only";
        if (w.HasFlag(Warning.VolatileBackupFailed)) yield return "its power-loss backup has failed";
        if (w.HasFlag(Warning.PersistentMemoryReadOnly)) yield return "its persistent memory is read-only";
    }
}
