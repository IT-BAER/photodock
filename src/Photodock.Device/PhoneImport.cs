using Photodock.Core.Import;
using Windows.Devices.Enumeration;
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
public sealed record ImportOutcome(int Imported, int Deleted, bool DeleteSkipped, string DestinationFolder);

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
    public async Task<ImportOutcome> ImportAsync(IReadOnlyCollection<PhoneItem> selected, string destinationFolder, DateFolders dateFolders,
        bool deleteFromPhone, ImportedRecord record, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(destinationFolder);
        // Set before anything reads DestinationFolder: the getter creates an empty dated folder in Pictures.
        _session.DestinationFolder = await StorageFolder.GetFolderFromPathAsync(destinationFolder);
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

        var op = _found.ImportItemsAsync();
        if (progress is not null) op.Progress = (_, p) => progress.Report(p.ImportProgress);
        var result = await op.AsTask(ct);

        var importedKeys = ImportSelector.MatchImported(selected.Select(s => s.Key), result.ImportedItems.Select(PhoneItem.KeyOf));
        record.Add(Phone.Id, importedKeys);

        var deleted = 0;
        var deleteSkipped = false;
        if (deleteFromPhone && importedKeys.Count > 0)
        {
            // Delete nothing unless every copy is on disk in full.
            var copies = result.ImportedItems.SelectMany(FilesOf).Select(f => (ImportVerifier.CopyPath(destinationFolder, f.Name), f.Size));
            if (ImportVerifier.AllCopied(copies))
                deleted = (int)(await result.DeleteImportedItemsFromSourceAsync().AsTask(ct)).TotalCount;
            else
                deleteSkipped = true;
        }

        return new ImportOutcome(importedKeys.Count, deleted, deleteSkipped, destinationFolder);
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
    public void Dispose() => _session.Dispose();
}

public static class PhoneImport
{
    /// <summary>WPD device interface class: phones and cameras in MTP/PTP mode.</summary>
    public const string WpdInterfaceSelector = "System.Devices.InterfaceClassGuid:=\"{6AC27878-A6FA-4155-BA85-F98F491D4F33}\" AND System.Devices.InterfaceEnabled:=System.StructuredQueryType.Boolean#True";

    public static async Task<bool> IsSupportedAsync() => await PhotoImportManager.IsSupportedAsync();

    public static async Task<IReadOnlyList<Phone>> FindPhonesAsync()
    {
        var sources = await PhotoImportManager.FindAllSourcesAsync();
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
            var found = await op.AsTask(ct);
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

    private sealed class WatcherHandle(DeviceWatcher watcher) : IDisposable
    {
        public void Dispose()
        {
            if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop();
        }
    }
}
