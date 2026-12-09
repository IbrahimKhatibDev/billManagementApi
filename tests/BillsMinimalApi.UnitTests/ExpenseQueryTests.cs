using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

public sealed class ExpenseQueryTests
{
    private static readonly DateTime Today = new(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_month_reads_as_the_first_of_that_month_in_utc()
    {
        var month = ExpenseQuery.ParseMonth("2026-11", Today);

        Assert.Equal(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), month);
        Assert.Equal(DateTimeKind.Utc, month.Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("November")]
    [InlineData("2026-13")]
    [InlineData("2026-11-03")]
    public void Anything_else_falls_back_to_the_current_month(string? raw)
    {
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), ExpenseQuery.ParseMonth(raw, Today));
    }

    [Fact]
    public void MonthOf_drops_the_day_and_the_time()
    {
        Assert.Equal(
            new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            ExpenseQuery.MonthOf(new DateTime(2026, 2, 28, 23, 59, 0, DateTimeKind.Utc)));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("yes", false)]
    [InlineData(null, false)]
    public void Pending_is_on_only_for_true(string? raw, bool expected)
    {
        Assert.Equal(expected, ExpenseQuery.Parse(null, null, null, raw, Today).PendingOnly);
    }

    [Fact]
    public void An_unknown_category_means_no_category_filter()
    {
        Assert.Null(ExpenseQuery.Parse(null, null, "Snacks", null, Today).Category);
        Assert.Equal(SpendingCategory.Dining, ExpenseQuery.Parse(null, null, "dining", null, Today).Category);
    }

    [Fact]
    public void A_blank_search_is_no_search()
    {
        var query = ExpenseQuery.Parse(null, "   ", null, null, Today);

        Assert.Null(query.Search);
        Assert.False(query.IsSearch);
    }

    public static TheoryData<ExpenseQuery> Queries() => new()
    {
        ExpenseQuery.Parse(null, null, null, null, Today),
        ExpenseQuery.Parse("2026-03", null, "GasTransport", "true", Today),
        ExpenseQuery.Parse("2025-12", "printer ink", null, null, Today),
        ExpenseQuery.Parse(null, "a&b=c+d 50%", "Other", "true", Today),
    };

    [Theory]
    [MemberData(nameof(Queries))]
    public void A_query_survives_being_written_out_and_read_back(ExpenseQuery original)
    {
        var parts = original.ToQueryString()
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

        string? Get(string key) => parts.TryGetValue(key, out var value) ? value : null;

        var round = ExpenseQuery.Parse(Get("month"), Get("search"), Get("category"), Get("pending"), Today);

        Assert.Equal(original, round);
    }
}
