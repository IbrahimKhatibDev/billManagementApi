using System.Text;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>A table and a layout to rows: amounts signed money-out positive,
/// occurrences counted, and the lines that could not be read.</summary>
public sealed class BankRowReaderTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static BankFile Read(string text)
    {
        var table = CsvTable.Read(Encoding.UTF8.GetBytes(text))!;
        return BankRowReader.Read(table, LayoutGuess.Guess(table, null)!);
    }

    [Fact]
    public void Money_out_is_positive_and_money_in_negative()
    {
        var file = Read("Date,Description,Amount\n12/03/2026,COFFEE,-4.35\n12/04/2026,TEA,-3.10\n12/05/2026,PAY,2000.00\n");

        Assert.Equal(new[] { 4.35m, 3.10m, -2000.00m }, file.Rows.Select(r => r.Amount));
    }

    [Fact]
    public void A_pair_gives_money_out_positive_and_money_in_negative()
    {
        var file = Read("Date,Description,Debit,Credit\n12/03/2026,COFFEE,4.35,\n12/04/2026,PAY,,2000.00\n");

        Assert.Equal(new[] { 4.35m, -2000.00m }, file.Rows.Select(r => r.Amount));
    }

    [Fact]
    public void Rows_that_cannot_be_read_are_listed_by_line()
    {
        // Too many rows are bad for the guess to find the columns (under 90%
        // read as dates), so the layout is the one an account would have saved.
        var table = CsvTable.Read(Encoding.UTF8.GetBytes(
            "Date,Description,Amount\n"
            + "12/03/2026,COFFEE,-4.35\n"
            + "someday,TEA,-3.10\n"
            + "12/05/2026,LUNCH,lots\n"
            + "12/06/2026,NOTHING,0.00\n"
            + "12/07/2026,,-9.00\n"
            + "12/08/2026,DINNER,-30.00\n"))!;
        var layout = new ImportLayout
        {
            HasHeader = true,
            ColumnCount = 3,
            DateColumn = 0,
            DescriptionColumns = new List<int> { 1 },
            AmountColumn = 2,
            DateOrder = DateOrder.MonthDayYear,
            MoneyOutIsNegative = true,
            Signature = "Date,Description,Amount",
        };

        var file = BankRowReader.Read(table, layout);

        Assert.Equal(new[] { 3, 4, 5, 6 }, file.Unreadable);
        Assert.Equal(new[] { 2, 7 }, file.Rows.Select(r => r.Line));
    }

    [Fact]
    public void Lines_the_table_set_aside_are_unreadable_too_in_line_order()
    {
        var file = Read(
            "Date,Description,Amount\n"
            + "12/03/2026,COFFEE,-4.35\n"
            + "12/04/2026,TEA,-3.10\n"
            + "12/05/2026,LUNCH,-12.00,extra\n"
            + "12/06/2026,DINNER,-30.00\n"
            + "12/07/2026,SNACK,-2.00\n"
            + "12/08/2026,BREAKFAST,-6.00\n"
            + "12/09/2026,PAY,2000.00\n"
            + "12/10/2026,TAXI,-15.00\n"
            + "12/11/2026,BOOKS,-20.00\n"
            + "12/12/2026,FUEL,-40.00\n"
            + "12/13/2026,GROCERIES,-lots\n"
            + "12/14/2026,PARKING,-5.00\n");

        Assert.Equal(new[] { 4, 12 }, file.Unreadable);
        Assert.Equal(new[] { 2, 3, 5, 6, 7, 8, 9, 10, 11, 13 }, file.Rows.Select(r => r.Line));
    }

    [Fact]
    public void Identical_rows_are_counted_as_occurrences()
    {
        var file = Read(
            "Date,Description,Amount\n"
            + "12/03/2026,COFFEE,-4.35\n"
            + "12/03/2026,coffee ,-4.35\n"
            + "12/03/2026,COFFEE,-2.00\n");

        Assert.Equal(new[] { 1, 2, 1 }, file.Rows.Select(r => r.Occurrence));
    }

    [Fact]
    public void Descriptions_are_joined_collapsed_and_cut_at_500()
    {
        var file = Read(
            "Date,Description 1,Description 2,Amount\n"
            + $"12/03/2026,TIM HORTONS  #1234,TORONTO ON,-4.35\n"
            + $"12/04/2026,{new string('A', 600)},,-3.10\n");

        Assert.Equal("TIM HORTONS #1234 TORONTO ON", file.Rows[0].Description);
        Assert.Equal(D(2026, 12, 3), file.Rows[0].Date);
        Assert.Equal(500, file.Rows[1].Description.Length);
    }
}
