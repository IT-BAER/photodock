using Photodock.Core.Import;

namespace Photodock.Core.Tests;

public sealed class ImportVerifierTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("photodock-test-").FullName;

    private string File(string name, int bytes)
    {
        var path = Path.Combine(_dir, name);
        System.IO.File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    [Fact]
    public void Copies_with_the_source_size_are_verified()
    {
        var copies = new[] { (File("a.jpg", 10), 10UL), (File("b.jpg", 20), 20UL) };

        Assert.True(ImportVerifier.AllCopied(copies));
    }

    [Fact]
    public void A_missing_or_short_copy_fails_the_whole_import()
    {
        Assert.False(ImportVerifier.AllCopied([(File("a.jpg", 10), 10UL), (Path.Combine(_dir, "gone.jpg"), 5UL)]));
        Assert.False(ImportVerifier.AllCopied([(File("c.jpg", 7), 10UL)]));
    }

    [Theory]
    [InlineData(@"C:\in\2026\a.jpg", @"C:\in\2026\a.jpg")] // date subfolder
    [InlineData(@"c:\IN\a.jpg", @"c:\IN\a.jpg")]
    [InlineData(@"a.jpg", @"C:\in\a.jpg")]
    [InlineData(@"D:\other\a.jpg", @"C:\in\a.jpg")]
    [InlineData(@"\\evil\share\a.jpg", @"C:\in\a.jpg")]
    [InlineData(@"C:\in\..\other\a.jpg", @"C:\in\a.jpg")]
    [InlineData(@"C:\in2\a.jpg", @"C:\in\a.jpg")]
    public void A_reported_name_never_points_outside_the_destination(string reported, string expected)
    {
        Assert.Equal(expected, ImportVerifier.CopyPath(@"C:\in", reported));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_copy_without_write_access_is_no_failed_write_but_a_blocked_one_is()
    {
        var photo = File("a.jpg", 10);
        using (System.IO.File.Open(photo, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(ImportVerifier.CannotFlush(Assert.ThrowsAny<Exception>(() => ImportVerifier.FlushToDisk(photo, attempts: 1))));
        System.IO.File.SetAttributes(photo, FileAttributes.ReadOnly);
        Assert.True(ImportVerifier.CannotFlush(Assert.ThrowsAny<Exception>(() => ImportVerifier.FlushToDisk(photo, attempts: 1))));
        System.IO.File.SetAttributes(photo, FileAttributes.Normal);
    }

    [Fact]
    public void A_held_copy_can_be_renamed_and_read_but_not_locked_by_another_program()
    {
        string temp = File("a.photodock", 10), photo = Path.Combine(_dir, "a.jpg");
        using var held = ImportVerifier.Hold(temp);

        System.IO.File.Move(temp, photo);

        Assert.Throws<IOException>(() => System.IO.File.Open(photo, FileMode.Open, FileAccess.Read, FileShare.Read));
        using var reader = System.IO.File.Open(photo, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        RandomAccess.FlushToDisk(held);
        Assert.Equal(10, reader.Length);
    }
}
