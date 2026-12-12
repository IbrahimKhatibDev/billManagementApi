using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using BillsMinimalApi.Spaces;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Spending;

public enum SpendingChange
{
    None,
    Add,
    Update,
    Remove,
}

/// <summary>
/// Split rows waiting for a newly-added synced <see cref="Expense"/> to receive
/// its database-generated <see cref="Expense.Id"/> before they can be inserted.
/// </summary>
public readonly record struct PendingExpenseSplits(Expense Expense, IReadOnlyCollection<string> UserIds);

/// <summary>
/// How a bill becomes spending.
/// <para>
/// A bill should have an expense exactly when it is paid and is not a credit
/// card payment. Its expense is Pending while the bill is charged to
/// a card. Every write to a bill reconciles against that one sentence:
/// the decision is <see cref="Decide"/>, pure so it is unit tested, and
/// <see cref="ReconcileAsync"/> applies it to the DbContext so the bill and its
/// expense commit in the caller's single SaveChanges.
/// </para>
/// </summary>
public static class BillSpending
{
    public static bool ShouldHaveExpense(Bill bill) => bill.Paid && !bill.IsCardPayment;

    public static SpendingChange Decide(Bill bill, bool hasExpense) =>
        (ShouldHaveExpense(bill), hasExpense) switch
        {
            (true, false) => SpendingChange.Add,
            (true, true) => SpendingChange.Update,
            (false, true) => SpendingChange.Remove,
            _ => SpendingChange.None,
        };

    /// <param name="date">
    /// The day it counts as spent: today for a bill being paid now, the due date
    /// for a bill that paid itself or that the seeder creates already paid, the
    /// bank row's date for a bill an import paid.
    /// </param>
    public static Expense NewExpense(Bill bill, DateTime date)
    {
        if (string.IsNullOrEmpty(bill.PaidByUserId))
        {
            throw new InvalidOperationException(
                "Cannot create an expense for a bill with no PaidByUserId.");
        }

        var expense = new Expense
        {
            // The navigation, not BillId: a bill created already paid has no id
            // yet, and EF fills the key in when both are saved.
            Bill = bill,
            SpaceId = bill.SpaceId,
            PaidByUserId = bill.PaidByUserId,
            Date = date,

            // On a card, it is spending on credit until the card is paid.
            Paid = !bill.ChargedToCard,
        };

        Mirror(bill, expense);
        return expense;
    }

    /// <summary>
    /// Copies what the expense shows from the bill. Not the date: an edit to a
    /// paid bill's amount does not move when it was paid. Not whether it is
    /// paid either: once the bill has made it, clearing a pending expense is the
    /// Spending page's to do, and an edit to the bill must not undo it.
    /// </summary>
    public static void Mirror(Bill bill, Expense expense)
    {
        expense.Merchant = bill.PayeeName;
        expense.Total = bill.PaymentDue;
        expense.Category = bill.Category;

        if (bill.SpaceId > 0)
        {
            expense.SpaceId = bill.SpaceId;
        }

        if (!string.IsNullOrEmpty(bill.PaidByUserId))
        {
            expense.PaidByUserId = bill.PaidByUserId;
        }
    }

    /// <summary>
    /// Brings the bill's expense (and its <see cref="ExpenseSplit"/> rows) in
    /// line with the bill. <paramref name="paidOn"/> is the new expense's date,
    /// when there is one to make (see <see cref="NewExpense"/>). Stages the
    /// change on the DbContext and saves nothing — the caller's SaveChanges
    /// writes the bill and its expense together, so a refused bill write
    /// changes no spending either. When a new expense with split rows is
    /// staged, returns <see cref="PendingExpenseSplits"/> so the caller can
    /// insert the split rows inside the same transaction once
    /// <see cref="Expense.Id"/> has been generated.
    /// </summary>
    public static Task<PendingExpenseSplits?> ReconcileAsync(
        AppDbContext db,
        Bill bill,
        DateTime paidOn,
        CancellationToken cancellationToken = default) =>
        ReconcileAsync(db, bill, paidOn, billSplitUserIds: null, cancellationToken);

    /// <inheritdoc cref="ReconcileAsync(AppDbContext, Bill, DateTime, CancellationToken)"/>
    public static async Task<PendingExpenseSplits?> ReconcileAsync(
        AppDbContext db,
        Bill bill,
        DateTime paidOn,
        IReadOnlyCollection<string>? billSplitUserIds,
        CancellationToken cancellationToken = default)
    {
        // A bill that has never been saved cannot have an expense yet.
        // Note: after db.Bills.Add(bill), EF assigns a negative temporary Id,
        // so check <= 0 or EntityState.Added rather than == 0.
        var isNewBill = bill.Id <= 0 || db.Entry(bill).State == EntityState.Added;

        // IgnoreQueryFilters lets cross-space operations (bank import, multi-space
        // catch-up, space moves) find the bill's existing expense by unique BillId.
        var existing = isNewBill
            ? null
            : await db.Expenses
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(e => e.BillId == bill.Id, cancellationToken);

        async Task<IReadOnlyCollection<string>> ResolveSplitsAsync()
        {
            if (billSplitUserIds is not null)
            {
                return billSplitUserIds;
            }

            if (isNewBill)
            {
                return Array.Empty<string>();
            }

            return await SplitRules.LoadBillSplitsAsync(db, bill.Id, cancellationToken);
        }

        switch (Decide(bill, existing is not null))
        {
            case SpendingChange.Add:
                var created = NewExpense(bill, paidOn);
                db.Expenses.Add(created);
                var splits = await ResolveSplitsAsync();
                return splits.Count > 0 ? new PendingExpenseSplits(created, splits) : null;

            case SpendingChange.Update:
                Mirror(bill, existing!);

                // Turning the card flag on or off is the one bill edit that
                // changes whether its spending is on credit.
                var charged = db.Entry(bill).Property(b => b.ChargedToCard);
                if (charged.OriginalValue != charged.CurrentValue)
                {
                    existing!.Paid = !bill.ChargedToCard;
                }

                await SplitRules.SyncExpenseSplitsAsync(
                    db, existing!.Id, await ResolveSplitsAsync(), cancellationToken);
                return null;

            case SpendingChange.Remove:
                db.Expenses.Remove(existing!);
                return null;

            default:
                return null;
        }
    }
}
