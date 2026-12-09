namespace BillsMinimalApi.Models;

/// <summary>
/// The two server-owned columns every user-owned row carries: whose it is and
/// when it was made. <c>AppDbContext.StampAuditFields</c> stamps both, and the
/// owner is what each entity's query filter compares.
/// </summary>
public interface IOwnedRecord
{
    string OwnerId { get; set; }

    DateTime CreateTime { get; set; }
}

/// <summary>
/// An owned row that can also be edited, so it carries a version for
/// optimistic concurrency and the time of its last change. One pair of
/// interfaces so that <c>AppDbContext.StampAuditFields</c> stamps bills,
/// expenses and receipt photos with one loop — two copies of the ownership rule
/// is one more place for them to drift apart.
/// </summary>
public interface IAuditedRecord : IOwnedRecord
{
    int Version { get; set; }

    DateTime? UpdateTime { get; set; }
}
