namespace BillsMinimalApi.Models;

/// <summary>
/// Durable monthly AI receipt-scan counter per <see cref="AppUser"/> and
/// invariant UTC <c>yyyy-MM</c> bucket.
/// </summary>
public class ReceiptScanUsage
{
    public string UserId { get; set; } = string.Empty;

    /// <summary>Invariant UTC calendar month bucket (<c>yyyy-MM</c>).</summary>
    public string YearMonth { get; set; } = string.Empty;

    public int ScanCount { get; set; }

    public DateTime UpdatedAt { get; set; }
}
