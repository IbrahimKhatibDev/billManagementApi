using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// A bill charged to a card is spending on credit: its expense stays Pending
/// until it is marked paid on the Spending page, like a card purchase.
/// </summary>
public sealed class ChargedToCardTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private async Task<BillDto> CreateAsync(bool paid, bool chargedToCard = true)
    {
        var response = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Netflix",
            DueDate = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc),
            PaymentDue = 16.99m,
            Paid = paid,
            ChargedToCard = chargedToCard,
        });

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BillDto>())!;
    }

    private async Task<BillDto> PutAsync(BillDto bill)
    {
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BillDto>())!;
    }

    [Fact]
    public async Task A_paid_bill_charged_to_a_card_records_a_pending_expense()
    {
        var bill = await CreateAsync(paid: true);

        var expense = await Fixture.ReadExpenseForBillAsync(bill.Id);

        Assert.NotNull(expense);
        Assert.False(expense!.Paid);
    }

    [Fact]
    public async Task Marking_a_charged_bill_paid_records_it_pending()
    {
        var bill = await CreateAsync(paid: false);
        bill.Paid = true;

        await PutAsync(bill);

        Assert.False((await Fixture.ReadExpenseForBillAsync(bill.Id))!.Paid);
    }

    [Fact]
    public async Task Turning_the_flag_off_makes_the_expense_paid_and_on_makes_it_pending()
    {
        var bill = await CreateAsync(paid: true);

        bill.ChargedToCard = false;
        bill = await PutAsync(bill);
        Assert.True((await Fixture.ReadExpenseForBillAsync(bill.Id))!.Paid);

        bill.ChargedToCard = true;
        await PutAsync(bill);
        Assert.False((await Fixture.ReadExpenseForBillAsync(bill.Id))!.Paid);
    }

    [Fact]
    public async Task Clearing_the_expense_survives_later_edits_to_the_bill()
    {
        var bill = await CreateAsync(paid: true);
        var expense = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;

        var cleared = await Client.PostAsJsonAsync(Routes.ExpensesPaid, new MarkPaidRequest { Ids = { expense.Id } });
        cleared.EnsureSuccessStatusCode();

        bill.PaymentDue = 18.99m;
        await PutAsync(bill);

        var after = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.True(after.Paid);
        Assert.Equal(18.99m, after.Total);
    }

    [Fact]
    public async Task Both_card_flags_together_are_refused()
    {
        var created = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Visa",
            DueDate = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc),
            PaymentDue = 500m,
            IsCardPayment = true,
            ChargedToCard = true,
        });

        Assert.Equal(HttpStatusCode.BadRequest, created.StatusCode);
        Assert.Equal(BillMessages.BothCardFlags, await created.Content.ReadFromJsonAsync<string>());

        var bill = await CreateAsync(paid: false);
        bill.IsCardPayment = true;

        var updated = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);

        Assert.Equal(HttpStatusCode.BadRequest, updated.StatusCode);
        Assert.Equal(BillMessages.BothCardFlags, await updated.Content.ReadFromJsonAsync<string>());
    }

    [Fact]
    public async Task Reads_carry_the_flag_and_no_schedule()
    {
        var bill = await CreateAsync(paid: false);

        var read = (await Client.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{bill.Id}"))!;
        var page = await Fixture.GetPageAsync();

        Assert.True(read.ChargedToCard);
        Assert.Null(read.Repeat);
        Assert.True(Assert.Single(page.Items).ChargedToCard);
    }
}
