using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

public class ExpenseMarkPaidTests : ApiTestBase
{
    public ExpenseMarkPaidTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private async Task<ExpensePaidOutcome> MarkAsync(params long[] ids)
    {
        var response = await Client.PostAsJsonAsync(Routes.ExpensesPaid, new MarkPaidRequest { Ids = ids.ToList() });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<ExpensePaidOutcome>();
    }

    [Fact]
    public async Task Marks_the_pending_ones_and_skips_the_rest()
    {
        var a = await Fixture.CreateExpenseAsync("A", paid: false);
        var b = await Fixture.CreateExpenseAsync("B", paid: false);
        var c = await Fixture.CreateExpenseAsync("C", paid: true);

        var outcome = await MarkAsync(a.Id, b.Id, c.Id, 999_999);

        Assert.Equal(new ExpensePaidOutcome(2, 2), outcome);
        Assert.All(await Fixture.ReadExpensesAsync(), e => Assert.True(e.Paid));
    }

    [Fact]
    public async Task A_repeated_id_is_counted_once()
    {
        var a = await Fixture.CreateExpenseAsync("A", paid: false);

        Assert.Equal(new ExpensePaidOutcome(1, 0), await MarkAsync(a.Id, a.Id));
    }

    [Fact]
    public async Task Marking_bumps_the_version_so_an_open_form_cannot_overwrite_it()
    {
        var a = await Fixture.CreateExpenseAsync("A", paid: false);

        await MarkAsync(a.Id);

        a.Merchant = "Edited in a stale form";
        var response = await Client.PutAsJsonAsync($"{Routes.Expenses}/{a.Id}", a);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Another_users_ids_are_skipped_and_left_alone()
    {
        var theirs = await Fixture.CreateExpenseAsync("Theirs", paid: false, client: Fixture.OtherClient);

        Assert.Equal(new ExpensePaidOutcome(0, 1), await MarkAsync(theirs.Id));

        var stored = await Fixture.OtherClient.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{theirs.Id}");
        Assert.False(stored!.Paid);
    }

    [Fact]
    public async Task More_than_the_limit_is_400()
    {
        var ids = Enumerable.Range(1, MarkPaidRequest.MaxIds + 1).Select(i => (long)i).ToList();

        var response = await Client.PostAsJsonAsync(Routes.ExpensesPaid, new MarkPaidRequest { Ids = ids });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task An_empty_list_does_nothing()
    {
        Assert.Equal(new ExpensePaidOutcome(0, 0), await MarkAsync());
    }
}
