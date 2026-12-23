using Microsoft.Win32.SafeHandles;
using Photodock.Core.Import;
using Windows.Devices.Portable;
using Windows.Media.Import;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Search;
using Windows.Storage.Streams;
using File = System.IO.File;

namespace Photodock.Device;

/// <param name="Photos">Each photo with its side files.</param>
/// <param name="Unreadable">Folders that the phone could not list.</param>
internal sealed record PhoneListing(IReadOnlyList<IReadOnlyList<PhoneFile<StorageFile>>> Photos, int Unreadable);

/// <summary>
/// Reads a phone folder by folder instead of with Windows.Media.Import. That API never ends its scan when, for example, a RAW file
/// was saved before the JPEG with the same name, and it cannot be cancelled then.
/// </summary>
internal sealed class FolderScan : PhoneScan
{
    private sealed class Item(ImportItemKey key, bool isNew, bool isVideo, IReadOnlyList<(StorageFile File, ImportItemKey Key)> files, bool isComplete) : PhoneItem(key, isNew, isVideo)
    {
        /// <summary>False when the phone did not let a file of this photo be read; the photo must stay on the phone then.</summary>
        public bool IsComplete { get; } = isComplete;
        public IReadOnlyList<(StorageFile File, ImportItemKey Key)> Files { get; } = files;

        public override async Task<IRandomAccessStream?> OpenThumbnailAsync() => await Files[0].File.GetThumbnailAsync(ThumbnailMode.SingleItem, 160);
    }

    private sealed class CutCopyException(string name) : IOException(name);

    private FolderScan(Phone phone, IReadOnlyList<PhoneItem> items, int unreadable) : base(phone, items, unreadable) { }

    /// <summary>One bad file or folder must not hide all others, but without the phone each of them would fail.</summary>
    internal static async Task<bool> IsConnectedAsync(Phone phone) => (await PhoneImport.FindPhonesAsync()).Any(p => p.Id == phone.Id);

