using Microsoft.Data.Sqlite;
using PCHealth.Core;
using PCHealth.Core.Models;

namespace PCHealth.Data;

/// <summary>
/// Disk health history in a local SQLite file (by default %LOCALAPPDATA%\PCHealth\pchealth.db).
/// Nothing leaves the PC.
/// </summary>
public sealed class SqliteHealthHistory : IHealthHistory
{
    private readonly Database _db;

    public static string DefaultPath => Database.DefaultPath;

    public SqliteHealthHistory(string databasePath) : this(new Database(databasePath)) { }

    public SqliteHealthHistory(Database database) => _db = database;

    private SqliteConnection Open() => _db.Open();

    private static readonly string[] Columns =
    [
        "taken_unix_ms", "disk_key", "disk_number", "model", "media_kind", "is_full",
        "temperature_c", "drive_warn_c", "drive_crit_c", "wear_pct", "spare_pct", "spare_threshold_pct",
        "power_on_hours", "power_cycles", "unsafe_shutdowns",
        "read_errors_total", "read_errors_uncorrected", "write_errors_total", "write_errors_uncorrected",
        "media_errors", "reallocated", "pending", "uncorrectable", "crc_errors",
        "nvme_critical_warning", "smart_predicts_failure", "failing_attributes",
    ];

