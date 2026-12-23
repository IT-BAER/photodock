using Photodock.Core.Catalog;

namespace Photodock.Core.Import;

/// <summary>One file in a phone folder.</summary>
public sealed record PhoneFile<T>(string Folder, string Name, T Source);

/// <param name="File">Null when the phone has no file with this name.</param>
/// <param name="Failed">The phone gave no answer.</param>
public readonly record struct PhoneLookup<T>(PhoneFile<T>? File, bool Failed);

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

    /// <summary>Names of every file type that matters here with the base name of <paramref name="name"/>, the usual partners of a photo first.</summary>
    public static IEnumerable<string> OtherNames(string name) =>
        new[] { ".jpg", ".heic", ".dng", ".mp4", ".mov", ".xmp", ".aae" }.Concat(MediaFiles.Extensions).Concat(Pictures).Concat(Videos).Concat(Side)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(e => Path.GetFileNameWithoutExtension(name) + e)
            .Where(n => !n.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The files of one folder. With hidden file extensions in Explorer, Windows lists the first of a.heic and a.jpg twice;
    /// only <paramref name="find"/> with the exact name reaches each of them.</summary>
    /// <returns>Without photos of which a file could not be looked up: half a photo must not be offered, and never be deleted.</returns>
    public static async Task<(IReadOnlyList<PhoneFile<T>> Files, int Unreadable)> WithHiddenAsync<T>(IReadOnlyList<PhoneFile<T>> listed, Func<string, Task<PhoneLookup<T>>> find)
    {
        var known = listed.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lost = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<PhoneFile<T>>();
        foreach (var same in listed.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            var missing = same.Count();
            if (missing == 1)
            {
                files.Add(same.First());
                continue;
            }
            foreach (var name in OtherNames(same.Key).Where(n => !known.Contains(n)).Prepend(same.Key))
            {
                var (file, failed) = await find(name);
                if (!name.Equals(file?.Name, StringComparison.OrdinalIgnoreCase)) file = null;
                if (failed || (file is null && name == same.Key))
                {
                    lost.Add(Path.GetFileNameWithoutExtension(name));
                    break;
                }
                if (file is null) continue;
                files.Add(file);
                known.Add(name);
                if (--missing == 0) break;
            }
        }
        files.RemoveAll(f => lost.Contains(Path.GetFileNameWithoutExtension(f.Name)));
        return (files, lost.Count);
    }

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
