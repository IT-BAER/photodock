using System.Collections.Concurrent;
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
public sealed record Phone(string Id, string DisplayName, PhotoImportSourceType Type, PhotoImportSource Source)
{
    /// <summary>The Windows device id, as in <see cref="PhoneImport.WatchPhones"/>; it changes with the USB port.</summary>
    public string DeviceId => Source.Id;

    public PhoneMaker Maker =>
        Source.Manufacturer.Contains("Samsung", StringComparison.OrdinalIgnoreCase) ? PhoneMaker.Samsung
        : Source.Manufacturer.Contains("Apple", StringComparison.OrdinalIgnoreCase) ? PhoneMaker.Apple
        : PhoneMaker.Other;
}

/// <summary>Makers whose phones name the setting for JPEG photos differently.</summary>
public enum PhoneMaker { Other, Samsung, Apple }

/// <summary>One photo or video found on a phone.</summary>
public abstract class PhoneItem(ImportItemKey key, bool isNew, bool isVideo)
{
    public ImportItemKey Key { get; } = key;
    public bool IsNew { get; } = isNew;
    public bool IsVideo { get; } = isVideo;

    /// <summary>Null where the phone has no small picture.</summary>
    public abstract Task<IRandomAccessStream?> OpenThumbnailAsync();
}

/// <summary>Subfolders inside an import folder, by the date of each file.</summary>
public enum DateFolders { None, Year, YearMonth, YearMonthDay }

/// <param name="DeleteSkipped">Delete was requested but not every copy could be verified, so nothing was deleted.</param>
/// <param name="DeleteFailed">The phone did not delete every imported item.</param>
/// <param name="Error">Why the import ended early; null when it ran to the end. <see cref="DriveNotFoundException"/>: the target was not reachable.</param>
/// <param name="OpenNotes">Numbers of the import in the record when it may have left incomplete copies that can be removed now.</param>
public sealed record ImportOutcome(int Selected, int Imported, int Deleted, bool DeleteSkipped, bool DeleteFailed, string DestinationFolder, Exception? Error, IReadOnlyList<long> OpenNotes)
{
    /// <summary>Paths of the complete copies.</summary>
    public IReadOnlyList<string> Copies { get; init; } = [];

    /// <summary>Photos that were not imported because the end of a file is missing: the phone cut it while converting, or it is damaged on the phone.</summary>
    public IReadOnlyList<ImportItemKey> Cut { get; init; } = [];
}

/// <summary>Scan result for one phone. Keep it alive until the import is done.</summary>
public abstract class PhoneScan(Phone phone, IReadOnlyList<PhoneItem> items, int unreadable = 0) : IDisposable
{
    public Phone Phone { get; } = phone;
    public IReadOnlyList<PhoneItem> Items { get; } = items;

    /// <summary>Files and folders that the phone listed but could not read; they are missing in <see cref="Items"/>.</summary>
    public int Unreadable { get; } = unreadable;

    /// <summary>Copies <paramref name="selected"/> into <paramref name="destinationFolder"/> (created if missing), records them, optionally deletes them from the phone.</summary>
    /// <remarks>An import that is cancelled or fails halfway still records the complete copies, so the next one does not repeat them.</remarks>
    /// <param name="acceptCut">Imports files without their end too, see <see cref="ImportOutcome.Cut"/>.</param>
    public abstract Task<ImportOutcome> ImportAsync(IReadOnlyCollection<PhoneItem> selected, string destinationFolder, DateFolders dateFolders,
        bool deleteFromPhone, ImportedRecord record, IProgress<double>? progress = null, CancellationToken ct = default, bool acceptCut = false);

    public abstract void Dispose();

    private protected static long? NoteStart(ImportedRecord record, string folder, IEnumerable<ImportItemKey> files)
    {
        try
        {
            return record.BeginImport(folder, files.Select(f => (f.Name, f.SizeInBytes)));
        }
        catch (Exception)
        {
            // The import still works; only a broken copy after a crash would stay unnoticed.
            return null;
        }
    }

    /// <returns>The note when it stays open, because a copy may be incomplete.</returns>
    private protected static long? TryEnd(ImportedRecord record, long? note, bool complete)
    {
        if (note is not { } id || !complete) return note;
        try
        {
            record.EndImport(id);
        }
        catch (Exception)
        {
            // The next start looks for broken copies and finds none.
        }
        return null;
    }
}

