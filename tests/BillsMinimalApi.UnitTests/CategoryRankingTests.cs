using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

public sealed class CategoryRankingTests
{
    private static CategoryTotal Total(SpendingCategory category, decimal total, int count = 1) =>
        new() { Category = category, Total = total, Count = count };

    [Fact]
    public void Nothing_spent_is_an_empty_ranking()
    {
        Assert.Empty(CategoryRanking.Build(null));
        Assert.Empty(CategoryRanking.Build(new List<CategoryTotal>()));
        Assert.Empty(CategoryRanking.Build(new[] { Total(SpendingCategory.Dining, 0m) }));
    }

    [Fact]
    public void Categories_rank_by_what_they_cost()
    {
        var rows = CategoryRanking.Build(new[]
        {
            Total(SpendingCategory.Dining, 40m),
            Total(SpendingCategory.Groceries, 160m),
            Total(SpendingCategory.GasTransport, 100m),
        });

        Assert.Equal(
            new[] { SpendingCategory.Groceries, SpendingCategory.GasTransport, SpendingCategory.Dining },
            rows.Select(r => r.Category));
    }

    [Fact]
    public void Each_share_is_of_the_months_total()
    {
        var rows = CategoryRanking.Build(new[]
        {
            Total(SpendingCategory.Groceries, 150m),
            Total(SpendingCategory.Dining, 50m),
        });

        Assert.Equal(75d, rows[0].SharePercent, precision: 6);
        Assert.Equal(25d, rows[1].SharePercent, precision: 6);
    }

    [Fact]
    public void A_tie_keeps_the_picker_order()
    {
        var rows = CategoryRanking.Build(new[]
        {
            Total(SpendingCategory.Other, 10m),
            Total(SpendingCategory.Dining, 10m),
            Total(SpendingCategory.Groceries, 10m),
        });

        Assert.Equal(
            new[] { SpendingCategory.Groceries, SpendingCategory.Dining, SpendingCategory.Other },
            rows.Select(r => r.Category));
    }

    [Fact]
    public void One_category_is_the_whole_month()
    {
        var row = Assert.Single(CategoryRanking.Build(new[] { Total(SpendingCategory.Travel, 412.50m, 2) }));

        Assert.Equal(100d, row.SharePercent, precision: 6);
        Assert.Equal("Travel", row.Name);
        Assert.Equal(2, row.Count);
    }
}
