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
            var t = WithAsciiDigits(tokens[i]);
            if (Header(tokens, i, culture) is var (header, words))
            {
                (from, to) = (header, header.AddMonths(1));
                i += words - 1;
            }
            else if (Day().Match(t) is { Success: true } d && TryDate(d, 3, out var day))
                (from, to) = (day, day.AddDays(1));
            else if (YearMonth().Match(t) is { Success: true } ym && TryDate(ym, 2, out var month))
                (from, to) = (month, month.AddMonths(1));
            else if (Month(t, culture) is { } m)
            {
                if (i + 1 < tokens.Length && Year(WithAsciiDigits(tokens[i + 1])) is { } y)
                {
                    from = new DateTime(y, m, 1);
                    to = from.Value.AddMonths(1);
                    i++;
                }
                else monthOfYear = m;
            }
            else if (Year(t) is { } year)
                (from, to) = (new DateTime(year, 1, 1), new DateTime(year + 1, 1, 1));
            else terms.Add(tokens[i]);
        }
        return new SearchQuery(terms, from, to, monthOfYear);
    }

    /// <summary>The header of a month in the catalog, for example "diciembre de 2026" or "2026年12月", and its number of words.</summary>
    private static (DateTime Month, int Words)? Header(string[] tokens, int start, CultureInfo culture)
    {
        for (var words = Math.Min(4, tokens.Length - start); words > 0; words--)
        {
            var text = WithAsciiDigits(string.Join(' ', tokens, start, words));
            if (DateTime.TryParseExact(text, "Y", culture, DateTimeStyles.AllowWhiteSpaces, out var month) && month.Year <= 9998)
                return (month, words);
        }
        return null;
    }

    /// <summary>Japanese and Chinese keyboards can write "２０２６".</summary>
    private static string WithAsciiDigits(string text) =>
        string.Concat(text.Select(c => c is >= '０' and <= '９' ? (char)(c - '０' + '0') : c));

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

    /// <summary>Full month names in the UI language and in English, so "Dezember" and "december" both work; also "12月" and "12월".</summary>
    private static int? Month(string token, CultureInfo culture)
    {
        if (NumberedMonth().Match(token) is { Success: true } n && int.Parse(n.Groups[1].Value, CultureInfo.InvariantCulture) is >= 1 and <= 12 and var number)
            return number;
        foreach (var names in new[] { culture.DateTimeFormat.MonthNames, CultureInfo.InvariantCulture.DateTimeFormat.MonthNames })
            for (var m = 0; m < 12; m++)
                if (string.Equals(names[m], token, StringComparison.CurrentCultureIgnoreCase)) return m + 1;
        return null;
    }

    [GeneratedRegex(@"^([0-9]{4})-([0-9]{1,2})-([0-9]{1,2})$")]
    private static partial Regex Day();

    [GeneratedRegex(@"^([0-9]{4})[-年]([0-9]{1,2})月?$")]
    private static partial Regex YearMonth();

    [GeneratedRegex(@"^([0-9]{1,2})[月월]$")]
    private static partial Regex NumberedMonth();
}
