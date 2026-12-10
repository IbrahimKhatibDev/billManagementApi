using System.Globalization;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Importing;

/// <summary>One row of a bank file, read. Money out is positive, money in negative.</summary>
/// <param name="Occurrence">1 for the first row in the file with this date,
/// amount and description, 2 for the second, and so on.</param>
public sealed record BankFileRow(int Line, DateTime Date, decimal Amount, string Description, int Occurrence);

/// <summary>A file's rows, and the lines that could not be read.</summary>
public sealed record BankFile(IReadOnlyList<BankFileRow> Rows, IReadOnlyList<int> Unreadable);

public static class BankRowReader
{
    /// <summary>
    /// Every data record as a row. A record whose date or amount does not
    /// read, whose amount is zero, or whose description is empty is listed by
    /// its line instead, and does not stop the rest. The lines the table set
    /// aside are listed with them.
    /// </summary>
    public static BankFile Read(CsvTable table, ImportLayout layout)
    {
        var rows = new List<BankFileRow>();
        var unreadable = new List<int>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var record in table.Records.Skip(layout.HasHeader ? 1 : 0))
        {
            var fields = record.Fields;
            var description = Describe(fields, layout);

            if (!ImportValues.TryReadDate(fields[layout.DateColumn], layout.DateOrder, out var date)
                || AmountOf(fields, layout) is not { } amount
                || amount == 0m
                || description.Length == 0)
            {
                unreadable.Add(record.Line);
                continue;
            }

            var same = string.Create(
                CultureInfo.InvariantCulture,
                $"{date:yyyy-MM-dd}|{amount:0.00}|{ImportText.Normalize(description)}");

            var occurrence = seen[same] = seen.GetValueOrDefault(same) + 1;

            rows.Add(new BankFileRow(record.Line, date, amount, description, occurrence));
        }

        // Lines the table set aside (another number of fields) are unreadable
        // too; keep the list in line order, each line once.
        unreadable.AddRange(table.SetAside);

        return new BankFile(rows, unreadable.Distinct().Order().ToList());
    }

    private static string Describe(IReadOnlyList<string> fields, ImportLayout layout)
    {
        var text = ImportText.Collapse(string.Join(' ', layout.DescriptionColumns.Select(c => fields[c])));

        return text.Length > ImportLimits.MaxDescriptionLength
            ? text[..ImportLimits.MaxDescriptionLength].TrimEnd()
            : text;
    }

    /// <summary>Signed the import's way, or null when it does not read.</summary>
    private static decimal? AmountOf(IReadOnlyList<string> fields, ImportLayout layout)
    {
        if (layout.AmountColumn is { } column)
        {
            if (!ImportValues.TryReadMoney(fields[column], out var value))
            {
                return null;
            }

            return layout.MoneyOutIsNegative ? -value : value;
        }

        var outText = fields[layout.MoneyOutColumn!.Value];
        var inText = fields[layout.MoneyInColumn!.Value];
        var moneyOut = 0m;
        var moneyIn = 0m;

        if ((outText.Length == 0 && inText.Length == 0)
            || (outText.Length > 0 && !ImportValues.TryReadMoney(outText, out moneyOut))
            || (inText.Length > 0 && !ImportValues.TryReadMoney(inText, out moneyIn)))
        {
            return null;
        }

        // A pair's values are amounts: the column, not a sign, says which way
        // the money went.
        return Math.Abs(moneyOut) - Math.Abs(moneyIn);
    }
}
