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

    [Theory]
    [InlineData("２０２６年１２月")]
    [InlineData("１２月 ２０２６")]
    [InlineData("２０２６-１２")]
    public void Full_width_digits_give_that_month(string text)
    {
        var q = SearchParser.Parse(text, new CultureInfo("ja-JP"));

        Assert.Equal((new DateTime(2026, 12, 1), new DateTime(2027, 1, 1)), (q.From, q.To));
        Assert.Empty(q.Terms);
    }

    [Theory]
    [InlineData("写真２")]
    [InlineData("٢٠٢٦-١٢")]
    public void Other_digits_stay_a_word(string text) =>
        Assert.Equal([text], SearchParser.Parse(text, German).Terms);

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

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("zh-Hans")]
    [InlineData("ru-RU")]
    [InlineData("es-ES")]
    [InlineData("pt-BR")]
    [InlineData("fr-FR")]
    [InlineData("ja-JP")]
    [InlineData("pl-PL")]
    [InlineData("ko-KR")]
    public void The_month_header_of_the_catalog_finds_that_month(string language)
    {
        var culture = new CultureInfo(language);

        var q = SearchParser.Parse(new DateTime(2026, 12, 1).ToString("Y", culture), culture);

        Assert.Equal((new DateTime(2026, 12, 1), new DateTime(2027, 1, 1)), (q.From, q.To));
        Assert.Empty(q.Terms);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("zh-Hans")]
    [InlineData("ru-RU")]
    [InlineData("es-ES")]
    [InlineData("pt-BR")]
    [InlineData("fr-FR")]
    [InlineData("ja-JP")]
    [InlineData("pl-PL")]
    [InlineData("ko-KR")]
    public void The_month_header_works_next_to_other_words(string language)
    {
        var culture = new CultureInfo(language);

        var q = SearchParser.Parse("Lisa " + new DateTime(2026, 12, 1).ToString("Y", culture) + " A56", culture);

        Assert.Equal((new DateTime(2026, 12, 1), new DateTime(2027, 1, 1)), (q.From, q.To));
        Assert.Equal(["Lisa", "A56"], q.Terms);
    }

    [Theory]
    [InlineData("zh-Hans", "5月")]
    [InlineData("ja-JP", "5月")]
    [InlineData("ko-KR", "5월")]
    [InlineData("ru-RU", "май")]
    public void A_month_is_found_as_it_is_written_in_that_language(string language, string text)
    {
        Assert.Equal(5, SearchParser.Parse(text, new CultureInfo(language)).MonthOfYear);
    }
}
