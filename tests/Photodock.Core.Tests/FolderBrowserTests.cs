using Photodock.Core.Catalog;

namespace Photodock.Core.Tests;

public sealed class FolderBrowserTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("photodock-test-").FullName;

    private string File(string name, DateTime written)
    {
        var path = Path.Combine(_root, name);
        System.IO.File.WriteAllBytes(path, [1, 2, 3]);
        System.IO.File.SetLastWriteTime(path, written);
        return path;
    }

    [Fact]
    public void Lists_subfolders_by_name_and_media_files_newest_first()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Urlaub"));
        Directory.CreateDirectory(Path.Combine(_root, "alt"));
        File("old.jpg", new DateTime(2024, 5, 1));
        File("clip.mp4", new DateTime(2026, 5, 1));
        File("notes.txt", new DateTime(2026, 6, 1));

        var content = FolderBrowser.List(_root);

        Assert.Equal(["alt", "Urlaub"], content.Folders.Select(f => f.Name));
        Assert.Equal(["clip.mp4", "old.jpg"], content.Items.Select(i => i.Name));
        Assert.True(content.Items[0].IsVideo);
        Assert.Equal(new DateTime(2024, 5, 1), content.Items[1].Taken);
        Assert.Equal(_root, content.Items[1].Folder);
        Assert.Equal(3, content.Items[1].Size);
    }

    [Fact]
    public void Hidden_and_system_entries_are_left_out()
    {
        var hidden = Directory.CreateDirectory(Path.Combine(_root, "secret"));
        hidden.Attributes |= FileAttributes.Hidden;
        var file = File("thumb.jpg", DateTime.Now);
        System.IO.File.SetAttributes(file, FileAttributes.Hidden | FileAttributes.System);

        var content = FolderBrowser.List(_root);

        Assert.Empty(content.Folders);
        Assert.Empty(content.Items);
    }

    [Fact]
    public void A_missing_folder_throws_so_the_page_can_say_so()
    {
        Assert.Throws<DirectoryNotFoundException>(() => FolderBrowser.List(Path.Combine(_root, "gone")));
    }

    [Theory]
    [InlineData(@"C:\Users\me\Pictures", new[] { @"C:\", @"C:\Users", @"C:\Users\me", @"C:\Users\me\Pictures" })]
    [InlineData(@"D:\", new[] { @"D:\" })]
    [InlineData(@"\\nas\photos\2026", new[] { @"\\nas\photos", @"\\nas\photos\2026" })]
    public void Parents_go_from_the_drive_to_the_folder(string path, string[] expected)
    {
        Assert.Equal(expected, FolderBrowser.Parents(path));
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root)) System.IO.File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }
}
