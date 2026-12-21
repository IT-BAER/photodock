using System.Globalization;
using Photodock.Core.Catalog;

namespace Photodock.Core.Tests;

public sealed class CatalogTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("photodock-test-").FullName;
    private readonly string _root;
    private readonly FakeReader _reader = new();
    private readonly PhotoCatalog _catalog;
    private readonly CatalogIndexer _indexer;

    public CatalogTests()
    {
        _root = Directory.CreateDirectory(Path.Combine(_dir, "Bilder")).FullName;
        _catalog = new PhotoCatalog(Path.Combine(_dir, "catalog.db"));
        _indexer = new CatalogIndexer(_catalog, _reader);
    }

    private string Write(string relative, int bytes = 10)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    [Fact]
    public async Task Indexes_media_files_and_reads_metadata_only_for_new_or_changed_files()
    {
        var jpg = Write(@"Urlaub\a.jpg");
        Write(@"Urlaub\b.mp4");
        Write(@"Urlaub\notes.txt");
        _reader.Set(jpg, new DateTime(2026, 7, 14, 10, 0, 0), "SM-A566B");

        var first = await _indexer.IndexAsync(_root, TestContext.Current.CancellationToken);
        var second = await _indexer.IndexAsync(_root, TestContext.Current.CancellationToken);
        Write(@"Urlaub\a.jpg", bytes: 20);
        File.Delete(Path.Combine(_root, @"Urlaub\b.mp4"));
        var third = await _indexer.IndexAsync(_root, TestContext.Current.CancellationToken);

        Assert.Equal((2, 0, 0), (first.Added, first.Updated, first.Removed));
        Assert.Equal((0, 0, 0), (second.Added, second.Updated, second.Removed));
        Assert.Equal((0, 1, 1), (third.Added, third.Updated, third.Removed));
        Assert.Equal(3, _reader.Reads);
        var item = Assert.Single(_catalog.Query());
        Assert.Equal(("a.jpg", "SM-A566B", new DateTime(2026, 7, 14, 10, 0, 0), 20L), (item.Name, item.Camera, item.Taken, item.Size));
    }

    [Fact]
    public async Task Query_filters_by_term_date_and_folder_newest_first()
    {
        var a = Write(@"Urlaub\a.jpg");
        var b = Write(@"Arbeit\b.png");
        var c = Write(@"Arbeit\c.heic");
        _reader.Set(a, new DateTime(2026, 7, 14), "SM-A566B");
        _reader.Set(b, new DateTime(2026, 12, 2), null);
        _reader.Set(c, new DateTime(2025, 12, 24), null);
        await _indexer.IndexAsync(_root, TestContext.Current.CancellationToken);
        var de = new CultureInfo("de-DE");

        Assert.Equal(["b.png", "a.jpg", "c.heic"], _catalog.Query().Select(i => i.Name));
        Assert.Equal(["a.jpg"], _catalog.Query(SearchParser.Parse("urlaub", de)).Select(i => i.Name));
        Assert.Equal(["a.jpg"], _catalog.Query(SearchParser.Parse("a566", de)).Select(i => i.Name));
        Assert.Equal(["b.png"], _catalog.Query(SearchParser.Parse("Dezember 2026", de)).Select(i => i.Name));
        Assert.Equal(["b.png", "c.heic"], _catalog.Query(SearchParser.Parse("Dezember", de)).Select(i => i.Name));
        Assert.Equal(["b.png", "c.heic"], _catalog.Query(folder: Path.Combine(_root, "Arbeit")).Select(i => i.Name));
    }

    [Fact]
    public async Task Cloud_only_files_are_indexed_without_reading_them()
    {
        var path = Write("cloud.jpg");
        _reader.Set(path, new DateTime(2020, 1, 1), "X");
        var indexer = new CatalogIndexer(_catalog, _reader, isCloudOnly: _ => true);

        var result = await indexer.IndexAsync(_root, TestContext.Current.CancellationToken);

        Assert.Equal((1, 1, 0), (result.Added, result.CloudOnly, _reader.Reads));
        Assert.Null(Assert.Single(_catalog.Query()).Camera);
    }

    [Fact]
    public void Cloud_only_attribute_bits_as_measured_on_OneDrive()
    {
        Assert.True(MediaFiles.IsCloudOnly((FileAttributes)0x401620)); // seen by PowerShell 7
        Assert.True(MediaFiles.IsCloudOnly((FileAttributes)0x400020)); // same file seen by a .NET app
        Assert.False(MediaFiles.IsCloudOnly((FileAttributes)0x420));
    }

    [Fact]
    public async Task Default_roots_are_added_once_and_removing_a_root_drops_its_items()
    {
        Write("a.jpg");
        Assert.True(_catalog.EnsureDefaultRoots([_root]));
        await _indexer.IndexAsync(_root, TestContext.Current.CancellationToken);

        Assert.False(_catalog.AddRoot(Path.Combine(_root, "Sub")));
        _catalog.RemoveRoot(_root);

        Assert.False(_catalog.EnsureDefaultRoots([_root]));
        Assert.Empty(_catalog.Roots);
        Assert.Empty(_catalog.Query());
    }

    [Fact]
    public void An_empty_default_root_is_left_out()
    {
        Assert.True(_catalog.EnsureDefaultRoots([""]));

        Assert.Empty(_catalog.Roots);
    }

    public void Dispose()
    {
        _catalog.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private sealed class FakeReader : IMetadataReader
    {
        private readonly Dictionary<string, PhotoMetadata> _data = new(StringComparer.OrdinalIgnoreCase);
        private int _reads;
        public int Reads => _reads;

        public void Set(string path, DateTime taken, string? camera) => _data[path] = new PhotoMetadata(taken, camera);

        public Task<PhotoMetadata> ReadAsync(string path, CancellationToken ct)
        {
            Interlocked.Increment(ref _reads);
            return Task.FromResult(_data.GetValueOrDefault(path, new PhotoMetadata(null, null)));
        }
    }
}
