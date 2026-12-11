namespace BillsMinimalApi.Models;

/// <summary>
/// A workspace that owns bills, repeating series, expenses, and receipt photos.
/// Every user has one private Personal space (<see cref="IsPersonal"/> = true,
/// <see cref="PersonalOwnerId"/> set) and may belong to any number of shared
/// spaces (<see cref="IsPersonal"/> = false, <see cref="PersonalOwnerId"/> null).
/// </summary>
public class Space
{
    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public bool IsPersonal { get; set; }

    /// <summary>
    /// Set to the owner's <see cref="AppUser.Id"/> for Personal spaces and null
    /// for shared spaces. Backed by a unique filtered index so each user can
    /// never have more than one Personal space.
    /// </summary>
    public string? PersonalOwnerId { get; set; }

    public int Version { get; set; }

    public DateTime CreateTime { get; set; }

    public DateTime? UpdateTime { get; set; }
}
