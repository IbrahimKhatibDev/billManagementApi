namespace BillsMinimalApi.Models;

/// <summary>
/// A single-use, time-limited invite link to join a shared <see cref="Space"/>.
/// Only the SHA-256 hex digest of the raw token is stored at rest.
/// </summary>
public class SpaceInvite
{
    public long Id { get; set; }

    public long SpaceId { get; set; }

    /// <summary>64-character lowercase hex SHA-256 of the raw invite token.</summary>
    public string TokenHash { get; set; } = string.Empty;

    public string CreatedByUserId { get; set; } = string.Empty;

    public DateTime CreateTime { get; set; }

    public DateTime ExpiresAt { get; set; }

    public DateTime? UsedAt { get; set; }

    public string? UsedByUserId { get; set; }

    public DateTime? CancelledAt { get; set; }
}
