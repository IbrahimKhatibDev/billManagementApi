using System.Text;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// Bytes to a table: the encoding, the separator, RFC 4180 quoting, and the
/// lines a bank puts above the table.
/// </summary>
public sealed class CsvTableTests
{
    private static CsvTable Read(string text) => CsvTable.Read(Encoding.UTF8.GetBytes(text))!;

    [Theory]
    [InlineData(',')]
    [InlineData(';')]
    [InlineData('\t')]
    public void Each_separator_is_found(char separator)
    {
        var table = Read($"Date{separator}Description{separator}Amount\n2026-12-03{separator}COFFEE{separator}4.35\n");

        Assert.Equal(separator, table.Separator);
        Assert.Equal(3, table.ColumnCount);
        Assert.Equal(new[] { "2026-12-03", "COFFEE", "4.35" }, table.Records[1].Fields);
    }

    [Fact]
    public void Quoted_fields_keep_separators_quotes_and_line_breaks()
    {
        var table = Read(
            "Date,Description,Amount\r\n"
            + "2026-12-03,\"SMITH, JOHN \"\"JJ\"\"\",4.35\r\n"
            + "2026-12-04,\"TWO\r\nLINES\",5.00\r\n"
            + "2026-12-05,AFTER,6.00\r\n");

        Assert.Equal("SMITH, JOHN \"JJ\"", table.Records[1].Fields[1]);
        Assert.Equal("TWO\nLINES", table.Records[2].Fields[1]);
        Assert.Equal(3, table.Records[2].Line);
        Assert.Equal(5, table.Records[3].Line);
    }

    [Fact]
    public void Fields_are_trimmed()
    {
        var table = Read("Date , Amount \n 2026-12-03 ,  4.35\n");

        Assert.Equal(new[] { "Date", "Amount" }, table.Records[0].Fields);
        Assert.Equal(new[] { "2026-12-03", "4.35" }, table.Records[1].Fields);
    }

    [Fact]
    public void A_byte_order_mark_is_dropped()
    {
        var bytes = Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes("Date,Amount\n2026-12-03,4.35\n"))
            .ToArray();

