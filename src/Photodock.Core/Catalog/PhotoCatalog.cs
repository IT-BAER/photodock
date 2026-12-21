using Microsoft.Data.Sqlite;

namespace Photodock.Core.Catalog;

/// <summary>One indexed photo or video. <see cref="Taken"/> is the EXIF date taken (local time), else the file's last write time.</summary>
public sealed record PhotoItem(string Path, string Name, string Folder, long Size, DateTime Taken, string? Camera, bool IsVideo, bool IsFavorite = false);

/// <summary>A user album. <see cref="Count"/> counts only the photos that are in the catalog now.</summary>
public sealed record Album(long Id, string Name, int Count);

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
    private int _revision;

    /// <summary>Changes whenever the catalog changes, so a view can tell whether its list is out of date.</summary>
    public int Revision => Volatile.Read(ref _revision);

    /// <summary>Raised on the calling thread after a user edit (favorites, albums, rename, delete), never by the indexer.</summary>
    public event Action? Edited;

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
            -- Keyed by path and kept when an item leaves the index: an unplugged drive must not cost the user an album.
            CREATE TABLE IF NOT EXISTS favorites (path TEXT PRIMARY KEY COLLATE NOCASE);
            CREATE TABLE IF NOT EXISTS albums (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS album_items (
                album  INTEGER NOT NULL,
                path   TEXT NOT NULL COLLATE NOCASE,
                PRIMARY KEY (album, path)) WITHOUT ROWID;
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
        // Windows returns an empty path for a known folder that does not exist.
        foreach (var root in defaults.Where(r => r.Length > 0)) AddRoot(root);
        return true;
    }

    public string? GetSetting(string key)
    {
        lock (_gate)
        {
            using var cmd = Command("SELECT value FROM settings WHERE key = $k");
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public void SetSetting(string key, string value)
    {
        lock (_gate)
        {
            using var cmd = Command("INSERT OR REPLACE INTO settings VALUES ($k, $v)");
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>True when the file lies in an indexed folder, so favorites and albums can show it.</summary>
    public bool Covers(string path) => Roots.Any(r => IsUnder(path, r));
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
        Interlocked.Increment(ref _revision);
    }

    /// <summary>Drops the items of a folder that is no longer indexed, itself or through a parent. True when there were any.</summary>
    internal bool DropUncovered(string folder)
    {
        lock (_gate)
        {
            if (Roots.Any(r => r.Equals(folder, StringComparison.OrdinalIgnoreCase) || IsUnder(folder, r))) return false;
            using var items = Command("DELETE FROM items WHERE under(path, $f)");
            items.Parameters.AddWithValue("$f", folder);
            if (items.ExecuteNonQuery() == 0) return false;
        }
        Interlocked.Increment(ref _revision);
        return true;
    }

    /// <summary>
    /// Newest first. <paramref name="folder"/> limits the result to that folder and its subfolders,
    /// <paramref name="album"/> to that album, <paramref name="favorites"/> to the favorites.
    /// </summary>
    public IReadOnlyList<PhotoItem> Query(SearchQuery? query = null, string? folder = null, bool favorites = false, long? album = null)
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
            if (favorites) where.Add("path IN (SELECT path FROM favorites)");
            if (album is { } id) { where.Add("path IN (SELECT path FROM album_items WHERE album = $album)"); cmd.Parameters.AddWithValue("$album", id); }

            cmd.CommandText = "SELECT path, name, folder, size, taken, camera, is_video, path IN (SELECT path FROM favorites) FROM items"
                + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "")
                + " ORDER BY taken DESC, name";
            using var r = cmd.ExecuteReader();
            var list = new List<PhotoItem>();
            while (r.Read())
                list.Add(new PhotoItem(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3),
                    new DateTime(r.GetInt64(4)), r.IsDBNull(5) ? null : r.GetString(5), r.GetInt64(6) != 0, r.GetInt64(7) != 0));
            return list;
        }
    }

    public bool IsFavorite(string path)
    {
        lock (_gate)
        {
            using var cmd = Command("SELECT 1 FROM favorites WHERE path = $p");
            cmd.Parameters.AddWithValue("$p", path);
            return cmd.ExecuteScalar() is not null;
        }
    }

    public void SetFavorite(IEnumerable<string> paths, bool favorite) =>
        Edit(favorite ? "INSERT OR IGNORE INTO favorites VALUES ($p)" : "DELETE FROM favorites WHERE path = $p", paths);

    /// <summary>All albums, sorted by name.</summary>
    public IReadOnlyList<Album> Albums
    {
        get
        {
            lock (_gate)
            {
                using var cmd = Command("""
                    SELECT id, name, (SELECT COUNT(*) FROM album_items m JOIN items i ON i.path = m.path WHERE m.album = a.id)
                    FROM albums a
                    """);
                using var r = cmd.ExecuteReader();
                var list = new List<Album>();
                while (r.Read()) list.Add(new Album(r.GetInt64(0), r.GetString(1), r.GetInt32(2)));
                return list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }
    }

    /// <summary>Null when the name is empty or another album has it.</summary>
    public Album? CreateAlbum(string name)
    {
        name = name.Trim();
        Album album;
        lock (_gate)
        {
            if (!IsFreeAlbumName(name, except: null)) return null;
            using var cmd = Command("INSERT INTO albums (name) VALUES ($n) RETURNING id");
            cmd.Parameters.AddWithValue("$n", name);
            album = new Album((long)cmd.ExecuteScalar()!, name, 0);
        }
        RaiseEdited();
        return album;
    }

    /// <summary>False when the name is empty or another album has it.</summary>
    public bool RenameAlbum(long id, string name)
    {
        name = name.Trim();
        lock (_gate)
        {
            if (!IsFreeAlbumName(name, except: id)) return false;
            using var cmd = Command("UPDATE albums SET name = $n WHERE id = $id");
            cmd.Parameters.AddWithValue("$n", name);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        RaiseEdited();
        return true;
    }

    /// <summary>Deletes the album only; its photos stay in the catalog and on disk.</summary>
    public void DeleteAlbum(long id)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            using var cmd = Command("DELETE FROM album_items WHERE album = $id; DELETE FROM albums WHERE id = $id");
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        RaiseEdited();
    }

    public void AddToAlbum(long id, IEnumerable<string> paths) =>
        Edit("INSERT OR IGNORE INTO album_items VALUES ($id, $p)", paths, id);

    public void RemoveFromAlbum(long id, IEnumerable<string> paths) =>
        Edit("DELETE FROM album_items WHERE album = $id AND path = $p", paths, id);

    /// <summary>Moves the item, its favorite mark and its album entries to the new path. Call it after the file was renamed.</summary>
    public void FileRenamed(string oldPath, string newPath)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            using var cmd = Command("""
                UPDATE OR REPLACE items SET path = $new, name = $name WHERE path = $old;
                UPDATE OR REPLACE favorites SET path = $new WHERE path = $old;
                UPDATE OR REPLACE album_items SET path = $new WHERE path = $old;
                """);
            cmd.Parameters.AddWithValue("$old", oldPath);
            cmd.Parameters.AddWithValue("$new", newPath);
            cmd.Parameters.AddWithValue("$name", Path.GetFileName(newPath));
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        RaiseEdited();
    }

    /// <summary>
    /// Drops files the user deleted. Favorite and album entries stay, so a file restored from the recycle bin gets them back.
    /// </summary>
    public void FilesDeleted(IEnumerable<string> paths) => Edit("DELETE FROM items WHERE path = $p", paths);

    private bool IsFreeAlbumName(string name, long? except) =>
        name.Length > 0 && !Albums.Any(a => a.Id != except && a.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));

    private void Edit(string sql, IEnumerable<string> paths, long? album = null)
    {
        RunForEach(sql, paths, album);
        Edited?.Invoke();
    }

    private void RaiseEdited()
    {
        Interlocked.Increment(ref _revision);
        Edited?.Invoke();
    }

    /// <summary>Runs <paramref name="sql"/> once per path ($p) in one transaction.</summary>
    private void RunForEach(string sql, IEnumerable<string> paths, long? album = null)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            using var cmd = Command(sql);
            if (album is { } id) cmd.Parameters.AddWithValue("$id", id);
            var p = cmd.Parameters.Add("$p", SqliteType.Text);
            foreach (var path in paths)
            {
                p.Value = path;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        Interlocked.Increment(ref _revision);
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
        Interlocked.Increment(ref _revision);
    }

    internal void Delete(IReadOnlyCollection<string> paths)
    {
        if (paths.Count > 0) RunForEach("DELETE FROM items WHERE path = $p", paths);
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
