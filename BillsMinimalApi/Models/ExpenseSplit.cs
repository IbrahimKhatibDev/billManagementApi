namespace BillsMinimalApi.Models;

/// <summary>
/// Records that an <see cref="AppUser"/> shares in an <see cref="Expense"/> in
/// a shared space. Personal-space expenses have no split rows; shared-space
/// expenses always have one row per participant. Composite primary key
/// <c>(ExpenseId, UserId)</c>.
/// </summary>
public class ExpenseSplit
{
    public long ExpenseId { get; set; }

    public string UserId { get; set; } = string.Empty;
}
