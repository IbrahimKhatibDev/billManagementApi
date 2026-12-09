using System.Net;
using System.Text;
using System.Text.Json;
using Anthropic;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Receipts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The reader itself, against a stub HTTP handler standing in for the
/// Messages API: the real SDK client builds and parses everything, and nothing
/// leaves the process. The key is a dummy string and the environment is never
/// consulted.
/// </summary>
public sealed class ClaudeReceiptReaderTests
{
    private const string Model = "claude-sonnet-5-5";

    private static readonly ReceiptImage Photo = new("image/jpeg", new byte[] { 1, 2, 3 });

    private const string GoodReading = """
        {"merchant":"Corner Grocery","date":"2026-12-03","total":47.49,"category":"Groceries","items":[{"name":"Bananas","amount":1.2}],"note":null}
        """;

    /// <summary>A Messages response with one text block.</summary>
    private static string Message(string text, string stopReason = "end_turn") =>
        JsonSerializer.Serialize(new
        {
            id = "msg_test",
            type = "message",
            role = "assistant",
            model = "claude-sonnet-5-5",
            content = new[] { new { type = "text", text } },
            stop_reason = stopReason,
            stop_sequence = (string?)null,
            usage = new { input_tokens = 1200, output_tokens = 80 },
        });

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static Task<HttpResponseMessage> Answer(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        Task.FromResult(Json(status, body));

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

    /// <summary>Waits until cancelled, and never answers.</summary>
    private static async Task<HttpResponseMessage> Hang(CancellationToken cancellationToken)
    {
        await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken);

        throw new InvalidOperationException("unreachable");
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class CapturingLogger : ILogger<ClaudeReceiptReader>
    {
        public List<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + (exception is null ? "" : " " + exception));
    }