        Assert.Equal("Date", CsvTable.Read(bytes)!.Records[0].Fields[0]);
    }

    [Fact]
    public void Bytes_that_are_not_utf8_are_read_as_windows_1252()
    {
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes("Date;Dépôt\n2026-12-03;4,35\n");

        var table = CsvTable.Read(bytes)!;

        Assert.Equal(';', table.Separator);
        Assert.Equal("Dépôt", table.Records[0].Fields[1]);
    }

    [Fact]
    public void Lines_above_the_table_and_blank_lines_are_skipped()
    {
        var table = Read(
            "Following data is valid as of 20261210093015\n"
            + "\n"
            + "Date,Description,Amount\n"
            + "\n"
            + "2026-12-03,COFFEE,4.35\n"
            + "2026-12-04,TEA,3.10\n");

        Assert.Equal(3, table.Records.Count);
        Assert.Equal("Date", table.Records[0].Fields[0]);
        Assert.Equal(3, table.Records[0].Line);
        Assert.Equal(6, table.Records[2].Line);
    }

    [Fact]
    public void An_empty_file_or_one_that_is_not_text_has_no_table()
    {
        Assert.Null(CsvTable.Read(Array.Empty<byte>()));
        Assert.Null(CsvTable.Read(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00, 0x1A }));
        Assert.Null(CsvTable.Read(Encoding.UTF8.GetBytes("just one line of words\n")));
    }

    [Fact]
    public void A_line_with_another_number_of_fields_is_set_aside_and_reading_carries_on()
    {
        var table = Read(
            "Date,Description,Amount\n"
            + "2026-12-03,COFFEE,4.35\n"
            + "2026-12-04,SMITH, JOHN,5.00\n"
            + "2026-12-05,TEA,3.10\n");

        Assert.Equal(',', table.Separator);
        Assert.Equal(new[] { 1, 2, 4 }, table.Records.Select(r => r.Line));
        Assert.All(table.Records, r => Assert.Equal(table.ColumnCount, r.Fields.Count));
        Assert.Equal(new[] { 3 }, table.SetAside);
    }

    [Fact]
    public void A_one_field_footer_is_set_aside_and_the_table_still_reads()
    {
        var table = Read(
            "Date,Description,Amount\n"
            + "2026-12-03,COFFEE,4.35\n"
            + "2026-12-04,TEA,3.10\n"
            + "End of report\n");

        Assert.Equal(3, table.Records.Count);
        Assert.Equal(new[] { 4 }, table.SetAside);
    }

    [Fact]
    public void Info_lines_above_the_table_are_dropped_and_not_set_aside()
    {
        var table = Read(
            "Following data is valid as of 20261210093015\n"
            + "Account,Chequing\n"
            + "Date,Description,Amount\n"
            + "2026-12-03,COFFEE,4.35\n"
            + "2026-12-04,TEA,3.10\n");

        Assert.Equal(new[] { 3, 4, 5 }, table.Records.Select(r => r.Line));
        Assert.Empty(table.SetAside);
    }

    [Fact]
    public void Decimal_commas_in_a_semicolon_file_do_not_make_it_a_comma_file()
    {
        var table = Read(
            "Date;Description;Amount\n"
            + "2026-12-03;COFFEE;4,35\n"
            + "2026-12-04;TEA;3,10\n"
            + "2026-12-05;SMITH, JOHN;5,00\n"
            + "2026-12-06;BREAD;2,50\n"
            + "2026-12-07;MILK;1,99\n");

        Assert.Equal(';', table.Separator);
        Assert.Equal(3, table.ColumnCount);
        Assert.Equal(6, table.Records.Count);
        Assert.Empty(table.SetAside);
    }

    [Fact]
    public void An_odd_line_straight_after_the_header_does_not_cost_the_header()
    {
        var table = Read(
            "Date,Description,Amount\n"
            + "2026-12-03,SMITH, JOHN,4.35\n"
            + "2026-12-04,COFFEE,5.00\n"
            + "2026-12-05,TEA,3.10\n"
            + "2026-12-06,BREAD,2.50\n");

        Assert.Equal("Date", table.Records[0].Fields[0]);
        Assert.Equal(new[] { 1, 3, 4, 5 }, table.Records.Select(r => r.Line));
        Assert.Equal(new[] { 2 }, table.SetAside);
    }

    [Fact]
    public void A_one_field_line_partway_through_keeps_every_row_around_it()
    {
        var table = Read(
            "Date,Description,Amount\n"
            + "2026-12-03,COFFEE,4.35\n"
            + "2026-12-04,TEA,3.10\n"
            + "Page 2\n"
            + "2026-12-05,BREAD,2.50\n"
            + "2026-12-06,MILK,1.99\n");

        Assert.Equal(new[] { 1, 2, 3, 5, 6 }, table.Records.Select(r => r.Line));
        Assert.Equal(new[] { 4 }, table.SetAside);
    }

    [Fact]
    public void When_two_runs_are_equally_long_the_later_one_gives_the_width()
    {
        var table = Read(
            "Date,Amount\n"
            + "2026-12-03,4.35\n"
            + "Date,Description,Amount\n"
            + "2026-12-04,COFFEE,3.10\n");

        Assert.Equal(3, table.ColumnCount);
        Assert.Equal(new[] { 3, 4 }, table.Records.Select(r => r.Line));
        Assert.Empty(table.SetAside);
    }

    [Fact]
    public void A_comma_wins_when_it_and_a_semicolon_score_alike()
    {
        var table = Read(
            "Date,Description;Amount\n"
            + "2026-12-03,COFFEE;4.35\n");

        Assert.Equal(',', table.Separator);
        Assert.Equal("Date", table.Records[0].Fields[0]);
    }
}
