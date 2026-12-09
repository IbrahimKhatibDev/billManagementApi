using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// The one thing a person may change on an expense a bill recorded: the day.
/// Paying a bill late can put its expense in the wrong month, and nothing else
/// about it is the person's to edit — see ExpenseCrudTests for the 409 on every
/// other write.
/// </summary>
public class ExpenseDateTests : ApiTestBase
{
    private static readonly DateTime October15 = new(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);

    public ExpenseDateTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private static string DateRoute(long id) => $"{Routes.Expenses}/{id}/date";

    private async Task<ExpenseDto> BillMadeExpenseAsync()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paymentDue: 88.10m, paid: true);
        var recorded = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;

        return (await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{recorded.Id}"))!;
    }

    [Fact]
    public async Task Changes_the_date_of_an_expense_a_bill_recorded()
    {
        var expense = await BillMadeExpenseAsync();

        var response = await Client.PutAsJsonAsync(DateRoute(expense.Id),
            new ExpenseDateDto { Date = October15, Version = expense.Version });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var changed = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(October15, changed.Date);
        Assert.Equal(DateTimeKind.Utc, changed.Date!.Value.Kind);
        Assert.Equal(expense.Version + 1, changed.Version);
        Assert.Equal(expense.BillId, changed.BillId);

        var read = (await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{expense.Id}"))!;
        Assert.Equal(October15, read.Date);
        Assert.Equal(expense.Version + 1, read.Version);
    }

    [Fact]
    public async Task A_time_of_day_is_cut_to_midnight_utc()
    {
        var expense = await BillMadeExpenseAsync();

        var response = await Client.PutAsJsonAsync(DateRoute(expense.Id), new
        {
            date = "2026-10-15T23:30:00Z",
            version = expense.Version,
        });

        var changed = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(October15, changed.Date);
    }

    [Fact]
    public async Task A_later_bill_edit_mirrors_the_total_but_keeps_the_edited_date()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paymentDue: 88.10m, paid: true);
        var recorded = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        var edited = await Client.PutAsJsonAsync(DateRoute(recorded.Id),
            new ExpenseDateDto { Date = October15, Version = recorded.Version });
        edited.EnsureSuccessStatusCode();

        bill.PaymentDue = 91.00m;
        var put = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);
        put.EnsureSuccessStatusCode();

        var expense = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.Equal(91.00m, expense.Total);
        Assert.Equal(October15, expense.Date);
    }

    [Fact]
    public async Task A_stale_version_is_409_and_the_date_is_unchanged()
    {
        var expense = await BillMadeExpenseAsync();

        var winner = await Client.PutAsJsonAsync(DateRoute(expense.Id),
            new ExpenseDateDto { Date = October15, Version = expense.Version });
        Assert.Equal(HttpStatusCode.OK, winner.StatusCode);

        var loser = await Client.PutAsJsonAsync(DateRoute(expense.Id),
            new ExpenseDateDto { Date = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc), Version = expense.Version });

        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        var stored = (await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{expense.Id}"))!;
        Assert.Equal(October15, stored.Date);
    }

    [Fact]
    public async Task Another_users_expense_is_404_and_stays_as_it_was()
    {
        var theirs = await Fixture.CreateExpenseAsync("Their Store", client: Fixture.OtherClient);

        var response = await Client.PutAsJsonAsync(DateRoute(theirs.Id),
            new ExpenseDateDto { Date = October15, Version = theirs.Version });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var stillTheirs = (await Fixture.OtherClient.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{theirs.Id}"))!;
        Assert.Equal(theirs.Date, stillTheirs.Date);
        Assert.Equal(theirs.Version, stillTheirs.Version);
    }

    [Fact]
    public async Task A_missing_date_is_400()
    {
        var expense = await BillMadeExpenseAsync();

        var response = await Client.PutAsJsonAsync(DateRoute(expense.Id), new { version = expense.Version });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Date", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        var stored = (await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{expense.Id}"))!;
        Assert.Equal(expense.Date, stored.Date);
    }

    [Fact]
    public async Task Works_on_a_purchase_too()
    {
        var purchase = await Fixture.CreateExpenseAsync("Corner Grocery");
        Assert.Null(purchase.BillId);

        var response = await Client.PutAsJsonAsync(DateRoute(purchase.Id),
            new ExpenseDateDto { Date = October15, Version = purchase.Version });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var changed = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(October15, changed.Date);
        Assert.Equal("Corner Grocery", changed.Merchant);
        Assert.Equal(purchase.Version + 1, changed.Version);
    }

    [Fact]
    public async Task The_rest_of_a_bill_made_expense_is_still_refused()
    {
        var expense = await BillMadeExpenseAsync();

        expense.Merchant = "Something else";
        var put = await Client.PutAsJsonAsync($"{Routes.Expenses}/{expense.Id}", expense);
        var delete = await Client.DeleteAsync($"{Routes.Expenses}/{expense.Id}");

        Assert.Equal(HttpStatusCode.Conflict, put.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
    }
}
