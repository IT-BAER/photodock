using System.Globalization;
using Photodock.Core.Catalog;

namespace Photodock.Core.Tests;

public sealed class PhotoFileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("photodock-test-").FullName;

    private string Write(string name)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, name);
        return path;
    }

    [Fact]
    public void Rename_keeps_the_extension_and_returns_the_new_path()
    {
        var a = Write("IMG_1.JPG");

        var result = PhotoFile.Rename(a, " Strand v1.2 ");

        Assert.Equal((RenameProblem.None, Path.Combine(_dir, "Strand v1.2.JPG")), (result.Problem, result.Path));
        Assert.Equal("IMG_1.JPG", File.ReadAllText(result.Path));
        Assert.False(File.Exists(a));
    }

    [Fact]
    public void Rename_never_overwrites_another_file()
    {
        var a = Write("a.jpg");
        var b = Write("b.jpg");

        Assert.Equal(RenameProblem.Exists, PhotoFile.Rename(a, "B").Problem);

        Assert.Equal("a.jpg", File.ReadAllText(a));
        Assert.Equal("b.jpg", File.ReadAllText(b));
    }

    [Fact]
    public void Rename_can_change_only_the_case()
    {
        var a = Write("a.jpg");

        Assert.Equal(RenameProblem.None, PhotoFile.Rename(a, "A").Problem);

        Assert.Equal("A.jpg", Path.GetFileName(Assert.Single(Directory.GetFiles(_dir))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]
    [InlineData(@"..\a")]
    [InlineData("a:b")]
    [InlineData("what?")]
    [InlineData("CON")]
    [InlineData("com1.old")]
    public void Rename_refuses_names_Windows_cannot_store(string name)
    {
        var a = Write("a.jpg");

        Assert.Equal(RenameProblem.InvalidName, PhotoFile.Rename(a, name).Problem);
        Assert.True(File.Exists(a));
    }

    [Theory]
    [InlineData(48.20817, 16.37382, "de-DE", "48,20817° N, 16,37382° O")]
    [InlineData(-33.8568, -70.5, "de-DE", "33,85680° S, 70,50000° W")]
    [InlineData(48.20817, 16.37382, "en-US", "48.20817° N, 16.37382° E")]
    public void Position_is_shown_as_text(double latitude, double longitude, string culture, string expected) =>
        Assert.Equal(expected, PhotoFile.PositionText(latitude, longitude, new CultureInfo(culture)));

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
