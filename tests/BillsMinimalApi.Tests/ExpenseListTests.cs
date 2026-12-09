using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;

namespace BillsMinimalApi.Tests;

public class ExpenseListTests : ApiTestBase
{
    public ExpenseListTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private static DateTime Day(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_month_holds_only_its_own_days_newest_first()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("October 31", Day(2026, 10, 31)),
            Fixture.Purchase("November 1", Day(2026, 11, 1)),
            Fixture.Purchase("November 30", Day(2026, 11, 30)),
            Fixture.Purchase("December 1", Day(2026, 12, 1)));

        var list = await Fixture.GetExpensesAsync("month=2026-11");

        Assert.Equal(new[] { "November 30", "November 1" }, list.Items.Select(e => e.Merchant));
        Assert.Equal(2, list.TotalCount);
    }

    [Fact]
    public async Task No_month_means_the_current_month()
    {
        var today = DateTime.UtcNow.Date;
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("This month", DateTime.SpecifyKind(today, DateTimeKind.Utc)),
            Fixture.Purchase("Last year", DateTime.SpecifyKind(today.AddYears(-1), DateTimeKind.Utc)));

        var list = await Fixture.GetExpensesAsync();

        Assert.Equal("This month", Assert.Single(list.Items).Merchant);
    }

    [Fact]
    public async Task Search_matches_store_names_case_insensitively_across_months()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Corner Grocery", Day(2026, 3, 2)),
            Fixture.Purchase("CORNER GROCERY", Day(2026, 11, 2)),
            Fixture.Purchase("Fuel Stop", Day(2026, 11, 3)));

        var list = await Fixture.GetExpensesAsync("month=2026-11&search=corner");

        Assert.Equal(2, list.TotalCount);
        Assert.All(list.Items, e => Assert.Contains("corner", e.Merchant, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Search_matches_item_names()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("MegaMart", Day(2026, 6, 2), items: new[] { "Bananas", "Printer ink" }),
            Fixture.Purchase("Corner Grocery", Day(2026, 6, 3), items: new[] { "Bananas" }));

        var list = await Fixture.GetExpensesAsync("search=printer%20ink");

        Assert.Equal("MegaMart", Assert.Single(list.Items).Merchant);
    }

    [Fact]
    public async Task Search_reads_a_percent_sign_as_itself()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("50% Off Outlet", Day(2026, 6, 2)),
            Fixture.Purchase("500 Club", Day(2026, 6, 3)));

        var list = await Fixture.GetExpensesAsync("search=50%25");

        Assert.Equal("50% Off Outlet", Assert.Single(list.Items).Merchant);
    }

    [Fact]
    public async Task Category_and_pending_filter_the_month()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Taqueria", Day(2026, 11, 2), category: SpendingCategory.Dining, paid: false),
            Fixture.Purchase("Cafe", Day(2026, 11, 3), category: SpendingCategory.Dining, paid: true),
            Fixture.Purchase("Fuel Stop", Day(2026, 11, 4), category: SpendingCategory.GasTransport, paid: false));

        var dining = await Fixture.GetExpensesAsync("month=2026-11&category=Dining");
        var pending = await Fixture.GetExpensesAsync("month=2026-11&pending=true");
        var both = await Fixture.GetExpensesAsync("month=2026-11&category=Dining&pending=true");

        Assert.Equal(2, dining.TotalCount);
        Assert.Equal(2, pending.TotalCount);
        Assert.Equal("Taqueria", Assert.Single(both.Items).Merchant);
    }

    [Fact]
    public async Task A_search_is_capped_at_the_newest_200_with_the_true_count()
    {
        var start = Day(2026, 1, 1);
        await Fixture.SaveExpensesAsync(Enumerable.Range(0, 205)
            .Select(i => Fixture.Purchase($"Cafe {i}", start.AddDays(i)))
            .ToArray());

        var list = await Fixture.GetExpensesAsync("search=cafe");

        Assert.Equal(ExpenseQuery.SearchCap, list.Items.Count);
        Assert.Equal(205, list.TotalCount);
        Assert.True(list.IsCapped);
        Assert.Equal("Cafe 204", list.Items[0].Merchant);
    }

    [Fact]
    public async Task Another_users_expenses_never_appear()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Theirs", Day(2026, 11, 2), ownerId: Fixture.OtherOwnerId),
            Fixture.Purchase("Mine", Day(2026, 11, 3)));

        var month = await Fixture.GetExpensesAsync("month=2026-11");
        var search = await Fixture.GetExpensesAsync("search=theirs");

        Assert.Equal("Mine", Assert.Single(month.Items).Merchant);
        Assert.Empty(search.Items);
    }
}
