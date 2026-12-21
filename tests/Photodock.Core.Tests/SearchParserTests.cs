using System.Globalization;
using Photodock.Core.Catalog;

namespace Photodock.Core.Tests;

public sealed class SearchParserTests
{
    private static readonly CultureInfo German = new("de-DE");

    [Theory]
    [InlineData("Dezember 2026")]
    [InlineData("december 2026")]
    [InlineData("2026-12")]
    public void Month_and_year_give_that_month(string text)
    {
        var q = SearchParser.Parse(text, German);

        Assert.Equal(new DateTime(2026, 12, 1), q.From);
        Assert.Equal(new DateTime(2027, 1, 1), q.To);
        Assert.Empty(q.Terms);
    }

    [Fact]
    public void Year_and_day_give_their_ranges()
    {
        var year = SearchParser.Parse("2026", German);
        var day = SearchParser.Parse("2026-12-10", German);

        Assert.Equal((new DateTime(2026, 1, 1), new DateTime(2027, 1, 1)), (year.From, year.To));
        Assert.Equal((new DateTime(2026, 12, 10), new DateTime(2026, 12, 11)), (day.From, day.To));
    }

    [Theory]
    [InlineData("0000-01")]
    [InlineData("0000-01-01")]
    [InlineData("9999-12")]
    [InlineData("9999-12-31")]
    public void A_date_outside_the_calendar_is_a_plain_term(string text)
    {
        var q = SearchParser.Parse(text, German);

        Assert.Equal([text], q.Terms);
        Assert.Null(q.From);
    }

    [Fact]
    public void Month_name_alone_matches_that_month_in_any_year()
    {
        var q = SearchParser.Parse("Mai", German);

        Assert.Equal(5, q.MonthOfYear);
        Assert.Null(q.From);
    }

    [Fact]
    public void Other_words_are_terms_next_to_a_date()
    {
        var q = SearchParser.Parse("  Urlaub   SM-A566B 2026-07 ", German);

        Assert.Equal(["Urlaub", "SM-A566B"], q.Terms);
        Assert.Equal(new DateTime(2026, 7, 1), q.From);
    }
}
