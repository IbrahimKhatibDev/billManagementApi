namespace BillsMinimalApi.Models;

/// <summary>
/// A recorded reimbursement from <see cref="FromUserId"/> to
/// <see cref="ToUserId"/> within a shared <see cref="Space"/>. Append-only
/// (created or deleted, never edited), so it implements
/// <see cref="ISpaceRecord"/> rather than <see cref="ISpaceAuditedRecord"/>.
/// </summary>
public class Settlement : ISpaceRecord
{
    public long Id { get; set; }

    /// <summary>The <see cref="Space"/> this settlement belongs to, stamped from
    /// <c>ICurrentSpace</c> in <c>AppDbContext.StampAuditFields</c>.</summary>
    public long SpaceId { get; set; }

    /// <summary>The <see cref="AppUser"/> who paid this settlement.</summary>
    public string FromUserId { get; set; } = string.Empty;

    /// <summary>The <see cref="AppUser"/> who received this settlement.</summary>
    public string ToUserId { get; set; } = string.Empty;

    /// <summary>Positive settlement amount (enforced by a database check constraint).</summary>
    public decimal Amount { get; set; }

    /// <summary>The day the settlement occurred, at midnight UTC.</summary>
    public DateTime Date { get; set; }

    /// <summary>Optional short note (max <see cref="Contracts.SpaceLimits.MaxSettlementNoteLength"/>).</summary>
    public string? Note { get; set; }

    public DateTime CreateTime { get; set; }
}
