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

    /// <summary>Extensions of every file type that matters here, the usual parts of a photo first.</summary>
    public static IReadOnlyList<string> Types { get; } =
        [.. new[] { ".jpg", ".heic", ".dng", ".mp4", ".mov", ".xmp", ".aae" }.Concat(MediaFiles.Extensions).Concat(Pictures).Concat(Videos).Concat(Side).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The files of one folder. With hidden file extensions in Explorer, Windows lists the first of a.heic and a.jpg twice;
    /// only <paramref name="find"/> with the exact name reaches each of them.</summary>
    /// <param name="filter">Lists only files with one of the <see cref="Types"/>, so that few documents need a lookup; null when the phone cannot do that.</param>
    /// <returns>Without photos of which a file could not be looked up: half a photo must not be offered, and never be deleted.</returns>
    public static async Task<(IReadOnlyList<PhoneFile<T>> Files, int Unreadable)> WithHiddenAsync<T>(IReadOnlyList<PhoneFile<T>> listed,
        Func<Task<IReadOnlyList<PhoneFile<T>>?>> filter, Func<string, Task<PhoneLookup<T>>> find)
    {
        var doubtful = listed.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => BaseOf(g.Key)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (doubtful.Count == 0) return (listed, 0);

        var filtered = await filter();
        var kept = filtered?.Select(f => BaseOf(f.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var isFiltered = kept is not null && listed.All(f => !IsRelevant(f.Name) || kept.Contains(BaseOf(f.Name)));
        if (isFiltered && await MissesMediaAsync()) isFiltered = false;
        if (isFiltered) listed = filtered!;

        var known = listed.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lost = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknown = 0;
        var files = new List<PhoneFile<T>>();
        // The photos of a folder mostly have the same types, so types found before are tried first.
        var types = Types.ToList();
        foreach (var same in listed.GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            var missing = same.Count();
            if (missing == 1 && !doubtful.Contains(BaseOf(same.Key)))
            {
                files.Add(same.First());
                continue;
            }
            foreach (var name in types.Select(t => BaseOf(same.Key) + t).Where(n => !known.Contains(n)).Prepend(same.Key).ToList())
            {
                var (file, failed) = await find(name);
                if (!name.Equals(file?.Name, StringComparison.OrdinalIgnoreCase)) file = null;
                if (failed || (file is null && name == same.Key))
                {
                    lost.Add(BaseOf(name));
                    break;
                }
                // The filter counts only files of these types, so a document does not stand for one of them.
                if (file is null || (isFiltered && !IsRelevant(name))) continue;
                files.Add(file);
                known.Add(name);
                if (types.FindIndex(t => t.Equals(Path.GetExtension(name), StringComparison.OrdinalIgnoreCase)) is > 0 and var i)
                {
                    types.Insert(0, types[i]);
                    types.RemoveAt(i + 1);
                }
                if (--missing == 0) break;
            }
            if (missing == 0 || lost.Contains(BaseOf(same.Key))) continue;
            if (isFiltered) lost.Add(BaseOf(same.Key));
            // Probably a document, but it can be a photo that Windows does not find by its name.
            else unknown++;
        }
        files.RemoveAll(f => lost.Contains(BaseOf(f.Name)));
        return (files, lost.Count + unknown);

        // Of the files that the filter left out, some are looked up as the usual types.
        async Task<bool> MissesMediaAsync()
        {
            var all = listed.CountBy(f => BaseOf(f.Name), StringComparer.OrdinalIgnoreCase).ToDictionary(StringComparer.OrdinalIgnoreCase);
            var left = filtered!.CountBy(f => BaseOf(f.Name), StringComparer.OrdinalIgnoreCase).ToDictionary(StringComparer.OrdinalIgnoreCase);
            foreach (var photo in doubtful.Where(b => left.GetValueOrDefault(b) < all[b]).Take(FilterSamples))
            {
                // A document can stand in the filtered list for a photo with the same base name.
                var found = filtered!.Select(f => f.Name).Where(n => IsRelevant(n) && BaseOf(n).Equals(photo, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var name in Types.Take(UsualTypes).Select(t => photo + t))
                {
                    var (file, failed) = await find(name);
                    if (failed) return true;
                    if (name.Equals(file?.Name, StringComparison.OrdinalIgnoreCase)) found.Add(name);
                }
                if (found.Count > left.GetValueOrDefault(photo)) return true;
            }
            return false;
        }
    }

    // A lookup takes up to 60 ms, and a folder can hold thousands of documents with equal names.
    private const int FilterSamples = 10;
    private const int UsualTypes = 5;

    private static bool IsRelevant(string name) => Types.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    private static string BaseOf(string name) => Path.GetFileNameWithoutExtension(name);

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
