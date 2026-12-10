using BillsMinimalApi.Contracts;
using BillsMinimalApi.Receipts;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Stands in for the model, so no test ever calls one. A test sets what the
/// next reading returns; the fake records what it was handed.
/// </summary>
public sealed class FakeReceiptReader : IReceiptReader
{
    /// <summary>What every read returns until changed. A reader may throw
    /// from here too — the route has to survive that.</summary>
    public Func<IReadOnlyList<ReceiptImage>, ReceiptReaderResult> Respond { get; set; } = DefaultResponse;

    /// <summary>The images of each call, oldest first.</summary>
    public List<IReadOnlyList<ReceiptImage>> Calls { get; } = new();

    public Task<ReceiptReaderResult> ReadAsync(IReadOnlyList<ReceiptImage> images, CancellationToken cancellationToken)
    {
        Calls.Add(images);
        return Task.FromResult(Respond(images));
    }

    public void Returns(RawReceiptReading reading) => Respond = _ => ReceiptReaderResult.Read(reading);

    public void Fails(string reason) => Respond = _ => ReceiptReaderResult.Failed(reason);

    public void Reset()
    {
        Respond = DefaultResponse;
        Calls.Clear();
    }

    private static ReceiptReaderResult DefaultResponse(IReadOnlyList<ReceiptImage> images) =>
        ReceiptReaderResult.Read(new RawReceiptReading
        {
            Merchant = "Corner Grocery",
            Date = "2026-12-03",
            Total = 47.49m,
            Category = "Groceries",
        });
}
