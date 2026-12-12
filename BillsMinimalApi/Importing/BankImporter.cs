using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using BillsMinimalApi.Spaces;
using BillsMinimalApi.Spending;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BillsMinimalApi.Importing;

/// <summary>
/// An import refused after it began: the account is not the user's (404), or
/// something a row matched changed since the file was read (409). Thrown inside
/// the transaction, so nothing of the import is kept.
/// </summary>
public sealed class ImportRefusedException(bool accountNotFound)
    : Exception(accountNotFound ? "The account was not found." : ImportMessages.Changed)
{
    public bool AccountNotFound { get; } = accountNotFound;
}

/// <summary>
/// Saves one import: each row's decision, and a bank row for each, in one
/// transaction under a per-user advisory lock. Each row's fingerprint is
/// computed here, never taken from the request.
/// </summary>
public static class BankImporter
{
    /// <summary>The unique index on (AccountId, Fingerprint).</summary>
    public const string FingerprintIndex = "IX_BankRows_AccountId_Fingerprint";

    /// <summary>A bank row's amount is numeric(12,2), so below ten billion.</summary>
    public const decimal AmountLimit = 10_000_000_000m;

    public static bool IsFingerprintTaken(DbUpdateException ex) =>
        ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: FingerprintIndex,
        };

    /// <summary>The 400 for a request the preview would never send, or null.</summary>
    public static string? Check(ImportRequest request)
    {
        var rows = request.Rows ?? new List<ImportRowDecision>();

        if (rows.Count > ImportLimits.MaxRows)
        {
            return ImportMessages.TooLarge;
        }

        if (request.Layout is { } layout
            && (layout.ColumnCount > ImportLimits.MaxColumns
                || (layout.Signature?.Length ?? 0) > ImportLimits.MaxSignatureLength
                || !layout.Fits(layout.ColumnCount)))
        {
            return ImportMessages.BadRows;
        }

        return rows.All(IsSound) ? null : ImportMessages.BadRows;
    }

    private static bool IsSound(ImportRowDecision row)
    {
        var description = ImportText.Collapse(row.Description ?? string.Empty);

        if (row.Date.Year < 1900
            || row.Amount == 0m
            || Math.Abs(row.Amount) >= AmountLimit
            || row.Amount != Math.Round(row.Amount, 2)
            || description.Length is 0 or > ImportLimits.MaxDescriptionLength
            || row.Occurrence < 1)
        {
            return false;
        }

        return row.Decision switch
        {
            ImportDecision.Add =>
                (row.StoreName ?? string.Empty).Trim().Length is >= 1 and <= ImportLimits.MaxStoreNameLength
                && Enum.IsDefined(row.Category),
            ImportDecision.Join => row.ExpenseId is not null && row.Version is not null,
            ImportDecision.PayBill => row.BillId is not null && row.Version is not null,
            ImportDecision.Skip => true,
            _ => false,
        };
    }

    /// <summary>
    /// Saves the import, or throws: <see cref="ImportRefusedException"/>, or
    /// the DbContext's own exception for a change that landed between reading
    /// a match and saving it. Either way nothing is kept.
    /// </summary>
    public static async Task<ImportOutcome> ImportAsync(
        AppDbContext db,
        string ownerId,
        ImportRequest request,
        DateTime today,
        CancellationToken cancellationToken)
    {
        // The configured retrying strategy refuses a transaction it did not
        // start, so the whole unit runs through it, from a clear tracker each
        // try — as catch-up does.
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async ct =>
        {
            db.ChangeTracker.Clear();

            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            // One import per user at a time; concurrent edits or catch-up writes to
            // matched rows are caught by the Version concurrency check on SaveChanges.
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({ownerId}))", ct);

            var account = await db.BankAccounts.SingleOrDefaultAsync(a => a.Id == request.AccountId, ct)
                ?? throw new ImportRefusedException(accountNotFound: true);

            var memberSpaces = await db.SpaceMembers
                .AsNoTracking()
                .Where(m => m.UserId == ownerId)
                .Join(
                    db.Spaces.AsNoTracking(),
                    m => m.SpaceId,
                    s => s.Id,
                    (_, s) => new { s.Id, s.IsPersonal })
                .ToListAsync(ct);

            var rows = request.Rows ?? new List<ImportRowDecision>();
            var sharedSpaceIds = memberSpaces
                .Where(s => !s.IsPersonal)
                .Select(s => s.Id)
                .ToList();

            if (sharedSpaceIds.Count > 0
                && rows.Any(r => r.Decision is ImportDecision.PayBill or ImportDecision.Join))
            {
                // Acquire per-space advisory locks in ascending ID order after the
                // per-user lock so paying or joining a shared-space row serializes
                // with POST /restapi/spaces/{id}/leave without risking deadlock.
                await SplitRules.AcquireSpaceLocksAsync(db, sharedSpaceIds, ct);

                memberSpaces = await db.SpaceMembers
                    .AsNoTracking()
                    .Where(m => m.UserId == ownerId)
                    .Join(
                        db.Spaces.AsNoTracking(),
                        m => m.SpaceId,
                        s => s.Id,
                        (_, s) => new { s.Id, s.IsPersonal })
                    .ToListAsync(ct);
            }

            var memberSpaceIds = memberSpaces.Select(s => s.Id).ToHashSet();
            var personalSpaceId = memberSpaces.SingleOrDefault(s => s.IsPersonal)?.Id
                ?? throw new InvalidOperationException("Cannot import without a Personal space.");

            if (request.Layout is { } layout)
            {
                account.SaveLayout(layout);
            }

            var pendingExpenseSplits = new List<PendingExpenseSplits>();
            var outcome = await ApplyAsync(
                db, ownerId, personalSpaceId, memberSpaceIds, account,
                rows, today, pendingExpenseSplits, ct);

            await db.SaveChangesAsync(ct);

            if (pendingExpenseSplits.Count > 0)
            {
                foreach (var pending in pendingExpenseSplits)
                {
                    SplitRules.AddExpenseSplits(db, pending.Expense.Id, pending.UserIds);
                }

                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);

            return outcome;
        }, cancellationToken);
    }

    private static async Task<ImportOutcome> ApplyAsync(
        AppDbContext db,
        string ownerId,
        long personalSpaceId,
        HashSet<long> memberSpaceIds,
        BankAccount account,
        List<ImportRowDecision> rows,
        DateTime today,
        List<PendingExpenseSplits> pendingExpenseSplits,
        CancellationToken ct)
    {
        var prints = rows
            .Select(r => ImportText.Fingerprint(Day(r.Date), r.Amount, r.Description, r.Occurrence))
            .ToList();

        var stored = (await db.BankRows
                .Where(r => r.AccountId == account.Id && prints.Contains(r.Fingerprint))
                .Select(r => r.Fingerprint)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var toStore = new List<BankRow>();
        var madeHere = new List<(BankRow Row, Expense Expense)>();
        var claimedExpenses = new HashSet<long>();
        var claimedBills = new HashSet<long>();
        int added = 0, joined = 0, billsPaid = 0, skipped = 0, alreadyImported = 0;

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];

            // Imported before, perhaps by an import that ran while this one
            // waited for the lock; or sent twice in this request.
            if (stored.Contains(prints[i]) || !seen.Add(prints[i]))
            {
                alreadyImported++;
                continue;
            }

            var description = ImportText.Collapse(row.Description);
            var bankRow = new BankRow
            {
                AccountId = account.Id,
                Date = Day(row.Date),
                Amount = row.Amount,
                Description = description,
                Key = ImportText.Key(description),
                Fingerprint = prints[i],
            };

            switch (row.Decision)
            {
                case ImportDecision.Add:
                    var expense = new Expense
                    {
                        SpaceId = personalSpaceId,
                        PaidByUserId = ownerId,
                        Merchant = row.StoreName!.Trim(),
                        Date = bankRow.Date,
                        Total = row.Amount,
                        Category = row.Category,

                        // Chequing money has left the account; a card's is
                        // owed until the card is paid off. Refunds the same way.
                        Paid = account.Kind == AccountKind.Chequing,
                    };

                    db.Expenses.Add(expense);
                    madeHere.Add((bankRow, expense));
                    bankRow.Outcome = BankRowOutcome.Added;
                    added++;
                    break;

                case ImportDecision.Join:
                    bankRow.ExpenseId = await JoinAsync(
                        db, ownerId, memberSpaceIds, account.Kind, row, claimedExpenses, today, ct);
                    bankRow.Outcome = BankRowOutcome.Joined;
                    joined++;
                    break;

                case ImportDecision.PayBill:
                    bankRow.BillId = await PayBillAsync(
                        db, ownerId, memberSpaceIds, account.Kind, row, claimedBills, pendingExpenseSplits, ct);
                    bankRow.Outcome = BankRowOutcome.PaidBill;
                    billsPaid++;
                    break;

                default:
                    bankRow.Outcome = BankRowOutcome.Skipped;
                    skipped++;
                    break;
            }

            toStore.Add(bankRow);
        }

        // The expenses go in first so each bank row can name its own, and the
        // rows then go in in file order. One SaveChanges would put the rows
        // that name a new expense after all the others. Still one transaction.
        if (madeHere.Count > 0)
        {
            await db.SaveChangesAsync(ct);

            foreach (var (row, expense) in madeHere)
            {
                row.ExpenseId = expense.Id;
            }
        }

        db.BankRows.AddRange(toStore);

        return new ImportOutcome(added, joined, billsPaid, skipped, alreadyImported);
    }

    /// <summary>
    /// Joins the row to your expense, which keeps its name, category, items
    /// and photos. From a card, a paid expense is really on credit: it turns
    /// pending, or, when a bill made it, the bill is charged to the card
    /// through the bill's own rules.
    /// </summary>
    private static async Task<long> JoinAsync(
        AppDbContext db,
        string ownerId,
        HashSet<long> memberSpaceIds,
        AccountKind kind,
        ImportRowDecision row,
        HashSet<long> claimed,
        DateTime today,
        CancellationToken ct)
    {
        var expense = await db.Expenses
            .IgnoreQueryFilters()
            .Include(e => e.Bill)
            .SingleOrDefaultAsync(e => e.Id == row.ExpenseId, ct);

        if (expense is null
            || !memberSpaceIds.Contains(expense.SpaceId)
            || expense.PaidByUserId != ownerId
            || expense.Version != row.Version
            || expense.Total != row.Amount
            || !claimed.Add(expense.Id)

            // Added or joined by a bank row, or made by a bill a bank row paid.
            || await db.BankRows.AnyAsync(
                r => r.ExpenseId == expense.Id || (expense.BillId != null && r.BillId == expense.BillId), ct))
        {
            throw new ImportRefusedException(accountNotFound: false);
        }

        if (kind == AccountKind.CreditCard && expense.Paid)
        {
            if (expense.Bill is { } bill)
            {
                if (!bill.ChargedToCard)
                {
                    bill.ChargedToCard = true;
                    bill.Version++;
                    await BillSpending.ReconcileAsync(db, bill, today, ct);
                }
            }
            else
            {
                expense.Paid = false;
                expense.Version++;
            }
        }

        return expense.Id;
    }

    /// <summary>
    /// Marks the bill paid through the same rules as the bill PUT, so its
    /// spending is recorded once, dated the bank row's day. From a card it is
    /// charged to the card, unless it is a bill that pays a card off.
    /// </summary>
    private static async Task<long> PayBillAsync(
        AppDbContext db,
        string ownerId,
        HashSet<long> memberSpaceIds,
        AccountKind kind,
        ImportRowDecision row,
        HashSet<long> claimed,
        List<PendingExpenseSplits> pendingExpenseSplits,
        CancellationToken ct)
    {
        var bill = await db.Bills
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(b => b.Id == row.BillId, ct);

        if (bill is null
            || !memberSpaceIds.Contains(bill.SpaceId)
            || bill.Version != row.Version
            || bill.Paid
            || bill.PaymentDue != row.Amount
            || !claimed.Add(bill.Id))
        {
            throw new ImportRefusedException(accountNotFound: false);
        }

        bill.Paid = true;
        bill.PaidByUserId = ownerId;

        if (kind == AccountKind.CreditCard && !bill.IsCardPayment)
        {
            bill.ChargedToCard = true;
        }

        bill.Version++;
        var pending = await BillSpending.ReconcileAsync(db, bill, Day(row.Date), ct);
        if (pending is { } p)
        {
            pendingExpenseSplits.Add(p);
        }

        return bill.Id;
    }

    private static DateTime Day(DateTime date) => UtcDateTime.Normalize(date).Date;
}
