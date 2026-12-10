using System.Globalization;

namespace Photodock.Core.Import;

/// <summary>Per-import folder names like the old Windows Photos import: "YYYY-MM-DD NNN".</summary>
public static class ImportFolderNamer
{
    /// <summary>Path of the next import folder for <paramref name="day"/> under <paramref name="root"/>. Does not create it.</summary>
    public static string Next(string root, DateOnly day)
    {
        var prefix = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " ";
        var highest = 0;
        if (Directory.Exists(root))
        {
            foreach (var dir in Directory.EnumerateDirectories(root, prefix + "???"))
            {
                if (int.TryParse(Path.GetFileName(dir).AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                    highest = Math.Max(highest, n);
            }
        }
        return Path.Combine(root, prefix + (highest + 1).ToString("000", CultureInfo.InvariantCulture));
    }
}