/// <summary>A scan by the photo import of Windows; it owns the import session.</summary>
internal sealed class WindowsScan : PhoneScan
{
    private sealed class Item(PhotoImportItem raw, IReadOnlyList<ImportItemKey> parts, bool isNew) : PhoneItem(parts[0], isNew, raw.ContentType == PhotoImportContentType.Video)
    {
        public PhotoImportItem Raw { get; } = raw;
        public IReadOnlyList<ImportItemKey> Parts { get; } = parts;

        public override async Task<IRandomAccessStream?> OpenThumbnailAsync() => Raw.Thumbnail is { } thumbnail ? await thumbnail.OpenReadAsync() : null;
    }

    private readonly PhotoImportSession _session;
    private readonly PhotoImportFindItemsResult _found;

    /// <summary>An import that Windows did not end after a stop.</summary>
    private Task? _abandoned;

    private WindowsScan(Phone phone, PhotoImportSession session, PhotoImportFindItemsResult found, IReadOnlyList<PhoneItem> items) : base(phone, items)
    {
        _session = session; _found = found;
    }

    private static ImportItemKey KeyOf(PhotoImportItem i) => new(i.Name, i.SizeInBytes, i.Date);

    /// <remarks>A cancelled scan returns at once: Windows may never end the operation, see <see cref="FolderScan"/>.</remarks>
    public static async Task<PhoneScan> OpenAsync(Phone phone, ImportedRecord record, CancellationToken ct)
    {
        var session = phone.Source.CreateImportSession();
        Task<PhotoImportFindItemsResult>? scan = null;
        try
        {
            // SelectNew fails with E_INVALIDARG on Windows 11 26100+, so Photodock keeps its own record.
            var op = session.FindItemsAsync(PhotoImportContentTypeFilter.ImagesAndVideos, PhotoImportItemSelectionMode.SelectNone);
            scan = op.AsTask();
            PhotoImportFindItemsResult found;
            using (ct.Register(op.Cancel)) found = await scan.WaitAsync(ct);
            var items = await Task.Run(() => found.FoundItems.Select(i =>
            {
                var parts = FilesOf(i).ToList();
                return (PhoneItem)new Item(i, parts, ImportSelector.IsNew(parts, record, phone.Id));
            }).ToList());
            return new WindowsScan(phone, session, found, items);
        }
        catch
        {
            // Closing the session while Windows still scans fails with "busy".
            _ = (scan ?? Task.CompletedTask).ContinueWith(_ => session.Dispose(), TaskScheduler.Default);
            throw;
        }
    }

    public override async Task<ImportOutcome> ImportAsync(IReadOnlyCollection<PhoneItem> selected, string destinationFolder, DateFolders dateFolders,
        bool deleteFromPhone, ImportedRecord record, IProgress<double>? progress = null, CancellationToken ct = default, bool acceptCut = false)
    {
        var (outcome, missing) = await ImportWithWindowsAsync(selected, destinationFolder, dateFolders, deleteFromPhone, record, progress, ct, acceptCut);
        // Windows ends the whole import at a file that is smaller than listed, see ConvertedCopy.
        return missing.Count == 0 ? outcome : await ImportRestAsync(outcome, missing, dateFolders, deleteFromPhone, record, progress, ct, acceptCut);
    }

