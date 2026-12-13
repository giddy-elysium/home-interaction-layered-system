using Microsoft.Data.Sqlite;
using PCHealth.Core.Activity;

namespace PCHealth.Data.Tests;

public sealed class SqliteActivityLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pchealth-tests-" + Guid.NewGuid().ToString("N"));
    private string Db => Path.Combine(_dir, "test.db");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public async Task AddAndRead_NewestFirst_AllFieldsKept()
    {
        var log = new SqliteActivityLog(new Database(Db));
        var t0 = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
        await log.AddAsync(new ActivityEntry(t0, ActivityAreas.Cleanup, "Cleaned Your temporary files", ActivityResult.Succeeded,
            BytesFreed: 812_000_000, Details: "1,234 removed, 3 skipped"));
        long id = await log.AddAsync(new ActivityEntry(t0.AddMinutes(5), ActivityAreas.DriveMaintenance, "Retrim E:", ActivityResult.Cancelled,
            Target: "E:", Elevated: true));

        var rows = await log.GetRecentAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(id, rows[0].Id);
        Assert.Equal("Retrim E:", rows[0].Action);
        Assert.Equal(ActivityResult.Cancelled, rows[0].Result);
        Assert.Equal("E:", rows[0].Target);
        Assert.True(rows[0].Elevated);
        Assert.Null(rows[0].BytesFreed);
        Assert.Equal(812_000_000, rows[1].BytesFreed);
        Assert.Equal(t0, rows[1].At);
        Assert.Equal("1,234 removed, 3 skipped", rows[1].Details);
    }

    [Fact]
    public async Task Version1Database_IsUpgraded_AndKeepsHealthHistory()
    {
        Directory.CreateDirectory(_dir);
        // A Phase 2 database: only the disk_snapshot table, user_version 1.
        using (var c = new SqliteConnection($"Data Source={Db};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE disk_snapshot (id INTEGER PRIMARY KEY, taken_unix_ms INTEGER NOT NULL, disk_key TEXT NOT NULL,
                    disk_number INTEGER NOT NULL, model TEXT NOT NULL, media_kind INTEGER NOT NULL, is_full INTEGER NOT NULL,
                    temperature_c INTEGER, drive_warn_c INTEGER, drive_crit_c INTEGER, wear_pct INTEGER, spare_pct INTEGER,
                    spare_threshold_pct INTEGER, power_on_hours INTEGER, power_cycles INTEGER, unsafe_shutdowns INTEGER,
                    read_errors_total INTEGER, read_errors_uncorrected INTEGER, write_errors_total INTEGER, write_errors_uncorrected INTEGER,
                    media_errors INTEGER, reallocated INTEGER, pending INTEGER, uncorrectable INTEGER, crc_errors INTEGER,
                    nvme_critical_warning INTEGER, smart_predicts_failure INTEGER, failing_attributes TEXT);
                INSERT INTO disk_snapshot (taken_unix_ms, disk_key, disk_number, model, media_kind, is_full, temperature_c)
                    VALUES (1765000000000, 'Samsung SSD 980 1TB|S1', 3, 'Samsung SSD 980 1TB', 3, 0, 33);
                PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
        }

        var db = new Database(Db);
        Assert.Equal(Database.SchemaVersion, db.Version);

        var latest = await new SqliteHealthHistory(db).GetLatestAsync("Samsung SSD 980 1TB|S1");
        Assert.Equal(33, latest!.TemperatureC);

        var log = new SqliteActivityLog(db);
        await log.AddAsync(new ActivityEntry(DateTimeOffset.Now, ActivityAreas.RestorePoint, "Created a restore point", ActivityResult.Succeeded));
        Assert.Single(await log.GetRecentAsync());
    }

    [Fact]
    public void OpeningTwice_IsHarmless()
    {
        _ = new Database(Db);
        var again = new Database(Db);
        Assert.Equal(Database.SchemaVersion, again.Version);
    }
}
