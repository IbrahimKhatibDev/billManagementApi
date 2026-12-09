using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Dtos;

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

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public Task A_total_that_is_not_positive_is_refused(decimal total) =>
        AssertRejectedAsync(new { merchant = "Corner Grocery", date = "2026-11-03", total }, "Total");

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