    /// <summary>Copies file by file what the import of Windows left out.</summary>
    private async Task<ImportOutcome> ImportRestAsync(ImportOutcome first, IReadOnlyCollection<ImportItemKey> missing, DateFolders dateFolders,
        bool deleteFromPhone, ImportedRecord record, IProgress<double>? progress, CancellationToken ct, bool acceptCut)
    {
        ImportOutcome rest;
        var delete = false;
        try
        {
            // A phone that does not answer must not hold the page.
            if (!await FolderScan.IsConnectedAsync(Phone).WaitAsync(ct)) return first;
            var names = missing.Select(k => k.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            using var scan = await Task.Run(async () => await FolderScan.OpenAsync(Phone, await FolderScan.ListAsync(Phone, ct), record, null, ct, names), ct).WaitAsync(ct);
            // The phone can hold the same file in two folders.
            var wanted = missing.CountBy(k => k).ToDictionary();
            var found = scan.Items.Where(i => wanted.ContainsKey(i.Key)).ToList();
            var items = found.GroupBy(i => i.Key).SelectMany(g => g.Take(wanted[g.Key])).ToList();
            // Deleting is all or nothing, as in an import by Windows alone, and only when it is clear which files were selected.
            delete = deleteFromPhone && items.Count == first.Selected && found.Count == items.Count;
            var share = (double)missing.Count / first.Selected;
            var part = new Progress<double>(p => progress?.Report(1 - share + share * p));
            rest = await scan.ImportAsync(items, first.DestinationFolder, dateFolders, delete, record, part, ct, acceptCut);
        }
        catch (Exception e)
        {
            return first with { Error = e };
        }
        return rest with
        {
            Selected = first.Selected,
            Imported = first.Imported + rest.Imported,
            DeleteSkipped = rest.DeleteSkipped || (deleteFromPhone && !delete),
            OpenNotes = [.. first.OpenNotes, .. rest.OpenNotes],
            Copies = [.. first.Copies, .. rest.Copies],
        };
    }

    /// <returns>The result, and the photos to copy in another way, because Windows ended the import without a reason.</returns>
    private async Task<(ImportOutcome Outcome, IReadOnlyCollection<ImportItemKey> Missing)> ImportWithWindowsAsync(IReadOnlyCollection<PhoneItem> selected, string destinationFolder,
        DateFolders dateFolders, bool deleteFromPhone, ImportedRecord record, IProgress<double>? progress, CancellationToken ct, bool acceptCut)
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

        var wanted = selected.Select(s => ((Item)s).Raw).ToHashSet();
        foreach (var item in _found.FoundItems) item.IsSelected = wanted.Contains(item);

        var parts = selected.Cast<Item>().ToLookup(i => i.Key, i => i.Parts);
        var note = await Task.Run(() => NoteStart(record, destinationFolder, selected.SelectMany(i => ((Item)i).Parts)));

        // A photo that comes back with fewer files than the phone listed is not complete.
        var listed = selected.Cast<Item>().ToLookup(i => (i.Key.SizeInBytes, i.Key.Date.UtcTicks), i => i.Parts);
        bool HasAllFiles(PhotoImportItem item)
        {
            var same = listed[(item.SizeInBytes, item.Date.UtcTicks)].ToList();
            // Only a renamed copy has no equal name; it must then have as many files as any photo that it may be.
            var named = same.Where(p => p[0].Name.Equals(Path.GetFileName(item.Name), StringComparison.OrdinalIgnoreCase)).ToList();
            return FilesOf(item).Count() >= (named.Count > 0 ? named : same).Select(p => p.Count).DefaultIfEmpty(1).Max();
        }

        // What cannot be checked, for example because the phone is gone, does not count as copied.
        bool Copied(IReadOnlyCollection<PhotoImportItem> items)
        {
            try
            {
                return items.All(HasAllFiles) && ImportVerifier.AllCopied(items.SelectMany(FilesOf).Select(f => (ImportVerifier.CopyPath(destinationFolder, f.Name), f.SizeInBytes)));
            }
            catch (Exception)
            {
                return false;
            }
        }

        var flushes = new CopyFlushes(acceptCut);
        // A stopped import deletes nothing, so it need not wait for files that another program has open.
        bool All(IReadOnlyCollection<PhotoImportItem> items, Func<string, int, bool> check)
        {
            try
            {
                return Copied(items) && items.SelectMany(FilesOf).All(f => check(ImportVerifier.CopyPath(destinationFolder, f.Name), ct.IsCancellationRequested ? 1 : 10));
            }
            catch (Exception)
            {
                return false;
            }
        }
        // Copied, and also safe from a power loss.
        bool Safe(IReadOnlyCollection<PhotoImportItem> items) => All(items, flushes.Flush);

        // Windows reports a copy long after it is complete, for example only after a long video.
        // All selected photos, also known ones: otherwise the copy of one photo could count for another with the same size and date.
        var photos = selected.Select(s => ((Item)s).Parts).ToList();
        var early = new HashSet<ImportItemKey>();
        var seen = new HashSet<ImportItemKey>();
        IReadOnlyList<IReadOnlyList<ImportItemKey>> FinishedOnDisk()
        {
            try
            {
                var wantedFiles = photos.SelectMany(p => p).Select(f => (f.SizeInBytes, f.Date.UtcTicks)).ToHashSet();
                var copies = new List<ImportItemKey>();
                foreach (var f in new DirectoryInfo(destinationFolder).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    var copy = new ImportItemKey(f.FullName, (ulong)f.Length, f.LastWriteTimeUtc);
                    if (!wantedFiles.Contains((copy.SizeInBytes, copy.Date.UtcTicks))) continue;
                    // In use by another program: looked at again in the next round.
                    if (flushes.Flush(f.FullName, 1)) copies.Add(copy);
                }
                return ImportSelector.Finished(photos, copies);
            }
            catch (Exception)
            {
                return [];
            }
        }

        // The copies that Windows reported, and complete ones that it never reported.
        IReadOnlyList<string> CopiesOf(IEnumerable<PhotoImportItem> reportedItems, HashSet<(ulong, long)> recorded)
        {
            bool IsRecorded(string path)
            {
                try
                {
                    var file = new FileInfo(path);
                    return recorded.Contains(((ulong)file.Length, file.LastWriteTimeUtc.Ticks));
                }
                catch (Exception)
                {
                    return false;
                }
            }
            return [.. reportedItems.SelectMany(FilesOf).Select(f => ImportVerifier.CopyPath(destinationFolder, f.Name))
                .Union(flushes.Flushed.Where(IsRecorded), StringComparer.OrdinalIgnoreCase)];
        }

        // After a stop Windows itself may remove the folder, so then only a missing volume counts.
        var volume = await Task.Run(() => new TargetVolume(destinationFolder));
        var existed = false;
        bool TargetGone()
        {
            if (!Directory.Exists(destinationFolder)) return volume.IsGone || (existed && !ct.IsCancellationRequested);
            existed = true;
            return false;
        }
        // Once the target was gone, a copy with its full size can still miss data, so only copies flushed before count.
        var targetLost = false;

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task RecordFinishedAsync(CancellationToken ended)
        {
            while (!ended.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ended).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                // The last round runs after the import, when Windows may have removed an empty folder.
                if (!ended.IsCancellationRequested && TargetGone())
                {
                    targetLost = true;
                    _ = stop.CancelAsync();
                    return;
                }
                var finished = FinishedOnDisk();
                try
                {
                    var files = finished.SelectMany(p => p).Where(f => seen.Add(f) && !record.Contains(Phone.Id, f)).ToList();
                    record.Add(Phone.Id, files);
                    early.UnionWith(files);
                }
                catch (Exception)
                {
                    // The end of the import records all copies again and reports a problem.
                }
            }
        }

