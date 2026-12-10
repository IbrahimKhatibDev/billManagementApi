using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Importing;

/// <summary>A reading, or the sentence it was refused with.</summary>
public sealed record ReadAnswer(ImportReading? Reading, string? Refusal);

/// <summary>
/// Reads a file for an account and sorts its rows against what the database
/// holds. Stores nothing.
/// </summary>
public static class ImportReads
{
    /// <summary>How many rows the confirm step shows.</summary>
    public const int SampleRows = 5;

    /// <param name="given">The confirm step's layout, or null to use the
    /// account's saved one or recognise the columns afresh.</param>
    public static async Task<ReadAnswer> ReadAsync(
        AppDbContext db,
        BankAccount account,
        byte[] bytes,
        ImportLayout? given,
        CancellationToken cancellationToken)
    {
        if (bytes.Length > ImportLimits.MaxBytes)
        {
            return Refuse(ImportMessages.TooLarge);
        }

        if (CsvTable.Read(bytes) is not { } table)
        {
            return Refuse(ImportMessages.NoTable);
        }

        var hasHeader = LayoutGuess.HasHeader(table);

        if (table.Records.Count - (hasHeader ? 1 : 0) > ImportLimits.MaxRows)
        {
            return Refuse(ImportMessages.TooLarge);
        }

        var signature = LayoutGuess.Signature(table);
        var saved = account.ReadLayout();
        ImportLayout? layout;
        bool needsConfirming;

        if (given is not null)
        {
            // The header and signature are the file's, whatever was sent.
            given.HasHeader = hasHeader;
            given.Signature = signature;
            layout = given.Fits(table.ColumnCount) ? given : null;
            needsConfirming = true;
        }
        else if (saved is not null && saved.Signature == signature && saved.Fits(table.ColumnCount))
        {
            layout = saved;
            needsConfirming = false;
        }
        else
        {
            // A saved layout that does not fit may still carry a date order,
            // but not one that is not a DateOrder.
            DateOrder? savedOrder = saved is not null && Enum.IsDefined(saved.DateOrder) ? saved.DateOrder : null;
            layout = LayoutGuess.Guess(table, savedOrder);
            needsConfirming = true;
        }

        if (layout is null)
        {
            return Refuse(ImportMessages.NoTable);
        }

        var file = BankRowReader.Read(table, layout);

        // A layout from the confirm step may read nothing; the step then shows
        // an empty sample to fix. Otherwise a file with no readable row is not
        // a bank export.
        if (file.Rows.Count == 0 && given is null)
        {
            return Refuse(ImportMessages.NoTable);
        }

        var sorted = file.Rows.Count == 0
            ? new SortedRows(Array.Empty<ImportRowDto>(), 0)
            : await SortAsync(db, account, file.Rows, cancellationToken);

        return new ReadAnswer(
            new ImportReading
            {
                Layout = layout,
                NeedsConfirming = needsConfirming,
                Columns = LayoutGuess.Columns(table),
                Sample = file.Rows
                    .Take(SampleRows)
                    .Select(r => new ImportSampleRow { Line = r.Line, Date = r.Date, Description = r.Description, Amount = r.Amount })
                    .ToList(),
                Rows = sorted.Rows.ToList(),
                AlreadyImported = sorted.AlreadyImported,
                Unreadable = file.Unreadable.ToList(),
            },
            null);
    }

    private static ReadAnswer Refuse(string message) => new(null, message);

    /// <summary>Loads what the rows are sorted against: this account's stored
    /// fingerprints, unpaid bills and unjoined expenses near the file's dates,
    /// and the history to learn from. The ownership filter scopes every query.</summary>
    private static async Task<SortedRows> SortAsync(
        AppDbContext db,
        BankAccount account,
        IReadOnlyList<BankFileRow> rows,
        CancellationToken cancellationToken)
    {
        var first = rows.Min(r => r.Date);
        var last = rows.Max(r => r.Date);

        var prints = rows
            .Select(r => ImportText.Fingerprint(r.Date, r.Amount, r.Description, r.Occurrence))
            .ToList();

        var keys = rows
            .Select(r => ImportText.Key(r.Description))
            .Where(k => k.Length > 0)
            .Distinct()
            .ToList();

        var stored = await db.BankRows
            .Where(r => r.AccountId == account.Id && prints.Contains(r.Fingerprint))
            .Select(r => r.Fingerprint)
            .ToListAsync(cancellationToken);

        var billsFrom = first.AddDays(-ImportSorting.BillWindowDays);
        var billsTo = last.AddDays(ImportSorting.BillWindowDays);

        var bills = await db.Bills
            .AsNoTracking()
            .Where(b => !b.Paid && b.DueDate >= billsFrom && b.DueDate <= billsTo)
            .Select(b => new BillCandidate(b.Id, b.PayeeName, b.DueDate, b.PaymentDue, b.IsCardPayment, b.Version))
            .ToListAsync(cancellationToken);

        var expensesFrom = first.AddDays(-ImportSorting.ExpenseDaysBefore);
        var expensesTo = last.AddDays(ImportSorting.ExpenseDaysAfter);

        // Not one a bank row already added or joined, nor one made by a bill a
        // bank row paid.
        var expenses = await db.Expenses
            .AsNoTracking()
            .Where(e => e.Date >= expensesFrom && e.Date <= expensesTo
                && !db.BankRows.Any(r => r.ExpenseId == e.Id || (e.BillId != null && r.BillId == e.BillId)))
            .Select(e => new ExpenseCandidate(
                e.Id, e.Merchant, e.Date, e.Total, e.Paid, e.BillId, e.Bill != null && e.Bill.ChargedToCard, e.Version))
            .ToListAsync(cancellationToken);

        // Newest first, so the newest teaches.
        var added = await db.BankRows
            .AsNoTracking()
            .Where(r => r.Outcome == BankRowOutcome.Added && r.Expense != null && keys.Contains(r.Key))
            .OrderByDescending(r => r.Id)
            .Select(r => new AddedHistory(r.Key, r.Expense!.Merchant, r.Expense.Category))
            .ToListAsync(cancellationToken);

        // Every expense's name and category, newest first. Two short columns
        // of a personal ledger; the key is computed in .NET, so it cannot be
        // filtered on in SQL.
        var recorded = await db.Expenses
            .AsNoTracking()
            .OrderByDescending(e => e.Date)
            .ThenByDescending(e => e.Id)
            .Select(e => new ExpenseHistory(e.Merchant, e.Category))
            .ToListAsync(cancellationToken);

        return ImportSorting.Sort(
            account.Kind,
            rows,
            stored.ToHashSet(StringComparer.Ordinal),
            bills,
            expenses,
            ImportSorting.Learn(keys, added, recorded));
    }
}
