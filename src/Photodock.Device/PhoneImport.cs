using System.Runtime.InteropServices;
using Photodock.Core.Import;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Media.Import;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Photodock.Device;

/// <summary>A phone or camera that Windows offers as a photo import source.</summary>
/// <param name="Id">Record key: manufacturer, model and device serial, so it survives a change of USB port. Falls back to the instance path without a serial.</param>
public sealed record Phone(string Id, string DisplayName, PhotoImportSourceType Type, PhotoImportSource Source);

/// <summary>One file found on a phone.</summary>
public sealed class PhoneItem(PhotoImportItem item, bool isNew)
{
    internal PhotoImportItem Raw { get; } = item;
    public ImportItemKey Key { get; } = KeyOf(item);
    public bool IsNew { get; } = isNew;
    public bool IsVideo => Raw.ContentType == PhotoImportContentType.Video;
    public IRandomAccessStreamReference? Thumbnail => Raw.Thumbnail;

    internal static ImportItemKey KeyOf(PhotoImportItem i) => new(i.Name, i.SizeInBytes, i.Date);
}

/// <summary>Subfolders inside an import folder, by the date of each file.</summary>
public enum DateFolders { None, Year, YearMonth, YearMonthDay }

/// <param name="DeleteSkipped">Delete was requested but not every copy could be verified, so nothing was deleted.</param>
/// <param name="DeleteFailed">The phone did not delete every imported item.</param>
/// <param name="Error">Why the import ended early; null when it ran to the end.</param>
public sealed record ImportOutcome(int Selected, int Imported, int Deleted, bool DeleteSkipped, bool DeleteFailed, string DestinationFolder, Exception? Error);

/// <summary>Scan result for one phone. Keep it alive until the import is done: it owns the Windows import session.</summary>
public sealed class PhoneScan : IDisposable
{
    private readonly PhotoImportSession _session;
    private readonly PhotoImportFindItemsResult _found;

    internal PhoneScan(Phone phone, PhotoImportSession session, PhotoImportFindItemsResult found, IReadOnlyList<PhoneItem> items)
    {
        Phone = phone; _session = session; _found = found; Items = items;
    }

    public Phone Phone { get; }
    public IReadOnlyList<PhoneItem> Items { get; }

    /// <summary>Copies <paramref name="selected"/> into <paramref name="destinationFolder"/> (created if missing), records them, optionally deletes them from the phone.</summary>
    /// <remarks>An import that is cancelled or fails halfway still records the complete copies, so the next one does not repeat them.</remarks>
    public async Task<ImportOutcome> ImportAsync(IReadOnlyCollection<PhoneItem> selected, string destinationFolder, DateFolders dateFolders,
        bool deleteFromPhone, ImportedRecord record, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(destinationFolder);
        // Set before anything reads DestinationFolder: the getter creates an empty dated folder in Pictures.
        _session.DestinationFolder = await Task.Run(() => StorageFolder.GetFolderFromPathAsync(destinationFolder).AsTask());
        _session.SubfolderCreationMode = dateFolders == DateFolders.None
            ? PhotoImportSubfolderCreationMode.DoNotCreateSubfolders : PhotoImportSubfolderCreationMode.CreateSubfoldersFromFileDate;
        if (dateFolders != DateFolders.None) _session.SubfolderDateFormat = dateFolders switch
        {
            DateFolders.Year => PhotoImportSubfolderDateFormat.Year,
            DateFolders.YearMonth => PhotoImportSubfolderDateFormat.YearMonth,
            _ => PhotoImportSubfolderDateFormat.YearMonthDay,
        };
        _session.AppendSessionDateToDestinationFolder = false;

        var wanted = selected.Select(s => s.Raw).ToHashSet();
        foreach (var item in _found.FoundItems) item.IsSelected = wanted.Contains(item);

        // What cannot be checked, for example because the phone is gone, does not count as copied.
        bool Copied(IEnumerable<PhotoImportItem> items)
        {
            try
            {
                return ImportVerifier.AllCopied(items.SelectMany(FilesOf).Select(f => (ImportVerifier.CopyPath(destinationFolder, f.Name), f.Size)));
            }
            catch (Exception)
            {
                return false;
            }
        }

        // An import that fails halfway has no result, only these events.
        var reported = new List<PhotoImportItem>();
        void OnImported(PhotoImportFindItemsResult sender, PhotoImportItemImportedEventArgs e)
        {
            lock (reported) reported.Add(e.ImportedItem);
            try
            {
                // At once, so that finished copies stay known when the window closes before the import ends.
                // Side files may still be incomplete here with their full size, so such items wait for the end.
                if (FilesOf(e.ImportedItem).Count() > 1) return;
                var copy = PhoneItem.KeyOf(e.ImportedItem);
                if (Copied([e.ImportedItem])) record.Add(Phone.Id, ImportSelector.MatchImported(selected.Select(s => s.Key).Where(k => k.SizeInBytes == copy.SizeInBytes), [copy]));
            }
            catch (Exception)
            {
                // The end of the import records all copies again and reports a problem.
            }
        }

        PhotoImportImportItemsResult? result = null;
        Exception? error = null;
        _found.ItemImported += OnImported;
        try
        {
            var op = _found.ImportItemsAsync();
            if (progress is not null) op.Progress = (_, p) => progress.Report(p.ImportProgress);
            result = await op.UntilEndAsync(ct);
            // Windows can answer a stopped import with a normal, partial result.
            if (ct.IsCancellationRequested) error = new OperationCanceledException(ct);
        }
        catch (Exception e)
        {
            error = e;
        }
        finally
        {
            _found.ItemImported -= OnImported;
        }

        List<PhotoImportItem> imported;
        lock (reported) imported = [.. result?.ImportedItems ?? reported];
        imported.RemoveAll(i => !Copied([i]));
        var importedKeys = ImportSelector.MatchImported(selected.Select(s => s.Key), imported.Select(PhoneItem.KeyOf));
        try
        {
            record.Add(Phone.Id, importedKeys);
        }
        catch (Exception e)
        {
            // The copies are fine, but they will show as new again.
            error ??= e;
        }

        var deleted = 0;
        var deleteSkipped = false;
        var deleteFailed = false;
        if (deleteFromPhone && importedKeys.Count > 0)
        {
            // Windows deletes everything it lists as imported, so all of that must be on disk in full and recorded.
            if (result is not { HasSucceeded: true } || error is not null || importedKeys.Count != result.ImportedItems.Count || !Copied(result.ImportedItems))
                deleteSkipped = true;
            else
            {
                try
                {
                    var deletion = await result.DeleteImportedItemsFromSourceAsync().UntilEndAsync(ct);
                    deleted = (int)deletion.TotalCount;
                    deleteFailed = !deletion.HasSucceeded || deleted < importedKeys.Count;
                }
                catch (Exception)
                {
                    deleteFailed = true;
                }
            }
        }

        return new ImportOutcome(selected.Count, importedKeys.Count, deleted, deleteSkipped, deleteFailed, destinationFolder, error);
    }

