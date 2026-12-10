using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// A refund is an expense with a negative total. It is stored as sent and
/// lowers its category's spending, and the month's.
/// </summary>
public sealed class RefundTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_refund_is_stored_with_its_negative_total()
    {
        var created = await Fixture.CreateExpenseAsync("Bookshop", total: -42.99m, date: D(2026, 11, 5));

        Assert.Equal(-42.99m, created.Total);
        Assert.Equal(-42.99m, Assert.Single(await Fixture.ReadExpensesAsync()).Total);
    }

    [Fact]
    public async Task An_expense_can_be_changed_into_a_refund()
    {
        var created = await Fixture.CreateExpenseAsync("Bookshop", total: 42.99m, date: D(2026, 11, 5));
        created.Total = -42.99m;

        var response = await Client.PutAsJsonAsync($"{Routes.Expenses}/{created.Id}", created);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(-42.99m, (await response.Content.ReadFromJsonAsync<ExpenseDto>())!.Total);
    }

    [Fact]
    public async Task A_refund_lowers_its_category_and_the_month()
    {
        await Fixture.CreateExpenseAsync("Bookshop", total: 100m, date: D(2026, 11, 3), category: SpendingCategory.Shopping);
        await Fixture.CreateExpenseAsync("Bookshop", total: -40m, date: D(2026, 11, 9), category: SpendingCategory.Shopping);

        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-11");

        Assert.Equal(60m, summary.Spent);
        Assert.Equal(60m, summary.Categories.Single(c => c.Category == SpendingCategory.Shopping).Total);
    }
}
