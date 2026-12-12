namespace BillsMinimalApi.Models;

/// <summary>
/// The two server-owned columns every space-owned row carries: which space it
/// belongs to and when it was made. <c>AppDbContext.StampAuditFields</c> stamps
/// both, and the space is what each entity's query filter compares.
/// </summary>
public interface ISpaceRecord
{
    long SpaceId { get; set; }

    DateTime CreateTime { get; set; }
}

/// <summary>
/// A space-owned row that can also be edited, so it carries a version for
/// optimistic concurrency and the time of its last change. Bills, series and
/// expenses are <see cref="ISpaceAuditedRecord"/>; receipt photos are
/// <see cref="ISpaceRecord"/> only, because they are never edited.
/// </summary>
public interface ISpaceAuditedRecord : ISpaceRecord
{
    int Version { get; set; }

    DateTime? UpdateTime { get; set; }
}
