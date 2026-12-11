using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Importing;

/// <summary>
/// Recognises a bank file's columns. Values decide first; header names break
/// ties. In order:
/// <list type="number">
/// <item>the date column: at least 90% of rows hold a date; of two, the one
/// named Transaction (or Opération), otherwise the first;</item>
/// <item>columns ignored before the amount is decided: empty, named for
/// another currency, a balance (by name or running sum), the same on every row
/// (text, from three rows), only digits, *, X and dashes, or named Account,
/// Type, Card or Cheque (or Compte, Carte, Chèque);</item>
/// <item>the amount: a named Debit/Credit pair, else two money columns never
/// both filled and each filled somewhere (the left one money out), else one
/// signed column (one named Amount or Montant first);</item>
/// <item>the description: every other text column, in order.</item>
/// </list>
/// </summary>
public static class LayoutGuess
{
    /// <summary>The share of rows that must hold a date.</summary>
    public const double DateShare = 0.9;

    /// <summary>The share of a column's filled values that must be money.</summary>
    public const double MoneyShare = 0.9;

    private static readonly string[] OtherCurrency = { "USD", "US$" };
    private static readonly string[] BalanceNames = { "BALANCE", "SOLDE" };
    private static readonly string[] NumberNames = { "ACCOUNT", "TYPE", "CARD", "CHEQUE", "COMPTE", "CARTE" };
    private static readonly string[] MoneyOutNames = { "DEBIT", "WITHDRAWAL", "RETRAIT" };
    private static readonly string[] MoneyInNames = { "CREDIT", "DEPOSIT", "DEPOT" };
    private static readonly string[] AmountNames = { "AMOUNT", "MONTANT" };
    private static readonly string[] TransactionNames = { "TRANSACTION", "OPERATION" };

    /// <summary>The first record is a header when none of its values reads as
    /// a date or an amount.</summary>
    public static bool HasHeader(CsvTable table) =>
        table.Records[0].Fields.All(f => !ImportValues.LooksLikeDate(f) && !ImportValues.TryReadMoney(f, out _));

    /// <summary>The header as read, fields joined with commas, or
    /// "no header, N columns". A later file with the same signature reuses the
    /// account's layout.</summary>
    public static string Signature(CsvTable table) =>
        HasHeader(table) ? string.Join(",", table.Records[0].Fields) : $"no header, {table.ColumnCount} columns";

    /// <summary>Each column's header (or "Column N") and first value, for the
    /// confirm step.</summary>
    public static List<ImportColumn> Columns(CsvTable table)
    {
        var hasHeader = HasHeader(table);
        var rows = table.Records.Skip(hasHeader ? 1 : 0).ToList();

        return Enumerable.Range(0, table.ColumnCount)
            .Select(c => new ImportColumn
            {
                Index = c,
                Header = hasHeader && table.Records[0].Fields[c].Length > 0
                    ? table.Records[0].Fields[c]
                    : $"Column {c + 1}",
                Sample = rows.Select(r => r.Fields[c]).FirstOrDefault(v => v.Length > 0) ?? string.Empty,
            })
            .ToList();
    }

    /// <summary>
    /// Day/month/year when any date's first part is above 12; month/day/year
    /// when any second part is; year/month/day for year-first dates; otherwise
    /// the account's saved order, and month/day/year on its first import.
    /// </summary>
    public static DateOrder DecideOrder(IEnumerable<string> dates, DateOrder? saved)
    {
        var values = dates.ToList();
        var parts = values
            .Select(ImportValues.DayMonthParts)
            .Where(p => p is not null)
            .Select(p => p!.Value)
            .ToList();

        if (parts.Any(p => p.First > 12))
        {
            return DateOrder.DayMonthYear;
        }

        if (parts.Any(p => p.Second > 12))
        {
            return DateOrder.MonthDayYear;
        }

        if (parts.Count == 0 && values.Any(ImportValues.IsYearFirst))
        {
            return DateOrder.YearMonthDay;
        }

        return saved ?? DateOrder.MonthDayYear;
    }

