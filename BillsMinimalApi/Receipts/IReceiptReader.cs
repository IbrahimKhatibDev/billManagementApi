using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Receipts;

/// <summary>One photo of a receipt, as it was uploaded.</summary>
/// <param name="ContentType"><c>image/jpeg</c>, <c>image/png</c> or
/// <c>image/webp</c> — already checked by <see cref="ImageUploadRules"/>.</param>
public sealed record ReceiptImage(string ContentType, byte[] Bytes);

/// <summary>
/// What a reader came back with: the model's raw reading, or the reason there
/// is none. The token counts and the model are for the log line only, and a
/// reader that has none leaves them null.
/// </summary>
public sealed record ReceiptReaderResult(
    RawReceiptReading? Reading,
    string? FailureReason,
    string? Model = null,
    long? InputTokens = null,
    long? OutputTokens = null,
    long? CachedInputTokens = null,
    bool Escalated = false)
{
    /// <summary>
    /// Whether this read produced a model reading that counts against the
    /// caller's monthly scan quota. Provider errors, timeouts, and
    /// unconfigured readers leave <see cref="Reading"/> null and are not billed.
    /// </summary>
    public bool IsBillable => Reading is not null;

    public static ReceiptReaderResult Read(
        RawReceiptReading reading,
        string? model = null,
        long? inputTokens = null,
        long? outputTokens = null,
        long? cachedInputTokens = null,
        bool escalated = false) =>
        new(reading, null, model, inputTokens, outputTokens, cachedInputTokens, escalated);

    public static ReceiptReaderResult Failed(
        string reason,
        string? model = null,
        long? inputTokens = null,
        long? outputTokens = null,
        long? cachedInputTokens = null,
        bool escalated = false) =>
        new(null, reason, model, inputTokens, outputTokens, cachedInputTokens, escalated);
}

/// <summary>
/// Reads the photos of one receipt. The seam between the read route and the
/// model: the route knows nothing about who does the reading, and the tests
/// put a fake here so none of them calls a model.
/// </summary>
public interface IReceiptReader
{
    /// <summary>
    /// Whether this reader has a configured AI provider backing it.
    /// <see cref="UnconfiguredReceiptReader"/> returns <c>false</c> so scans
    /// never reserve or consume quota when no API key is configured.
    /// </summary>
    bool IsConfigured => true;

    /// <summary>
    /// Reads <paramref name="images"/> — one receipt, in order — and returns
    /// what was read or why nothing was. Failing is an answer, not an
    /// exception: a refusal, a timeout and an API error all come back as
    /// <see cref="ReceiptReaderResult.Failed"/>.
    /// </summary>
    Task<ReceiptReaderResult> ReadAsync(IReadOnlyList<ReceiptImage> images, CancellationToken cancellationToken);
}

/// <summary>
/// The reader when there is no API key: every reading fails, politely. The
/// rest of the feature still works — the form opens empty with the photos, and
/// they are stored with the expense.
/// </summary>
public sealed class UnconfiguredReceiptReader : IReceiptReader
{
    public bool IsConfigured => false;

    public Task<ReceiptReaderResult> ReadAsync(
        IReadOnlyList<ReceiptImage> images,
        CancellationToken cancellationToken) =>
        Task.FromResult(ReceiptReaderResult.Failed(ReceiptReadings.NotSetUp));
}
