namespace Photodock.Core.Catalog;

/// <summary>
/// Keeps the catalog current: indexes every root once, then reindexes a root shortly after its files change.
/// OneDrive syncs and imports arrive as bursts of events, so changes are debounced; a buffer overflow also triggers a reindex.
/// </summary>
public sealed class CatalogWatcher(PhotoCatalog catalog, CatalogIndexer indexer, Action<string>? log = null) : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(1.5);
    private readonly Dictionary<string, (FileSystemWatcher? Watcher, Timer Timer)> _roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _indexGate = new(1, 1);
    private int _running;

    /// <summary>Raised on a background thread after an index pass that changed the catalog.</summary>
    public event Action? Changed;

    /// <summary>Raised on a background thread when indexing starts (true) or the last pass ends (false).</summary>
    public event Action<bool>? Indexing;

    public bool IsIndexing => Volatile.Read(ref _running) > 0;

    /// <summary>Watches the catalog's current roots and indexes the new ones now.</summary>
    public void Sync()
    {
        var roots = catalog.Roots;
        lock (_roots)
        {
            foreach (var gone in _roots.Keys.Where(k => !roots.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                _roots[gone].Watcher?.Dispose();
                _roots[gone].Timer.Dispose();
                _roots.Remove(gone);
            }
            foreach (var root in roots.Where(r => !_roots.ContainsKey(r)))
            {
                var timer = new Timer(_ => _ = IndexAsync(root));
                FileSystemWatcher? watcher = null;
                if (Directory.Exists(root))
                {
                    watcher = new FileSystemWatcher(root)
                    {
                        IncludeSubdirectories = true,
                        InternalBufferSize = 64 * 1024,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    };
                    FileSystemEventHandler changed = (_, _) => timer.Change(Debounce, Timeout.InfiniteTimeSpan);
                    watcher.Created += changed;
                    watcher.Changed += changed;
                    watcher.Deleted += changed;
                    watcher.Renamed += (_, _) => timer.Change(Debounce, Timeout.InfiniteTimeSpan);
                    watcher.Error += (_, e) =>
                    {
                        log?.Invoke($"watcher error on {root}: {e.GetException().Message}; full reindex");
                        timer.Change(Debounce, Timeout.InfiniteTimeSpan);
                    };
                    watcher.EnableRaisingEvents = true;
                }
                _roots[root] = (watcher, timer);
                timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private async Task IndexAsync(string root)
    {
        if (Interlocked.Increment(ref _running) == 1) Indexing?.Invoke(true);
        await _indexGate.WaitAsync();
        try
        {
            lock (_roots) if (!_roots.ContainsKey(root)) return;
            var result = await indexer.IndexAsync(root);
            log?.Invoke($"index {root}: +{result.Added} ~{result.Updated} -{result.Removed} (cloud-only {result.CloudOnly})");
            if (result.Added + result.Updated + result.Removed > 0) Changed?.Invoke();
        }
        catch (Exception e)
        {
            log?.Invoke($"index {root} failed: {e.Message}");
        }
        finally
        {
            _indexGate.Release();
            if (Interlocked.Decrement(ref _running) == 0) Indexing?.Invoke(false);
        }
    }

    public void Dispose()
    {
        lock (_roots)
        {
            foreach (var (watcher, timer) in _roots.Values)
            {
                watcher?.Dispose();
                timer.Dispose();
            }
            _roots.Clear();
        }
    }
}
