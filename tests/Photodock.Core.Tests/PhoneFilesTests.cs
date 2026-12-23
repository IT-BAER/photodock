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

    [Fact]
    public void Names_that_a_hidden_second_file_can_have()
    {
        var names = PhoneFiles.OtherNames("IMG.1.jpg").ToList();

        Assert.Equal(["IMG.1.heic", "IMG.1.dng"], names.Take(2));
        Assert.DoesNotContain("IMG.1.jpg", names);
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var part in new[] { "IMG.1.jpeg", "IMG.1.MOV", "IMG.1.mp4", "IMG.1.xmp", "IMG.1.aae", "IMG.1.cr3", "IMG.1.webm", "IMG.1.png" })
            Assert.Contains(part, names, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("a.png", PhoneFiles.OtherNames("a.xml"));
    }

    /// <summary>A folder as Windows lists it when Explorer hides file extensions: files with the same base name all look like one of them.</summary>
    [Theory]
    [InlineData("a.jpg a.jpg", "a.heic a.jpg", "", "a.jpg+a.heic", 0)]
    [InlineData("a.xml a.xml b.png", "a.png a.xml b.png", "", "a.png | b.png", 0)]
    [InlineData("a.jpg a.jpg a.xmp", "a.cr3 a.jpg a.xmp", "", "a.jpg+a.cr3+a.xmp", 0)] // the listed side file is not the hidden one
    [InlineData("a.jpg a.jpg a.xmp b.jpg", "a.cr3 a.jpg a.xmp b.jpg", "a.cr3", "b.jpg", 1)] // half a photo must not be offered
    [InlineData("a.jpg a.jpg b.jpg", "a.heic a.jpg b.jpg", "a.jpg", "b.jpg", 1)]
    [InlineData("a.jpg a.jpg b.jpg", "a.heic b.jpg", "", "b.jpg", 1)] // the listed file is gone meanwhile
    public async Task Files_hidden_behind_the_same_name_are_found(string listed, string onPhone, string broken, string expected, int unreadable)
    {
        var real = onPhone.Split(' ');
        var (files, lost) = await PhoneFiles.WithHiddenAsync([.. listed.Split(' ').Select(n => new PhoneFile<string>("", n, "from the list " + n))], name => Task.FromResult(
            name == broken ? new PhoneLookup<string>(null, true) : new PhoneLookup<string>(real.Contains(name) ? new PhoneFile<string>("", name, name) : null, false)));

        Assert.Equal(expected, string.Join(" | ", PhoneFiles.Group(files).Select(g => string.Join("+", g.Select(f => f.Name)))));
        Assert.Equal(unreadable, lost);
        // An object from the list may point to another file with the same base name.
        Assert.All(files.Where(f => listed.Split(' ').Count(n => n == f.Name) > 1), f => Assert.Equal(f.Name, f.Source));
    }

    [Fact]
    public async Task A_folder_without_equal_names_needs_no_lookup() =>
        Assert.Equal(2, (await PhoneFiles.WithHiddenAsync([new PhoneFile<int>("", "a.jpg", 1), new PhoneFile<int>("", "a.dng", 2)], _ => throw new InvalidOperationException())).Files.Count);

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
