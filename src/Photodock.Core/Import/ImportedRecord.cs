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
                PRIMARY KEY (device_id, name, size, date_utc));
            CREATE TABLE IF NOT EXISTS running_import (
                folder      TEXT NOT NULL,
                started_utc INTEGER NOT NULL,
                name        TEXT NOT NULL,
                size        INTEGER NOT NULL)
            """);
    }

    public void Add(string deviceId, IEnumerable<ImportItemKey> items)
    {
        lock (_db) ForEach("INSERT OR IGNORE INTO imported VALUES ($d, $n, $s, $t)", deviceId, items);
    }

    public void Remove(string deviceId, IEnumerable<ImportItemKey> items)
    {
        lock (_db) ForEach("DELETE FROM imported WHERE device_id=$d AND name=$n AND size=$s AND date_utc=$t", deviceId, items);
    }

    private void ForEach(string sql, string deviceId, IEnumerable<ImportItemKey> items)
    {
        using var tx = _db.BeginTransaction();
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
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

    /// <summary>Notes the files of an import before it starts, so <see cref="FindUnfinished"/> can name a broken copy after a crash or power loss.</summary>
    /// <returns>The number to end the import with.</returns>
    public long BeginImport(string folder, IEnumerable<(string Name, ulong Size)> files)
    {
        lock (_db)
        {
            using var tx = _db.BeginTransaction();
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT IFNULL(MAX(started_utc), 0) FROM running_import";
            var id = Math.Max(DateTime.UtcNow.Ticks, (long)cmd.ExecuteScalar()! + 1);
            cmd.Parameters.AddWithValue("$f", folder);
            if (HasNoFiles(folder))
            {
                // Notes about an earlier folder with this name would blame the new photos.
                cmd.CommandText = "DELETE FROM running_import WHERE folder = $f COLLATE NOCASE";
                cmd.ExecuteNonQuery();
            }
            cmd.CommandText = "INSERT INTO running_import VALUES ($f, $u, $n, $s)";
            cmd.Parameters.AddWithValue("$u", id);
            var n = cmd.Parameters.Add("$n", SqliteType.Text);
            var s = cmd.Parameters.Add("$s", SqliteType.Integer);
            foreach (var (name, size) in files)
            {
                n.Value = name; s.Value = (long)size;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
            return id;
        }
    }

    private static bool HasNoFiles(string folder)
    {
        try
        {
            return !Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void EndImport(long id)
    {
        lock (_db)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "DELETE FROM running_import WHERE started_utc = $u";
            cmd.Parameters.AddWithValue("$u", id);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>The imports that never reached <see cref="EndImport"/>, each with the copies it left incomplete. Imports to a drive that is not connected are left out.</summary>
    /// <param name="id">Only this import; others may lie on a network share that answers slowly.</param>
    /// <remarks>Windows creates a copy with its size rounded up to whole blocks and today's date, and corrects both when it is complete.
    /// A file whose size is a multiple of a block cannot be told apart this way and is not reported.</remarks>
    public IReadOnlyList<(long Id, IReadOnlyList<string> Files)> FindUnfinished(long? id = null)
    {
        var files = new List<(long Id, string Folder, NotedFile File)>();
        lock (_db)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT folder, started_utc, name, size FROM running_import";
            using var row = cmd.ExecuteReader();
            while (row.Read()) files.Add((row.GetInt64(1), row.GetString(0), new NotedFile(row.GetString(2), row.GetInt64(3))));
        }
        return files.Where(f => id is null || f.Id == id).GroupBy(f => (f.Id, f.Folder))
            .Where(g => IsConnected(g.Key.Folder))
            .Select(g => (g.Key.Id, Incomplete(g.Key.Folder, g.Key.Id, g.Select(f => f.File).ToList()))).ToList();
    }

    /// <summary>A drive that was mounted in a folder and is gone leaves that folder behind, but it cannot be read.</summary>
    private static bool IsConnected(string folder)
    {
        for (var existing = folder; existing is not null; existing = Path.GetDirectoryName(existing))
        {
            if (!Directory.Exists(existing)) continue;
            try
            {
                _ = Directory.EnumerateFileSystemEntries(existing).Any();
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }
        return false;
    }

    private sealed record NotedFile(string Name, long Size)
    {
        /// <summary>Windows adds a number to a name that is already taken.</summary>
        public bool MayBe(FileInfo copy)
        {
            if (!copy.Extension.Equals(Path.GetExtension(Name), StringComparison.OrdinalIgnoreCase)) return false;
            var stem = Path.GetFileNameWithoutExtension(Name);
            var name = Path.GetFileNameWithoutExtension(copy.Name);
            if (!name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)) return false;
            return name.Length == stem.Length || (name[stem.Length..].StartsWith(" (") && name.EndsWith(')'));
        }
    }

    private static IReadOnlyList<string> Incomplete(string folder, long started, IReadOnlyList<NotedFile> noted)
    {
        if (!Directory.Exists(folder)) return [];
        // The clock of a network drive may be slightly behind.
        var earliest = new DateTime(started, DateTimeKind.Utc).AddMinutes(-1);
        bool IsBroken(FileInfo copy)
        {
            if (copy.CreationTimeUtc < earliest) return false;
            var sizes = noted.Where(n => n.MayBe(copy)).Select(n => n.Size).ToList();
            return !sizes.Contains(copy.Length) && sizes.Any(s => copy.Length > s && copy.Length - s < MaxBlock);
        }
        return new DirectoryInfo(folder)
            .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
            .Where(f => (f.Name.StartsWith('~') && f.Extension == TemporaryExtension) || IsBroken(f))
            .Select(f => f.FullName).ToList();
    }

    private const long MaxBlock = 1 << 16;

    /// <summary>Extension of a copy that has not got its real name yet.</summary>
    public const string TemporaryExtension = ".photodock";

    public void Dispose() => _db.Dispose();

    private void Execute(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
