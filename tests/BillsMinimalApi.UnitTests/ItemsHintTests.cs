using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The line under a receipt's items when they do not add up to its total. A
/// hint, never an error: tax and discounts make a gap normal.
/// </summary>
public sealed class ItemsHintTests
{
    [Fact]
    public void No_items_means_no_hint()
    {
        Assert.Null(ItemsHint.Describe(12m, null));
        Assert.Null(ItemsHint.Describe(12m, Array.Empty<decimal>()));
    }

    [Fact]
    public void Items_that_add_up_need_no_hint()
    {
        Assert.Null(ItemsHint.Describe(10m, new[] { 4m, 6m }));
    }

    [Fact]
    public void Items_under_the_total_say_how_far_short()
    {
        Assert.Equal(
            "Items add up to $41.20 — $1.97 short of the total",
            ItemsHint.Describe(43.17m, new[] { 40m, 1.20m }));
    }

    [Fact]
    public void Items_over_the_total_say_how_far_over()
    {
        Assert.Equal(
            "Items add up to $12.00 — $2.00 over the total",
            ItemsHint.Describe(10m, new[] { 12m }));
    }

    [Fact]
    public void A_coupon_line_counts_against_the_sum()
    {
        Assert.Null(ItemsHint.Describe(9m, new[] { 10m, -1m }));
    }

    [Fact]
    public void Large_sums_are_grouped()
    {
        Assert.Equal(
            "Items add up to $1,200.00 — $34.50 short of the total",
            ItemsHint.Describe(1234.50m, new[] { 1200m }));
    }
}
