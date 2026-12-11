using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// The migration that adds the ledger records every bill already paid at that
/// moment. The migration itself ran on an empty database when the host booted,
/// so these run the same SQL again against bills arranged for the purpose.
/// <para>
/// Each test empties Expenses after arranging its bills: once paying a bill
/// records an expense on its own, the bills arrive with expenses already, and
/// the backfill's job is precisely the bills that have none.
/// </para>
/// </summary>
public class ExpenseBackfillTests : ApiTestBase
{
    public ExpenseBackfillTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private Task ForgetExpensesAsync() => Fixture.ExecuteSqlAsync("DELETE FROM \"Expenses\"");

    [Fact]
    public async Task A_paid_bill_with_no_expense_gets_one_dated_its_due_date()
    {
        var due = new DateTime(2026, 9, 14, 0, 0, 0, DateTimeKind.Utc);
        var bill = await Fixture.CreateBillAsync("City Water", paymentDue: 61.20m, paid: true, dueDate: due);
        await ForgetExpensesAsync();

        await Fixture.ExecuteSqlAsync(ExpenseBackfill.Sql);

        var expense = await Fixture.ReadExpenseForBillAsync(bill.Id);

        Assert.NotNull(expense);
        Assert.Equal("City Water", expense!.Merchant);
        Assert.Equal(61.20m, expense.Total);
        Assert.Equal(due, expense.Date);
        Assert.Equal(SpendingCategory.Other, expense.Category);
        Assert.True(expense.Paid);
        Assert.Equal(Fixture.PersonalSpaceId, expense.SpaceId);
        Assert.Equal(Fixture.OwnerId, expense.PaidByUserId);
        Assert.Equal(1, expense.Version);
    }

    [Fact]
    public async Task Unpaid_bills_get_nothing()
    {
        var bill = await Fixture.CreateBillAsync("City Water", paid: false);
        await ForgetExpensesAsync();

        await Fixture.ExecuteSqlAsync(ExpenseBackfill.Sql);

        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Card_payment_bills_get_nothing()
    {
        var response = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Visa",
            DueDate = new DateTime(2026, 9, 14, 0, 0, 0, DateTimeKind.Utc),
            PaymentDue = 900m,
            Paid = true,
            IsCardPayment = true,
        });
        response.EnsureSuccessStatusCode();
        var bill = (await response.Content.ReadFromJsonAsync<BillDto>())!;
        await ForgetExpensesAsync();

        await Fixture.ExecuteSqlAsync(ExpenseBackfill.Sql);

        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Running_it_twice_records_each_bill_once()
    {
        await Fixture.CreateBillAsync("City Water", paid: true);
        await ForgetExpensesAsync();

        await Fixture.ExecuteSqlAsync(ExpenseBackfill.Sql);
        await Fixture.ExecuteSqlAsync(ExpenseBackfill.Sql);

        Assert.Single(await Fixture.ReadExpensesAsync());
    }

    [Fact]
    public async Task An_expense_with_items_round_trips_in_receipt_order()
    {
        var purchase = Fixture.Purchase(
            "Corner Grocery",
            new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc),
            total: 12.40m,
            category: SpendingCategory.Groceries,
            items: new[] { "Bananas", "Milk", "Bread" });

        await Fixture.SaveExpensesAsync(purchase);

        var stored = Assert.Single(await Fixture.ReadExpensesAsync());

        Assert.Equal(new[] { "Bananas", "Milk", "Bread" },
            stored.Items.OrderBy(i => i.Position).Select(i => i.Name));
        Assert.Equal(SpendingCategory.Groceries, stored.Category);
        Assert.Null(stored.BillId);
    }
}
