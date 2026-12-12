namespace PCHealth.Core.Parsing;

public sealed record AtaSmartAttribute(int Id, int Current, int Worst, long Raw, int? Threshold)
{
    /// <summary>The drive's own pass/fail line: normalized value at or below a non-zero threshold.</summary>
    public bool IsFailing => Threshold is > 0 && Current <= Threshold;
}

/// <summary>
/// Parses ATA SMART READ DATA / READ THRESHOLDS buffers (as returned by WMI
/// MSStorageDriver_FailurePredictData / ...Thresholds VendorSpecific): a 2-byte revision
/// followed by 30 entries of 12 bytes.
/// </summary>
public static class AtaSmart
{
    public const int ReallocatedSectors = 5;
    public const int PowerOnHours = 9;
    public const int PowerCycles = 12;
    public const int UnexpectedPowerLoss = 174;  // SSDs
    public const int PowerOffRetract = 192;      // HDDs: emergency head retracts = unsafe shutdowns
    public const int AirflowTemperature = 190;
    public const int Temperature = 194;
    public const int PendingSectors = 197;
    public const int Uncorrectable = 198;
    public const int CrcErrors = 199;

    private const int EntryCount = 30;
    private const int EntrySize = 12;
    private const int Offset = 2;

    public static IReadOnlyList<AtaSmartAttribute> Parse(ReadOnlySpan<byte> data, ReadOnlySpan<byte> thresholds = default)
    {
        var limits = new Dictionary<int, int>();
        for (int i = 0; i < EntryCount && Offset + (i + 1) * EntrySize <= thresholds.Length; i++)
        {
            var e = thresholds.Slice(Offset + i * EntrySize, EntrySize);
            if (e[0] != 0) limits[e[0]] = e[1];
        }

        var list = new List<AtaSmartAttribute>();
        for (int i = 0; i < EntryCount && Offset + (i + 1) * EntrySize <= data.Length; i++)
        {
            var e = data.Slice(Offset + i * EntrySize, EntrySize);
            int id = e[0];
            if (id == 0) continue;
            // e[1..2] flags, e[3] current, e[4] worst, e[5..10] 48-bit raw (little-endian), e[11] reserved
            long raw = 0;
            for (int b = 5; b >= 0; b--) raw = (raw << 8) | e[5 + b];
            list.Add(new AtaSmartAttribute(id, e[3], e[4], raw, limits.TryGetValue(id, out int t) ? t : null));
        }
        return list;
    }

    /// <summary>
    /// Raw value interpreted for the attributes we use. Several vendors pack extra data in the
    /// upper raw bytes (e.g. Seagate power-on hours, temperature min/max), so only the meaningful part is kept.
    /// </summary>
    public static long Value(AtaSmartAttribute a) => a.Id switch
    {
        Temperature or AirflowTemperature => a.Raw & 0xFF,
        PowerOnHours => a.Raw & 0xFFFFFFFF,
        ReallocatedSectors or PendingSectors or Uncorrectable or CrcErrors => a.Raw & 0xFFFFFFFF,
        _ => a.Raw,
    };

    /// <summary>Copies the attributes PC Health tracks into a snapshot (values already present are kept).</summary>
    public static Models.DiskHealthSnapshot ApplyTo(Models.DiskHealthSnapshot s, IReadOnlyList<AtaSmartAttribute> attributes)
    {
        long? Get(params int[] ids)
        {
            foreach (int id in ids)
                if (attributes.FirstOrDefault(a => a.Id == id) is { } a) return Value(a);
            return null;
        }

        long? temp = Get(Temperature, AirflowTemperature);
        // SSDs count unexpected power loss in 174; hard drives count emergency head retracts in 192.
        long? unsafeShutdowns = s.MediaKind == Models.MediaKind.Hdd ? Get(PowerOffRetract) : Get(UnexpectedPowerLoss, PowerOffRetract);

        return s with
        {
            TemperatureC = s.TemperatureC ?? (temp is > 0 and < 150 ? (int)temp : null),
            PowerOnHours = s.PowerOnHours ?? Get(PowerOnHours),
            PowerCycles = s.PowerCycles ?? Get(PowerCycles),
            UnsafeShutdowns = s.UnsafeShutdowns ?? unsafeShutdowns,
            ReallocatedSectors = s.ReallocatedSectors ?? Get(ReallocatedSectors),
            PendingSectors = s.PendingSectors ?? Get(PendingSectors),
            UncorrectableSectors = s.UncorrectableSectors ?? Get(Uncorrectable),
            CrcErrors = s.CrcErrors ?? Get(CrcErrors),
            FailingAttributes = attributes.Where(a => a.IsFailing).Select(a => $"{a.Id} {Name(a.Id)}").ToList(),
        };
    }

    public static string Name(int id) => id switch
    {
        1 => "Read error rate",
        3 => "Spin-up time",
        ReallocatedSectors => "Reallocated sectors",
        7 => "Seek error rate",
        PowerOnHours => "Power-on hours",
        10 => "Spin retry count",
        PowerCycles => "Power cycles",
        UnexpectedPowerLoss => "Unexpected power loss",
        187 => "Reported uncorrectable errors",
        PowerOffRetract => "Emergency head retracts",
        AirflowTemperature => "Airflow temperature",
        Temperature => "Temperature",
        PendingSectors => "Pending sectors",
        Uncorrectable => "Uncorrectable sectors",
        CrcErrors => "Cable (CRC) errors",
        _ => $"Attribute {id}",
    };
}
