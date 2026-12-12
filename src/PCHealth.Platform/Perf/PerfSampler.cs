using System.Diagnostics;
using System.Runtime.InteropServices;
using PCHealth.Core;
using PCHealth.Core.Models;

namespace PCHealth.Platform.Perf;

/// <summary>
/// Live CPU / RAM / disk / GPU readings from Windows performance counters (no admin needed).
/// Not thread-safe: call <see cref="Sample"/> from one thread at a time.
/// </summary>
public sealed class PerfSampler : IPerfSampler
{
    private readonly PerformanceCounter? _cpu;
    private readonly List<PerformanceCounter> _diskIdle = new();
    private readonly PerformanceCounterCategory? _gpuCategory;
    private Dictionary<string, CounterSample> _gpuPrevious = new();

    public PerfSampler()
    {
        _cpu = TryCreate("Processor Information", "% Processor Utility", "_Total")
               ?? TryCreate("Processor", "% Processor Time", "_Total");

        try
        {
            var cat = new PerformanceCounterCategory("PhysicalDisk");
            foreach (var instance in cat.GetInstanceNames().Where(i => i != "_Total"))
            {
                if (TryCreate("PhysicalDisk", "% Idle Time", instance) is { } c) _diskIdle.Add(c);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
        {
        }

        if (PerformanceCounterCategory.Exists("GPU Engine")) _gpuCategory = new PerformanceCounterCategory("GPU Engine");
        Prime();
    }

    public PerfSample Sample()
    {
        double? cpu = Read(_cpu);
        var (ramPct, ramUsed, ramTotal) = ReadMemory();

        // Busiest disk, like Task Manager's per-disk "Active time" â€” an average would hide one maxed-out drive.
        double? disk = _diskIdle.Count == 0
            ? null
            : _diskIdle.Select(c => 100 - (Read(c) ?? 100)).Max();

        double? gpu = _gpuCategory is null ? null : ReadGpu();

        return new PerfSample(DateTimeOffset.Now,
            Clamp(cpu), ramPct, Clamp(disk), Clamp(gpu), ramUsed, ramTotal);
    }

    /// <summary>
    /// GPU usage the way Task Manager computes it: add up all processes per engine type
    /// (3D, Copy, VideoDecode, â€¦) and report the busiest engine type.
    /// </summary>
    /// <remarks>
    /// One ReadCategory call per sample, instead of one PerformanceCounter per engine instance
    /// (there can be hundreds, one per process per engine), keeps this cheap.
    /// </remarks>
    private double? ReadGpu()
    {
        InstanceDataCollection? data;
        try
        {
            data = _gpuCategory!.ReadCategory()["utilization percentage"];
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
        if (data is null) return null;

        var current = new Dictionary<string, CounterSample>(data.Count);
        var perType = new Dictionary<string, double>();
        foreach (InstanceData inst in data.Values)
        {
            current[inst.InstanceName] = inst.Sample;
            if (!_gpuPrevious.TryGetValue(inst.InstanceName, out var prev)) continue;

            double v = CounterSample.Calculate(prev, inst.Sample);
            int idx = inst.InstanceName.LastIndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
            string type = idx >= 0 ? inst.InstanceName[(idx + 8)..] : "other";
            perType[type] = perType.GetValueOrDefault(type) + v;
        }
        _gpuPrevious = current;
        return perType.Count == 0 ? 0 : perType.Values.Max();
    }

    private void Prime()
    {
        Read(_cpu);
        foreach (var c in _diskIdle) Read(c);
        if (_gpuCategory is not null) ReadGpu();
    }

    private static PerformanceCounter? TryCreate(string category, string counter, string instance)
    {
        try
        {
            return new PerformanceCounter(category, counter, instance, readOnly: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static double? Read(PerformanceCounter? c)
    {
        if (c is null) return null;
        try
        {
            return c.NextValue();
        }
        catch (InvalidOperationException)
        {
            return null; // instance went away (e.g. a process using the GPU exited)
        }
    }

    private static double? Clamp(double? v) => v is null ? null : Math.Clamp(v.Value, 0, 100);

    private static (double? Percent, long Used, long Total) ReadMemory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status)) return (null, 0, 0);
        long total = (long)status.TotalPhys;
        long used = total - (long)status.AvailPhys;
        return (total == 0 ? null : used * 100.0 / total, used, total);
    }

    public void Dispose()
    {
        _cpu?.Dispose();
        foreach (var c in _diskIdle) c.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
