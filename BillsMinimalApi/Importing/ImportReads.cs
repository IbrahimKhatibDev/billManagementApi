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
        string ownerId,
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
            : await SortAsync(db, ownerId, account, file.Rows, cancellationToken);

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
    /// fingerprints, unpaid bills and caller-paid unjoined expenses across all
    /// spaces the caller belongs to, and the caller's learning history. Queries
    /// across space-scoped tables bypass the single-space filter explicitly and
    /// scope to the caller's memberships.</summary>
    private static async Task<SortedRows> SortAsync(
        AppDbContext db,
        string ownerId,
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

        var memberSpaces = await db.SpaceMembers
            .AsNoTracking()
            .Where(m => m.UserId == ownerId)
            .Join(
                db.Spaces.AsNoTracking(),
                m => m.SpaceId,
                s => s.Id,
                (_, s) => new { s.Id, s.Name, s.IsPersonal })
            .ToListAsync(cancellationToken);

        var memberSpaceIds = memberSpaces.Select(s => s.Id).ToList();
        var personalSpaceId = memberSpaces.SingleOrDefault(s => s.IsPersonal)?.Id ?? 0;
        var sharedSpaceNames = memberSpaces
            .Where(s => !s.IsPersonal)
            .ToDictionary(s => s.Id, s => s.Name);

        var stored = await db.BankRows
            .Where(r => r.AccountId == account.Id && prints.Contains(r.Fingerprint))
            .Select(r => r.Fingerprint)
            .ToListAsync(cancellationToken);

        var billsFrom = first.AddDays(-ImportSorting.BillWindowDays);
        var billsTo = last.AddDays(ImportSorting.BillWindowDays);

        var rawBills = await db.Bills
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(b => memberSpaceIds.Contains(b.SpaceId)
                && !b.Paid
                && b.DueDate >= billsFrom
                && b.DueDate <= billsTo)
            .Select(b => new { b.Id, b.SpaceId, b.PayeeName, b.DueDate, b.PaymentDue, b.IsCardPayment, b.Version })
            .ToListAsync(cancellationToken);

        var bills = rawBills
            .Select(b => new BillCandidate(
                b.Id,
                b.PayeeName,
                b.DueDate,
                b.PaymentDue,
                b.IsCardPayment,
                b.Version,
                sharedSpaceNames.GetValueOrDefault(b.SpaceId)))
            .ToList();

        var expensesFrom = first.AddDays(-ImportSorting.ExpenseDaysBefore);
        var expensesTo = last.AddDays(ImportSorting.ExpenseDaysAfter);

        // Caller-paid expenses across all spaces the caller belongs to, not one
        // a bank row already added or joined, nor one made by a bill a bank row paid.
        var rawExpenses = await db.Expenses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => memberSpaceIds.Contains(e.SpaceId)
                && e.PaidByUserId == ownerId
                && e.Date >= expensesFrom
                && e.Date <= expensesTo
                && !db.BankRows.Any(r => r.OwnerId == ownerId
                    && (r.ExpenseId == e.Id || (e.BillId != null && r.BillId == e.BillId))))
            .Select(e => new
            {
                e.Id,
                e.SpaceId,
                e.Merchant,
                e.Date,
                e.Total,
                e.Paid,
                e.BillId,
                BillChargedToCard = e.Bill != null && e.Bill.ChargedToCard,
                e.Version,
            })
            .ToListAsync(cancellationToken);

        var expenses = rawExpenses
            .Select(e => new ExpenseCandidate(
                e.Id,
                e.Merchant,
                e.Date,
                e.Total,
                e.Paid,
                e.BillId,
                e.BillChargedToCard,
                e.Version,
                sharedSpaceNames.GetValueOrDefault(e.SpaceId)))
            .ToList();

        // Newest first, so the newest teaches. IgnoreQueryFilters lets a row
        // whose expense was later moved into a shared space still teach while
        // the caller remains a member of that space.
        var added = await db.BankRows
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => r.OwnerId == ownerId
                && r.Outcome == BankRowOutcome.Added
                && r.Expense != null
                && memberSpaceIds.Contains(r.Expense.SpaceId)
                && keys.Contains(r.Key))
            .OrderByDescending(r => r.Id)
            .Select(r => new AddedHistory(r.Key, r.Expense!.Merchant, r.Expense.Category))
            .ToListAsync(cancellationToken);

        // Caller's Personal expenses plus caller-paid shared expenses, newest
        // first. Two short columns; the key is computed in .NET, so it cannot
        // be filtered on in SQL.
        var recorded = await db.Expenses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.SpaceId == personalSpaceId
                || (memberSpaceIds.Contains(e.SpaceId) && e.PaidByUserId == ownerId))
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
