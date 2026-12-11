using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Dtos;
using Microsoft.AspNetCore.Http;

namespace BillsMinimalApi.Tests;

public class ExpenseValidationTests : ApiTestBase
{
    public ExpenseValidationTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private async Task AssertRejectedAsync(object payload, string field)
    {
        var response = await Client.PostAsJsonAsync(Routes.Expenses, payload);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field, await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await Fixture.ReadExpensesAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public Task A_blank_store_is_refused(string merchant) =>
        AssertRejectedAsync(new { merchant, date = "2026-11-03", total = 5m }, "Merchant");

    [Fact]
    public Task A_missing_date_is_refused() =>
        AssertRejectedAsync(new { merchant = "Corner Grocery", total = 5m }, "Date");

    [Fact]
    public async Task A_zero_total_is_refused_with_its_sentence()
    {
        var response = await Client.PostAsJsonAsync(
            Routes.Expenses, new { merchant = "Corner Grocery", date = "2026-11-03", total = 0m });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>();
        var messages = problem!.Errors.Single(e => e.Key.Equals("Total", StringComparison.OrdinalIgnoreCase)).Value;

        Assert.Equal(new[] { "The total can't be zero." }, messages);
        Assert.Empty(await Fixture.ReadExpensesAsync());
    }

    [Fact]
    public Task An_undefined_category_is_refused() =>
        AssertRejectedAsync(
            new { merchant = "Corner Grocery", date = "2026-11-03", total = 5m, category = 99 },
            "Category");

    [Fact]
    public Task An_item_with_no_name_is_refused() =>
        AssertRejectedAsync(
            new
            {
                merchant = "Corner Grocery",
                date = "2026-11-03",
                total = 5m,
                items = new[] { new { name = "", amount = 1m } },
            },
            "Name");

    [Fact]
    public Task More_than_200_items_are_refused() =>
        AssertRejectedAsync(
            new
            {
                merchant = "Corner Grocery",
                date = "2026-11-03",
                total = 5m,
                items = Enumerable.Range(1, 201).Select(i => new { name = $"Item {i}", amount = 0.01m }),
            },
            "Items");
}
