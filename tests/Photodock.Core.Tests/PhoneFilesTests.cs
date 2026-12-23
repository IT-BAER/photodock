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
    public void Types_that_a_hidden_second_file_can_have()
    {
        Assert.Equal([".jpg", ".heic", ".dng"], PhoneFiles.Types.Take(3));
        Assert.Equal(PhoneFiles.Types.Count, PhoneFiles.Types.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var type in new[] { ".jpeg", ".mov", ".mp4", ".xmp", ".aae", ".cr3", ".webm", ".png" }) Assert.Contains(type, PhoneFiles.Types);
    }

    /// <summary>A folder as Windows lists it when Explorer hides file extensions: files with the same base name all look like the first of them.</summary>
    private sealed class HiddenNames(string onPhone, string broken = "", bool canFilter = true, string gone = "")
    {
        private readonly string[] _real = onPhone.Split(' ');
        public int Lookups { get; private set; }

        private static IReadOnlyList<PhoneFile<string>> Listed(IEnumerable<string> names) =>
            [.. names.GroupBy(Path.GetFileNameWithoutExtension).SelectMany(g => g.Select(_ => new PhoneFile<string>("", g.First(), "from the list")))];

        public Task<(IReadOnlyList<PhoneFile<string>> Files, int Unreadable)> ReadAsync() => PhoneFiles.WithHiddenAsync(Listed(_real),
            () => Task.FromResult(canFilter ? Listed(_real.Where(n => PhoneFiles.Types.Contains(Path.GetExtension(n)))) : null),
            name =>
            {
                Lookups++;
                return Task.FromResult(name == broken ? new PhoneLookup<string>(null, true)
                    : new PhoneLookup<string>(name != gone && _real.Contains(name) ? new PhoneFile<string>("", name, "exact") : null, false));
            });
    }

    [Theory]
    [InlineData("a.heic a.jpg", "", "", "a.heic+a.jpg", 0)]
    [InlineData("a.xml a.png b.png", "", "", "a.png | b.png", 0)]
    [InlineData("a.cr3 a.jpg a.xmp", "", "", "a.jpg+a.cr3+a.xmp", 0)]
    [InlineData("a.jpg a.cr3 b.jpg", "a.cr3", "", "b.jpg", 1)] // half a photo must not be offered
    [InlineData("a.heic a.jpg b.jpg", "a.heic", "", "b.jpg", 1)]
    [InlineData("a.heic a.jpg b.jpg", "", "a.heic", "b.jpg", 1)] // gone meanwhile
    public async Task Files_hidden_behind_the_same_name_are_found(string onPhone, string broken, string gone, string expected, int unreadable)
    {
        foreach (var canFilter in new[] { true, false })
        {
            var (files, lost) = await new HiddenNames(onPhone, broken, canFilter, gone).ReadAsync();

            Assert.Equal(expected, string.Join(" | ", PhoneFiles.Group(files).Select(g => string.Join("+", g.Select(f => f.Name)))));
            Assert.Equal(unreadable, lost);
            // An object from the list may point to another file with the same base name.
            Assert.All(files.Where(f => f.Name.StartsWith('a')), f => Assert.Equal("exact", f.Source));
        }
    }

    [Fact]
    public async Task A_photo_with_a_file_that_no_name_reaches_is_not_offered()
    {
        var (files, lost) = await new HiddenNames("a.heic a.jpg b.jpg", gone: "a.jpg").ReadAsync();

        Assert.Equal(["b.jpg"], files.Select(f => f.Name));
        Assert.Equal(1, lost);
    }

    [Theory]
    [InlineData("{0}.docx {0}.pdf", 0)] // no photos
    [InlineData("{0}.docx {0}.jpg", 1)]
    [InlineData("{0}.cr3 {0}.jpg", 2)]
    [InlineData("{0}.jpg {0}.x3f", 2)] // the type is searched once, then expected
    public async Task Many_files_with_equal_names_need_few_lookups(string photo, int perPhoto)
    {
        var folder = new HiddenNames(string.Join(' ', Enumerable.Range(0, 1000).Select(i => string.Format(photo, "p" + i))));

        var (_, lost) = await folder.ReadAsync();

        Assert.Equal(0, lost);
        Assert.InRange(folder.Lookups, perPhoto * 1000, perPhoto * 1000 + 60);
    }

    [Fact]
    public async Task A_filter_that_misses_a_photo_is_not_used()
    {
        var (files, lost) = await PhoneFiles.WithHiddenAsync([new PhoneFile<int>("", "a.jpg", 0), new PhoneFile<int>("", "a.jpg", 0), new PhoneFile<int>("", "b.jpg", 0)],
            () => Task.FromResult<IReadOnlyList<PhoneFile<int>>?>([]),
            name => Task.FromResult(new PhoneLookup<int>(name is "a.jpg" or "a.heic" ? new PhoneFile<int>("", name, 1) : null, false)));

        Assert.Equal(["a.heic", "a.jpg", "b.jpg"], files.Select(f => f.Name).Order());
        Assert.Equal(0, lost);
    }

    /// <summary>The second file is a document, or a photo that Windows does not find by its name. The user must not clear the phone without a message.</summary>
    [Fact]
    public async Task A_second_file_that_stays_unknown_is_reported()
    {
        var (files, lost) = await new HiddenNames("a.jpg a.pdf b.jpg", canFilter: false).ReadAsync();

        Assert.Equal(["a.jpg", "b.jpg"], files.Select(f => f.Name));
        Assert.Equal(1, lost);
    }

    [Theory]
    [InlineData("a.jpg", false)]
    [InlineData("a.dng", true)] // no answer
    public async Task A_photo_that_the_filter_lists_nowhere_is_found_or_reported(string hidden, bool failed)
    {
        PhoneFile<int> document = new("", "a.pdf", 0);
        var (files, lost) = await PhoneFiles.WithHiddenAsync([document, document], () => Task.FromResult<IReadOnlyList<PhoneFile<int>>?>([]),
            name => Task.FromResult(new PhoneLookup<int>(name == "a.pdf" || (name == hidden && !failed) ? new PhoneFile<int>("", name, 1) : null, name == hidden && failed)));

        Assert.Equal(failed ? 0 : 1, PhoneFiles.Group(files).Count);
        Assert.Equal(failed ? 1 : 0, lost);
    }

    [Fact]
    public async Task A_filter_that_lists_only_one_of_two_photos_is_not_used()
    {
        PhoneFile<int> png = new("", "a.png", 0);
        var (files, lost) = await PhoneFiles.WithHiddenAsync([png, png], () => Task.FromResult<IReadOnlyList<PhoneFile<int>>?>([png]),
            name => Task.FromResult(new PhoneLookup<int>(name is "a.png" or "a.jpg" ? new PhoneFile<int>("", name, 1) : null, false)));

        Assert.Equal(["a.jpg", "a.png"], files.Select(f => f.Name).Order());
        Assert.Equal(0, lost);
    }

    /// <summary>Should Windows name a filtered entry after a document with the same base name, the photo must still be found.</summary>
    [Fact]
    public async Task The_name_of_a_document_does_not_stand_for_a_photo()
    {
        PhoneFile<int> document = new("", "a.docx", 0);
        var (files, lost) = await PhoneFiles.WithHiddenAsync([document, document], () => Task.FromResult<IReadOnlyList<PhoneFile<int>>?>([document]),
            name => Task.FromResult(new PhoneLookup<int>(name is "a.docx" or "a.jpg" ? new PhoneFile<int>("", name, 1) : null, false)));

        Assert.Equal("a.jpg", Assert.Single(PhoneFiles.Group(files))[0].Name);
        Assert.Equal(0, lost);
    }

    [Fact]
    public async Task A_folder_without_equal_names_needs_no_lookup() =>
        Assert.Equal(2, (await PhoneFiles.WithHiddenAsync([new PhoneFile<int>("", "a.jpg", 1), new PhoneFile<int>("", "a.dng", 2)], () => throw new InvalidOperationException(), _ => throw new InvalidOperationException())).Files.Count);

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
