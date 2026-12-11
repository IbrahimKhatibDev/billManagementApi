using BillsMinimalApi.Data;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The demo account's generated purchases. Fake data, but it is the first thing
/// a visitor sees on the Spending page, so it has to exercise every state the
/// page draws: items, no items, paid, pending, several categories.
/// </summary>
public sealed class DemoPurchasesTests
{
    private static readonly DateTime Today = new(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);

    private static List<Models.Expense> Generate() => DemoPurchases.Generate(1L, "demo-id", Today);

    [Fact]
    public void Makes_thirty_purchases_for_the_owner_with_no_bill()
    {
        var purchases = Generate();

        Assert.Equal(DemoPurchases.Count, purchases.Count);
        Assert.All(purchases, p =>
        {
            Assert.Equal(1L, p.SpaceId);
            Assert.Equal("demo-id", p.PaidByUserId);
            Assert.Null(p.BillId);
            Assert.True(p.Total > 0m);
            Assert.False(string.IsNullOrWhiteSpace(p.Merchant));
            Assert.True(Enum.IsDefined(p.Category));
        });
    }

    [Fact]
    public void Every_date_is_a_utc_midnight_in_the_last_three_months()
    {
        Assert.All(Generate(), p =>
        {
            Assert.Equal(DateTimeKind.Utc, p.Date.Kind);
            Assert.Equal(TimeSpan.Zero, p.Date.TimeOfDay);
            Assert.InRange(p.Date, Today.AddDays(-89), Today);
        });
    }

    [Fact]
    public void Some_are_pending_and_some_have_items()
    {
        var purchases = Generate();

        Assert.Contains(purchases, p => !p.Paid);
        Assert.Contains(purchases, p => p.Paid);
        Assert.Contains(purchases, p => p.Items.Count > 0);
        Assert.Contains(purchases, p => p.Items.Count == 0);
        Assert.True(purchases.Select(p => p.Category).Distinct().Count() >= 5);
    }

    [Fact]
    public void Itemised_totals_include_tax_on_top_of_the_items()
    {
        Assert.All(Generate().Where(p => p.Items.Count > 0), p =>
            Assert.True(p.Total >= p.Items.Sum(i => i.Amount)));
    }

    [Fact]
    public void The_same_seed_makes_the_same_purchases()
    {
        var first = Generate().Select(p => (p.Merchant, p.Date, p.Total));
        var second = Generate().Select(p => (p.Merchant, p.Date, p.Total));

        Assert.Equal(first, second);
    }
}
