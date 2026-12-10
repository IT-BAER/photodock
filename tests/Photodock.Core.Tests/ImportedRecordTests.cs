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

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }
}
