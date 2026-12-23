namespace Photodock.Core.Catalog;

/// <summary>Which files the catalog shows, and which of them are only in the cloud.</summary>
public static class MediaFiles
{
    private static readonly HashSet<string> Photos = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif", ".bmp", ".tif", ".tiff" };

    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mov", ".m4v" };

    public static IEnumerable<string> Extensions => Photos.Concat(Videos);

    // FILE_ATTRIBUTE_OFFLINE, _RECALL_ON_OPEN, _RECALL_ON_DATA_ACCESS: reading such a file makes OneDrive download it.
    private const FileAttributes CloudOnlyBits = (FileAttributes)(0x1000 | 0x40000 | 0x400000);

    public static bool IsMedia(string path) => Photos.Contains(Path.GetExtension(path)) || IsVideo(path);

    public static bool IsVideo(string path) => Videos.Contains(Path.GetExtension(path));

    public static bool IsHeif(string path) => Path.GetExtension(path).ToLowerInvariant() is ".heic" or ".heif" or ".hif";

    public static bool IsCloudOnly(FileAttributes attributes) => (attributes & CloudOnlyBits) != 0;
}
