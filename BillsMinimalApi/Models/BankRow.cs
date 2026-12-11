using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Models;

/// <summary>
/// A row of a bank file that an import decided on, kept so the same row in a
/// later file is known as already imported. Never edited, so it has no
/// version. Deleting the expense it made or joined leaves it, with no expense,
/// so the row stays imported.
/// </summary>
public class BankRow : IOwnedRecord
{
    public long Id { get; set; }

    public string OwnerId { get; set; } = string.Empty;

    public long AccountId { get; set; }

    public DateTime Date { get; set; }

    /// <summary>Money out positive, money in negative.</summary>
    public decimal Amount { get; set; }

    /// <summary>As read: whitespace collapsed, at most 500 characters.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>The first two words of the description, for learning store
    /// names and categories. See <c>ImportText.Key</c>.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>64 hex characters, unique per account. See <c>ImportText.Fingerprint</c>.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    public BankRowOutcome Outcome { get; set; }

    /// <summary>The expense it added or joined.</summary>
    public long? ExpenseId { get; set; }

    /// <summary>The navigation, so a row and the expense it adds go in with one
    /// SaveChanges: the expense has no id until then.</summary>
    public Expense? Expense { get; set; }

    /// <summary>The bill it paid.</summary>
    public long? BillId { get; set; }

    public DateTime CreateTime { get; set; }
}