        // An import that fails halfway has no result, only these events.
        var reported = new List<PhotoImportItem>();
        var recordedByEvent = new List<ImportItemKey>();
        var counted = false;
        void OnImported(PhotoImportFindItemsResult sender, PhotoImportItemImportedEventArgs e)
        {
            lock (reported) reported.Add(e.ImportedItem);
            try
            {
                // At once, so that finished copies stay known when the window closes before the import ends.
                // Side files may still be incomplete here with their full size, so such items wait for the end.
                if (FilesOf(e.ImportedItem).Count() > 1) return;
                var copy = KeyOf(e.ImportedItem);
                if (!Safe([e.ImportedItem])) return;
                lock (reported)
                {
                    if (counted) return;
                    var files = ImportSelector.MatchImported(selected.Select(s => s.Key).Where(k => k.SizeInBytes == copy.SizeInBytes), [copy]).Where(k => !record.Contains(Phone.Id, k)).ToList();
                    record.Add(Phone.Id, files);
                    recordedByEvent.AddRange(files);
                }
            }
            catch (Exception)
            {
                // The end of the import records all copies again and reports a problem.
            }
        }

        PhotoImportImportItemsResult? result = null;
        Exception? error = null;
        _found.ItemImported += OnImported;
        using var ended = new CancellationTokenSource();
        var recording = Task.Run(() => RecordFinishedAsync(ended.Token));
        try
        {
            var op = _found.ImportItemsAsync();
            var lastSign = Environment.TickCount64;
            op.Progress = (_, p) =>
            {
                Volatile.Write(ref lastSign, Environment.TickCount64);
                if (_abandoned is null) progress?.Report(p.ImportProgress);
            };
            var running = op.UntilEndAsync(stop.Token);
            while (await Task.WhenAny(running, Task.Delay(1000)) != running)
            {
                if (!stop.IsCancellationRequested) Volatile.Write(ref lastSign, Environment.TickCount64);
                else if (Environment.TickCount64 - Volatile.Read(ref lastSign) > StopPatienceMs) break;
            }
            if (running.IsCompleted) result = await running;
            // Windows never ends an import when the phone does not answer.
            else _abandoned = running;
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
            ended.Cancel();
            await recording;
        }
        // Windows may also remove a folder without finished copies when the import fails for another reason.
        existed &= seen.Count > 0;
        targetLost |= await Task.Run(TargetGone);
        if (targetLost) error = new DriveNotFoundException();

