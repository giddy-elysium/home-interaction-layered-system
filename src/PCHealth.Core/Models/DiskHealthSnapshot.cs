namespace PCHealth.Core.Models;

/// <summary>
/// Everything known about one physical disk's health at one moment. Every reading is
/// nullable: which ones are filled depends on the drive type and whether the elevated
/// helper was used. Null means "not reported", never zero.
/// </summary>
public sealed record DiskHealthSnapshot
{
    public required DateTimeOffset TakenAt { get; init; }
    public required string DiskKey { get; init; }
    public required int DiskNumber { get; init; }
    public required string Model { get; init; }
    public required MediaKind MediaKind { get; init; }

    /// <summary>True when the elevated helper took this snapshot (SMART + reliability counters included).</summary>
    public bool IsFull { get; init; }

    // Temperature (°C). Warn/Crit are the drive's own reported limits, if any.
    public int? TemperatureC { get; init; }
    public int? DriveWarnTemperatureC { get; init; }
    public int? DriveCritTemperatureC { get; init; }

    // Wear / life
    /// <summary>Percent of rated endurance used (0 = new, 100 = rated life reached; can exceed 100).</summary>
    public int? WearPercent { get; init; }
    public int? AvailableSparePercent { get; init; }
    public int? AvailableSpareThresholdPercent { get; init; }

    // Usage
    public long? PowerOnHours { get; init; }
    public long? PowerCycles { get; init; }
    public long? UnsafeShutdowns { get; init; }

    // Errors
    public long? ReadErrorsTotal { get; init; }
    public long? ReadErrorsUncorrected { get; init; }
    public long? WriteErrorsTotal { get; init; }
    public long? WriteErrorsUncorrected { get; init; }
    /// <summary>NVMe "media and data integrity errors".</summary>
    public long? MediaErrors { get; init; }
    /// <summary>ATA attribute 5.</summary>
    public long? ReallocatedSectors { get; init; }
    /// <summary>ATA attribute 197.</summary>
    public long? PendingSectors { get; init; }
    /// <summary>ATA attribute 198.</summary>
    public long? UncorrectableSectors { get; init; }
    /// <summary>ATA attribute 199: cable/connection errors, not media errors.</summary>
    public long? CrcErrors { get; init; }

    // Drive's own verdict
    /// <summary>NVMe critical-warning bit field (0 = none).</summary>
    public int? NvmeCriticalWarning { get; init; }
    /// <summary>ATA SMART "predict failure" flag.</summary>
    public bool? SmartPredictsFailure { get; init; }
    /// <summary>ATA attributes at or below their failure threshold, e.g. "5 Reallocated sectors".</summary>
    public IReadOnlyList<string> FailingAttributes { get; init; } = [];

    /// <summary>Fills any reading this snapshot lacks from <paramref name="other"/> (this one wins on conflicts).</summary>
    public DiskHealthSnapshot MergeMissingFrom(DiskHealthSnapshot other) => this with
    {
        IsFull = IsFull || other.IsFull,
        TemperatureC = TemperatureC ?? other.TemperatureC,
        DriveWarnTemperatureC = DriveWarnTemperatureC ?? other.DriveWarnTemperatureC,
        DriveCritTemperatureC = DriveCritTemperatureC ?? other.DriveCritTemperatureC,
        WearPercent = WearPercent ?? other.WearPercent,
        AvailableSparePercent = AvailableSparePercent ?? other.AvailableSparePercent,
        AvailableSpareThresholdPercent = AvailableSpareThresholdPercent ?? other.AvailableSpareThresholdPercent,
        PowerOnHours = PowerOnHours ?? other.PowerOnHours,
        PowerCycles = PowerCycles ?? other.PowerCycles,
        UnsafeShutdowns = UnsafeShutdowns ?? other.UnsafeShutdowns,
        ReadErrorsTotal = ReadErrorsTotal ?? other.ReadErrorsTotal,
        ReadErrorsUncorrected = ReadErrorsUncorrected ?? other.ReadErrorsUncorrected,
        WriteErrorsTotal = WriteErrorsTotal ?? other.WriteErrorsTotal,
        WriteErrorsUncorrected = WriteErrorsUncorrected ?? other.WriteErrorsUncorrected,
        MediaErrors = MediaErrors ?? other.MediaErrors,
        ReallocatedSectors = ReallocatedSectors ?? other.ReallocatedSectors,
        PendingSectors = PendingSectors ?? other.PendingSectors,
        UncorrectableSectors = UncorrectableSectors ?? other.UncorrectableSectors,
        CrcErrors = CrcErrors ?? other.CrcErrors,
        NvmeCriticalWarning = NvmeCriticalWarning ?? other.NvmeCriticalWarning,
        SmartPredictsFailure = SmartPredictsFailure ?? other.SmartPredictsFailure,
        FailingAttributes = FailingAttributes.Count > 0 ? FailingAttributes : other.FailingAttributes,
    };
}
