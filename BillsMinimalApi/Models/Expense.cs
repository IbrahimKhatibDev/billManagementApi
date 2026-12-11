using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Models;

/// <summary>
/// One real charge: something bought, or a bill paid. The ledger every spending
/// view reads, and the one table later imports match against.
/// </summary>
public class Expense : ISpaceAuditedRecord
{
    public long Id { get; set; }

    /// <summary>The <see cref="Space"/> this expense belongs to, stamped from
    /// <c>ICurrentSpace</c> in <c>AppDbContext.StampAuditFields</c>.</summary>
    public long SpaceId { get; set; }

    /// <summary>The <see cref="AppUser"/> who paid for this expense.</summary>
    public string PaidByUserId { get; set; } = string.Empty;

    /// <summary>Shown as "Store". For an expense recorded by paying a bill, the
    /// payee.</summary>
    public string Merchant { get; set; } = string.Empty;

    /// <summary>The day it was spent, at midnight UTC.</summary>
    public DateTime Date { get; set; }

    /// <summary>What was paid. Never derived from <see cref="Items"/>: tax,
    /// discounts and tips mean the lines rarely add up to it.</summary>
    public decimal Total { get; set; }

    public SpendingCategory Category { get; set; }

    /// <summary>False while it sits on a credit card that has not been paid
    /// off. Pending still counts as spending.</summary>
    public bool Paid { get; set; }

    /// <summary>
    /// Set only when paying a bill recorded this expense. Such an expense is
    /// edited through its bill — see <c>BillSpending</c> — except for its date,
    /// which <c>PUT /{id}/date</c> may change.
    /// </summary>
    public long? BillId { get; set; }

    /// <summary>
    /// The bill behind <see cref="BillId"/>. A navigation rather than the id
    /// alone because a bill created already paid has no id until it is saved,
    /// and this lets the bill and its expense go in with one SaveChanges.
    /// </summary>
    public Bill? Bill { get; set; }

    public List<ExpenseItem> Items { get; set; } = new();

    public int Version { get; set; }

    public DateTime CreateTime { get; set; }

    public DateTime? UpdateTime { get; set; }
}
