using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Models
{
    /// <summary>
    /// One photo of a receipt, held in the page's memory between choosing it
    /// and storing it with the expense: the shrunken image that is read and
    /// stored, and a much smaller one to show while it waits.
    /// </summary>
    /// <param name="ContentType">Always <c>image/jpeg</c>: the browser converts
    /// whatever was chosen — an iPhone's HEIC included — when it shrinks it.</param>
    /// <param name="Bytes">About 1,600px on the long side.</param>
    /// <param name="ThumbnailUrl">A <c>data:</c> URL of about 240px, so an
    /// <c>&lt;img&gt;</c> can show it without a request.</param>
    public sealed record ScannedPhoto(string ContentType, byte[] Bytes, string ThumbnailUrl);

    /// <summary>What the scan sheet hands the page: the photos, and what the
    /// API read from them (or why it read nothing).</summary>
    public sealed record ReceiptScan(IReadOnlyList<ScannedPhoto> Photos, ReceiptReading Reading);
}
