using Microsoft.Data.Sqlite;

namespace PCHealth.Data;

/// <summary>
/// The local SQLite file shared by health history and the activity log
/// (by default %LOCALAPPDATA%\PCHealth\pchealth.db). Nothing leaves the PC.
/// Schema changes are applied in order using PRAGMA user_version.
/// </summary>
public sealed class Database
{
    public const int SchemaVersion = 2;
    private readonly string _connectionString;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PCHealth", "pchealth.db");

    public Database(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false, // release the file when idle so it can be backed up or deleted
        }.ToString();
        Migrate();
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    private static readonly string[] Migrations =
    [
        // v1: disk health snapshots (Phase 2)
        """
            CREATE TABLE IF NOT EXISTS disk_snapshot (
                id                       INTEGER PRIMARY KEY,
                taken_unix_ms            INTEGER NOT NULL,
                disk_key                 TEXT    NOT NULL,
                disk_number              INTEGER NOT NULL,
                model                    TEXT    NOT NULL,
                media_kind               INTEGER NOT NULL,
                is_full                  INTEGER NOT NULL,
                temperature_c            INTEGER,
                drive_warn_c             INTEGER,
                drive_crit_c             INTEGER,
                wear_pct                 INTEGER,
                spare_pct                INTEGER,
                spare_threshold_pct      INTEGER,
                power_on_hours           INTEGER,
                power_cycles             INTEGER,
                unsafe_shutdowns         INTEGER,
                read_errors_total        INTEGER,
                read_errors_uncorrected  INTEGER,
                write_errors_total       INTEGER,
                write_errors_uncorrected INTEGER,
                media_errors             INTEGER,
                reallocated              INTEGER,
                pending                  INTEGER,
                uncorrectable            INTEGER,
                crc_errors               INTEGER,
                nvme_critical_warning    INTEGER,
                smart_predicts_failure   INTEGER,
                failing_attributes       TEXT
            );
            CREATE INDEX IF NOT EXISTS ix_disk_snapshot_key_time ON disk_snapshot (disk_key, taken_unix_ms);
            """,
        // v2: activity history (Phase 3)
        """
            CREATE TABLE IF NOT EXISTS activity (
                id            INTEGER PRIMARY KEY,
                at_unix_ms    INTEGER NOT NULL,
                area          TEXT    NOT NULL,
                action        TEXT    NOT NULL,
                result        INTEGER NOT NULL,
                target        TEXT,
                bytes_freed   INTEGER,
                details       TEXT,
                elevated      INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_activity_time ON activity (at_unix_ms);
            """,
    ];

    public long Version
    {
        get
        {
            using var c = Open();
            return Scalar(c, "PRAGMA user_version");
        }
    }

    private void Migrate()
    {
        using var c = Open();
        long version = Scalar(c, "PRAGMA user_version");
        for (int v = (int)version; v < Migrations.Length; v++)
        {
            using var tx = c.BeginTransaction();
            Exec(c, Migrations[v], tx);
            Exec(c, $"PRAGMA user_version = {v + 1}", tx);
            tx.Commit();
        }
    }

    private static long Scalar(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
    }

    private static void Exec(SqliteConnection c, string sql, SqliteTransaction tx)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
