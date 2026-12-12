using System.Net;
using System.Text;
using System.Text.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Receipts;
using Microsoft.Extensions.Logging;

namespace BillsMinimalApi.UnitTests;

public sealed class GeminiReceiptReaderTests
{
    private const string Model = "gemini-2.5-flash-lite";
    private const string RawApiKey = "  test-gemini-secret-key  ";
    private const string TrimmedApiKey = "test-gemini-secret-key";

    private static readonly ReceiptImage Photo = new("image/jpeg", new byte[] { 1, 2, 3 });

    private const string GoodReadingJson = """
        {"merchant":"Corner Grocery","date":"2026-12-03","dateOrderClear":false,"total":47.49,"category":"Groceries","items":[{"name":"Bananas","amount":1.2}],"note":null}
        """;

    private static string GeminiSuccessEnvelope(string innerJson, string modelVersion = "gemini-2.5-flash-lite-001") =>
        JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        role = "model",
                        parts = new[] { new { text = innerJson } },
                    },
                    finishReason = "STOP",
                },
            },
            usageMetadata = new
            {
                promptTokenCount = 1400,
                candidatesTokenCount = 95,
                cachedContentTokenCount = 600,
            },
            modelVersion,
        });

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static Task<HttpResponseMessage> Answer(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        Task.FromResult(JsonResponse(status, body));

    private static async Task<HttpResponseMessage> Hang(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new InvalidOperationException("unreachable");
    }

    private sealed class StubHandler(Func<CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();

        public List<string> Bodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            return await respond(cancellationToken);
        }
    }

    private sealed class CapturingLogger : ILogger<GeminiReceiptReader>
    {
        public List<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + (exception is null ? "" : " " + exception));
    }

    private static (GeminiReceiptReader Reader, HttpClient Http, StubHandler Handler, CapturingLogger Logger) ReaderFor(
        Func<CancellationToken, Task<HttpResponseMessage>> respond,
        TimeSpan? timeout = null,
        string apiKey = RawApiKey)
    {
        var handler = new StubHandler(respond);
        var http = new HttpClient(handler)
        {
            BaseAddress = GeminiReceiptReader.DefaultBaseUri,
        };
        var logger = new CapturingLogger();
        var reader = new GeminiReceiptReader(http, apiKey, Model, logger, timeout);
        return (reader, http, handler, logger);
    }

    [Fact]
    public async Task Sends_x_goog_api_key_header_never_in_url_and_returns_parsed_reading()
    {
        var (reader, http, handler, logger) = ReaderFor(_ => Answer(GeminiSuccessEnvelope(GoodReadingJson)));

        var result = await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.NotNull(request.RequestUri);
        Assert.Equal(
            new Uri(GeminiReceiptReader.DefaultBaseUri, GeminiReceiptRequest.EndpointPath(Model)).ToString(),
            request.RequestUri.ToString());
        Assert.DoesNotContain(TrimmedApiKey, request.RequestUri.ToString());
        Assert.True(request.Headers.TryGetValues(GeminiReceiptReader.ApiKeyHeader, out var headerValues));
        Assert.Equal(TrimmedApiKey, Assert.Single(headerValues));
        Assert.False(http.DefaultRequestHeaders.Contains(GeminiReceiptReader.ApiKeyHeader));

        Assert.Null(result.FailureReason);
        Assert.NotNull(result.Reading);
        Assert.Equal("Corner Grocery", result.Reading.Merchant);
        Assert.Equal(47.49m, result.Reading.Total);
        Assert.Equal("gemini-2.5-flash-lite-001", result.Model);
        Assert.Equal(1400, result.InputTokens);
        Assert.Equal(95, result.OutputTokens);
        Assert.Equal(600, result.CachedInputTokens);
        Assert.False(result.Escalated);

        var logged = string.Join("\n", logger.Lines);
        Assert.DoesNotContain("Corner Grocery", logged);
        Assert.DoesNotContain("47.49", logged);
        Assert.DoesNotContain("Bananas", logged);
        Assert.DoesNotContain(TrimmedApiKey, logged);
    }

    [Fact]
    public async Task Http_errors_timeouts_and_malformed_bodies_return_failed_result_and_log_no_secrets_or_bodies()
    {
        foreach (var status in new[] { HttpStatusCode.TooManyRequests, HttpStatusCode.InternalServerError })
        {
            var secretBody = $$$"""{"error":{"message":"sensitive-body-token-{{{(int)status}}} key={{{TrimmedApiKey}}}"}}""";
            var (reader, _, _, logger) = ReaderFor(_ => Answer(secretBody, status));

            var result = await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

            Assert.Null(result.Reading);
            Assert.Equal(ReceiptReadings.CouldNotRead, result.FailureReason);
            Assert.Equal(Model, result.Model);

            var logged = string.Join("\n", logger.Lines);
            Assert.Contains(((int)status).ToString(), logged);
            Assert.Contains(Model, logged);
            Assert.DoesNotContain("sensitive-body-token", logged);
            Assert.DoesNotContain(TrimmedApiKey, logged);
        }

        {
            var (reader, _, _, logger) = ReaderFor(Hang, timeout: TimeSpan.FromMilliseconds(150));

            var result = await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

            Assert.Null(result.Reading);
            Assert.Equal(ClaudeReceiptReader.TimedOutMessage, result.FailureReason);
            Assert.Equal(Model, result.Model);

            var logged = string.Join("\n", logger.Lines);
            Assert.Contains(Model, logged);
            Assert.DoesNotContain(TrimmedApiKey, logged);
        }

        {
            var malformedBody = $"not-json-sensitive-payload-{TrimmedApiKey}";
            var (reader, _, _, logger) = ReaderFor(_ => Answer(malformedBody));

            var result = await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

            Assert.Null(result.Reading);
            Assert.Equal(ReceiptReadings.CouldNotRead, result.FailureReason);
            Assert.Equal(Model, result.Model);

            var logged = string.Join("\n", logger.Lines);
            Assert.DoesNotContain("not-json-sensitive-payload", logged);
            Assert.DoesNotContain(TrimmedApiKey, logged);
        }

        {
            var (reader, _, _, logger) = ReaderFor(_ =>
                throw new HttpRequestException($"transport error mentioning {TrimmedApiKey} and merchant"));

            var result = await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

            Assert.Null(result.Reading);
            Assert.Equal(ReceiptReadings.CouldNotRead, result.FailureReason);
            Assert.Equal(Model, result.Model);

            var logged = string.Join("\n", logger.Lines);
            Assert.Contains("HttpRequestException", logged);
            Assert.DoesNotContain(TrimmedApiKey, logged);
            Assert.DoesNotContain("transport error", logged);
        }
    }

    [Fact]
    public async Task Caller_cancellation_propagates_OperationCanceledException()
    {
        var (reader, _, handler, _) = ReaderFor(Hang);
        using var caller = new CancellationTokenSource();

        var readTask = reader.ReadAsync(new[] { Photo }, caller.Token);

        while (handler.Requests.Count == 0)
        {
            await Task.Delay(10);
        }

        caller.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => readTask);
    }
}
