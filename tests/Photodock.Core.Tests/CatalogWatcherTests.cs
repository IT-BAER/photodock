using System.Security.AccessControl;
using System.Security.Principal;
using Photodock.Core.Catalog;

namespace Photodock.Core.Tests;

public sealed class CatalogWatcherTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private readonly string _dir = Directory.CreateTempSubdirectory("photodock-test-").FullName;
    private readonly PhotoCatalog _catalog;
    private readonly GatedReader _reader = new();
    private readonly CatalogWatcher _watcher;

    public CatalogWatcherTests()
    {
        _catalog = new PhotoCatalog(Path.Combine(_dir, "catalog.db"));
        _watcher = new CatalogWatcher(_catalog, new CatalogIndexer(_catalog, _reader), rootCheck: TimeSpan.FromMilliseconds(100));
    }

    private string Folder(string name, params string[] files)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;
        foreach (var file in files) File.WriteAllBytes(Path.Combine(folder, file), new byte[10]);
        return folder;
    }

    private static async Task Until(Func<bool> condition)
    {
        var end = DateTime.UtcNow + Limit;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < end, "timed out");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task A_folder_that_may_not_be_listed_does_not_stop_the_others()
    {
        var locked = Folder("locked");
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var acl = new DirectoryInfo(locked).GetAccessControl();
        acl.AddAccessRule(deny);
        new DirectoryInfo(locked).SetAccessControl(acl);
        try
        {
            _catalog.AddRoot(locked);
            _catalog.AddRoot(Folder("open", "a.jpg"));

            _watcher.Sync();

            await Until(() => _catalog.Query().Count == 1);
        }
        finally
        {
            acl.RemoveAccessRule(deny);
            new DirectoryInfo(locked).SetAccessControl(acl);
        }
    }

    [Fact]
    public async Task A_folder_removed_while_it_is_indexed_leaves_no_photos()
    {
        var root = Folder("big", "a.jpg", "b.jpg");
        _reader.Hold();
        _catalog.AddRoot(root);
        _watcher.Sync();
        await Until(() => _reader.Waiting > 0);

        _catalog.RemoveRoot(root);
        _watcher.Sync();
        _reader.Release();
        await Until(() => !_watcher.IsIndexing);

        Assert.Empty(_catalog.Query());
    }

    [Fact]
    public async Task A_drive_that_comes_back_is_indexed_and_watched_again()
    {
        var root = Path.Combine(_dir, "usb");
        _catalog.AddRoot(root);
        _watcher.Sync();
        await Until(() => !_watcher.IsIndexing);

        Folder("usb", "a.jpg");
        await Until(() => _catalog.Query().Count == 1);
        Folder("usb", "b.jpg");
        await Until(() => _catalog.Query().Count == 2);
        Directory.Delete(root, recursive: true);
        await Until(() => _catalog.Query().Count == 0);
        Folder("usb", "c.jpg");
        await Until(() => _catalog.Query().Count == 1);
    }

    public void Dispose()
    {
        _reader.Release();
        _watcher.Dispose();
        _catalog.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private sealed class GatedReader : IMetadataReader
    {
        private TaskCompletionSource? _gate;
        private int _waiting;
        public int Waiting => Volatile.Read(ref _waiting);

        public void Hold() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Release() => _gate?.TrySetResult();

        public async Task<PhotoMetadata> ReadAsync(string path, CancellationToken ct)
        {
            if (_gate is { } gate)
            {
                Interlocked.Increment(ref _waiting);
                await gate.Task;
            }
            return new PhotoMetadata(null, null);
        }
    }
}