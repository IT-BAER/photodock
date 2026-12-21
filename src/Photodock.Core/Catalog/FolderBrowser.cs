namespace Photodock.Core.Catalog;

public sealed record FolderEntry(string Path, string Name);

public sealed record FolderContent(IReadOnlyList<FolderEntry> Folders, IReadOnlyList<PhotoItem> Items);

/// <summary>Reads drives and folders directly from disk, without the catalog. Files are not opened, so OneDrive downloads nothing.</summary>
public static class FolderBrowser
{
    private static readonly EnumerationOptions Visible = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };

    /// <summary>Subfolders by name; photos and videos newest first, dated by their write time.</summary>
    public static FolderContent List(string path)
    {
        var folder = new DirectoryInfo(path);
        var folders = folder.EnumerateDirectories("*", Visible)
            .Select(d => new FolderEntry(d.FullName, d.Name))
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var items = folder.EnumerateFiles("*", Visible)
            .Where(f => MediaFiles.IsMedia(f.Name))
            .Select(f => new PhotoItem(f.FullName, f.Name, f.DirectoryName!, f.Length, f.LastWriteTime, null, MediaFiles.IsVideo(f.Name)))
            .OrderByDescending(i => i.Taken).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return new FolderContent(folders, items);
    }

    /// <summary>Drives that can be read now, as "Data (D:)" or "D:".</summary>
    public static IReadOnlyList<FolderEntry> Drives() => DriveInfo.GetDrives().Where(d => d.IsReady).Select(d =>
    {
        var letter = d.Name.TrimEnd('\\');
        return new FolderEntry(d.Name, d.VolumeLabel is { Length: > 0 } label ? $"{label} ({letter})" : letter);
    }).ToList();

    /// <summary>The folder's drive or share, every folder on the way, and the folder itself.</summary>
    public static IReadOnlyList<string> Parents(string path)
    {
        var chain = new List<string>();
        for (var at = path; at is { Length: > 0 }; at = Path.GetDirectoryName(at)) chain.Insert(0, at);
        return chain;
    }
}
