namespace BillsMinimalApi.Models;

/// <summary>
/// Outbox row enqueued by the database trigger whenever a <see cref="ReceiptPhoto"/>
/// row is deleted, so the background worker removes the object from storage
/// after the database transaction commits.
/// </summary>
public class PendingPhotoDeletion
{
    public long Id { get; set; }

    public string StorageKey { get; set; } = string.Empty;

    public DateTime EnqueuedAt { get; set; }

    public DateTime NextAttemptAt { get; set; }

    public int Attempts { get; set; }
}
