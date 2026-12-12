using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Receipts;

/// <summary>
/// Orchestrates image normalization and an optional Tier 1 -> Tier 2 fallback
/// read under a shared total deadline.
/// </summary>
public sealed class TwoTierReceiptReader : IReceiptReader
{
    public static readonly TimeSpan DefaultTotalTimeout = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan DefaultPrimaryTimeout = TimeSpan.FromSeconds(25);

    private readonly IReceiptReader _primary;
    private readonly IReceiptReader? _fallback;
    private readonly ILogger<TwoTierReceiptReader> _logger;
    private readonly TimeSpan _totalTimeout;
    private readonly TimeSpan _primaryTimeout;
    private readonly Func<IReadOnlyList<ReceiptImage>, IReadOnlyList<ReceiptImage>> _normalizer;

    public TwoTierReceiptReader(
        IReceiptReader primary,
        IReceiptReader? fallback,
        ILogger<TwoTierReceiptReader> logger,
        TimeSpan? totalTimeout = null,
        TimeSpan? primaryTimeout = null,
        Func<IReadOnlyList<ReceiptImage>, IReadOnlyList<ReceiptImage>>? normalizer = null)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(logger);

        _primary = primary;
        _fallback = fallback;
        _logger = logger;
        _totalTimeout = totalTimeout ?? DefaultTotalTimeout;
        _primaryTimeout = primaryTimeout ?? DefaultPrimaryTimeout;
        _normalizer = normalizer ?? ReceiptImageNormalizer.NormalizeAll;
    }

    public async Task<ReceiptReaderResult> ReadAsync(
        IReadOnlyList<ReceiptImage> images,
        CancellationToken cancellationToken)
    {
        var normalized = _normalizer(images);

        using var totalDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        totalDeadline.CancelAfter(_totalTimeout);

        if (_fallback is null)
        {
            try
            {
                return await _primary.ReadAsync(normalized, totalDeadline.Token);
            }
            catch (OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _logger.LogWarning("Receipt read timed out after {Seconds} s", _totalTimeout.TotalSeconds);
                return ReceiptReaderResult.Failed(ClaudeReceiptReader.TimedOutMessage);
            }
        }

        using var primaryDeadline = CancellationTokenSource.CreateLinkedTokenSource(totalDeadline.Token);
        primaryDeadline.CancelAfter(_primaryTimeout);

        ReceiptReaderResult first;
        try
        {
            first = await _primary.ReadAsync(normalized, primaryDeadline.Token);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (totalDeadline.IsCancellationRequested)
            {
                _logger.LogWarning("Receipt read timed out after {Seconds} s", _totalTimeout.TotalSeconds);
                return ReceiptReaderResult.Failed(ClaudeReceiptReader.TimedOutMessage);
            }

            _logger.LogWarning("Primary receipt read timed out after {Seconds} s; escalating", _primaryTimeout.TotalSeconds);
            first = ReceiptReaderResult.Failed(ClaudeReceiptReader.TimedOutMessage);
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (!ReceiptReadQuality.ShouldEscalate(first))
        {
            return first;
        }

        if (totalDeadline.IsCancellationRequested)
        {
            return first.Reading is not null
                ? first
                : ReceiptReaderResult.Failed(
                    ClaudeReceiptReader.TimedOutMessage,
                    first.Model,
                    first.InputTokens,
                    first.OutputTokens,
                    first.CachedInputTokens);
        }

        _logger.LogInformation("Escalating receipt read from {PrimaryModel} to fallback", first.Model ?? "primary");

        ReceiptReaderResult second;
        try
        {
            second = await _fallback.ReadAsync(normalized, totalDeadline.Token);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogWarning("Fallback receipt read timed out after {Seconds} s total", _totalTimeout.TotalSeconds);
            second = ReceiptReaderResult.Failed(ClaudeReceiptReader.TimedOutMessage);
        }

        var inputTokens = Combine(first.InputTokens, second.InputTokens);
        var outputTokens = Combine(first.OutputTokens, second.OutputTokens);
        var cachedInputTokens = Combine(first.CachedInputTokens, second.CachedInputTokens);

        if (second.Reading is not null)
        {
            return ReceiptReaderResult.Read(
                second.Reading,
                second.Model,
                inputTokens,
                outputTokens,
                cachedInputTokens,
                escalated: true);
        }

        if (first.Reading is not null)
        {
            return ReceiptReaderResult.Read(
                first.Reading,
                first.Model,
                inputTokens,
                outputTokens,
                cachedInputTokens,
                escalated: true);
        }

        return ReceiptReaderResult.Failed(
            second.FailureReason ?? first.FailureReason ?? ReceiptReadings.CouldNotRead,
            second.Model ?? first.Model,
            inputTokens,
            outputTokens,
            cachedInputTokens,
            escalated: true);
    }

    private static long? Combine(long? a, long? b) => (a, b) switch
    {
        (null, null) => null,
        _ => (a ?? 0) + (b ?? 0),
    };
}