    public async Task SaveAsync(IEnumerable<DiskHealthSnapshot> snapshots, CancellationToken cancellationToken = default)
    {
        await using var c = Open();
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(cancellationToken);
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"INSERT INTO disk_snapshot ({string.Join(", ", Columns)}) VALUES ({string.Join(", ", Columns.Select(n => "$" + n))})";
        var p = Columns.ToDictionary(n => n, n => cmd.Parameters.Add("$" + n, SqliteType.Text));

        foreach (var s in snapshots)
        {
            object Db(object? v) => v ?? DBNull.Value;
            p["taken_unix_ms"].Value = s.TakenAt.ToUnixTimeMilliseconds();
            p["disk_key"].Value = s.DiskKey;
            p["disk_number"].Value = s.DiskNumber;
            p["model"].Value = s.Model;
            p["media_kind"].Value = (int)s.MediaKind;
            p["is_full"].Value = s.IsFull ? 1 : 0;
            p["temperature_c"].Value = Db(s.TemperatureC);
            p["drive_warn_c"].Value = Db(s.DriveWarnTemperatureC);
            p["drive_crit_c"].Value = Db(s.DriveCritTemperatureC);
            p["wear_pct"].Value = Db(s.WearPercent);
            p["spare_pct"].Value = Db(s.AvailableSparePercent);
            p["spare_threshold_pct"].Value = Db(s.AvailableSpareThresholdPercent);
            p["power_on_hours"].Value = Db(s.PowerOnHours);
            p["power_cycles"].Value = Db(s.PowerCycles);
            p["unsafe_shutdowns"].Value = Db(s.UnsafeShutdowns);
            p["read_errors_total"].Value = Db(s.ReadErrorsTotal);
            p["read_errors_uncorrected"].Value = Db(s.ReadErrorsUncorrected);
            p["write_errors_total"].Value = Db(s.WriteErrorsTotal);
            p["write_errors_uncorrected"].Value = Db(s.WriteErrorsUncorrected);
            p["media_errors"].Value = Db(s.MediaErrors);
            p["reallocated"].Value = Db(s.ReallocatedSectors);
            p["pending"].Value = Db(s.PendingSectors);
            p["uncorrectable"].Value = Db(s.UncorrectableSectors);
            p["crc_errors"].Value = Db(s.CrcErrors);
            p["nvme_critical_warning"].Value = Db(s.NvmeCriticalWarning);
            p["smart_predicts_failure"].Value = s.SmartPredictsFailure is bool b ? (b ? 1 : 0) : DBNull.Value;
            p["failing_attributes"].Value = s.FailingAttributes.Count == 0 ? DBNull.Value : string.Join("\n", s.FailingAttributes);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<DiskHealthSnapshot?> GetLatestAsync(string diskKey, DateTimeOffset? before = null, CancellationToken cancellationToken = default)
    {
        var list = await QueryAsync(
            "disk_key = $key AND taken_unix_ms < $before ORDER BY taken_unix_ms DESC LIMIT 1",
            cancellationToken,
            ("$key", diskKey),
            ("$before", (before ?? DateTimeOffset.MaxValue).ToUnixTimeMilliseconds()));
        return list.FirstOrDefault();
    }

    public async Task<DiskHealthSnapshot?> GetLatestFullAsync(string diskKey, CancellationToken cancellationToken = default)
    {
        var list = await QueryAsync(
            "disk_key = $key AND is_full = 1 ORDER BY taken_unix_ms DESC LIMIT 1",
            cancellationToken, ("$key", diskKey));
        return list.FirstOrDefault();
    }

    public async Task<DiskHealthSnapshot?> GetLatestFullAsync(string diskKey, DateTimeOffset before, CancellationToken cancellationToken = default)
    {
        var list = await QueryAsync(
            "disk_key = $key AND is_full = 1 AND taken_unix_ms < $before ORDER BY taken_unix_ms DESC LIMIT 1",
            cancellationToken, ("$key", diskKey), ("$before", before.ToUnixTimeMilliseconds()));
        return list.FirstOrDefault();
    }

    public async Task<DiskHealthSnapshot?> GetOldestAsync(string diskKey, bool fullOnly = false, CancellationToken cancellationToken = default)
    {
        var list = await QueryAsync(
            "disk_key = $key" + (fullOnly ? " AND is_full = 1" : "") + " ORDER BY taken_unix_ms LIMIT 1",
            cancellationToken, ("$key", diskKey));
        return list.FirstOrDefault();
    }

    public Task<IReadOnlyList<DiskHealthSnapshot>> GetHistoryAsync(string diskKey, DateTimeOffset since, CancellationToken cancellationToken = default) =>
        QueryAsync("disk_key = $key AND taken_unix_ms >= $since ORDER BY taken_unix_ms",
            cancellationToken, ("$key", diskKey), ("$since", since.ToUnixTimeMilliseconds()));

    private async Task<IReadOnlyList<DiskHealthSnapshot>> QueryAsync(string where, CancellationToken ct, params (string Name, object Value)[] args)
    {
        await using var c = Open();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {string.Join(", ", Columns)} FROM disk_snapshot WHERE {where}";
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);

        var list = new List<DiskHealthSnapshot>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            int? I(int i) => r.IsDBNull(i) ? null : r.GetInt32(i);
            long? L(int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
            list.Add(new DiskHealthSnapshot
            {
                TakenAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(0)).ToLocalTime(),
                DiskKey = r.GetString(1),
                DiskNumber = r.GetInt32(2),
                Model = r.GetString(3),
                MediaKind = (MediaKind)r.GetInt32(4),
                IsFull = r.GetInt32(5) != 0,
                TemperatureC = I(6),
                DriveWarnTemperatureC = I(7),
                DriveCritTemperatureC = I(8),
                WearPercent = I(9),
                AvailableSparePercent = I(10),
                AvailableSpareThresholdPercent = I(11),
                PowerOnHours = L(12),
                PowerCycles = L(13),
                UnsafeShutdowns = L(14),
                ReadErrorsTotal = L(15),
                ReadErrorsUncorrected = L(16),
                WriteErrorsTotal = L(17),
                WriteErrorsUncorrected = L(18),
                MediaErrors = L(19),
                ReallocatedSectors = L(20),
                PendingSectors = L(21),
                UncorrectableSectors = L(22),
                CrcErrors = L(23),
                NvmeCriticalWarning = I(24),
                SmartPredictsFailure = r.IsDBNull(25) ? null : r.GetInt32(25) != 0,
                FailingAttributes = r.IsDBNull(26) ? [] : r.GetString(26).Split('\n'),
            });
        }
        return list;
    }
}
