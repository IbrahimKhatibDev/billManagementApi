using System.Text;
using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Receipts;

/// <summary>
/// Reads receipts via the Gemini REST <c>generateContent</c> endpoint using
/// per-request <c>x-goog-api-key</c> authentication. All HTTP, JSON, and timeout
/// failures return <see cref="ReceiptReaderResult.Failed"/> while caller
/// cancellation propagates <see cref="OperationCanceledException"/>.
/// </summary>
public sealed class GeminiReceiptReader : IReceiptReader
{
    public const string ApiKeyHeader = "x-goog-api-key";

    public static readonly Uri DefaultBaseUri = new("https://generativelanguage.googleapis.com/");

    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly string _model;
    private readonly ILogger<GeminiReceiptReader> _logger;
    private readonly TimeSpan _timeout;

    public GeminiReceiptReader(
        HttpClient http,
        string apiKey,
        string model,
        ILogger<GeminiReceiptReader> logger,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(logger);

        _http = http;
        _apiKey = apiKey.Trim();
        _model = model;
        _logger = logger;
        _timeout = timeout ?? TwoTierReceiptReader.DefaultTotalTimeout;
    }

    public async Task<ReceiptReaderResult> ReadAsync(
        IReadOnlyList<ReceiptImage> images,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);

        var endpointPath = GeminiReceiptRequest.EndpointPath(_model);
        var requestUri = _http.BaseAddress is null
            ? new Uri(DefaultBaseUri, endpointPath)
            : new Uri(endpointPath, UriKind.Relative);

        using var request = new HttpRequestMessage(HttpMethod.Post, requestUri);
        request.Headers.Add(ApiKeyHeader, _apiKey);
        request.Content = new StringContent(GeminiReceiptRequest.BuildJson(images), Encoding.UTF8, "application/json");

        try
        {
            using var response = await _http.SendAsync(request, deadline.Token);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Gemini receipt read failed for {Model}: HTTP {StatusCode}",
                    _model, (int)response.StatusCode);
                return ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead, _model);
            }

            var body = await response.Content.ReadAsStringAsync(deadline.Token);
            return GeminiReceiptRequest.ParseResponse(body, _model);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (deadline.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "Gemini receipt read timed out for {Model} after {Seconds} s",
                    _model, _timeout.TotalSeconds);
                return ReceiptReaderResult.Failed(ClaudeReceiptReader.TimedOutMessage, _model);
            }

            _logger.LogWarning(
                "Gemini receipt read failed for {Model}: {ExceptionType}",
                _model, ex.GetType().Name);
            return ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead, _model);
        }
    }
}