    private static (ClaudeReceiptReader Reader, StubHandler Handler, CapturingLogger Logger) ReaderFor(
        Func<CancellationToken, Task<HttpResponseMessage>> respond,
        TimeSpan? timeout = null)
    {
        var handler = new StubHandler(respond);
        var logger = new CapturingLogger();

        // Retries off, so an error answer is not waited out through back-off.
        // The base URL is spelled out so nothing is read from the environment.
        var client = new AnthropicClient
        {
            ApiKey = "test-key",
            BaseUrl = "https://stub.invalid",
            MaxRetries = 0,
            HttpClient = new HttpClient(handler),
        };

        var reader = new ClaudeReceiptReader(
            client,
            Options.Create(new ReceiptOptions { Model = Model }),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 9, 3, 30, 0, TimeSpan.Zero)),
            logger,
            timeout);

        return (reader, handler, logger);
    }

    [Fact]
    public async Task A_good_answer_is_the_reading_with_the_model_and_the_token_counts()
    {
        var (reader, _, _) = ReaderFor(_ => Answer(Message(GoodReading)));

        var result = await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

        Assert.Null(result.FailureReason);
        Assert.NotNull(result.Reading);
        Assert.Equal("Corner Grocery", result.Reading.Merchant);
        Assert.Equal(47.49m, result.Reading.Total);
        Assert.Equal("claude-sonnet-5-5", result.Model);
        Assert.Equal(1200, result.InputTokens);
        Assert.Equal(80, result.OutputTokens);
    }

    [Fact]
    public async Task The_request_on_the_wire_has_the_fallback_beta_the_model_and_no_thinking_or_tool_choice()
    {
        var (reader, handler, _) = ReaderFor(_ => Answer(Message(GoodReading)));

        await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        var body = JsonDocument.Parse(Assert.Single(handler.Bodies)).RootElement;

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Contains(
            ReceiptRequest.FallbackBeta,
            request.Headers.GetValues("anthropic-beta").SelectMany(value => value.Split(',')).Select(value => value.Trim()));
        Assert.Equal(Model, body.GetProperty("model").GetString());
        Assert.False(body.TryGetProperty("thinking", out _));
        Assert.False(body.TryGetProperty("tool_choice", out _));
    }

    [Fact]
    public async Task The_request_carries_todays_date_from_the_time_provider()
    {
        var (reader, handler, _) = ReaderFor(_ => Answer(Message(GoodReading)));

        await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

        Assert.Contains("Today's date is 2026-12-09.", Assert.Single(handler.Bodies));
    }

    [Fact]
    public async Task A_refusal_is_a_failure_that_says_the_model_declined()
    {
        var (reader, _, _) = ReaderFor(_ => Answer(Message("", "refusal")));

        var result = await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

        Assert.Null(result.Reading);
        Assert.Equal(ClaudeReceiptReader.DeclinedMessage, result.FailureReason);
        Assert.Equal(1200, result.InputTokens);
    }

    [Fact]
    public async Task An_answer_cut_off_at_the_token_limit_is_a_failure_that_keeps_the_counts()
    {
        var (reader, _, _) = ReaderFor(_ => Answer(Message("{ \"merchant\": \"Corner Gro", "max_tokens")));

        var result = await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

        Assert.Null(result.Reading);
        Assert.Equal(ReceiptReadings.CouldNotRead, result.FailureReason);
        Assert.Equal(1200, result.InputTokens);
        Assert.Equal(80, result.OutputTokens);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task An_error_from_the_server_is_a_failure_and_never_an_exception(HttpStatusCode status)
    {
        var (reader, _, logger) = ReaderFor(_ => Answer(
            """{"type":"error","error":{"type":"api_error","message":"secret detail"}}""", status));

        var result = await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

        Assert.Null(result.Reading);
        Assert.Equal(ReceiptReadings.CouldNotRead, result.FailureReason);
        Assert.Contains(((int)status).ToString(), string.Join("\n", logger.Lines));
        Assert.DoesNotContain("secret detail", string.Join("\n", logger.Lines));
    }

    [Fact]
    public async Task A_server_that_never_answers_is_a_timeout_failure()
    {
        var (reader, _, _) = ReaderFor(Hang, timeout: TimeSpan.FromMilliseconds(200));

        var result = await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

        Assert.Null(result.Reading);
        Assert.Equal(ClaudeReceiptReader.TimedOutMessage, result.FailureReason);
    }

    [Fact]
    public async Task A_caller_that_goes_away_while_the_server_is_silent_cancels_the_read()
    {
        var (reader, handler, _) = ReaderFor(Hang);
        using var caller = new CancellationTokenSource();

        var read = reader.ReadAsync(new[] { Photo }, caller.Token);

        // Until the request is in flight, so the cancel lands on the wait.
        while (handler.Requests.Count == 0)
        {
            await Task.Delay(10);
        }

        caller.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
    }

    [Theory]
    [InlineData("this is not json")]
    [InlineData("""{"id":"msg_test","type":"message","role":"assistant","model":5,"content":"nope","usage":"x"}""")]
    [InlineData("""{"type":"message"}""")]
    public async Task A_200_that_is_not_a_messages_response_is_a_failure_and_never_an_exception(string body)
    {
        var (reader, _, logger) = ReaderFor(_ => Answer(body));

        var result = await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

        Assert.Null(result.Reading);
        Assert.Equal(ReceiptReadings.CouldNotRead, result.FailureReason);
        Assert.DoesNotContain("nope", string.Join("\n", logger.Lines));
    }

    [Fact]
    public async Task A_200_of_the_wrong_shape_is_logged_by_its_exception_type_only()
    {
        var (reader, _, logger) = ReaderFor(_ => Answer("""{"type":"message","model":5,"content":"nope","usage":"x"}"""));

        await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

        var line = Assert.Single(logger.Lines);

        Assert.Contains("AnthropicInvalidDataException", line);
        Assert.DoesNotContain("nope", line);
    }

    [Fact]
    public void The_container_builds_the_reader_unambiguously_leaving_the_timeout_at_its_default()
    {
        using var provider = new ServiceCollection()
            .AddLogging()
            .AddSingleton(TimeProvider.System)
            .AddSingleton(Options.Create(new ReceiptOptions()))
            .AddSingleton(new AnthropicClient { ApiKey = "test-key", BaseUrl = "https://stub.invalid" })
            .AddSingleton<ClaudeReceiptReader>()
            .BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<ClaudeReceiptReader>());
    }

    [Fact]
    public async Task A_good_read_logs_nothing_from_the_receipt()
    {
        var (reader, _, logger) = ReaderFor(_ => Answer(Message(GoodReading)));

        await reader.ReadAsync(new[] { Photo }, CancellationToken.None);

        var logged = string.Join("\n", logger.Lines);

        Assert.DoesNotContain("Corner Grocery", logged);
        Assert.DoesNotContain("47.49", logged);
    }
}
