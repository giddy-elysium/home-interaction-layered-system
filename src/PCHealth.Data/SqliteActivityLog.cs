using Microsoft.Data.Sqlite;
using PCHealth.Core.Activity;

namespace PCHealth.Data;

/// <summary>The Activity history: every action PC Health took, kept on this PC.</summary>
public sealed class SqliteActivityLog(Database database) : IActivityLog
{
    public async Task<long> AddAsync(ActivityEntry e, CancellationToken cancellationToken = default)
    {
        await using var c = database.Open();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO activity (at_unix_ms, area, action, result, target, bytes_freed, details, elevated)
            VALUES ($at, $area, $action, $result, $target, $bytes, $details, $elevated);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$at", e.At.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue("$area", e.Area);
        cmd.Parameters.AddWithValue("$action", e.Action);
        cmd.Parameters.AddWithValue("$result", (int)e.Result);
        cmd.Parameters.AddWithValue("$target", (object?)e.Target ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$bytes", (object?)e.BytesFreed ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$details", (object?)e.Details ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$elevated", e.Elevated ? 1 : 0);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken));
    }

    public async Task<IReadOnlyList<ActivityEntry>> GetRecentAsync(int count = 500, CancellationToken cancellationToken = default)
    {
        await using var c = database.Open();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id, at_unix_ms, area, action, result, target, bytes_freed, details, elevated
            FROM activity ORDER BY at_unix_ms DESC, id DESC LIMIT $n
            """;
        cmd.Parameters.AddWithValue("$n", Math.Clamp(count, 1, 10_000));
        var list = new List<ActivityEntry>();
        await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await r.ReadAsync(cancellationToken))
        {
            list.Add(new ActivityEntry(
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)).ToLocalTime(),
                r.GetString(2),
                r.GetString(3),
                (ActivityResult)r.GetInt32(4),
                r.IsDBNull(5) ? null : r.GetString(5),
                r.IsDBNull(6) ? null : r.GetInt64(6),
                r.IsDBNull(7) ? null : r.GetString(7),
                r.GetInt32(8) != 0,
                r.GetInt64(0)));
        }
        return list;
    }
}
