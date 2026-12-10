using System.Text;

namespace Photodock.Core.Import;

/// <summary>Command-line argument that opens Photodock on the import gallery of one phone.</summary>
public static class ImportLaunch
{
    public const string Switch = "--import-from";

    /// <summary>Hex-encoded so the phone id survives quoting and toast argument parsing.</summary>
    public static string Argument(string phoneId) => $"{Switch} {Convert.ToHexString(Encoding.UTF8.GetBytes(phoneId))}";

    /// <summary>The phone id from a command line, or null when the switch is absent or broken.</summary>
    public static string? PhoneId(string commandLine)
    {
        var parts = commandLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var at = Array.IndexOf(parts, Switch);
        if (at < 0 || at + 1 >= parts.Length) return null;
        try
        {
            return Encoding.UTF8.GetString(Convert.FromHexString(parts[at + 1]));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