        List<PhotoImportItem> imported;
        lock (reported)
        {
            counted = true;
            imported = [.. result?.ImportedItems ?? reported];
        }
        // With the copies of an import that Windows ended.
        List<PhotoImportItem> written;
        lock (reported) written = [.. imported.Union(reported)];
        // Windows may still write the side files of these.
        if (_abandoned is not null) imported.RemoveAll(i => FilesOf(i).Count() > 1);
        if (targetLost) imported.Clear();
        // A copy whose flush failed may be lost with its drive, so it does not count and is offered again.
        // Where no flush is possible at all the copies count, but then nothing is deleted from the phone.
        var copies = written.SelectMany(FilesOf).Select(f => ImportVerifier.CopyPath(destinationFolder, f.Name)).ToList();
        await Task.Run(() => imported.RemoveAll(i => !All([i], flushes.Counts)));
        var cutCopies = flushes.Cut.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cut = ImportSelector.MatchImported(selected.Select(s => s.Key),
            written.Where(i => FilesOf(i).Any(f => cutCopies.Contains(ImportVerifier.CopyPath(destinationFolder, f.Name)))).Select(KeyOf));
        // Only copies of this import: the folder may hold older files.
        await Task.Run(() => DeleteCut(flushes.Cut.Intersect(copies, StringComparer.OrdinalIgnoreCase)));
        var matched = ImportSelector.MatchImported(selected.Select(s => s.Key), imported.Select(KeyOf));
        var finished = targetLost ? [] : await Task.Run(FinishedOnDisk);
        // The target can also disappear while the copies are checked.
        if (!targetLost && await Task.Run(TargetGone))
        {
            targetLost = true;
            error = new DriveNotFoundException();
            matched = [];
        }
        if (targetLost) finished = photos.Where(p => p.All(seen.Contains)).ToList();
        List<ImportItemKey> importedKeys = [.. matched, .. finished.Select(p => p[0]).Except(matched)];
        try
        {
            // Windows may have removed a copy that was already recorded, or its drive was gone.
            record.Remove(Phone.Id, early.Union(recordedByEvent).Except(importedKeys.SelectMany(k => parts[k]).SelectMany(p => p)));
            // With all parts, so that a RAW file or video added later is noticed.
            record.Add(Phone.Id, importedKeys.SelectMany(k => parts[k]).SelectMany(p => p));
        }
        catch (Exception e)
        {
            // The copies are fine, but they will show as new again.
            error ??= e;
        }

        note = TryEnd(record, note, result is { HasSucceeded: true } && error is null && importedKeys.Count == selected.Count);

        var deleted = 0;
        var deleteSkipped = false;
        var deleteFailed = false;
        if (deleteFromPhone)
        {
            // Windows deletes everything it lists as imported, so all of that must be on disk in full and recorded.
            if (importedKeys.Count == 0 || result is not { HasSucceeded: true } || error is not null || importedKeys.Count != result.ImportedItems.Count || !Safe(result.ImportedItems))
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

        // Windows may still have an incomplete copy open after an abandoned import; the next start offers to remove it.
        var outcome = new ImportOutcome(selected.Count, importedKeys.Count, deleted, deleteSkipped, deleteFailed, destinationFolder, error, _abandoned is null && note is { } open ? [open] : [])
        {
            Copies = targetLost ? [] : await Task.Run(() => CopiesOf(imported, importedKeys.SelectMany(k => parts[k]).SelectMany(p => p).Select(f => (f.SizeInBytes, f.Date.UtcTicks)).ToHashSet())),
            Cut = targetLost ? [] : [.. cut.Except(importedKeys)],
        };
        var isEndedByWindows = result is { HasSucceeded: false } && error is null && _abandoned is null;
        return (outcome, isEndedByWindows ? [.. selected.Select(s => s.Key).Where(k => !importedKeys.Contains(k))] : []);
    }

    /// <summary>A cut copy looks like a photo, but the photo is offered again.</summary>
    private static void DeleteCut(IEnumerable<string> copies)
    {
        foreach (var copy in copies)
        {
            try
            {
                File.Delete(copy);
            }
            catch (Exception)
            {
                // It does not count as imported.
            }
        }
    }

