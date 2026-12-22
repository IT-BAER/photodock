using Photodock.Core.Import;

namespace Photodock.Core.Tests;

public sealed class ImportSelectorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("photodock-test-").FullName;

    private static ImportItemKey Item(string name, ulong size, int day) =>
        new(name, size, new DateTimeOffset(2026, 12, day, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Only_items_not_imported_from_this_device_are_new()
    {
        using var record = new ImportedRecord(Path.Combine(_dir, "imported.db"));
        record.Add("phone-A", [Item("IMG_0001.jpg", 100, 1)]);
        record.Add("phone-B", [Item("IMG_0002.jpg", 200, 2)]);

        // IMG_0001 again but re-saved on the phone (new size) counts as new.
        var onPhone = new[]
        {
            Item("IMG_0001.jpg", 100, 1),
            Item("IMG_0002.jpg", 200, 2),
            Item("IMG_0003.jpg", 300, 3),
            Item("IMG_0001.jpg", 150, 1),
        };

        var fresh = onPhone.Where(i => ImportSelector.IsNew([i], record, "phone-A")).ToList();

        Assert.Equal(["IMG_0002.jpg", "IMG_0003.jpg", "IMG_0001.jpg"], fresh.Select(i => i.Name));
        Assert.Equal(150UL, fresh[2].SizeInBytes);
    }

    [Fact]
    public void A_known_photo_is_new_again_when_a_raw_file_or_video_was_added_to_it()
    {
        using var record = new ImportedRecord(Path.Combine(_dir, "imported.db"));
        record.Add("phone-A", [Item("IMG_0001.jpg", 100, 1), Item("IMG_0002.xyz", 100, 1)]);

        Assert.True(ImportSelector.IsNew([Item("IMG_0001.jpg", 100, 1), Item("IMG_0001.dng", 900, 1)], record, "phone-A"));
        // An edit file alone is no reason to copy the photo again.
        Assert.False(ImportSelector.IsNew([Item("IMG_0001.jpg", 100, 1), Item("IMG_0001.xmp", 5, 1)], record, "phone-A"));
        Assert.False(ImportSelector.IsNew([Item("IMG_0002.xyz", 100, 1)], record, "phone-A"));
        Assert.True(ImportSelector.IsNew([Item("IMG_0003.xyz", 100, 1)], record, "phone-A"));
    }

    [Fact]
    public void A_photo_is_finished_when_each_of_its_files_has_its_size_and_date()
    {
        IReadOnlyList<ImportItemKey> done = [Item("IMG_0001.jpg", 100, 1)];
        IReadOnlyList<ImportItemKey> renamed = [Item("IMG_0002.jpg", 200, 2)];
        IReadOnlyList<ImportItemKey> rawRunning = [Item("IMG_0003.jpg", 300, 3), Item("IMG_0003.dng", 900, 3)];
        IReadOnlyList<ImportItemKey> videoRunning = [Item("VID_0004.mp4", 400, 4)];
        IReadOnlyList<ImportItemKey> withRaw = [Item("IMG_0005.jpg", 500, 5), Item("IMG_0005.dng", 950, 5)];
        var copies = new[]
        {
            Item(@"C:\in\IMG_0001.jpg", 100, 1),
            Item(@"C:\in\IMG_0002 (1).jpg", 200, 2),
            Item(@"C:\in\IMG_0003.jpg", 300, 3),
            Item(@"C:\in\IMG_0003.dng", 900, 22), // full size, but still today's date
            Item(@"C:\in\VID_0004.mp4", 4096, 22),
            Item(@"C:\in\IMG_0005.jpg", 500, 5),
            Item(@"C:\in\IMG_0005.dng", 950, 5),
        };

        Assert.Equal([done, renamed, withRaw], ImportSelector.Finished([done, renamed, rawRunning, videoRunning, withRaw], copies));
    }

    /// <summary>RAW files of a burst have the same size and often the same second.</summary>
    [Fact]
    public void A_copy_never_makes_another_photo_with_the_same_size_and_date_finished()
    {
        IReadOnlyList<ImportItemKey> copied = [Item("IMG_0001.dng", 900, 1)];
        IReadOnlyList<ImportItemKey> waiting = [Item("IMG_0002.dng", 900, 1)];

        Assert.Equal([copied], ImportSelector.Finished([copied, waiting], [Item(@"C:\in\IMG_0001.dng", 900, 1)]));
    }

    [Fact]
    public void Imported_items_map_back_to_phone_keys_by_size_and_date()
    {
        var selected = new[]
        {
            Item("IMG_0001.jpg", 100, 1),
            Item("IMG_0002.jpg", 200, 2),
            Item("IMG_0003.jpg", 300, 3),
            Item("IMG_0004.jpg", 300, 3),
        };
        // Windows reports imported items under their destination path; IMG_0002 failed to copy.
        var imported = new[]
        {
            Item(@"C:\Pictures\2026-12-10 001\IMG_0003.jpg", 300, 3),
            Item(@"C:\Pictures\2026-12-10 001\IMG_0001.jpg", 100, 1),
            Item(@"C:\Pictures\2026-12-10 001\IMG_0004.jpg", 300, 3),
        };

        var keys = ImportSelector.MatchImported(selected, imported);

        Assert.Equal(["IMG_0001.jpg", "IMG_0003.jpg", "IMG_0004.jpg"], keys.Select(k => k.Name));
    }

    [Fact]
    public void Of_two_photos_with_the_same_size_and_date_the_copied_one_is_matched_by_name()
    {
        var selected = new[] { Item("IMG_0001.dng", 500, 1), Item("IMG_0002.dng", 500, 1) };

        var keys = ImportSelector.MatchImported(selected, [Item(@"C:\Pictures\2026-12-10 001\IMG_0002.dng", 500, 1)]);

        Assert.Equal(["IMG_0002.dng"], keys.Select(k => k.Name));
    }

    [Fact]
    public void A_renamed_copy_that_fits_two_photos_matches_none_of_them()
    {
        var selected = new[] { Item("IMG_0001.dng", 500, 1), Item("IMG_0002.dng", 500, 1) };

        Assert.Empty(ImportSelector.MatchImported(selected, [Item(@"C:\Pictures\2026-12-10 001\IMG_0001 (1).dng", 500, 1)]));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }
}
