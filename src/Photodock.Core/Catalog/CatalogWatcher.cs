namespace Photodock.Core.Catalog;

/// <summary>
/// Keeps the catalog current: indexes every root once, then reindexes a root shortly after its files change.
/// OneDrive syncs and imports arrive as bursts of events, so changes are debounced; a buffer overflow also triggers a reindex.
/// </summary>
public sealed class CatalogWatcher : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(1.5);
    private readonly PhotoCatalog _catalog;
    private readonly CatalogIndexer _indexer;
    private readonly Action<string>? _log;
    private readonly Dictionary<string, Root> _roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _indexGate = new(1, 1);
    private readonly TimeSpan _rootCheck;
    private readonly Timer _checkTimer;
    private int _running;

    /// <param name="rootCheck">How often to look for drives that left or came back.</param>
    public CatalogWatcher(PhotoCatalog catalog, CatalogIndexer indexer, Action<string>? log = null, TimeSpan? rootCheck = null)
    {
        (_catalog, _indexer, _log, _rootCheck) = (catalog, indexer, log, rootCheck ?? TimeSpan.FromSeconds(30));
        _checkTimer = new Timer(_ => CheckRoots());
        _checkTimer.Change(_rootCheck, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Raised on a background thread after an index pass that changed the catalog.</summary>
    public event Action? Changed;

    /// <summary>Raised on a background thread when indexing starts (true) or the last pass ends (false).</summary>
    public event Action<bool>? Indexing;

    public bool IsIndexing => Volatile.Read(ref _running) > 0;

    /// <summary>Watches the catalog's current roots and indexes the new ones now.</summary>
    public void Sync()
    {
        var roots = _catalog.Roots;
        var removed = false;
        lock (_roots)
        {
            foreach (var gone in _roots.Keys.Where(k => !roots.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                removed = true;
                _roots[gone].Dispose();
                _roots.Remove(gone);
            }
            foreach (var path in roots.Where(r => !_roots.ContainsKey(r)))
            {
                var root = new Root(path, () => _ = IndexAsync(path));
                root.Watcher = Watch(root);
                _roots[path] = root;
                root.IndexIn(TimeSpan.Zero);
            }
        }
        if (removed) Changed?.Invoke();
    }

    /// <summary>Null when the folder is missing or may not be listed; <see cref="CheckRoots"/> tries again.</summary>
    private FileSystemWatcher? Watch(Root root)
    {
        if (!Directory.Exists(root.Path)) return null;
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(root.Path)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            FileSystemEventHandler changed = (_, _) => root.IndexIn(Debounce);
            watcher.Created += changed;
            watcher.Changed += changed;
            watcher.Deleted += changed;
            watcher.Renamed += (_, _) => root.IndexIn(Debounce);
            watcher.Error += (_, e) =>
            {
                _log?.Invoke($"watcher error on {root.Path}: {e.GetException().Message}; full reindex");
                // After an overflow the watcher goes on; after any other error it is dead.
                if (e.GetException() is not InternalBufferOverflowException) root.WatcherFailed = true;
                root.IndexIn(Debounce);
            };
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _log?.Invoke($"cannot watch {root.Path}: {e.Message}");
            watcher?.Dispose();
            return null;
        }
    }

    /// <summary>Drives and network folders come and go without an event: watches them again and indexes them when their state changed.</summary>
    private void CheckRoots()
    {
        try
        {
            Root[] roots;
            lock (_roots) roots = [.. _roots.Values];
            foreach (var root in roots)
            {
                // Outside the lock: an offline network folder can take seconds to answer.
                var usable = Directory.Exists(root.Path);
                if (usable && root is { Watcher: not null, WatcherFailed: false } || !usable && root.Watcher is null) continue;
                var watcher = usable ? Watch(root) : null;
                lock (_roots)
                {
                    if (!_roots.TryGetValue(root.Path, out var current) || !ReferenceEquals(current, root))
                    {
                        watcher?.Dispose();
                        continue;
                    }
                    var before = root.Watcher;
                    root.Watcher = watcher;
                    root.WatcherFailed = false;
                    before?.Dispose();
                    if (before is not null || watcher is not null) root.IndexIn(TimeSpan.Zero);
                }
            }
        }
        catch (Exception e)
        {
            _log?.Invoke($"root check failed: {e.Message}");
        }
        finally
        {
            try { _checkTimer.Change(_rootCheck, Timeout.InfiniteTimeSpan); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task IndexAsync(string path)
    {
        if (Interlocked.Increment(ref _running) == 1) Indexing?.Invoke(true);
        await _indexGate.WaitAsync();
        try
        {
            CancellationToken removed;
            lock (_roots)
            {
                if (!_roots.TryGetValue(path, out var root)) return;
                removed = root.Removed;
            }
            var changed = false;
            try
            {
                var result = await _indexer.IndexAsync(path, removed);
                _log?.Invoke($"index {path}: +{result.Added} ~{result.Updated} -{result.Removed} (cloud-only {result.CloudOnly})");
                changed = result.Added + result.Updated + result.Removed > 0;
            }
            finally
            {
                // The pass may have written a last batch after the folder was removed from the catalog.
                changed |= _catalog.DropUncovered(path);
                if (changed) Changed?.Invoke();
            }
        }
        catch (Exception e)
        {
            _log?.Invoke($"index {path} failed: {e.Message}");
        }
        finally
        {
            _indexGate.Release();
            if (Interlocked.Decrement(ref _running) == 0) Indexing?.Invoke(false);
        }
    }

    public void Dispose()
    {
        _checkTimer.Dispose();
        lock (_roots)
        {
            foreach (var root in _roots.Values) root.Dispose();
            _roots.Clear();
        }
    }

    private sealed class Root(string path, Action index) : IDisposable
    {
        private readonly Timer _timer = new(_ => index());
        private readonly CancellationTokenSource _removed = new();

        public string Path { get; } = path;
        public FileSystemWatcher? Watcher { get; set; }
        public volatile bool WatcherFailed;
        public CancellationToken Removed => _removed.Token;

        public void IndexIn(TimeSpan delay)
        {
            try { _timer.Change(delay, Timeout.InfiniteTimeSpan); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            _removed.Cancel();
            Watcher?.Dispose();
            _timer.Dispose();
        }
    }
}
