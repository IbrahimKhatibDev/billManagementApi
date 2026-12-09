namespace BillsMinimalApi.Models;

/// <summary>
/// One line of a receipt. Owned by its <see cref="Expense"/>: loaded with it,
/// replaced with it, deleted with it, and covered by its ownership filter.
/// </summary>
public class ExpenseItem
{
    /// <summary>A surrogate key, so replacing the whole list on an edit inserts
    /// fresh rows instead of colliding with the ones being removed.</summary>
    public long Id { get; set; }

    /// <summary>Receipt order.</summary>
    public int Position { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The line's price, quantity folded in. Negative for a coupon or
    /// a discount line.</summary>
    public decimal Amount { get; set; }
}
