using Photodock.Core.Import;

namespace Photodock.Core.Tests;

public sealed class ImportedRecordTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("photodock-test-").FullName;
    private string DbPath => Path.Combine(_dir, "imported.db");

    private static readonly ImportItemKey Photo1 =
        new("IMG_0001.jpg", 2_345_678, new DateTimeOffset(2026, 12, 9, 18, 30, 0, TimeSpan.FromHours(1)));

    [Fact]
    public void Item_added_for_a_device_is_found_again_after_reopening_the_record()
    {
        using (var record = new ImportedRecord(DbPath))
            record.Add("phone-A", [Photo1]);

        using var reopened = new ImportedRecord(DbPath);
        Assert.True(reopened.Contains("phone-A", Photo1));
    }

    [Fact]
    public void A_removed_item_is_new_again()
    {
        using var record = new ImportedRecord(DbPath);
        var other = Photo1 with { Name = "IMG_0002.jpg" };
        record.Add("phone-A", [Photo1, other]);

        record.Remove("phone-A", [Photo1]);

        Assert.False(record.Contains("phone-A", Photo1));
        Assert.True(record.Contains("phone-A", other));
    }

    /// <summary>Windows turns the phone's local time into UTC with today's offset, so the same photo moves by an hour between summer and winter.</summary>
    [Theory]
    [InlineData(-60)]
    [InlineData(60)]
    [InlineData(-330)]
    public void Item_is_found_again_after_a_clock_or_time_zone_change(int minutes)
    {
        using var record = new ImportedRecord(DbPath);
        record.Add("phone-A", [Photo1]);

        Assert.True(record.Contains("phone-A", Photo1 with { Date = Photo1.Date.AddMinutes(minutes) }));
    }

    /// <summary>Windows reports finished copies on several threads while the app reads the record.</summary>
    [Fact]
    public void Record_accepts_calls_from_several_threads()
    {
        using var record = new ImportedRecord(DbPath);
        var photos = Enumerable.Range(0, 200).Select(i => Photo1 with { Name = $"IMG_{i}.jpg" }).ToList();

        Parallel.ForEach(photos, p =>
        {
            record.Add("phone-A", [p]);
            record.Contains("phone-A", Photo1);
        });

        Assert.All(photos, p => Assert.True(record.Contains("phone-A", p)));
    }
    [Fact]
    public void Another_photo_with_the_same_name_and_size_is_new()
    {
        using var record = new ImportedRecord(DbPath);
        record.Add("phone-A", [Photo1]);

        Assert.False(record.Contains("phone-A", Photo1 with { Date = Photo1.Date.AddSeconds(3607) }));
        Assert.False(record.Contains("phone-A", Photo1 with { Date = Photo1.Date.AddDays(2) }));
        Assert.False(record.Contains("phone-B", Photo1));
    }

    /// <summary>Windows creates a copy with its size rounded up to whole blocks and today's date; both are corrected when it is complete.</summary>
    [Fact]
    public void Only_the_incomplete_copy_of_an_interrupted_import_is_found_after_a_restart()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "import", "2026-12")).FullName;
        string Copy(string name, int size, DateTime? created = null)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllBytes(path, new byte[size]);
            if (created is { } date) File.SetCreationTimeUtc(path, date);
            return path;
        }
        var lastYear = DateTime.UtcNow.AddYears(-1);
        Copy("old.mp4", 8192, lastYear);
        long id;
        using (var record = new ImportedRecord(DbPath))
            id = record.BeginImport(Path.Combine(_dir, "import"), [("done.jpg", 5000), ("done(0).jpg", 6000), ("done.jpg", 7000), ("video.mp4", 5000), ("old.mp4", 5000)]);
        Copy("done.jpg", 5000, lastYear);
        // Complete, although its name starts like that of a smaller photo and the phone's clock is ahead.
        Copy("done(0).jpg", 6000);
        Copy("done (1).jpg", 7000);
        Copy("other.mp4", 8192);
        var broken = Copy("video (1).mp4", 8192);
        var temporary = Copy("~0123.photodock", 100);

        using var reopened = new ImportedRecord(DbPath);
        var unfinished = Assert.Single(reopened.FindUnfinished());
        Assert.Equal(id, unfinished.Id);
        Assert.Equal([broken, temporary], unfinished.Files.Order(StringComparer.Ordinal));

        reopened.EndImport(id);
        Assert.Empty(reopened.FindUnfinished());
    }

    [Fact]
    public void A_deleted_import_folder_has_no_incomplete_copies()
    {
        using var record = new ImportedRecord(DbPath);
        var id = record.BeginImport(Path.Combine(_dir, "gone"), [("video.mp4", 5000)]);

        var unfinished = Assert.Single(record.FindUnfinished());
        Assert.Equal(id, unfinished.Id);
        Assert.Empty(unfinished.Files);
    }

    /// <summary>The next import of the day gets the name of a deleted folder again.</summary>
    [Fact]
    public void A_note_about_a_deleted_folder_does_not_blame_the_photos_of_a_new_one_with_the_same_name()
    {
        var folder = Path.Combine(_dir, "2026-12-23 001");
        using var record = new ImportedRecord(DbPath);
        record.BeginImport(folder, [("a.jpg", 5000)]);

        Directory.CreateDirectory(folder);
        var second = record.BeginImport(folder, [("a.jpg", 5000)]);
        File.WriteAllBytes(Path.Combine(folder, "a.jpg"), new byte[5000]);
        record.EndImport(second);
        File.WriteAllBytes(Path.Combine(folder, "a.jpg"), new byte[6000]);

        Assert.Empty(record.FindUnfinished());
    }

    /// <summary>A junction without its target behaves like the folder of a mounted drive that is gone.</summary>
    [Fact]
    public void Notes_wait_for_a_drive_that_is_mounted_in_a_folder()
    {
        var drive = Directory.CreateDirectory(Path.Combine(_dir, "drive")).FullName;
        var mount = Path.Combine(_dir, "mount");
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{mount}\" \"{drive}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!)
            mklink.WaitForExit();
        var folder = Directory.CreateDirectory(Path.Combine(mount, "Photos", "2026-12-22")).FullName;
        using var record = new ImportedRecord(DbPath);
        var id = record.BeginImport(folder, [("VID_0001.mp4", 100_000)]);

        Directory.Move(drive, drive + "-away");
        Assert.Empty(record.FindUnfinished());

        Directory.Move(drive + "-away", drive);
        Assert.Equal(id, Assert.Single(record.FindUnfinished()).Id);
        Directory.Delete(mount);
    }

    [Fact]
    public void Notes_wait_for_a_disconnected_drive_and_survive_the_next_import()
    {
        var free = Enumerable.Range('D', 23).Select(c => $"{(char)c}:\\").First(d => !Directory.Exists(d));
        using var record = new ImportedRecord(DbPath);
        record.BeginImport(free + "Photos", [("video.mp4", 5000)]);
        Assert.Empty(record.FindUnfinished());

        var folder = Directory.CreateDirectory(Path.Combine(_dir, "import")).FullName;
        var first = record.BeginImport(folder, [("a.jpg", 5000)]);
        File.WriteAllBytes(Path.Combine(folder, "a.jpg"), new byte[5000]);
        var second = record.BeginImport(folder, [("b.jpg", 5000)]);
        Assert.Equal([first, second], record.FindUnfinished().Select(u => u.Id).Order());
        Assert.Equal(second, Assert.Single(record.FindUnfinished(second)).Id);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }
}
