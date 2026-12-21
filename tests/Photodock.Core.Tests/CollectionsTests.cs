using Photodock.Core.Catalog;

namespace Photodock.Core.Tests;

/// <summary>Favorites and albums: what the user adds to the catalog on top of the indexed files.</summary>
public sealed class CollectionsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("photodock-test-").FullName;
    private readonly string _root;
    private readonly PhotoCatalog _catalog;
    private readonly CatalogIndexer _indexer;

    public CollectionsTests()
    {
        _root = Directory.CreateDirectory(Path.Combine(_dir, "Bilder")).FullName;
        _catalog = new PhotoCatalog(Path.Combine(_dir, "catalog.db"));
        _indexer = new CatalogIndexer(_catalog, new NoMetadata());
    }

    private string Write(string name, int bytes = 10)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private Task Index() => _indexer.IndexAsync(_root, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Favorites_can_be_set_listed_and_cleared()
    {
        var a = Write("a.jpg");
        Write("b.jpg");
        await Index();

        _catalog.SetFavorite([a], true);
        _catalog.SetFavorite([a.ToUpperInvariant()], true);

        Assert.True(_catalog.IsFavorite(a));
        Assert.Equal(["a.jpg"], _catalog.Query(favorites: true).Select(i => i.Name));
        Assert.Equal(["a.jpg"], _catalog.Query().Where(i => i.IsFavorite).Select(i => i.Name));

        _catalog.SetFavorite([a], false);
        Assert.False(_catalog.IsFavorite(a));
        Assert.Empty(_catalog.Query(favorites: true));
    }

    [Fact]
    public async Task Favorites_and_albums_survive_a_changed_file_and_a_folder_that_was_away()
    {
        var a = Write("a.jpg");
        await Index();
        _catalog.SetFavorite([a], true);
        var album = _catalog.CreateAlbum("Urlaub")!;
        _catalog.AddToAlbum(album.Id, [a]);

        Write("a.jpg", bytes: 20);
        await Index();
        Directory.Move(_root, _root + "-away");
        await Index();
        Assert.Empty(_catalog.Query(favorites: true));
        Assert.Equal(0, Assert.Single(_catalog.Albums).Count);
        Directory.Move(_root + "-away", _root);
        await Index();

        Assert.Equal(["a.jpg"], _catalog.Query(favorites: true).Select(i => i.Name));
        Assert.Equal(["a.jpg"], _catalog.Query(album: album.Id).Select(i => i.Name));
    }

    [Fact]
    public async Task Albums_hold_photos_without_duplicates_and_deleting_one_keeps_the_photos()
    {
        var a = Write("a.jpg");
        var b = Write("b.jpg");
        await Index();

        var trip = _catalog.CreateAlbum("  Urlaub ")!;
        var home = _catalog.CreateAlbum("Ärger")!;
        _catalog.AddToAlbum(trip.Id, [a, b]);
        _catalog.AddToAlbum(trip.Id, [a]);
        _catalog.AddToAlbum(home.Id, [b]);
        _catalog.RemoveFromAlbum(trip.Id, [b]);

        Assert.Equal([("Ärger", 1), ("Urlaub", 1)], _catalog.Albums.Select(x => (x.Name, x.Count)));
        Assert.Equal(["a.jpg"], _catalog.Query(album: trip.Id).Select(i => i.Name));

        _catalog.DeleteAlbum(trip.Id);
        Assert.Equal(["Ärger"], _catalog.Albums.Select(x => x.Name));
        Assert.Equal(2, _catalog.Query().Count);
    }

    [Fact]
    public void Album_names_are_unique_ignoring_case_and_never_empty()
    {
        var first = _catalog.CreateAlbum("Ärger")!;
        var second = _catalog.CreateAlbum("Urlaub")!;

        Assert.Null(_catalog.CreateAlbum("äRGER"));
        Assert.Null(_catalog.CreateAlbum("   "));
        Assert.False(_catalog.RenameAlbum(second.Id, "ärger"));
        Assert.True(_catalog.RenameAlbum(first.Id, "ÄRGER"));
        Assert.Equal(["ÄRGER", "Urlaub"], _catalog.Albums.Select(x => x.Name));
    }

    [Fact]
    public async Task A_renamed_file_keeps_its_favorite_and_albums()
    {
        var a = Write("a.jpg");
        await Index();
        _catalog.SetFavorite([a], true);
        var album = _catalog.CreateAlbum("Urlaub")!;
        _catalog.AddToAlbum(album.Id, [a]);
        var renamed = Path.Combine(_root, "Strand.jpg");
        File.Move(a, renamed);

        _catalog.FileRenamed(a, renamed);

        Assert.Equal([("Strand.jpg", renamed, true)], _catalog.Query(album: album.Id).Select(i => (i.Name, i.Path, i.IsFavorite)));
        var again = await _indexer.IndexAsync(_root, TestContext.Current.CancellationToken);
        Assert.Equal((0, 0, 0), (again.Added, again.Updated, again.Removed));
    }

    [Fact]
    public async Task Every_change_raises_the_revision_and_only_user_edits_raise_Edited()
    {
        var edits = 0;
        _catalog.Edited += () => edits++;
        var a = Write("a.jpg");
        var start = _catalog.Revision;
        await Index();
        var indexed = _catalog.Revision;
        await Index();

        Assert.NotEqual(start, indexed);
        Assert.Equal(indexed, _catalog.Revision);
        Assert.Equal(0, edits);

        _catalog.SetFavorite([a], true);
        _catalog.FilesDeleted([a]);
        Assert.Equal(2, edits);
        Assert.Empty(_catalog.Query());
    }

    public void Dispose()
    {
        _catalog.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private sealed class NoMetadata : IMetadataReader
    {
        public Task<PhotoMetadata> ReadAsync(string path, CancellationToken ct) => Task.FromResult(new PhotoMetadata(null, null));
    }
}
