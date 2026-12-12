using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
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
    /// Brings the bill's expense in line with the bill. <paramref name="paidOn"/>
    /// is the new expense's date, when there is one to make (see
    /// <see cref="NewExpense"/>). Stages the change on the
    /// DbContext and saves nothing — the caller's SaveChanges writes the bill and
    /// its expense together, so a refused bill write changes no spending either.
    /// </summary>
    public static async Task ReconcileAsync(
        AppDbContext db,
        Bill bill,
        DateTime paidOn,
        CancellationToken cancellationToken = default)
    {
        // A bill that has never been saved cannot have an expense yet.
        // IgnoreQueryFilters lets cross-space operations (bank import, multi-space
        // catch-up, space moves) find the bill's existing expense by unique BillId.
        var existing = bill.Id == 0
            ? null
            : await db.Expenses
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(e => e.BillId == bill.Id, cancellationToken);

        switch (Decide(bill, existing is not null))
        {
            case SpendingChange.Add:
                db.Expenses.Add(NewExpense(bill, paidOn));
                break;

            case SpendingChange.Update:
                Mirror(bill, existing!);

                // Turning the card flag on or off is the one bill edit that
                // changes whether its spending is on credit.
                var charged = db.Entry(bill).Property(b => b.ChargedToCard);
                if (charged.OriginalValue != charged.CurrentValue)
                {
                    existing!.Paid = !bill.ChargedToCard;
                }

                break;

            case SpendingChange.Remove:
                db.Expenses.Remove(existing!);
                break;
        }
    }
}
