using Photodock.Core.Import;

namespace Photodock.Core.Tests;

public sealed class ImportFolderNamerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("photodock-test-").FullName;
    private static readonly DateOnly Day = new(2026, 12, 10);

    [Fact]
    public void First_import_of_the_day_gets_number_001()
    {
        Assert.Equal(Path.Combine(_root, "2026-12-10 001"), ImportFolderNamer.Next(_root, Day));
    }

    [Fact]
    public void Next_number_follows_the_highest_existing_folder_of_that_day()
    {
        Directory.CreateDirectory(Path.Combine(_root, "2026-12-10 001"));
        Directory.CreateDirectory(Path.Combine(_root, "2026-12-10 003"));
        Directory.CreateDirectory(Path.Combine(_root, "2026-12-09 007"));
        Directory.CreateDirectory(Path.Combine(_root, "2026-12-10 Urlaub"));

        Assert.Equal(Path.Combine(_root, "2026-12-10 004"), ImportFolderNamer.Next(_root, Day));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
