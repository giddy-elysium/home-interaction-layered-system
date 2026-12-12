using PCHealth.Core.Models;
using PCHealth.Data;

namespace PCHealth.Data.Tests;

public sealed class SqliteHealthHistoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pchealth-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _db;
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public SqliteHealthHistoryTests() => _db = Path.Combine(_dir, "sub", "test.db");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static DiskHealthSnapshot Snap(string key, DateTimeOffset at, bool full = false, int? temp = 30) => new()
    {
        TakenAt = at,
        DiskKey = key,
        DiskNumber = 3,
        Model = "Samsung SSD 980 1TB",
        MediaKind = MediaKind.NvmeSsd,
        IsFull = full,
        TemperatureC = temp,
    };

    [Fact]
    public async Task RoundTrip_PreservesEveryField_IncludingNulls()
    {
        var store = new SqliteHealthHistory(_db);
        var original = Snap("k", T0, full: true) with
        {
            DriveWarnTemperatureC = 82, DriveCritTemperatureC = 85, WearPercent = 3,
            AvailableSparePercent = 100, AvailableSpareThresholdPercent = 10,
            PowerOnHours = 3246, PowerCycles = 900, UnsafeShutdowns = 85,
            ReadErrorsTotal = 1, ReadErrorsUncorrected = 0, WriteErrorsTotal = 2, WriteErrorsUncorrected = 0,
            MediaErrors = 0, ReallocatedSectors = null, PendingSectors = 4, UncorrectableSectors = 5, CrcErrors = 6,
            NvmeCriticalWarning = 0, SmartPredictsFailure = false,
            FailingAttributes = ["5 Reallocated sectors", "197 Pending sectors"],
        };

        await store.SaveAsync([original]);
        var loaded = await store.GetLatestAsync("k");

        Assert.NotNull(loaded);
        Assert.Equal(original.TakenAt, loaded.TakenAt);
        Assert.Equal(original.FailingAttributes, loaded.FailingAttributes);
        Assert.Equivalent(original with { FailingAttributes = [] }, loaded with { FailingAttributes = [] }, strict: true);
        Assert.Null(loaded.ReallocatedSectors);
    }

    [Fact]
    public async Task Queries_FilterByDiskTimeAndFullness()
    {
        var store = new SqliteHealthHistory(_db);
        await store.SaveAsync(
        [
            Snap("a", T0, full: true, temp: 30),
            Snap("a", T0.AddDays(1), temp: 31),
            Snap("a", T0.AddDays(2), full: true, temp: 32),
            Snap("a", T0.AddDays(3), temp: 33),
            Snap("b", T0.AddDays(4), temp: 99),
        ]);

        Assert.Equal(33, (await store.GetLatestAsync("a"))!.TemperatureC);
        Assert.Equal(31, (await store.GetLatestAsync("a", T0.AddDays(2)))!.TemperatureC); // strictly before
        Assert.Equal(32, (await store.GetLatestFullAsync("a"))!.TemperatureC);
        Assert.Equal(30, (await store.GetLatestFullAsync("a", T0.AddDays(2)))!.TemperatureC);
        Assert.Equal(30, (await store.GetOldestAsync("a"))!.TemperatureC);
        Assert.Equal([31, 32, 33], (await store.GetHistoryAsync("a", T0.AddDays(1))).Select(s => s.TemperatureC));
        Assert.Null(await store.GetLatestAsync("missing"));
    }

    [Fact]
    public async Task ReopeningAnExistingDatabase_KeepsData()
    {
        await new SqliteHealthHistory(_db).SaveAsync([Snap("a", T0)]);
        var reopened = new SqliteHealthHistory(_db);
        Assert.NotNull(await reopened.GetLatestAsync("a"));
    }

    [Fact]
    public void CreatesMissingFolders()
    {
        _ = new SqliteHealthHistory(_db);
        Assert.True(File.Exists(_db));
    }
}