    /// <summary>The layout of a file, or null when it has no rows, no date
    /// column, no money column or no description.</summary>
    public static ImportLayout? Guess(CsvTable table, DateOrder? savedOrder)
    {
        var hasHeader = HasHeader(table);
        var headers = hasHeader ? table.Records[0].Fields : null;
        var rows = table.Records.Skip(hasHeader ? 1 : 0).Select(r => r.Fields).ToList();
        var width = table.ColumnCount;

        if (rows.Count == 0)
        {
            return null;
        }

        bool Named(int column, string[] words)
        {
            if (headers is null)
            {
                return false;
            }

            var header = ImportText.Fold(headers[column]);
            return words.Any(w => header.Contains(w, StringComparison.Ordinal));
        }

        List<string> Values(int column) => rows.Select(r => r[column]).ToList();

        List<string> Filled(int column) => rows.Select(r => r[column]).Where(v => v.Length > 0).ToList();

        bool IsMoney(int column)
        {
            var filled = Filled(column);
            return filled.Count > 0
                && filled.Count(v => ImportValues.TryReadMoney(v, out _)) >= MoneyShare * filled.Count;
        }

        var dateColumns = Enumerable.Range(0, width)
            .Where(c => Values(c).Count(ImportValues.LooksLikeDate) >= DateShare * rows.Count)
            .ToList();

        if (dateColumns.Count == 0)
        {
            return null;
        }

        var dateColumn = dateColumns.FirstOrDefault(c => Named(c, TransactionNames), dateColumns[0]);
        var others = Enumerable.Range(0, width).Except(dateColumns).ToList();

        var ignored = others
            .Where(c => Filled(c).Count == 0
                || Named(c, OtherCurrency)
                || Named(c, BalanceNames)
                || Named(c, NumberNames)
                || (!IsMoney(c) && rows.Count >= 3 && Values(c).Distinct().Count() == 1)
                || (!IsMoney(c) && Filled(c).All(IsNumberLike)))
            .ToHashSet();

        var money = others.Where(c => !ignored.Contains(c) && IsMoney(c)).ToList();
        var balances = money.Where(c => IsRunningBalance(rows, c, money)).ToList();
        money.RemoveAll(balances.Contains);

        int? amountColumn = null;
        int? moneyOutColumn = null;
        int? moneyInColumn = null;

        var namedOut = money.Where(c => Named(c, MoneyOutNames)).ToList();
        var namedIn = money.Where(c => Named(c, MoneyInNames)).ToList();

        if (namedOut.Count > 0 && namedIn.Count > 0 && namedOut[0] != namedIn[0])
        {
            moneyOutColumn = namedOut[0];
            moneyInColumn = namedIn[0];
        }
        else if (UnnamedPair(rows, money) is { } pair)
        {
            moneyOutColumn = pair.Out;
            moneyInColumn = pair.In;
        }
        else if (money.Count > 0)
        {
            amountColumn = money.FirstOrDefault(c => Named(c, AmountNames), money[0]);
        }
        else
        {
            return null;
        }

        // Every remaining text column; leftover money columns are not text.
        var description = others.Where(c => !ignored.Contains(c) && !IsMoney(c)).ToList();

        if (description.Count == 0)
        {
            return null;
        }

        // With one signed column, the sign more rows use is money out, since
        // most rows are purchases; on a tie, negative.
        var moneyOutIsNegative = true;

        if (amountColumn is { } single)
        {
            var amounts = Values(single)
                .Select(v => ImportValues.TryReadMoney(v, out var amount) ? amount : 0m)
                .ToList();

            moneyOutIsNegative = amounts.Count(a => a < 0) >= amounts.Count(a => a > 0);
        }

        return new ImportLayout
        {
            HasHeader = hasHeader,
            ColumnCount = width,
            DateColumn = dateColumn,
            DescriptionColumns = description,
            AmountColumn = amountColumn,
            MoneyOutColumn = moneyOutColumn,
            MoneyInColumn = moneyInColumn,
            DateOrder = DecideOrder(Values(dateColumn), savedOrder),
            MoneyOutIsNegative = moneyOutIsNegative,
            Signature = Signature(table),
        };
    }

    /// <summary>Account, card and cheque numbers: only digits, *, X and dashes.</summary>
    private static bool IsNumberLike(string value) =>
        value.All(c => char.IsAsciiDigit(c) || c is '*' or 'X' or 'x' or '-');

    /// <summary>Two money columns never both filled on a row and each filled
    /// on some row: the left one is money out.</summary>
    private static (int Out, int In)? UnnamedPair(List<IReadOnlyList<string>> rows, List<int> money)
    {
        foreach (var left in money)
        {
            foreach (var right in money.Where(c => c > left))
            {
                if (rows.All(r => r[left].Length == 0 || r[right].Length == 0)
                    && rows.Any(r => r[left].Length > 0)
                    && rows.Any(r => r[right].Length > 0))
                {
                    return (left, right);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// A money column, filled on every row, in which each value is the
    /// previous one plus that row's amount — read from another money column, or
    /// from a pair as money in minus money out — in either sign convention and
    /// for rows oldest-first or newest-first.
    /// </summary>
    private static bool IsRunningBalance(List<IReadOnlyList<string>> rows, int column, List<int> money)
    {
        if (rows.Count < 2)
        {
            return false;
        }

        var balance = new decimal[rows.Count];

        for (var i = 0; i < rows.Count; i++)
        {
            if (!ImportValues.TryReadMoney(rows[i][column], out balance[i]))
            {
                return false;
            }
        }

        var changes = new List<decimal[]>();
        var candidates = money.Where(c => c != column).ToList();

        foreach (var a in candidates)
        {
            changes.Add(rows.Select(r => MoneyOrZero(r[a])).ToArray());

            foreach (var b in candidates.Where(c => c > a))
            {
                changes.Add(rows.Select(r => MoneyOrZero(r[b]) - MoneyOrZero(r[a])).ToArray());
            }
        }

        return changes.Any(change =>
            Steps(balance, i => change[i])
            || Steps(balance, i => -change[i])
            || Steps(balance, i => change[i - 1])
            || Steps(balance, i => -change[i - 1]));
    }

    private static bool Steps(decimal[] balance, Func<int, decimal> step) =>
        Enumerable.Range(1, balance.Length - 1).All(i => balance[i] - balance[i - 1] == step(i));

    private static decimal MoneyOrZero(string value) =>
        ImportValues.TryReadMoney(value, out var amount) ? amount : 0m;
}
