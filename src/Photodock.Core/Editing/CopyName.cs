namespace Photodock.Core.Editing;

public static class CopyName
{
    /// <summary>A free name next to the original: "a (edited).jpg", then "a (edited 2).jpg".</summary>
    public static string For(string original, string suffix, string extension, Func<string, bool> exists)
    {
        var stem = Path.Combine(Path.GetDirectoryName(original)!, Path.GetFileNameWithoutExtension(original));
        for (var n = 1; ; n++)
        {
            var path = $"{stem} ({suffix}{(n == 1 ? "" : $" {n}")}){extension}";
            if (!exists(path)) return path;
        }
    }
}
