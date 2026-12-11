using System.Text;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// Recognising the columns: values decide first, header names break ties.
/// </summary>
public sealed class LayoutGuessTests
{
    private static CsvTable Table(string text) => CsvTable.Read(Encoding.UTF8.GetBytes(text))!;

    private static ImportLayout Guess(string text, DateOrder? saved = null) => LayoutGuess.Guess(Table(text), saved)!;

    [Fact]
    public void A_file_with_a_header()
    {
        var layout = Guess(
            "Date,Description,Amount\n"
            + "12/03/2026,COFFEE,-4.35\n"
            + "12/04/2026,TEA,-3.10\n"
            + "12/05/2026,PAY,2000.00\n");

        Assert.True(layout.HasHeader);
        Assert.Equal(3, layout.ColumnCount);
        Assert.Equal(0, layout.DateColumn);
        Assert.Equal(new[] { 1 }, layout.DescriptionColumns);
        Assert.Equal(2, layout.AmountColumn);
        Assert.True(layout.MoneyOutIsNegative);
        Assert.Equal("Date,Description,Amount", layout.Signature);
    }

    [Fact]
    public void A_file_without_a_header()
    {
        var layout = Guess("12/03/2026,COFFEE,4.35\n12/04/2026,TEA,3.10\n");

        Assert.False(layout.HasHeader);
        Assert.Equal("no header, 3 columns", layout.Signature);
        Assert.Equal(2, layout.AmountColumn);
    }

    [Fact]
    public void One_signed_column_with_purchases_positive()
    {
        var layout = Guess("12/03/2026,COFFEE,4.35\n12/04/2026,TEA,3.10\n12/05/2026,PAYMENT,-50.00\n");

        Assert.False(layout.MoneyOutIsNegative);
    }

    [Fact]
    public void On_a_tie_negative_is_money_out()
    {
        var layout = Guess("12/03/2026,COFFEE,4.35\n12/05/2026,PAYMENT,-50.00\n");

        Assert.True(layout.MoneyOutIsNegative);
    }

    [Theory]
    [InlineData(new[] { "25/11/2026", "03/12/2026" }, null, DateOrder.DayMonthYear)]
    [InlineData(new[] { "11/25/2026", "12/03/2026" }, null, DateOrder.MonthDayYear)]
    [InlineData(new[] { "11/10/2026", "12/03/2026" }, DateOrder.DayMonthYear, DateOrder.DayMonthYear)]
    [InlineData(new[] { "11/10/2026", "12/03/2026" }, null, DateOrder.MonthDayYear)]
    [InlineData(new[] { "2026-12-03", "2026-12-04" }, null, DateOrder.YearMonthDay)]
    [InlineData(new[] { "Dec 3, 2026" }, null, DateOrder.MonthDayYear)]
    public void The_date_order(string[] dates, DateOrder? saved, DateOrder expected) =>
        Assert.Equal(expected, LayoutGuess.DecideOrder(dates, saved));

    [Fact]
    public void A_named_debit_and_credit_pair()
    {
        var layout = Guess(
            "Date,Description,Debit,Credit\n"
            + "12/03/2026,COFFEE,4.35,\n"
            + "12/04/2026,PAY,,2000.00\n");

        Assert.Null(layout.AmountColumn);
        Assert.Equal(2, layout.MoneyOutColumn);
        Assert.Equal(3, layout.MoneyInColumn);
    }

    [Fact]
    public void A_balance_is_ignored_by_its_name()
    {
        var layout = Guess(
            "Date,Description,Amount,Balance\n"
            + "12/03/2026,COFFEE,-4.35,10.00\n"
            + "12/04/2026,TEA,-3.10,99.00\n"
            + "12/05/2026,PAY,2000.00,5.00\n");

        Assert.Equal(2, layout.AmountColumn);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(3));
    }

    [Fact]
    public void A_balance_is_ignored_by_its_running_sum_even_before_the_amount()
    {
        var layout = Guess(
            "12/01/2026,COFFEE,95.65,-4.35\n"
            + "12/02/2026,TEA,92.55,-3.10\n"
            + "12/03/2026,PAY,192.55,100.00\n");

        Assert.Equal(3, layout.AmountColumn);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(2));
    }

    [Fact]
    public void Of_two_date_columns_the_transaction_date_wins()
    {
        var layout = Guess(
            "Posting Date,Transaction Date,Description,Amount\n"
            + "12/04/2026,12/03/2026,COFFEE,-4.35\n"
            + "12/05/2026,12/04/2026,TEA,-3.10\n");

        Assert.Equal(1, layout.DateColumn);
        Assert.Equal(new[] { 2 }, layout.DescriptionColumns);
    }

    [Fact]
    public void Of_two_unnamed_date_columns_the_first_wins()
    {
        var layout = Guess("12/03/2026,12/04/2026,COFFEE,-4.35\n12/04/2026,12/05/2026,TEA,-3.10\n");

        Assert.Equal(0, layout.DateColumn);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(1));
    }

    [Fact]
    public void A_column_the_same_on_every_row_is_ignored_from_three_rows()
    {
        var layout = Guess(
            "12/03/2026,Chequing,COFFEE,-4.35\n"
            + "12/04/2026,Chequing,TEA,-3.10\n"
            + "12/05/2026,Chequing,PAY,2000.00\n");

        Assert.Equal(new[] { 2 }, layout.DescriptionColumns);
    }

    [Fact]
    public void A_file_with_no_dates_or_no_money_has_no_layout()
    {
        Assert.Null(LayoutGuess.Guess(Table("Name,Amount\nCOFFEE,4.35\nTEA,3.10\n"), null));
        Assert.Null(LayoutGuess.Guess(Table("Date,Name\n12/03/2026,COFFEE\n12/04/2026,TEA\n"), null));
        Assert.Null(LayoutGuess.Guess(Table("Date,Description,Amount\n"), null));
    }

    [Fact]
    public void Columns_have_their_header_and_first_value()
    {
        var columns = LayoutGuess.Columns(Table("Date,,Amount\n12/03/2026,,4.35\n12/04/2026,TEA,3.10\n"));

        Assert.Equal(new[] { "Date", "Column 2", "Amount" }, columns.Select(c => c.Header));
        Assert.Equal(new[] { "12/03/2026", "TEA", "4.35" }, columns.Select(c => c.Sample));
        Assert.Equal(new[] { 0, 1, 2 }, columns.Select(c => c.Index));
    }

    [Fact]
    public void The_same_header_gives_the_same_signature_and_another_does_not()
    {
        var first = LayoutGuess.Signature(Table("Date,Description,Amount\n12/03/2026,COFFEE,-4.35\n"));
        var later = LayoutGuess.Signature(Table("Date,Description,Amount\n01/09/2027,TEA,-3.10\n"));
        var other = LayoutGuess.Signature(Table("Date,Details,Amount\n12/03/2026,COFFEE,-4.35\n"));

        Assert.Equal(first, later);
        Assert.NotEqual(first, other);
    }
}
