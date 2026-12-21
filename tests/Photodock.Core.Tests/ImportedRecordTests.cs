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

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }
}
