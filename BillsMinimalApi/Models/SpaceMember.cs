namespace BillsMinimalApi.Models;

/// <summary>
/// Membership linking an <see cref="AppUser"/> to a <see cref="Space"/>.
/// Composite primary key <c>(SpaceId, UserId)</c>.
/// </summary>
public class SpaceMember
{
    public long SpaceId { get; set; }

    public string UserId { get; set; } = string.Empty;

    public DateTime JoinedAt { get; set; }
}
