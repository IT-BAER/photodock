using System.Globalization;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Photodock.App;

/// <summary>Localized strings from Strings/&lt;lang&gt;/Resources.resw; the language follows the Windows display language.</summary>
internal static class Strings
{
    private static readonly ResourceLoader Loader = new();

    public static string Get(string name) => Loader.GetString(name);

    public static string Format(string name, params object[] args) => string.Format(CultureInfo.CurrentCulture, Get(name), args);
}
