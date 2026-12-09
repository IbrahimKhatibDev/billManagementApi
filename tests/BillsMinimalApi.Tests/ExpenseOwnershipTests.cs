using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>One user's expenses are another user's 404 — the same rule, and
/// the same reasoning, as <see cref="BillOwnershipTests"/>.</summary>
public class ExpenseOwnershipTests : ApiTestBase
{
    public ExpenseOwnershipTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    public static TheoryData<string, string> AnonymousRequests() => new()
    {
        { "GET", Routes.Expenses },
        { "GET", Routes.ExpenseSummary },
        { "GET", $"{Routes.Expenses}/1" },
        { "POST", Routes.Expenses },
        { "POST", Routes.ExpensesPaid },
        { "PUT", $"{Routes.Expenses}/1" },
        { "PUT", $"{Routes.Expenses}/1/date" },
        { "DELETE", $"{Routes.Expenses}/1" },
    };

    [Theory]
    [MemberData(nameof(AnonymousRequests))]
    public async Task Every_expense_route_rejects_a_request_with_no_token(string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);

        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(new { merchant = "Trespasser", date = "2026-11-03", total = 1m });
        }

        var response = await Fixture.AnonymousClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Another_users_expense_is_404_for_get_put_and_delete()
    {
        var theirs = await Fixture.CreateExpenseAsync("Their Store", client: Fixture.OtherClient);

        var get = await Client.GetAsync($"{Routes.Expenses}/{theirs.Id}");
        theirs.Merchant = "Mine now";
        var put = await Client.PutAsJsonAsync($"{Routes.Expenses}/{theirs.Id}", theirs);
        var delete = await Client.DeleteAsync($"{Routes.Expenses}/{theirs.Id}");

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);

        var stillTheirs = await Fixture.OtherClient.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{theirs.Id}");
        Assert.Equal("Their Store", stillTheirs!.Merchant);
    }
}
