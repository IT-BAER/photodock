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

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
