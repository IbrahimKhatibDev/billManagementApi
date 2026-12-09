using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Every rule that ties bills to spending, through the real endpoints.
/// </summary>
public class BillSpendingRulesTests : ApiTestBase
{
    public BillSpendingRulesTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private async Task<BillDto> PutAsync(BillDto bill)
    {
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BillDto>())!;
    }

    [Fact]
    public async Task Marking_a_bill_paid_records_an_expense_dated_today()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paymentDue: 88.10m);
        bill.Category = SpendingCategory.Utilities;
        bill.Paid = true;

        await PutAsync(bill);

        var expense = await Fixture.ReadExpenseForBillAsync(bill.Id);
        Assert.NotNull(expense);
        Assert.Equal("PG&E", expense!.Merchant);
        Assert.Equal(88.10m, expense.Total);
        Assert.Equal(SpendingCategory.Utilities, expense.Category);
        Assert.True(expense.Paid);
        Assert.Equal(DateTime.UtcNow.Date, expense.Date);
    }

    [Fact]
    public async Task Creating_a_bill_already_paid_records_an_expense()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paid: true);

        Assert.NotNull(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Editing_a_paid_bill_updates_its_expense_and_keeps_the_date()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paymentDue: 88.10m, paid: true);
        await Fixture.ExecuteSqlAsync(
            $"UPDATE \"Expenses\" SET \"Date\" = '2026-10-01T00:00:00Z' WHERE \"BillId\" = {bill.Id}");

        bill.PayeeName = "Pacific Gas & Electric";
        bill.PaymentDue = 91.00m;
        bill.Category = SpendingCategory.Utilities;
        await PutAsync(bill);

        var expense = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.Equal("Pacific Gas & Electric", expense.Merchant);
        Assert.Equal(91.00m, expense.Total);
        Assert.Equal(SpendingCategory.Utilities, expense.Category);
        Assert.Equal(new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), expense.Date);
    }

    [Fact]
    public async Task Marking_a_bill_unpaid_removes_its_expense()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paid: true);
        bill.Paid = false;

        await PutAsync(bill);

        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Deleting_a_paid_bill_removes_its_expense()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paid: true);

        var response = await Client.DeleteAsync($"{Routes.Bills}/{bill.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await Fixture.ReadExpensesAsync());
    }

    [Fact]
    public async Task A_card_payment_never_records_an_expense()
    {
        var bill = await Fixture.CreateBillAsync("Visa", paymentDue: 1240m);
        bill.IsCardPayment = true;
        bill.Paid = true;

        await PutAsync(bill);

        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Ticking_card_payment_on_a_paid_bill_removes_the_expense_and_unticking_adds_it_back()
    {
        var bill = await Fixture.CreateBillAsync("Visa", paid: true);

        bill.IsCardPayment = true;
        bill = await PutAsync(bill);
        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));

        bill.IsCardPayment = false;
        await PutAsync(bill);
        Assert.NotNull(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task A_refused_bill_write_changes_no_spending()
    {
        var bill = await Fixture.CreateBillAsync("PG&E");
        var stale = bill.Version;

        bill.PayeeName = "First writer";
        await PutAsync(bill);

        // Still holding version 1, now marking it paid: the PUT is refused, and
        // the expense it would have recorded must not land either.
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", new BillDto
        {
            Id = bill.Id,
            PayeeName = "Second writer",
            DueDate = bill.DueDate,
            PaymentDue = bill.PaymentDue,
            Paid = true,
            Version = stale,
        });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }
}
