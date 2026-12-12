namespace BillsMinimalApi.Models;

/// <summary>
/// Records that an <see cref="AppUser"/> shares in a <see cref="Bill"/> in a
/// shared space. Personal-space bills have no split rows; shared-space bills
/// carry their split participants here and copy them to <see cref="ExpenseSplit"/>
/// when paid. Composite primary key <c>(BillId, UserId)</c>.
/// </summary>
public class BillSplit
{
    public long BillId { get; set; }

    public string UserId { get; set; } = string.Empty;
}
