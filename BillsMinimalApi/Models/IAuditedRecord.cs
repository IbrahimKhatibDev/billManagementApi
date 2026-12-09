namespace BillsMinimalApi.Models;

/// <summary>
/// The server-owned columns every user-owned row carries. One interface so that
/// <c>AppDbContext.StampAuditFields</c> stamps bills and expenses with one loop —
/// two copies of the ownership rule is one more place for them to drift apart.
/// </summary>
public interface IAuditedRecord
{
    string OwnerId { get; set; }

    int Version { get; set; }

    DateTime CreateTime { get; set; }

    DateTime? UpdateTime { get; set; }
}
