using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using BillsMinimalApi.Contracts;
using Microsoft.Extensions.Options;

namespace BillsMinimalApi.Receipts;

/// <summary>
/// Reads receipts with Claude: one Messages request per receipt, built by
/// <see cref="ReceiptRequest"/>. Everything that can go wrong on the way comes
/// back as a failed result with a sentence for the user, never as an exception.
/// </summary>
public sealed class ClaudeReceiptReader : IReceiptReader
{
    /// <summary>For the whole call, retries included. A phone on a patchy
    /// connection is already waiting; past a minute the form opens empty.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public const string DeclinedMessage = "The model declined to read this receipt.";

    public const string TimedOutMessage = "Reading the receipt took too long.";

    private readonly AnthropicClient _client;
    private readonly string _model;
    private readonly ILogger<ClaudeReceiptReader> _logger;

    public ClaudeReceiptReader(
        AnthropicClient client,
        IOptions<ReceiptOptions> options,
        ILogger<ClaudeReceiptReader> logger)
    {
        _client = client;
        _model = options.Value.Model;
        _logger = logger;
    }

    public async Task<ReceiptReaderResult> ReadAsync(
        IReadOnlyList<ReceiptImage> images,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Timeout);

        BetaMessage response;

        try
        {
            response = await _client.Beta.Messages.Create(ReceiptRequest.Build(_model, images), deadline.Token);
        }
        catch (Exception ex) when (ex is AnthropicException or HttpRequestException or OperationCanceledException)
        {
            // The caller went away: nobody is waiting for an answer.
            cancellationToken.ThrowIfCancellationRequested();

            // Asked of the deadline rather than of the exception's type,
            // because a cancelled request can surface as either a
            // cancellation or an I/O failure.
            if (deadline.IsCancellationRequested)
            {
                _logger.LogWarning("Receipt read timed out after {Seconds} s", Timeout.TotalSeconds);
                return ReceiptReaderResult.Failed(TimedOutMessage);
            }

            // The type, and for an API error the status and the request id,
            // say everything needed to look it up. The message is left out:
            // it can echo parts of the request.
            if (ex is AnthropicApiException api)
            {
                _logger.LogWarning(
                    "Receipt read failed: the API answered {StatusCode} (request {RequestId})",
                    (int)api.StatusCode, api.RequestID);
            }
            else
            {
                _logger.LogWarning("Receipt read failed: {ExceptionType}", ex.GetType().Name);
            }

            return ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead);
        }

        string model = response.Model;
        var inputTokens = response.Usage.InputTokens;
        var outputTokens = response.Usage.OutputTokens;

        // Before the content: a refusal that no fallback model took up has
        // nothing in it that follows the schema.
        if (response.StopReason == "refusal")
        {
            return ReceiptReaderResult.Failed(DeclinedMessage, model, inputTokens, outputTokens);
        }

        // By type, not by position: a thinking block can come first.
        string? json = null;

        foreach (var block in response.Content)
        {
            if (block.TryPickText(out var text))
            {
                json = text.Text;
            }
        }

        return ReceiptRequest.Parse(json) is { } reading
            ? ReceiptReaderResult.Read(reading, model, inputTokens, outputTokens)
            : ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead, model, inputTokens, outputTokens);
    }
}
