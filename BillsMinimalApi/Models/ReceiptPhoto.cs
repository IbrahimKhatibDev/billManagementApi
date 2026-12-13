namespace BillsMinimalApi.Models;

/// <summary>
/// One photo of the receipt behind an expense. An entity of its own rather
/// than something <see cref="Expense"/> owns, so that reading expenses never
/// loads storage metadata unnecessarily: nothing touches <see cref="StorageKey"/>
/// except the photo routes and deletion outbox.
/// </summary>
public class ReceiptPhoto : ISpaceRecord
{
    public long Id { get; set; }

    /// <summary>The expense this is a photo of. Deleting the expense deletes
    /// its photos, at the database.</summary>
    public long ExpenseId { get; set; }

    /// <summary>The <see cref="Space"/> this photo belongs to, stamped from
    /// <c>ICurrentSpace</c> and filtered on, exactly as
    /// <see cref="Expense.SpaceId"/> is.</summary>
    public long SpaceId { get; set; }

    /// <summary>
    /// The <see cref="AppUser"/> who uploaded this photo, or null for
    /// pre-subscription shared-space rows or deleted accounts.
    /// </summary>
    public string? UploadedByUserId { get; set; }

    /// <summary>1 to 4: the order the photos were taken in, top of the receipt
    /// first. Unique within the expense.</summary>
    public int Position { get; set; }

    /// <summary><c>image/jpeg</c>, <c>image/png</c> or <c>image/webp</c>.</summary>
    public string ContentType { get; set; } = string.Empty;

    public string StorageKey { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public DateTime CreateTime { get; set; }
}
