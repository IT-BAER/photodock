using Photodock.Core.Catalog;

namespace Photodock.Core.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("photodock-test-").FullName;
    private string Db => Path.Combine(_dir, "catalog.db");

    [Fact]
    public void A_setting_survives_a_restart_and_can_be_changed()
    {
        using (var catalog = new PhotoCatalog(Db))
        {
            Assert.Null(catalog.GetSetting("import_root"));
            catalog.SetSetting("import_root", @"D:\Fotos");
            catalog.SetSetting("import_root", @"E:\Fotos");
        }
        using var reopened = new PhotoCatalog(Db);
        Assert.Equal(@"E:\Fotos", reopened.GetSetting("import_root"));
    }

    [Fact]
    public void Covers_tells_whether_a_file_lies_in_an_indexed_folder()
    {
        using var catalog = new PhotoCatalog(Db);
        catalog.AddRoot(@"C:\Bilder");

        Assert.True(catalog.Covers(@"c:\bilder\2026\a.jpg"));
        Assert.False(catalog.Covers(@"C:\Bilder2\a.jpg"));
        Assert.False(catalog.Covers(@"D:\a.jpg"));
    }

    [Fact]
    public void The_log_keeps_the_newest_entries_when_it_reaches_its_limit()
    {
        var log = new LocalLog(Path.Combine(_dir, "crash.log"), limit: 200);
        log.Write(new string('a', 300));
        log.Write("second");

        var text = File.ReadAllText(Path.Combine(_dir, "crash.log"));
        Assert.Contains("second", text);
        Assert.DoesNotContain("aaa", text);
        Assert.Contains("aaa", File.ReadAllText(Path.Combine(_dir, "crash.log.old")));
    }

    [Fact]
    public void A_log_that_cannot_be_written_does_not_throw()
    {
        new LocalLog(Path.Combine(_dir, "missing", "crash.log")).Write("x");
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }
}
