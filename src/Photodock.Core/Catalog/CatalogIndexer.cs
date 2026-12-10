namespace Photodock.Core.Catalog;

public sealed record IndexResult(int Added, int Updated, int Removed, int CloudOnly);

/// <summary>
/// Brings the catalog in line with a root folder. Unchanged files (same size and write time) are not opened;
/// cloud-only files are indexed from their directory entry alone, so indexing never downloads them.
/// </summary>
public sealed class CatalogIndexer(PhotoCatalog catalog, IMetadataReader reader, Func<FileAttributes, bool>? isCloudOnly = null)
{
    private const int Batch = 500;
    private readonly Func<FileAttributes, bool> _isCloudOnly = isCloudOnly ?? MediaFiles.IsCloudOnly;

    public async Task<IndexResult> IndexAsync(string root, CancellationToken ct = default)
    {
        var known = catalog.Snapshot(root);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = new List<(FileInfo File, bool CloudOnly, bool IsNew)>();

        if (Directory.Exists(root))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
            {
                if (!MediaFiles.IsMedia(file.Name)) continue;
                seen.Add(file.FullName);
                var cloudOnly = _isCloudOnly(file.Attributes);
                if (known.TryGetValue(file.FullName, out var k)
                    && k.Size == file.Length && k.Modified == file.LastWriteTimeUtc.Ticks
                    && (k.HasMeta || cloudOnly))
                    continue;
                changed.Add((file, cloudOnly, !known.ContainsKey(file.FullName)));
            }
        }
        ct.ThrowIfCancellationRequested();

        foreach (var chunk in changed.Chunk(Batch))
        {
            var rows = new PhotoCatalog.Row[chunk.Length];
            await Parallel.ForAsync(0, chunk.Length, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (i, token) =>
            {
                var (file, cloudOnly, _) = chunk[i];
                rows[i] = new PhotoCatalog.Row(file, cloudOnly ? null : await ReadSafeAsync(file.FullName, token));
            });
            catalog.Upsert(rows);
        }

        var removed = known.Keys.Where(p => !seen.Contains(p)).ToList();
        catalog.Delete(removed);
        return new IndexResult(changed.Count(c => c.IsNew), changed.Count(c => !c.IsNew), removed.Count, changed.Count(c => c.CloudOnly));
    }

    private async Task<PhotoMetadata> ReadSafeAsync(string path, CancellationToken ct)
    {
        try
        {
            return await reader.ReadAsync(path, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A file Windows cannot parse is still listed, dated by its write time.
            return new PhotoMetadata(null, null);
        }
    }
}
