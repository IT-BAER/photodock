using Microsoft.Data.Sqlite;

namespace Photodock.Core.Import;

/// <summary>Per-device record of items Photodock has imported, kept in a SQLite file. Windows reports copies on its own threads, so calls take turns.</summary>
public sealed class ImportedRecord : IDisposable
{
    private readonly SqliteConnection _db;

    public ImportedRecord(string databasePath)
    {
        _db = new SqliteConnection($"Data Source={databasePath}");
        _db.Open();
        Execute("""
            CREATE TABLE IF NOT EXISTS imported (
                device_id TEXT NOT NULL,
                name      TEXT NOT NULL,
                size      INTEGER NOT NULL,
                date_utc  INTEGER NOT NULL,
                PRIMARY KEY (device_id, name, size, date_utc))
            """);
    }

    public void Add(string deviceId, IEnumerable<ImportItemKey> items)
    {
        lock (_db) AddAll(deviceId, items);
    }

    private void AddAll(string deviceId, IEnumerable<ImportItemKey> items)
    {
        using var tx = _db.BeginTransaction();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "INSERT OR IGNORE INTO imported VALUES ($d, $n, $s, $t)";
        var d = cmd.Parameters.Add("$d", SqliteType.Text);
        var n = cmd.Parameters.Add("$n", SqliteType.Text);
        var s = cmd.Parameters.Add("$s", SqliteType.Integer);
        var t = cmd.Parameters.Add("$t", SqliteType.Integer);
        foreach (var item in items)
        {
            d.Value = deviceId; n.Value = item.Name; s.Value = (long)item.SizeInBytes; t.Value = item.Date.UtcTicks;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>
    /// Phones report local time and Windows adds today's UTC offset, so the same photo moves by whole quarter hours
    /// when the clock or the time zone changes. Such a shift (26 hours at most) still counts as the same photo.
    /// </summary>
    public bool Contains(string deviceId, ImportItemKey item)
    {
        lock (_db) return Find(deviceId, item);
    }

    private bool Find(string deviceId, ImportItemKey item)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM imported WHERE device_id=$d AND name=$n AND size=$s AND (date_utc-$t) % $quarter = 0 AND ABS(date_utc-$t) <= $limit";
        cmd.Parameters.AddWithValue("$d", deviceId);
        cmd.Parameters.AddWithValue("$n", item.Name);
        cmd.Parameters.AddWithValue("$s", (long)item.SizeInBytes);
        cmd.Parameters.AddWithValue("$t", item.Date.UtcTicks);
        cmd.Parameters.AddWithValue("$quarter", TimeSpan.FromMinutes(15).Ticks);
        cmd.Parameters.AddWithValue("$limit", TimeSpan.FromHours(26).Ticks);
        return cmd.ExecuteScalar() is not null;
    }

    public void Dispose() => _db.Dispose();

    private void Execute(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
