using System.Globalization;
using System.Text.RegularExpressions;

namespace Photodock.Core.Catalog;

public enum RenameProblem { None, InvalidName, Exists }

/// <summary><see cref="Path"/> is the file's path after the call; unchanged when there was a problem.</summary>
public sealed record RenameResult(RenameProblem Problem, string Path);

public static partial class PhotoFile
{
    /// <summary>Renames the file inside its folder; the extension stays and no other file is overwritten. Throws on I/O errors.</summary>
    public static RenameResult Rename(string path, string newName)
    {
        newName = newName.Trim();
        if (newName.Length == 0 || newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || DeviceName().IsMatch(newName))
            return new RenameResult(RenameProblem.InvalidName, path);

        var target = Path.Combine(Path.GetDirectoryName(path)!, newName + Path.GetExtension(path));
        var sameFile = target.Equals(path, StringComparison.OrdinalIgnoreCase);
        if (!sameFile && (File.Exists(target) || Directory.Exists(target))) return new RenameResult(RenameProblem.Exists, path);
        File.Move(path, target);
        return new RenameResult(RenameProblem.None, target);
    }

    /// <summary>A GPS position as text, for example "48,20817° N, 16,37382° O" in German.</summary>
    public static string PositionText(double latitude, double longitude, CultureInfo culture)
    {
        var east = culture.TwoLetterISOLanguageName == "de" ? "O" : "E";
        return string.Format(culture, "{0:F5}° {1}, {2:F5}° {3}",
            Math.Abs(latitude), latitude < 0 ? "S" : "N", Math.Abs(longitude), longitude < 0 ? "W" : east);
    }

    // Names Windows reserves for devices, with or without an extension.
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();
}