    /// <summary>An item with its side files (RAW partner, XMP, video parts): Windows copies them along and also deletes them along.</summary>
    private static IEnumerable<(string Name, ulong Size)> FilesOf(PhotoImportItem item)
    {
        yield return (item.Name, item.SizeInBytes);
        if (item.Sibling is { } sibling) yield return (sibling.Name, sibling.SizeInBytes);
        foreach (var sidecar in item.Sidecars) yield return (sidecar.Name, sidecar.SizeInBytes);
        foreach (var segment in item.VideoSegments)
        {
            yield return (segment.Name, segment.SizeInBytes);
            if (segment.Sibling is { } partner) yield return (partner.Name, partner.SizeInBytes);
            foreach (var sidecar in segment.Sidecars) yield return (sidecar.Name, sidecar.SizeInBytes);
        }
    }

    public void Dispose()
    {
        try
        {
            _session.Dispose();
        }
        catch (COMException e) when (e.HResult == Busy)
        {
            // Only when the window closes without waiting for a stopped import: the end of the process frees the session.
        }
    }

    /// <summary>HRESULT of ERROR_BUSY: Windows still ends an operation of this session.</summary>
    private const int Busy = unchecked((int)0x800700AA);
}

public static class PhoneImport
{
    /// <summary>WPD device interface class: phones and cameras in MTP/PTP mode.</summary>
    public const string WpdInterfaceSelector = "System.Devices.InterfaceClassGuid:=\"{6AC27878-A6FA-4155-BA85-F98F491D4F33}\" AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True";

    public static async Task<bool> IsSupportedAsync() => await PhotoImportManager.IsSupportedAsync();

    public static async Task<IReadOnlyList<Phone>> FindPhonesAsync()
    {
        var sources = await Task.Run(() => PhotoImportManager.FindAllSourcesAsync().AsTask());
        return sources.Select(s => new Phone(RecordId(s), s.DisplayName, s.Type, s)).ToList();
    }

    private static string RecordId(PhotoImportSource s) =>
        string.IsNullOrWhiteSpace(s.SerialNumber) ? s.Id : $"{s.Manufacturer}|{s.Model}|{s.SerialNumber}";

    /// <summary>Raises <paramref name="changed"/> when a phone or camera is attached or removed. Dispose the returned handle to stop.</summary>
    public static IDisposable WatchPhones(Action changed)
    {
        var watcher = DeviceInformation.CreateWatcher(WpdInterfaceSelector);
        var started = false;
        watcher.Added += (_, _) => { if (started) changed(); };
        watcher.Removed += (_, _) => changed();
        watcher.EnumerationCompleted += (_, _) => started = true;
        watcher.Start();
        return new WatcherHandle(watcher);
    }

    public static async Task<PhoneScan> ScanAsync(Phone phone, ImportedRecord record, IProgress<uint>? progress = null, CancellationToken ct = default)
    {
        var session = phone.Source.CreateImportSession();
        try
        {
            // SelectNew fails with E_INVALIDARG on Windows 11 26100+, so Photodock keeps its own record.
            var op = session.FindItemsAsync(PhotoImportContentTypeFilter.ImagesAndVideos, PhotoImportItemSelectionMode.SelectNone);
            if (progress is not null) op.Progress = (_, n) => progress.Report(n);
            var found = await op.UntilEndAsync(ct);
            var keys = found.FoundItems.Select(PhoneItem.KeyOf).ToList();
            var fresh = ImportSelector.SelectNew(keys, record, phone.Id).ToHashSet();
            var items = found.FoundItems.Select(i => new PhoneItem(i, fresh.Contains(PhoneItem.KeyOf(i)))).ToList();
            return new PhoneScan(phone, session, found, items);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>Cancels the operation with <paramref name="ct"/> but waits until Windows has stopped it: AsTask(ct) ends at once, and closing the session then fails with "busy".</summary>
    internal static async Task<TResult> UntilEndAsync<TResult, TProgress>(this IAsyncOperationWithProgress<TResult, TProgress> op, CancellationToken ct)
    {
        using (ct.Register(op.Cancel)) return await op.AsTask();
    }

    private sealed class WatcherHandle(DeviceWatcher watcher) : IDisposable
    {
        public void Dispose()
        {
            if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop();
        }
    }
}
