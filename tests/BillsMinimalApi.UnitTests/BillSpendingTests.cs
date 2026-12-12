using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;
using BillsMinimalApi.Spending;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The rule that turns paid bills into spending: a bill has an expense exactly
/// when it is paid and is not a credit card payment.
/// </summary>
public sealed class BillSpendingTests
{
    private static Bill NewBill(bool paid, bool card = false) => new()
    {
        Id = 7,
        SpaceId = 42,
        PaidByUserId = paid ? "owner-1" : null,
        PayeeName = "PG&E",
        PaymentDue = 88.10m,
        DueDate = new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc),
        Category = SpendingCategory.Utilities,
        Paid = paid,
        IsCardPayment = card,
    };

    [Theory]
    [InlineData(true, false, false, SpendingChange.Add)]     // marked paid
    [InlineData(true, false, true, SpendingChange.Update)]   // edited while paid
    [InlineData(false, false, true, SpendingChange.Remove)]  // marked unpaid
    [InlineData(false, false, false, SpendingChange.None)]   // edited while unpaid
    [InlineData(true, true, false, SpendingChange.None)]     // card payment, paid
    [InlineData(true, true, true, SpendingChange.Remove)]    // card tick added to a paid bill
    [InlineData(false, true, true, SpendingChange.Remove)]
    [InlineData(false, true, false, SpendingChange.None)]
    public void Decide_follows_the_reconcile_table(bool paid, bool card, bool hasExpense, SpendingChange expected)
    {
        Assert.Equal(expected, BillSpending.Decide(NewBill(paid, card), hasExpense));
    }

    [Fact]
    public void A_new_expense_copies_the_bill_and_is_paid_on_the_given_date()
    {
        var bill = NewBill(paid: true);
        var date = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);

        var expense = BillSpending.NewExpense(bill, date);

        Assert.Equal("PG&E", expense.Merchant);
        Assert.Equal(88.10m, expense.Total);
        Assert.Equal(SpendingCategory.Utilities, expense.Category);
        Assert.True(expense.Paid);
        Assert.Equal(date, expense.Date);
        Assert.Equal(42, expense.SpaceId);
        Assert.Equal("owner-1", expense.PaidByUserId);
        Assert.Same(bill, expense.Bill);
        Assert.Empty(expense.Items);
    }

    [Fact]
    public void Mirror_copies_payee_amount_and_category_and_leaves_the_date()
    {
        var bill = NewBill(paid: true);
        var originalDate = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var expense = new Expense { Merchant = "Old", Total = 1m, Date = originalDate };

        BillSpending.Mirror(bill, expense);

        Assert.Equal("PG&E", expense.Merchant);
        Assert.Equal(88.10m, expense.Total);
        Assert.Equal(SpendingCategory.Utilities, expense.Category);
        Assert.Equal(originalDate, expense.Date);
    }

    [Fact]
    public void A_new_expense_from_a_bill_charged_to_a_card_is_pending()
    {
        var bill = NewBill(paid: true);
        bill.ChargedToCard = true;

        Assert.False(BillSpending.NewExpense(bill, bill.DueDate).Paid);
    }

    [Fact]
    public void Mirror_leaves_whether_the_expense_is_paid_alone()
    {
        // Once a bill has made it, clearing a pending expense is the Spending
        // page's business; an edit to the bill's amount must not undo it.
        var expense = new Expense { Paid = false };

        BillSpending.Mirror(NewBill(paid: true), expense);

        Assert.False(expense.Paid);
    }
}
