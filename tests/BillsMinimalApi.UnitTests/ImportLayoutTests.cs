using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The layout an account learns: which column is which. The confirm step
/// builds one from a role per column, and both ends check that it fits the file.
/// </summary>
public sealed class ImportLayoutTests
{
    private static ImportLayout Single() => new()
    {
        HasHeader = true,
        ColumnCount = 3,
        DateColumn = 0,
        DescriptionColumns = new List<int> { 1 },
        AmountColumn = 2,
        Signature = "Date,Description,Amount",
    };

    [Fact]
    public void A_date_a_description_and_one_amount_fit() => Assert.True(Single().Fits(3));

    [Fact]
    public void A_layout_for_another_width_does_not_fit() => Assert.False(Single().Fits(4));

    [Fact]
    public void A_pair_fits_in_place_of_one_amount()
    {
        var layout = Single();
        layout.ColumnCount = 4;
        layout.AmountColumn = null;
        layout.MoneyOutColumn = 2;
        layout.MoneyInColumn = 3;

        Assert.True(layout.Fits(4));
    }

    [Fact]
    public void An_amount_and_a_pair_together_do_not_fit()
    {
        var layout = Single();
        layout.ColumnCount = 4;
        layout.MoneyOutColumn = 3;

        Assert.False(layout.Fits(4));
    }

    [Fact]
    public void One_column_in_two_roles_does_not_fit()
    {
        var layout = Single();
        layout.DescriptionColumns = new List<int> { 1, 2 };

        Assert.False(layout.Fits(3));
    }

    [Fact]
    public void A_layout_with_no_description_does_not_fit()
    {
        var layout = Single();
        layout.DescriptionColumns = new List<int>();

        Assert.False(layout.Fits(3));
    }

    public static TheoryData<string, Action<ImportLayout>> LayoutsThatDoNotFit() => new()
    {
        { "an undefined date order", l => l.DateOrder = (DateOrder)99 },
        { "no description columns list", l => l.DescriptionColumns = null! },
        { "a date column past the end", l => l.DateColumn = 3 },
        { "a negative date column", l => l.DateColumn = -1 },
        { "a description column past the end", l => l.DescriptionColumns = new List<int> { 3 } },
        { "a negative description column", l => l.DescriptionColumns = new List<int> { -1 } },
        { "an amount column past the end", l => l.AmountColumn = 3 },
        { "no amount and no pair", l => l.AmountColumn = null },
        { "half a pair: money out only", l => { l.AmountColumn = null; l.MoneyOutColumn = 2; } },
        { "half a pair: money in only", l => { l.AmountColumn = null; l.MoneyInColumn = 2; } },
        { "the date sharing a description column", l => l.DescriptionColumns = new List<int> { 0, 1 } },
    };

    [Theory]
    [MemberData(nameof(LayoutsThatDoNotFit))]
    public void A_layout_that_is_not_whole_or_not_in_range_does_not_fit(string why, Action<ImportLayout> spoil)
    {
        var layout = Single();
        spoil(layout);

        Assert.False(layout.Fits(3), why);
    }

    [Fact]
    public void Each_column_has_its_role()
    {
        var layout = Single();
        layout.ColumnCount = 4;

        Assert.Equal(
            new[] { ColumnRole.Date, ColumnRole.Description, ColumnRole.Amount, ColumnRole.Ignore },
            layout.Roles());
    }

    [Fact]
    public void Roles_make_a_layout_that_keeps_the_header_and_signature()
    {
        var made = Single().WithRoles(
            new[] { ColumnRole.Description, ColumnRole.Date, ColumnRole.MoneyOut, ColumnRole.MoneyIn },
            DateOrder.DayMonthYear,
            moneyOutIsNegative: false);

        Assert.NotNull(made);
        Assert.Equal(1, made!.DateColumn);
        Assert.Equal(new[] { 0 }, made.DescriptionColumns);
        Assert.Null(made.AmountColumn);
        Assert.Equal(2, made.MoneyOutColumn);
        Assert.Equal(3, made.MoneyInColumn);
        Assert.Equal(4, made.ColumnCount);
        Assert.Equal(DateOrder.DayMonthYear, made.DateOrder);
        Assert.False(made.MoneyOutIsNegative);
        Assert.True(made.HasHeader);
        Assert.Equal("Date,Description,Amount", made.Signature);
    }

    [Theory]
    [InlineData(new[] { ColumnRole.Description, ColumnRole.Description, ColumnRole.Amount })]
    [InlineData(new[] { ColumnRole.Date, ColumnRole.Date, ColumnRole.Amount })]
    [InlineData(new[] { ColumnRole.Date, ColumnRole.Description, ColumnRole.MoneyOut })]
    [InlineData(new[] { ColumnRole.Date, ColumnRole.Amount, ColumnRole.Amount })]
    [InlineData(new[] { ColumnRole.Date, ColumnRole.Ignore, ColumnRole.Amount })]
    public void Roles_that_do_not_make_a_layout_give_none(ColumnRole[] roles) =>
        Assert.Null(Single().WithRoles(roles, DateOrder.MonthDayYear, moneyOutIsNegative: true));

    [Theory]
    [InlineData(3, 2, 1, 0, 0, "Imported 3 · joined 2 · 1 bill paid")]
    [InlineData(0, 2, 2, 0, 0, "Joined 2 · 2 bills paid")]
    [InlineData(4, 0, 0, 5, 9, "Imported 4")]
    [InlineData(0, 0, 0, 3, 2, "Nothing new to import")]
    public void The_outcome_leaves_out_the_parts_that_are_zero(
        int added, int joined, int billsPaid, int skipped, int alreadyImported, string expected) =>
        Assert.Equal(expected, new ImportOutcome(added, joined, billsPaid, skipped, alreadyImported).Describe());
}
