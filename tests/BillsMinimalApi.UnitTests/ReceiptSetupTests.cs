using System.Net;
using System.Text;
using System.Text.Json;
using Anthropic;
using BillsMinimalApi.Receipts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BillsMinimalApi.UnitTests;

public sealed class ReceiptSetupTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri?> RequestUris { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUris.Add(request.RequestUri);
            return Task.FromResult(respond(request));
        }
    }

    private static IConfiguration BuildConfig(Dictionary<string, string?> values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

    private static ServiceProvider BuildProvider(
        Dictionary<string, string?> configValues,
        Dictionary<string, string?> envValues,
        Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddReceiptReading(
            BuildConfig(configValues),
            name => envValues.TryGetValue(name, out var value) ? value : null);
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static string GeminiSuccessBody(string modelVersion) =>
        JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        role = "model",
                        parts = new[]
                        {
                            new
                            {
                                text = """{"merchant":"Corner Grocery","date":"2026-12-03","dateOrderClear":true,"total":12.50,"category":"Groceries","items":[{"name":"Milk","amount":4.50}],"note":null}""",
                            },
                        },
                    },
                    finishReason = "STOP",
                },
            },
            usageMetadata = new
            {
                promptTokenCount = 100,
                candidatesTokenCount = 20,
                cachedContentTokenCount = 40,
            },
            modelVersion,
        });

    [Fact]
    public async Task AddReceiptReading_wires_gemini_claude_unconfigured_and_rejects_unknown_provider()
    {
        // 1. Default config (Provider omitted) + GEMINI_API_KEY set -> TwoTierReceiptReader singleton.
        {
            using var provider = BuildProvider(
                new Dictionary<string, string?>(),
                new Dictionary<string, string?> { [ReceiptOptions.GeminiApiKeyVariable] = "test-gemini-key" });

            var first = provider.GetRequiredService<IReceiptReader>();
            var second = provider.GetRequiredService<IReceiptReader>();
            Assert.IsType<TwoTierReceiptReader>(first);
            Assert.Same(first, second);
            Assert.NotNull(provider.GetService<TimeProvider>());
        }

        // 2. Default config + GEMINI_API_KEY missing (even if placed in IConfiguration!) -> UnconfiguredReceiptReader.
        {
            using var provider = BuildProvider(
                new Dictionary<string, string?>
                {
                    ["Receipts:GEMINI_API_KEY"] = "config-key-must-be-ignored",
                    [ReceiptOptions.GeminiApiKeyVariable] = "config-key-must-be-ignored",
                },
                new Dictionary<string, string?>());

            var reader = provider.GetRequiredService<IReceiptReader>();
            Assert.IsType<UnconfiguredReceiptReader>(reader);
        }

        // 3. Provider = "Gemini" + GeminiFallbackModel = "" + GEMINI_API_KEY set -> single-tier TwoTierReceiptReader.
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
            using var provider = BuildProvider(
                new Dictionary<string, string?>
                {
                    ["Receipts:Provider"] = "gemini",
                    ["Receipts:GeminiModel"] = "gemini-2.5-flash-lite",
                    ["Receipts:GeminiFallbackModel"] = "",
                },
                new Dictionary<string, string?> { [ReceiptOptions.GeminiApiKeyVariable] = "test-gemini-key" },
                services => services.AddHttpClient("GeminiReceipts")
                    .ConfigurePrimaryHttpMessageHandler(() => handler));

            var reader = provider.GetRequiredService<IReceiptReader>();
            Assert.IsType<TwoTierReceiptReader>(reader);

            var result = await reader.ReadAsync(
                new[] { new ReceiptImage("image/jpeg", new byte[] { 1, 2, 3 }) },
                CancellationToken.None);

            Assert.Single(handler.RequestUris);
            Assert.False(result.Escalated);
        }

        // 4. Provider = "Gemini" + GeminiFallbackModel equal to GeminiModel (trimmed, case-insensitive) -> single-tier.
        {
            var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
            using var provider = BuildProvider(
                new Dictionary<string, string?>
                {
                    ["Receipts:Provider"] = "Gemini",
                    ["Receipts:GeminiModel"] = "gemini-2.5-flash-lite",
                    ["Receipts:GeminiFallbackModel"] = "  GEMINI-2.5-FLASH-LITE  ",
                },
                new Dictionary<string, string?> { [ReceiptOptions.GeminiApiKeyVariable] = "test-gemini-key" },
                services => services.AddHttpClient("GeminiReceipts")
                    .ConfigurePrimaryHttpMessageHandler(() => handler));

            var reader = provider.GetRequiredService<IReceiptReader>();
            Assert.IsType<TwoTierReceiptReader>(reader);

            var result = await reader.ReadAsync(
                new[] { new ReceiptImage("image/jpeg", new byte[] { 1, 2, 3 }) },
                CancellationToken.None);

            Assert.Single(handler.RequestUris);
            Assert.False(result.Escalated);
        }

        // 5. Provider = "Claude" + ANTHROPIC_API_KEY set -> TwoTierReceiptReader wrapping ClaudeReceiptReader.
        {
            using var provider = BuildProvider(
                new Dictionary<string, string?> { ["Receipts:Provider"] = "claude" },
                new Dictionary<string, string?> { [ReceiptOptions.ApiKeyVariable] = "test-anthropic-key" });

            var reader = provider.GetRequiredService<IReceiptReader>();
            Assert.IsType<TwoTierReceiptReader>(reader);
            Assert.NotNull(provider.GetService<AnthropicClient>());
            Assert.NotNull(provider.GetService<ClaudeReceiptReader>());
        }

        // 6. Provider = "Claude" + ANTHROPIC_API_KEY missing (even if in IConfiguration!) -> UnconfiguredReceiptReader.
        {
            using var provider = BuildProvider(
                new Dictionary<string, string?>
                {
                    ["Receipts:Provider"] = "Claude",
                    ["Receipts:ANTHROPIC_API_KEY"] = "config-key-must-be-ignored",
                    [ReceiptOptions.ApiKeyVariable] = "config-key-must-be-ignored",
                },
                new Dictionary<string, string?>());

            var reader = provider.GetRequiredService<IReceiptReader>();
            Assert.IsType<UnconfiguredReceiptReader>(reader);
        }

        // 7. Unknown or blank provider -> throws InvalidOperationException at registration time.
        foreach (var badProvider in new[] { "OpenAI", "", "   " })
        {
            var services = new ServiceCollection();
            Assert.Throws<InvalidOperationException>(() =>
                services.AddReceiptReading(
                    BuildConfig(new Dictionary<string, string?> { ["Receipts:Provider"] = badProvider }),
                    _ => null));
        }
    }

    [Fact]
    public async Task AddReceiptReading_gemini_http_client_uses_default_base_uri_infinite_timeout_and_two_tier_escalation()
    {
        var handler = new StubHandler(req =>
        {
            var uri = req.RequestUri?.ToString() ?? "";
            if (uri.Contains("gemini-2.5-flash-lite", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(GeminiSuccessBody("gemini-2.5-flash"), Encoding.UTF8, "application/json"),
            };
        });

        using var provider = BuildProvider(
            new Dictionary<string, string?>(),
            new Dictionary<string, string?> { [ReceiptOptions.GeminiApiKeyVariable] = "test-gemini-key" },
            services => services.AddHttpClient("GeminiReceipts")
                .ConfigurePrimaryHttpMessageHandler(() => handler));

        var httpFactory = provider.GetRequiredService<IHttpClientFactory>();
        using var client = httpFactory.CreateClient("GeminiReceipts");
        Assert.Equal(GeminiReceiptReader.DefaultBaseUri, client.BaseAddress);
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);

        var reader = provider.GetRequiredService<IReceiptReader>();
        var result = await reader.ReadAsync(
            new[] { new ReceiptImage("image/jpeg", new byte[] { 1, 2, 3 }) },
            CancellationToken.None);

        Assert.Equal(2, handler.RequestUris.Count);
        Assert.Contains("v1beta/models/gemini-2.5-flash-lite:generateContent", handler.RequestUris[0]?.ToString());
        Assert.Contains("v1beta/models/gemini-2.5-flash:generateContent", handler.RequestUris[1]?.ToString());
        Assert.True(result.Escalated);
        Assert.NotNull(result.Reading);
        Assert.Equal("Corner Grocery", result.Reading.Merchant);
    }

    [Fact]
    public void AddReceiptReading_rejects_blank_gemini_model_when_gemini_key_is_set()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(() =>
            services.AddReceiptReading(
                BuildConfig(new Dictionary<string, string?>
                {
                    ["Receipts:Provider"] = "Gemini",
                    ["Receipts:GeminiModel"] = "   ",
                }),
                name => name == ReceiptOptions.GeminiApiKeyVariable ? "test-gemini-key" : null));
    }
}