    public static async Task<PhoneListing> ListAsync(Phone phone, CancellationToken ct)
    {
        var files = new List<PhoneFile<StorageFile>>();
        var unreadable = 0;
        async Task Walk(StorageFolder folder, string path)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<IStorageItem> entries;
            try
            {
                entries = await folder.GetItemsAsync();
            }
            catch (Exception) when (path.Length > 0)
            {
                if (!await IsConnectedAsync(phone)) throw;
                unreadable++;
                return;
            }
            var (found, lost) = await PhoneFiles.WithHiddenAsync([.. entries.OfType<StorageFile>().Select(f => new PhoneFile<StorageFile>(path, f.Name, f))], async () =>
            {
                try
                {
                    var query = new QueryOptions(CommonFileQuery.DefaultQuery, PhoneFiles.Types);
                    if (!folder.AreQueryOptionsSupported(query)) return null;
                    return [.. (await folder.CreateFileQueryWithOptions(query).GetFilesAsync()).Select(f => new PhoneFile<StorageFile>(path, f.Name, f))];
                }
                catch (Exception)
                {
                    if (!await IsConnectedAsync(phone)) throw;
                    return null;
                }
            }, async name =>
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var file = await folder.GetFileAsync(name);
                    return new PhoneLookup<StorageFile>(new PhoneFile<StorageFile>(path, file.Name, file), false);
                }
                catch (FileNotFoundException)
                {
                    return default;
                }
                catch (Exception)
                {
                    if (!await IsConnectedAsync(phone)) throw;
                    return new PhoneLookup<StorageFile>(null, true);
                }
            });
            files.AddRange(found);
            unreadable += lost;
            foreach (var sub in entries.OfType<StorageFolder>().Where(f => !PhoneFiles.IsSkipped(f.Name))) await Walk(sub, path + "\\" + sub.Name);
        }
        await Walk(StorageDevice.FromId(phone.Source.Id), "");
        return new PhoneListing(PhoneFiles.Group(files), unreadable);
    }

    /// <param name="names">Only the photos with one of these files; null for all.</param>
    public static async Task<PhoneScan> OpenAsync(Phone phone, PhoneListing listing, ImportedRecord record,
        IProgress<uint>? progress, CancellationToken ct, IReadOnlySet<string>? names = null)
    {
        var items = new List<PhoneItem>();
        var unreadable = listing.Unreadable;
        foreach (var photo in listing.Photos)
        {
            ct.ThrowIfCancellationRequested();
            if (names is not null && !photo.Any(f => names.Contains(f.Name))) continue;
            var files = new List<(StorageFile File, ImportItemKey Key)>();
            foreach (var file in photo)
            {
                try
                {
                    var p = await file.Source.GetBasicPropertiesAsync();
                    files.Add((file.Source, new ImportItemKey(file.Name, p.Size, p.DateModified)));
                }
                catch (Exception)
                {
                    if (!await IsConnectedAsync(phone)) throw;
                    unreadable++;
                }
            }
            if (files.Count == 0 || !PhoneFiles.IsMedia(files[0].Key.Name)) continue;
            var isNew = ImportSelector.IsNew(files.Select(f => f.Key).ToList(), record, phone.Id);
            items.Add(new Item(files[0].Key, isNew, PhoneFiles.IsVideo(files[0].Key.Name), files, files.Count == photo.Count));
            progress?.Report((uint)items.Count);
        }
        return new FolderScan(phone, items, unreadable);
    }

    public override Task<ImportOutcome> ImportAsync(IReadOnlyCollection<PhoneItem> selected, string destinationFolder, DateFolders dateFolders,
        bool deleteFromPhone, ImportedRecord record, IProgress<double>? progress = null, CancellationToken ct = default, bool acceptCut = false) => Task.Run(async () =>
    {
        Directory.CreateDirectory(destinationFolder);
        var items = selected.Cast<Item>().ToList();
        var note = NoteStart(record, destinationFolder, items.SelectMany(i => i.Files).Select(f => f.Key));

        var total = Math.Max(1, items.Sum(i => i.Files.Sum(f => (double)f.Key.SizeInBytes)));
        var done = 0.0;
        var copied = new List<(Item Item, IReadOnlyList<(string Path, ulong Size)> Copies)>();
        var cut = new List<ImportItemKey>();
        Exception? error = null;
        foreach (var item in items)
        {
            try
            {
                var copies = await CopyAsync(item, Path.Combine(destinationFolder, SubFolder(item.Key.Date, dateFolders)), bytes => progress?.Report((done += bytes) / total), acceptCut, ct);
                copied.Add((item, copies));
                record.Add(Phone.Id, item.Files.Select(f => f.Key));
            }
            catch (OperationCanceledException e)
            {
                error = e;
                break;
            }
            catch (CutCopyException)
            {
                cut.Add(item.Key);
            }
            catch (Exception e)
            {
                error ??= e;
                if (!await IsConnectedAsync(Phone)) break;
            }
        }
        note = TryEnd(record, note, error is null);

        var deleted = 0;
        var deleteSkipped = false;
        var deleteFailed = false;
        if (deleteFromPhone && copied.Count > 0)
        {
            if (error is not null || copied.Count != items.Count || !items.All(i => i.IsComplete) || !copied.All(c => ImportVerifier.AllCopied(c.Copies))
                || copied.Any(c => c.Copies.Any(p => MayBeIncomplete(p.Path))))
                deleteSkipped = true;
            else
            {
                try
                {
                    foreach (var (item, _) in copied)
                    {
                        ct.ThrowIfCancellationRequested();
                        foreach (var (file, _) in item.Files) await file.DeleteAsync(StorageDeleteOption.PermanentDelete);
                        deleted++;
                    }
                }
                catch (Exception)
                {
                    deleteFailed = true;
                }
            }
        }
        return new ImportOutcome(selected.Count, copied.Count, deleted, deleteSkipped, deleteFailed, destinationFolder, error, note is { } open ? [open] : []) { Copies = [.. copied.SelectMany(c => c.Copies).Select(c => c.Path)], Cut = cut };
    });

    private static bool MayBeIncomplete(string path)
    {
        try
        {
            return ConvertedCopy.IsIncomplete(path);
        }
        catch (Exception)
        {
            // Another program holds the copy, or its drive is gone.
            return true;
        }
    }

    /// <summary>Copies all parts of a photo under temporary names first, so an incomplete copy never looks like a photo.</summary>
    /// <returns>The copies with their size, which can differ from the listed one. They are on the disk under their final names, which the original needs before it may be deleted.</returns>
    private static async Task<IReadOnlyList<(string Path, ulong Size)>> CopyAsync(Item item, string folder, Action<long> copied, bool acceptCut, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var parts = item.Files.Select(_ => Path.Combine(folder, $"~{Guid.NewGuid():N}{ImportedRecord.TemporaryExtension}")).ToList();
        var moved = new List<string>();
        var sizes = new List<ulong>();
        var names = new List<string>();
        var held = new List<SafeFileHandle>();
        try
        {
            for (var i = 0; i < parts.Count; i++)
            {
                var (file, key) = item.Files[i];
                await using (var source = await file.OpenStreamForReadAsync())
                await using (var target = new FileStream(parts[i], FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
                {
                    var buffer = new byte[1 << 20];
                    for (int read; (read = await source.ReadAsync(buffer, ct)) > 0;)
                    {
                        await target.WriteAsync(buffer.AsMemory(0, read), ct);
                        copied(read);
                    }
                }
                var length = new FileInfo(parts[i]).Length;
                var isListedSize = (ulong)length == key.SizeInBytes;
                var size = ConvertedCopy.CompleteLength(parts[i], key.Name, key.SizeInBytes)
                    ?? (!isListedSize ? throw new EndOfStreamException(key.Name) : acceptCut ? length : throw new CutCopyException(key.Name));
                if (size < length) ImportVerifier.Shorten(parts[i], size);
                sizes.Add((ulong)size);
                var name = ConvertedCopy.FileName(parts[i], key.Name);
                // Another file of the photo may have the new name.
                names.Add(item.Files.Select(f => f.Key.Name).Concat(names).Contains(name, StringComparer.OrdinalIgnoreCase) ? key.Name : name);
                copied((long)key.SizeInBytes - length);
                File.SetCreationTimeUtc(parts[i], key.Date.UtcDateTime);
                File.SetLastWriteTimeUtc(parts[i], key.Date.UtcDateTime);
                held.Add(ImportVerifier.Hold(parts[i]));
                RandomAccess.FlushToDisk(held[i]);
            }
            var paths = PhoneFiles.FreePaths(folder, names);
            for (var i = 0; i < parts.Count; i++)
            {
                File.Move(parts[i], paths[i]);
                moved.Add(paths[i]);
            }
            // Without the final names on the disk, for example because the drive is gone, the photo is not copied.
            held.ForEach(RandomAccess.FlushToDisk);
            return [.. paths.Zip(sizes)];
        }
        catch
        {
            // A drive without NTFS removes a deleted file only after its last handle is closed.
            held.ForEach(f => f.Dispose());
            foreach (var path in parts.Concat(moved)) File.Delete(path);
            throw;
        }
        finally
        {
            held.ForEach(f => f.Dispose());
        }
    }

    /// <summary>The same folder names as the Windows import.</summary>
    private static string SubFolder(DateTimeOffset date, DateFolders folders) => folders switch
    {
        DateFolders.None => "",
        DateFolders.Year => date.LocalDateTime.ToString("yyyy", System.Globalization.CultureInfo.InvariantCulture),
        DateFolders.YearMonth => date.LocalDateTime.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
        _ => date.LocalDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
    };

    public override void Dispose() { }
}
