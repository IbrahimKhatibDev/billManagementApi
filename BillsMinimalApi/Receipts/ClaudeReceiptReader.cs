using System.Text.Json;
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
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ClaudeReceiptReader> _logger;
    private readonly TimeSpan _timeout;

    /// <param name="timeout">For tests that need a short wait; the container
    /// leaves it out and gets <see cref="Timeout"/>.</param>
    public ClaudeReceiptReader(
        AnthropicClient client,
        IOptions<ReceiptOptions> options,
        TimeProvider timeProvider,
        ILogger<ClaudeReceiptReader> logger,
        TimeSpan? timeout = null)
    {
        _client = client;
        _model = options.Value.Model;
        _timeProvider = timeProvider;
        _logger = logger;
        _timeout = timeout ?? Timeout;
    }

    public async Task<ReceiptReaderResult> ReadAsync(
        IReadOnlyList<ReceiptImage> images,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);

        // The UTC date, which is never behind a Canadian local date, so "on or
        // before today" holds for a receipt printed today.
        var today = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);

        BetaMessage response;

        try
        {
            response = await _client.Beta.Messages.Create(ReceiptRequest.Build(_model, images, today), deadline.Token);
        }
        catch (Exception ex) when (ex is AnthropicException or HttpRequestException or JsonException or OperationCanceledException)
        {
            // The caller went away: nobody is waiting for an answer.
            cancellationToken.ThrowIfCancellationRequested();

            // Asked of the deadline rather than of the exception's type,
            // because a cancelled request can surface as either a
            // cancellation or an I/O failure.
            if (deadline.IsCancellationRequested)
            {
                _logger.LogWarning("Receipt read timed out after {Seconds} s", _timeout.TotalSeconds);
                return ReceiptReaderResult.Failed(TimedOutMessage);
            }

            // A JsonException is a 200 whose body is not JSON at all.
            //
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

        // The SDK parses the body lazily, so a body that is not a Messages
        // response fails here, on first access, rather than in the call above.
        try
        {
            return Interpret(response);
        }
        catch (AnthropicException ex)
        {
            // The type only: the message can quote the response body.
            _logger.LogWarning("Receipt read failed: the answer could not be read ({ExceptionType})", ex.GetType().Name);
            return ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead);
        }
    }

    private static ReceiptReaderResult Interpret(BetaMessage response)
    {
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
