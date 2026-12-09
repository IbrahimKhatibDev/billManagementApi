using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The fixed category list. Every expense and every bill carries one, the API
/// validates against it, and the pickers render it — so a member missing from
/// <see cref="SpendingCategories.All"/> is a category nobody can choose.
/// </summary>
public sealed class SpendingCategoryTests
{
    [Fact]
    public void The_default_value_is_Other()
    {
        // Anything that leaves the category out — an old client, a bill posted
        // without one — must land in Other, not in the first real category.
        Assert.Equal(SpendingCategory.Other, default(SpendingCategory));
    }

    [Fact]
    public void All_lists_every_member_exactly_once()
    {
        var defined = Enum.GetValues<SpendingCategory>().OrderBy(c => c).ToList();
        var listed = SpendingCategories.All.OrderBy(c => c).ToList();

        Assert.Equal(defined, listed);
    }

    [Fact]
    public void All_is_in_picker_order_with_Other_last()
    {
        Assert.Equal(SpendingCategory.Groceries, SpendingCategories.All[0]);
        Assert.Equal(SpendingCategory.Other, SpendingCategories.All[^1]);
    }

    [Fact]
    public void Every_member_has_a_display_name()
    {
        foreach (var category in Enum.GetValues<SpendingCategory>())
        {
            Assert.False(string.IsNullOrWhiteSpace(category.DisplayName()));
        }
    }

    [Fact]
    public void GasTransport_reads_as_two_words_and_an_ampersand()
    {
        Assert.Equal("Gas & Transport", SpendingCategory.GasTransport.DisplayName());
    }

    [Theory]
    [InlineData("groceries", SpendingCategory.Groceries)]
    [InlineData("GasTransport", SpendingCategory.GasTransport)]
    [InlineData("  Other  ", SpendingCategory.Other)]
    public void TryParse_reads_member_names_in_any_case(string raw, SpendingCategory expected)
    {
        Assert.True(SpendingCategories.TryParse(raw, out var parsed));
        Assert.Equal(expected, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("3")]
    [InlineData("99")]
    [InlineData("Gas & Transport")]
    [InlineData("Snacks")]
    public void TryParse_refuses_anything_that_is_not_a_member_name(string? raw)
    {
        Assert.False(SpendingCategories.TryParse(raw, out _));
    }
}
