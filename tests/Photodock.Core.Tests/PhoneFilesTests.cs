using Photodock.Core.Import;

namespace Photodock.Core.Tests;

public sealed class PhoneFilesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("photodock-test-").FullName;

    private static string Groups(params string[] paths) =>
        string.Join(" | ", PhoneFiles.Group(paths.Select(p => new PhoneFile<int>(Path.GetDirectoryName(p)!, Path.GetFileName(p), 0)))
            .Select(g => string.Join("+", g.Select(f => f.Name))));

    [Theory]
    [InlineData("IMG_1.jpg+IMG_1.dng", @"DCIM\IMG_1.dng", @"DCIM\IMG_1.jpg")]
    [InlineData("IMG_1.HEIC+IMG_1.MOV+IMG_1.AAE", @"DCIM\IMG_1.AAE", @"DCIM\IMG_1.MOV", @"DCIM\IMG_1.HEIC")]
    [InlineData("IMG_1.dng+IMG_1.xmp", @"DCIM\IMG_1.xmp", @"DCIM\IMG_1.dng")]
    [InlineData("IMG_1.jpg | IMG_1.dng", @"DCIM\100\IMG_1.jpg", @"DCIM\101\IMG_1.dng")] // different folders
    [InlineData("IMG_1.jpg | IMG_2.jpg", @"DCIM\IMG_1.jpg", @"DCIM\IMG_2.jpg", @"DCIM\notes.txt", @"DCIM\alone.xmp")]
    public void Parts_of_one_photo_belong_together(string expected, params string[] paths) => Assert.Equal(expected, Groups(paths));

    [Theory]
    [InlineData("Android", false)]
    [InlineData(".thumbnails", true)]
    public void Only_hidden_folders_are_skipped(string folder, bool skipped) => Assert.Equal(skipped, PhoneFiles.IsSkipped(folder));

    [Fact]
    public void All_parts_of_a_photo_get_the_same_free_number()
    {
        File.WriteAllText(Path.Combine(_dir, "a.jpg"), "");
        File.WriteAllText(Path.Combine(_dir, "a (1).dng"), "");

        Assert.Equal(["a (2).jpg", "a (2).dng"], PhoneFiles.FreePaths(_dir, ["a.jpg", "a.dng"]).Select(p => Path.GetFileName(p)));
        Assert.Equal(["b.jpg"], PhoneFiles.FreePaths(_dir, ["b.jpg"]).Select(p => Path.GetFileName(p)));
    }

    [Theory]
    [InlineData(@"..\..\evil.jpg", ".._.._evil.jpg")]
    [InlineData("a:b?.jpg", "a_b_.jpg")]
    public void A_name_from_the_phone_never_leaves_the_folder(string name, string expected) =>
        Assert.Equal(Path.Combine(_dir, expected), PhoneFiles.FreePaths(_dir, [name])[0]);

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
