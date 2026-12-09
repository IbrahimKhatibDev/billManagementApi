using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Tests;

public class ExpenseSummaryTests : ApiTestBase
{
    public ExpenseSummaryTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private static DateTime Day(int month, int day) => new(2026, month, day, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Spent_and_count_cover_only_the_month()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Oct", Day(10, 31), total: 99m),
            Fixture.Purchase("Nov A", Day(11, 1), total: 20m),
            Fixture.Purchase("Nov B", Day(11, 30), total: 5.50m));

        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-11");

        Assert.Equal(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), summary.Month);
        Assert.Equal(25.50m, summary.Spent);
        Assert.Equal(2, summary.Count);
    }

    [Fact]
    public async Task Categories_total_per_category()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("A", Day(11, 2), total: 30m, category: SpendingCategory.Groceries),
            Fixture.Purchase("B", Day(11, 3), total: 12m, category: SpendingCategory.Groceries),
            Fixture.Purchase("C", Day(11, 4), total: 8m, category: SpendingCategory.Dining));

        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-11");

        var groceries = Assert.Single(summary.Categories, c => c.Category == SpendingCategory.Groceries);
        var dining = Assert.Single(summary.Categories, c => c.Category == SpendingCategory.Dining);
        Assert.Equal(42m, groceries.Total);
        Assert.Equal(2, groceries.Count);
        Assert.Equal(8m, dining.Total);
        Assert.Equal(2, summary.Categories.Count);
    }

    [Fact]
    public async Task Pending_counts_every_month_not_just_this_one()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Oct card", Day(10, 12), total: 40m, paid: false),
            Fixture.Purchase("Nov card", Day(11, 12), total: 15m, paid: false),
            Fixture.Purchase("Nov cash", Day(11, 13), total: 9m, paid: true));

        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-11");

        Assert.Equal(55m, summary.PendingTotal);
        Assert.Equal(2, summary.PendingCount);
        Assert.Equal(24m, summary.Spent);
    }

    [Fact]
    public async Task An_empty_month_is_all_zeros()
    {
        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-11");

        Assert.Equal(0m, summary.Spent);
        Assert.Equal(0, summary.Count);
        Assert.Equal(0m, summary.PendingTotal);
        Assert.Empty(summary.Categories);
    }

    [Fact]
    public async Task Another_users_spending_is_not_counted()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Theirs", Day(11, 2), total: 500m, paid: false, ownerId: Fixture.OtherOwnerId));

        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-11");

        Assert.Equal(0m, summary.Spent);
        Assert.Equal(0m, summary.PendingTotal);
    }
}
