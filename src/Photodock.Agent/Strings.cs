using System.Globalization;
using System.Resources;

namespace Photodock.Agent;

/// <summary>Localized strings from Strings.resx (English) and Strings.*.resx; the language follows the Windows display language.</summary>
internal static class Strings
{
    private static readonly ResourceManager Resources = new("Photodock.Agent.Strings", typeof(Strings).Assembly);

    public static string Get(string name) => Resources.GetString(name, CultureInfo.CurrentUICulture) ?? name;

    public static string Format(string name, params object[] args) => string.Format(CultureInfo.CurrentCulture, Get(name), args);
}
