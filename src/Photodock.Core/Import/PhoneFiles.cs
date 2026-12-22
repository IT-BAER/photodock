using Photodock.Core.Catalog;

namespace Photodock.Core.Import;

/// <summary>One file in a phone folder.</summary>
public sealed record PhoneFile<T>(string Folder, string Name, T Source);

/// <summary>Rules for reading a phone folder by folder, used where the Windows photo import cannot read it.</summary>
public static class PhoneFiles
{
    // With MediaFiles these are the types that the Windows import offers (measured with one file of each type).
    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase)
    {
        ".3fr", ".arw", ".avif", ".cr2", ".cr3", ".crw", ".dng", ".erf", ".hif", ".iiq", ".jfif", ".jpe", ".jxl", ".jxr", ".kdc", ".mrw",
        ".nef", ".nrw", ".orf", ".pef", ".raf", ".raw", ".rw2", ".rwl", ".sr2", ".srf", ".srw", ".wdp", ".x3f",
    };

    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase) { ".3g2", ".3gp", ".asf", ".avi", ".m2t", ".m2ts", ".mkv", ".mod", ".mpeg", ".mpg", ".mts", ".ts", ".webm", ".wmv" };

    // Edits and metadata that belong to a photo; alone they are not offered.
    private static readonly HashSet<string> Side = new(StringComparer.OrdinalIgnoreCase) { ".xmp", ".aae" };

    public static bool IsMedia(string name) => MediaFiles.IsMedia(name) || Pictures.Contains(Path.GetExtension(name)) || IsVideo(name);

    public static bool IsVideo(string name) => MediaFiles.IsVideo(name) || Videos.Contains(Path.GetExtension(name));

    /// <summary>Hidden folders hold thumbnails and caches. "Android" is not skipped: WhatsApp keeps its photos below Android/media, and Windows reads it too.</summary>
    public static bool IsSkipped(string folder) => folder.StartsWith('.');

    /// <summary>Files of one folder with the same name and different extensions are one photo, like RAW and JPEG or the parts of a Live Photo. The file to show comes first.</summary>
    public static IReadOnlyList<IReadOnlyList<PhoneFile<T>>> Group<T>(IEnumerable<PhoneFile<T>> files) =>
        files.Where(f => IsMedia(f.Name) || Side.Contains(Path.GetExtension(f.Name)))
            .GroupBy(f => (f.Folder, Path.GetFileNameWithoutExtension(f.Name).ToUpperInvariant()))
            .Select(g => (IReadOnlyList<PhoneFile<T>>)g.OrderBy(f => Rank(f.Name)).ToList())
            .Where(g => IsMedia(g[0].Name))
            .ToList();

    private static int Rank(string name) =>
        IsVideo(name) ? 2 : MediaFiles.IsMedia(name) ? 0 : IsMedia(name) ? 1 : 3;

    /// <summary>Names for the copies of one photo in <paramref name="folder"/>: free ones, with the same number for all parts, and without characters that Windows does not allow.</summary>
    public static IReadOnlyList<string> FreePaths(string folder, IReadOnlyList<string> names)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = names.Select(n => string.Concat(n.Select(c => invalid.Contains(c) ? '_' : c)).TrimEnd('.', ' ')).ToList();
        for (var i = 0; ; i++)
        {
            var paths = safe.Select(n => Path.Combine(folder, i == 0 ? n : $"{Path.GetFileNameWithoutExtension(n)} ({i}){Path.GetExtension(n)}")).ToList();
            if (!paths.Any(Path.Exists)) return paths;
        }
    }
}
