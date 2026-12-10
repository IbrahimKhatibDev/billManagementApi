using System.Text;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// Made-up files shaped like what RBC, TD, Scotiabank, BMO and CIBC exports
/// are generally known to look like, and one with French headers, each read
/// end to end. The live check confirms the shapes against real files.
/// </summary>
public sealed class BankSampleTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static (ImportLayout Layout, BankFile File) ReadAll(byte[] bytes)
    {
        var table = CsvTable.Read(bytes)!;
        var layout = LayoutGuess.Guess(table, null)!;
        return (layout, BankRowReader.Read(table, layout));
    }

    private static (ImportLayout Layout, BankFile File) ReadAll(string text) => ReadAll(Encoding.UTF8.GetBytes(text));

    private static void AssertRow(BankFileRow row, int line, DateTime date, decimal amount, string description)
    {
        Assert.Equal(line, row.Line);
        Assert.Equal(date, row.Date);
        Assert.Equal(amount, row.Amount);
        Assert.Equal(description, row.Description);
    }

    [Fact]
    public void Rbc_chequing()
    {
        var (layout, file) = ReadAll(
            "\"Account Type\",\"Account Number\",\"Transaction Date\",\"Cheque Number\",\"Description 1\",\"Description 2\",\"CAD$\",\"USD$\"\n"
            + "\"Chequing\",\"00102-1234567\",\"12/1/2026\",\"\",\"PAYROLL DEPOSIT\",\"MAPLE CORP\",2150.00,\n"
            + "\"Chequing\",\"00102-1234567\",\"12/3/2026\",\"\",\"TIM HORTONS #1234\",\"TORONTO ON\",-4.35,\n"
            + "\"Chequing\",\"00102-1234567\",\"12/4/2026\",\"\",\"LOBLAWS 1029\",\"TORONTO ON\",-84.12,\n"
            + "\"Chequing\",\"00102-1234567\",\"12/14/2026\",\"\",\"BILL PAYMENT\",\"ROGERS\",-85.00,\n");

        Assert.True(layout.HasHeader);
        Assert.Equal(2, layout.DateColumn);
        Assert.Equal(new[] { 4, 5 }, layout.DescriptionColumns);
        Assert.Equal(6, layout.AmountColumn);
        Assert.True(layout.MoneyOutIsNegative);
        Assert.Equal(DateOrder.MonthDayYear, layout.DateOrder);

        Assert.Equal(4, file.Rows.Count);
        AssertRow(file.Rows[0], 2, D(2026, 12, 1), -2150.00m, "PAYROLL DEPOSIT MAPLE CORP");
        AssertRow(file.Rows[1], 3, D(2026, 12, 3), 4.35m, "TIM HORTONS #1234 TORONTO ON");
        AssertRow(file.Rows[3], 5, D(2026, 12, 14), 85.00m, "BILL PAYMENT ROGERS");
    }

    [Fact]
    public void Td_credit_card_with_a_balance()
    {
        var (layout, file) = ReadAll(
            "12/02/2026,AMAZON.CA*AB12C3,42.99,,1042.99\n"
            + "12/03/2026,TIM HORTONS #1234 TORONTO ON,4.35,,1047.34\n"
            + "12/05/2026,PAYMENT - THANK YOU,,500.00,547.34\n"
            + "12/09/2026,AMAZON.CA*AB12C3,,42.99,504.35\n");

        Assert.False(layout.HasHeader);
        Assert.Equal("no header, 5 columns", layout.Signature);
        Assert.Equal(new[] { 1 }, layout.DescriptionColumns);
        Assert.Equal(2, layout.MoneyOutColumn);
        Assert.Equal(3, layout.MoneyInColumn);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(4));

        Assert.Equal(new[] { 42.99m, 4.35m, -500.00m, -42.99m }, file.Rows.Select(r => r.Amount));
        AssertRow(file.Rows[2], 3, D(2026, 12, 5), -500.00m, "PAYMENT - THANK YOU");
    }

    [Fact]
    public void Scotiabank_chequing()
    {
        var (layout, file) = ReadAll(
            "12/01/2026,2150.00,-,DEPOSIT,PAYROLL MAPLE CORP\n"
            + "12/03/2026,-4.35,-,POS PURCHASE,TIM HORTONS #1234 TORONTO ON\n"
            + "12/04/2026,-84.12,-,POS PURCHASE,LOBLAWS 1029 TORONTO ON\n"
            + "12/05/2026,-500.00,-,TRANSFER,TO VISA\n");

        Assert.Equal(1, layout.AmountColumn);
        Assert.Equal(new[] { 3, 4 }, layout.DescriptionColumns);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(2));

        AssertRow(file.Rows[1], 2, D(2026, 12, 3), 4.35m, "POS PURCHASE TIM HORTONS #1234 TORONTO ON");
        AssertRow(file.Rows[0], 1, D(2026, 12, 1), -2150.00m, "DEPOSIT PAYROLL MAPLE CORP");
    }

    [Fact]
    public void Bmo_credit_card_with_lines_above_the_table()
    {
        var (layout, file) = ReadAll(
            "Following data is valid as of 20261210093015 (Year/Month/Day/Hour/Minute/Second)\n"
            + "\n"
            + "Item #,Card #,Transaction Date,Posting Date,Transaction Amount,Description\n"
            + "1,'4520********1234',20261202,20261203,42.99,AMAZON.CA*AB12C3\n"
            + "2,'4520********1234',20261203,20261204,4.35,TIM HORTONS #1234 TORONTO ON\n"
            + "3,'4520********1234',20261204,20261205,84.12,LOBLAWS 1029 TORONTO ON\n"
            + "4,'4520********1234',20261205,20261205,-500.00,PAYMENT RECEIVED - THANK YOU\n"
            + "5,'4520********1234',20261208,20261209,-42.99,AMAZON.CA*AB12C3\n");

        Assert.True(layout.HasHeader);
        Assert.Equal(2, layout.DateColumn);
        Assert.Equal(4, layout.AmountColumn);
        Assert.False(layout.MoneyOutIsNegative);
        Assert.Equal(new[] { 5 }, layout.DescriptionColumns);
        Assert.Equal(DateOrder.YearMonthDay, layout.DateOrder);

        Assert.Equal(5, file.Rows.Count);
        AssertRow(file.Rows[0], 4, D(2026, 12, 2), 42.99m, "AMAZON.CA*AB12C3");
        AssertRow(file.Rows[3], 7, D(2026, 12, 5), -500.00m, "PAYMENT RECEIVED - THANK YOU");
    }

    [Fact]
    public void Cibc_chequing()
    {
        var (layout, file) = ReadAll(
            "2026-12-01,PAYROLL DEPOSIT MAPLE CORP,,2150.00\n"
            + "2026-12-03,TIM HORTONS #1234 TORONTO ON,4.35,\n"
            + "2026-12-04,LOBLAWS 1029 TORONTO ON,84.12,\n"
            + "2026-12-05,INTERNET BILL PAY ROGERS,85.00,\n");

        Assert.Equal(2, layout.MoneyOutColumn);
        Assert.Equal(3, layout.MoneyInColumn);
        Assert.Equal(DateOrder.YearMonthDay, layout.DateOrder);
        Assert.Equal(new[] { -2150.00m, 4.35m, 84.12m, 85.00m }, file.Rows.Select(r => r.Amount));
    }

    [Fact]
    public void Cibc_credit_card_with_masked_card_numbers()
    {
        var (layout, file) = ReadAll(
            "2026-12-02,AMAZON.CA*AB12C3,42.99,,4500********1234\n"
            + "2026-12-03,TIM HORTONS #1234 TORONTO ON,4.35,,4500********5678\n"
            + "2026-12-05,PAYMENT THANK YOU/PAIEMENT MERCI,,500.00,4500********1234\n");

        Assert.Equal(new[] { 1 }, layout.DescriptionColumns);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(4));
        Assert.Equal("PAYMENT THANK YOU/PAIEMENT MERCI", file.Rows[2].Description);
    }

    [Fact]
    public void French_headers_in_windows_1252_with_decimal_commas()
    {
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes(
            "Date de l'opération;Description;Retrait;Dépôt;Solde\n"
            + "2026-12-01;DÉPÔT PAIE MAPLE CORP;;2150,00;3150,00\n"
            + "2026-12-03;TIM HORTONS #1234 MONTRÉAL QC;4,35;;3145,65\n"
            + "2026-12-04;MÉTRO 123 MONTRÉAL QC;84,12;;3061,53\n");

        var (layout, file) = ReadAll(bytes);

        Assert.True(layout.HasHeader);
        Assert.Equal(2, layout.MoneyOutColumn);
        Assert.Equal(3, layout.MoneyInColumn);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(4));

        AssertRow(file.Rows[0], 2, D(2026, 12, 1), -2150.00m, "DÉPÔT PAIE MAPLE CORP");
        AssertRow(file.Rows[2], 4, D(2026, 12, 4), 84.12m, "MÉTRO 123 MONTRÉAL QC");
        Assert.Equal("Métro Montréal", ImportText.StoreName(file.Rows[2].Description));
    }
}