    /// <summary>An item with its side files (RAW partner, XMP, video parts): Windows copies them along and also deletes them along.</summary>
    private static IEnumerable<ImportItemKey> FilesOf(PhotoImportItem item)
    {
        static ImportItemKey Side(PhotoImportSidecar s) => new(s.Name, s.SizeInBytes, s.Date);
        yield return KeyOf(item);
        if (item.Sibling is { } sibling) yield return Side(sibling);
        foreach (var sidecar in item.Sidecars) yield return Side(sidecar);
        foreach (var segment in item.VideoSegments)
        {
            yield return new(segment.Name, segment.SizeInBytes, segment.Date);
            if (segment.Sibling is { } partner) yield return Side(partner);
            foreach (var sidecar in segment.Sidecars) yield return Side(sidecar);
        }
    }

    public override void Dispose()
    {
        if (_abandoned is { IsCompleted: false } running) _ = running.ContinueWith(_ => Close(), TaskScheduler.Default);
        else Close();
    }

    private void Close()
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

    /// <summary>How long a stopped import may stay without progress.</summary>
    private const int StopPatienceMs = 15_000;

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
    /// <param name="changed">Gets the <see cref="Phone.DeviceId"/>, with other upper and lower case.</param>
    public static IDisposable WatchPhones(Action<string> changed)
    {
        var watcher = DeviceInformation.CreateWatcher(WpdInterfaceSelector);
        var started = false;
        watcher.Added += (_, d) => { if (started) changed(d.Id); };
        watcher.Removed += (_, d) => changed(d.Id);
        watcher.EnumerationCompleted += (_, _) => started = true;
        watcher.Start();
        return new WatcherHandle(watcher);
    }

    /// <summary>Phones that the photo import of Windows could not read since this process started.</summary>
    private static readonly ConcurrentDictionary<string, bool> Unreadable = new();

    // Windows needs about 10 ms per photo and reports no progress, so a long scan alone does not mean that it is stuck.
    private static readonly TimeSpan WindowsAlone = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WindowsPerPhoto = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan WindowsWithoutFolders = TimeSpan.FromMinutes(2);

    /// <summary>Finds the photos on the phone. A cancelled scan returns at once.</summary>
    public static async Task<PhoneScan> ScanAsync(Phone phone, ImportedRecord record, IProgress<uint>? progress = null, CancellationToken ct = default)
    {
        // WaitAsync: a phone that stops answering must not hold back a cancelled scan.
        if (Unreadable.ContainsKey(phone.Id))
            return await Task.Run(async () => await FolderScan.OpenAsync(phone, await FolderScan.ListAsync(phone, ct), record, progress, ct)).WaitAsync(ct);

        using var windowsOnly = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var foldersOnly = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // On its own thread: FindItemsAsync itself can block without end, seen in the agent right after a phone was connected.
        var windows = Task.Run(() => WindowsScan.OpenAsync(phone, record, windowsOnly.Token));
        try
        {
            if (await Task.WhenAny(windows, Task.Delay(WindowsAlone, ct)) == windows) return await windows;

            var folders = Task.Run(() => FolderScan.ListAsync(phone, foldersOnly.Token)).WaitAsync(ct);
            if (await Task.WhenAny(windows, folders) == windows) return await windows;
            PhoneListing listing;
            try
            {
                listing = await folders;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                if (await Task.WhenAny(windows, Task.Delay(WindowsWithoutFolders, ct)) == windows) return await windows;
                throw;
            }
            // Photos with several files block Windows. Without them it is probably just slow and gets more time. An unreadable folder may hold such photos.
            if (listing.Unreadable == 0 && listing.Photos.All(p => p.Count == 1)
                && await Task.WhenAny(windows, Task.Delay(WindowsAlone + listing.Photos.Count * WindowsPerPhoto, ct)) == windows) return await windows;
            ct.ThrowIfCancellationRequested();
            Unreadable[phone.Id] = true;
            Abandon();
            return await Task.Run(() => FolderScan.OpenAsync(phone, listing, record, progress, ct)).WaitAsync(ct);
        }
        catch
        {
            Abandon();
            throw;
        }
        finally
        {
            foldersOnly.Cancel();
        }

        void Abandon()
        {
            windowsOnly.Cancel();
            _ = windows.ContinueWith(w => w.Result.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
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
