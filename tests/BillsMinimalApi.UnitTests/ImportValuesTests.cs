using BillsMinimalApi.Contracts;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>Money and dates as Canadian banks write them.</summary>
public sealed class ImportValuesTests
{
    private static readonly DateTime December3 = new(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("84.12", 84.12)]
    [InlineData("$1,234.56", 1234.56)]
    [InlineData("1 234,56", 1234.56)]
    [InlineData("1.234,56", 1234.56)]
    [InlineData("4,35", 4.35)]
    [InlineData("1,234", 1234)]
    [InlineData("-4.35", -4.35)]
    [InlineData("-$4.35", -4.35)]
    [InlineData("$-4.35", -4.35)]
    [InlineData("(42.99)", -42.99)]
    [InlineData("42.99-", -42.99)]
    [InlineData("+12", 12)]
    [InlineData("CAD 12.00", 12)]
    [InlineData(".50", 0.5)]
    public void Money_reads(string text, double expected)
    {
        Assert.True(ImportValues.TryReadMoney(text, out var amount));
        Assert.Equal((decimal)expected, amount);
    }

    [Theory]
    [InlineData("1\u00A0234,56", 1234.56)]
    [InlineData("1\u202F234,56", 1234.56)]
    [InlineData("-$\u00A04.35", -4.35)]
    [InlineData("\u00A0$1\u202F234.56", 1234.56)]
    public void Money_reads_with_non_breaking_spaces(string text, double expected)
    {
        Assert.True(ImportValues.TryReadMoney(text, out var amount));
        Assert.Equal((decimal)expected, amount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("abc")]
    [InlineData("00102-1234567")]
    [InlineData("4520********1234")]
    [InlineData("12345678901")]
    [InlineData("12/03/2026")]
    [InlineData("2026-12-03")]
    public void These_are_not_money(string text) => Assert.False(ImportValues.TryReadMoney(text, out _));

    [Theory]
    [InlineData("2026-12-03", DateOrder.DayMonthYear)]
    [InlineData("2026/12/03", DateOrder.DayMonthYear)]
    [InlineData("12/03/2026", DateOrder.MonthDayYear)]
    [InlineData("3/12/2026", DateOrder.DayMonthYear)]
    [InlineData("12-03-2026", DateOrder.MonthDayYear)]
    [InlineData("12/03/26", DateOrder.MonthDayYear)]
    [InlineData("03/12/26", DateOrder.DayMonthYear)]
    [InlineData("20261203", DateOrder.DayMonthYear)]
    [InlineData("Dec 3, 2026", DateOrder.DayMonthYear)]
    [InlineData("December 3, 2026", DateOrder.MonthDayYear)]
    [InlineData("Dec. 3, 2026", DateOrder.MonthDayYear)]
    [InlineData("03 Dec 2026", DateOrder.MonthDayYear)]
    [InlineData("3-Dec-2026", DateOrder.MonthDayYear)]
    [InlineData("3-Dec-26", DateOrder.MonthDayYear)]
    [InlineData("3 déc. 2026", DateOrder.MonthDayYear)]
    [InlineData("3 décembre 2026", DateOrder.MonthDayYear)]
    public void Every_format_reads_as_3_december_2026(string text, DateOrder order)
    {
        Assert.True(ImportValues.TryReadDate(text, order, out var date));
        Assert.Equal(December3, date);
        Assert.Equal(DateTimeKind.Utc, date.Kind);
    }

    [Theory]
    [InlineData("13/13/2026")]
    [InlineData("2026-02-30")]
    [InlineData("hello")]
    [InlineData("4.35")]
    [InlineData("1234")]
    [InlineData("Dec 2026")]
    public void These_are_not_dates(string text)
    {
        Assert.False(ImportValues.TryReadDate(text, DateOrder.MonthDayYear, out _));
        Assert.False(ImportValues.TryReadDate(text, DateOrder.DayMonthYear, out _));
    }

    [Fact]
    public void A_date_with_a_day_above_12_reads_only_one_way()
    {
        Assert.True(ImportValues.LooksLikeDate("25/11/2026"));
        Assert.False(ImportValues.TryReadDate("25/11/2026", DateOrder.MonthDayYear, out _));
    }

    [Theory]
    [InlineData("12/03/2026", 12, 3)]
    [InlineData("3-12-26", 3, 12)]
    public void A_year_last_date_gives_its_first_two_parts(string text, int first, int second) =>
        Assert.Equal((first, second), ImportValues.DayMonthParts(text));

    [Theory]
    [InlineData("2026-12-03")]
    [InlineData("20261203")]
    [InlineData("Dec 3, 2026")]
    public void Other_dates_give_no_parts(string text) => Assert.Null(ImportValues.DayMonthParts(text));

    [Theory]
    [InlineData("2026-12-03", true)]
    [InlineData("20261203", true)]
    [InlineData("12/03/2026", false)]
    [InlineData("Dec 3, 2026", false)]
    public void Year_first_dates_are_known(string text, bool expected) =>
        Assert.Equal(expected, ImportValues.IsYearFirst(text));
}
