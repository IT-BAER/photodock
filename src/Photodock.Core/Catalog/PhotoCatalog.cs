using Microsoft.Data.Sqlite;

namespace Photodock.Core.Catalog;

/// <summary>One indexed photo or video. <see cref="Taken"/> is the EXIF date taken (local time), else the file's last write time.</summary>
public sealed record PhotoItem(string Path, string Name, string Folder, long Size, DateTime Taken, string? Camera, bool IsVideo);

/// <summary>EXIF data the indexer stores; null where the file has none.</summary>
public sealed record PhotoMetadata(DateTime? Taken, string? Camera);

public interface IMetadataReader
{
    Task<PhotoMetadata> ReadAsync(string path, CancellationToken ct);
}

/// <summary>The local photo catalog: indexed root folders and their media files, in its own SQLite file.</summary>
public sealed class PhotoCatalog : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly Lock _gate = new();

    public PhotoCatalog(string databasePath)
    {
        _db = new SqliteConnection($"Data Source={databasePath}");
        _db.Open();
        // Case-insensitive matching for any script; SQLite's own LIKE folds ASCII only.
        _db.CreateFunction("has", (string? text, string term) => text is not null && text.Contains(term, StringComparison.CurrentCultureIgnoreCase));
        _db.CreateFunction("under", (string path, string folder) =>
            path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
        Execute("""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS roots (path TEXT PRIMARY KEY COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE IF NOT EXISTS items (
                path      TEXT PRIMARY KEY COLLATE NOCASE,
                folder    TEXT NOT NULL,
                name      TEXT NOT NULL,
                size      INTEGER NOT NULL,
                modified  INTEGER NOT NULL,
                taken     INTEGER NOT NULL,
                month     INTEGER NOT NULL,
                camera    TEXT,
                is_video  INTEGER NOT NULL,
                has_meta  INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS items_taken ON items (taken DESC);
            """);
    }

    public IReadOnlyList<string> Roots
    {
        get
        {
            lock (_gate)
            {
                using var cmd = Command("SELECT path FROM roots ORDER BY path");
                using var r = cmd.ExecuteReader();
                var list = new List<string>();
                while (r.Read()) list.Add(r.GetString(0));
                return list;
            }
        }
    }

    /// <summary>Adds the default roots on the very first start only, so a removed default stays removed.</summary>
    public bool EnsureDefaultRoots(IEnumerable<string> defaults)
    {
        lock (_gate)
        {
            using var check = Command("SELECT 1 FROM settings WHERE key='default_roots'");
            if (check.ExecuteScalar() is not null) return false;
            Execute("INSERT INTO settings VALUES ('default_roots', '1')");
        }
        foreach (var root in defaults) AddRoot(root);
        return true;
    }

    /// <summary>False when the folder is already indexed (itself or a parent). A new parent replaces its indexed subfolders.</summary>
    public bool AddRoot(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        lock (_gate)
        {
            if (Roots.Any(r => r.Equals(folder, StringComparison.OrdinalIgnoreCase) || IsUnder(folder, r))) return false;
            using var tx = _db.BeginTransaction();
            using (var del = Command("DELETE FROM roots WHERE under(path, $f)"))
            {
                del.Parameters.AddWithValue("$f", folder);
                del.ExecuteNonQuery();
            }
            using (var add = Command("INSERT INTO roots VALUES ($f)"))
            {
                add.Parameters.AddWithValue("$f", folder);
                add.ExecuteNonQuery();
            }
            tx.Commit();
            return true;
        }
    }

    /// <summary>Stops indexing the folder and drops its items from the catalog; the files stay on disk.</summary>
    public void RemoveRoot(string folder)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            using (var del = Command("DELETE FROM roots WHERE path = $f"))
            {
                del.Parameters.AddWithValue("$f", folder);
                del.ExecuteNonQuery();
            }
            using (var items = Command("DELETE FROM items WHERE under(path, $f)"))
            {
                items.Parameters.AddWithValue("$f", folder);
                items.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    /// <summary>Newest first. <paramref name="folder"/> limits the result to that folder and its subfolders.</summary>
    public IReadOnlyList<PhotoItem> Query(SearchQuery? query = null, string? folder = null)
    {
        query ??= SearchQuery.All;
        var where = new List<string>();
        lock (_gate)
        {
            using var cmd = _db.CreateCommand();
            for (var i = 0; i < query.Terms.Count; i++)
            {
                where.Add($"(has(name, $t{i}) OR has(folder, $t{i}) OR has(camera, $t{i}))");
                cmd.Parameters.AddWithValue($"$t{i}", query.Terms[i]);
            }
            if (query.From is { } from) { where.Add("taken >= $from"); cmd.Parameters.AddWithValue("$from", from.Ticks); }
            if (query.To is { } to) { where.Add("taken < $to"); cmd.Parameters.AddWithValue("$to", to.Ticks); }
            if (query.MonthOfYear is { } m) { where.Add("month = $m"); cmd.Parameters.AddWithValue("$m", m); }
            if (folder is not null) { where.Add("under(path, $folder)"); cmd.Parameters.AddWithValue("$folder", folder); }

            cmd.CommandText = "SELECT path, name, folder, size, taken, camera, is_video FROM items"
                + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "")
                + " ORDER BY taken DESC, name";
            using var r = cmd.ExecuteReader();
            var list = new List<PhotoItem>();
            while (r.Read())
                list.Add(new PhotoItem(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3),
                    new DateTime(r.GetInt64(4)), r.IsDBNull(5) ? null : r.GetString(5), r.GetInt64(6) != 0));
            return list;
        }
    }

    internal Dictionary<string, (long Size, long Modified, bool HasMeta)> Snapshot(string root)
    {
        lock (_gate)
        {
            using var cmd = Command("SELECT path, size, modified, has_meta FROM items WHERE under(path, $r)");
            cmd.Parameters.AddWithValue("$r", root);
            using var r = cmd.ExecuteReader();
            var map = new Dictionary<string, (long, long, bool)>(StringComparer.OrdinalIgnoreCase);
            while (r.Read()) map[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2), r.GetInt64(3) != 0);
            return map;
        }
    }

    internal record struct Row(FileInfo File, PhotoMetadata? Meta);

    /// <summary>Writes a batch in one transaction. A null <see cref="Row.Meta"/> means the file was not read.</summary>
    internal void Upsert(IEnumerable<Row> rows)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            using var cmd = Command("INSERT OR REPLACE INTO items VALUES ($p, $f, $n, $s, $mod, $t, $mo, $c, $v, $h)");
            var p = cmd.Parameters.Add("$p", SqliteType.Text);
            var f = cmd.Parameters.Add("$f", SqliteType.Text);
            var n = cmd.Parameters.Add("$n", SqliteType.Text);
            var s = cmd.Parameters.Add("$s", SqliteType.Integer);
            var mod = cmd.Parameters.Add("$mod", SqliteType.Integer);
            var t = cmd.Parameters.Add("$t", SqliteType.Integer);
            var mo = cmd.Parameters.Add("$mo", SqliteType.Integer);
            var c = cmd.Parameters.Add("$c", SqliteType.Text);
            var v = cmd.Parameters.Add("$v", SqliteType.Integer);
            var h = cmd.Parameters.Add("$h", SqliteType.Integer);
            foreach (var row in rows)
            {
                var taken = row.Meta?.Taken ?? row.File.LastWriteTime;
                p.Value = row.File.FullName; f.Value = row.File.DirectoryName; n.Value = row.File.Name;
                s.Value = row.File.Length; mod.Value = row.File.LastWriteTimeUtc.Ticks;
                t.Value = taken.Ticks; mo.Value = taken.Month;
                c.Value = (object?)row.Meta?.Camera ?? DBNull.Value;
                v.Value = MediaFiles.IsVideo(row.File.Name) ? 1 : 0; h.Value = row.Meta is null ? 0 : 1;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    internal void Delete(IEnumerable<string> paths)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            using var cmd = Command("DELETE FROM items WHERE path = $p");
            var p = cmd.Parameters.Add("$p", SqliteType.Text);
            foreach (var path in paths)
            {
                p.Value = path;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void Dispose() => _db.Dispose();

    private static bool IsUnder(string path, string folder) =>
        path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    private SqliteCommand Command(string sql)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        return cmd;
    }

    private void Execute(string sql)
    {
        using var cmd = Command(sql);
        cmd.ExecuteNonQuery();
    }
}
