using System.Globalization;
using System.Text.RegularExpressions;

namespace Photodock.Core.Catalog;

/// <summary>A parsed search: words that must all match (name, folder or camera) and an optional date filter.</summary>
public sealed record SearchQuery(IReadOnlyList<string> Terms, DateTime? From = null, DateTime? To = null, int? MonthOfYear = null)
{
    public static SearchQuery All { get; } = new([]);
}

/// <summary>Turns "Urlaub Dezember 2026", "2026-12" or "Mai" into a <see cref="SearchQuery"/>.</summary>
public static partial class SearchParser
{
    public static SearchQuery Parse(string text, CultureInfo culture)
    {
        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var terms = new List<string>();
        DateTime? from = null, to = null;
        int? monthOfYear = null;

        for (var i = 0; i < tokens.Length; i++)
        {
            var t = tokens[i];
            if (Day().Match(t) is { Success: true } d && TryDate(d, 3, out var day))
                (from, to) = (day, day.AddDays(1));
            else if (YearMonth().Match(t) is { Success: true } ym && TryDate(ym, 2, out var month))
                (from, to) = (month, month.AddMonths(1));
            else if (Month(t, culture) is { } m)
            {
                if (i + 1 < tokens.Length && Year(tokens[i + 1]) is { } y)
                {
                    from = new DateTime(y, m, 1);
                    to = from.Value.AddMonths(1);
                    i++;
                }
                else monthOfYear = m;
            }
            else if (Year(t) is { } year)
                (from, to) = (new DateTime(year, 1, 1), new DateTime(year + 1, 1, 1));
            else terms.Add(t);
        }
        return new SearchQuery(terms, from, to, monthOfYear);
    }

    private static bool TryDate(Match m, int parts, out DateTime date)
    {
        date = default;
        var y = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var mo = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        var d = parts == 3 ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : 1;
        // The last year is left out because the end of its range is not a valid date.
        if (y is < 1 or > 9998 || mo is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo)) return false;
        date = new DateTime(y, mo, d);
        return true;
    }

    private static int? Year(string token) =>
        token.Length == 4 && int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y is >= 1900 and <= 2200 ? y : null;

    /// <summary>Full month names in the UI language and in English, so "Dezember" and "december" both work.</summary>
    private static int? Month(string token, CultureInfo culture)
    {
        foreach (var names in new[] { culture.DateTimeFormat.MonthNames, CultureInfo.InvariantCulture.DateTimeFormat.MonthNames })
            for (var m = 0; m < 12; m++)
                if (string.Equals(names[m], token, StringComparison.CurrentCultureIgnoreCase)) return m + 1;
        return null;
    }

    [GeneratedRegex(@"^(\d{4})-(\d{1,2})-(\d{1,2})$")]
    private static partial Regex Day();

    [GeneratedRegex(@"^(\d{4})-(\d{1,2})$")]
    private static partial Regex YearMonth();
}
