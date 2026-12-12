using System.Runtime.CompilerServices;
using Anthropic;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: InternalsVisibleTo("BillsMinimalApi.UnitTests")]

namespace BillsMinimalApi.Receipts;

public static class ReceiptSetup
{
    public const string GeminiHttpClientName = "GeminiReceipts";

    /// <summary>
    /// Registers whatever reads receipts: two-tier Gemini (default) or Claude
    /// when the active provider's API key is in the environment, and otherwise a
    /// reader that says reading is not set up. No key is not a startup failure —
    /// everything but the reading still works, and a developer without a key
    /// should be able to run the app.
    /// </summary>
    public static IServiceCollection AddReceiptReading(this IServiceCollection services, IConfiguration configuration) =>
        services.AddReceiptReading(configuration, Environment.GetEnvironmentVariable);

    internal static IServiceCollection AddReceiptReading(
        this IServiceCollection services,
        IConfiguration configuration,
        Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        var section = configuration.GetSection(ReceiptOptions.SectionName);
        services.Configure<ReceiptOptions>(section);

        // The read route settles an unclear date against the clock, key or no key.
        services.TryAddSingleton(TimeProvider.System);

        var options = section.Get<ReceiptOptions>() ?? new ReceiptOptions();
        var isGemini = string.Equals(options.Provider, "Gemini", StringComparison.OrdinalIgnoreCase);
        var isClaude = string.Equals(options.Provider, "Claude", StringComparison.OrdinalIgnoreCase);

        if (!isGemini && !isClaude)
        {
            throw new InvalidOperationException(
                $"Unknown receipt provider '{options.Provider}'. Expected 'Gemini' or 'Claude'.");
        }

        if (isClaude)
        {
            // The environment and nowhere else — not IConfiguration, which would
            // also read it out of appsettings.json if somebody put it there.
            var claudeKey = getEnvironmentVariable(ReceiptOptions.ApiKeyVariable);
            if (string.IsNullOrWhiteSpace(claudeKey))
            {
                services.AddSingleton<IReceiptReader, UnconfiguredReceiptReader>();
                return services;
            }

            // One client for the process: it owns an HttpClient.
            services.AddSingleton(new AnthropicClient { ApiKey = claudeKey.Trim() });
            services.AddSingleton<ClaudeReceiptReader>();
            services.AddSingleton<IReceiptReader>(sp => new TwoTierReceiptReader(
                sp.GetRequiredService<ClaudeReceiptReader>(),
                fallback: null,
                sp.GetRequiredService<ILogger<TwoTierReceiptReader>>()));

            return services;
        }

        // The environment and nowhere else — not IConfiguration, which would
        // also read it out of appsettings.json if somebody put it there.
        var geminiKey = getEnvironmentVariable(ReceiptOptions.GeminiApiKeyVariable);
        if (string.IsNullOrWhiteSpace(geminiKey))
        {
            services.AddSingleton<IReceiptReader, UnconfiguredReceiptReader>();
            return services;
        }

        if (string.IsNullOrWhiteSpace(options.GeminiModel))
        {
            throw new InvalidOperationException(
                "Receipts:GeminiModel must not be blank when Gemini receipt reading is configured.");
        }

        var primaryModel = options.GeminiModel.Trim();
        var fallbackModel = options.GeminiFallbackModel?.Trim();
        var hasFallback = !string.IsNullOrWhiteSpace(fallbackModel)
            && !string.Equals(fallbackModel, primaryModel, StringComparison.OrdinalIgnoreCase);

        // Infinite HandlerLifetime + SocketsHttpHandler PooledConnectionLifetime
        // lets the singleton reader reuse pooled connections and rotate DNS
        // safely without IHttpClientFactory handler-expiry leaks.
        // Timeout.InfiniteTimeSpan leaves per-tier and total deadlines to
        // TwoTierReceiptReader / GeminiReceiptReader linked tokens.
        services.AddHttpClient(GeminiHttpClientName, client =>
        {
            client.BaseAddress = GeminiReceiptReader.DefaultBaseUri;
            client.Timeout = Timeout.InfiniteTimeSpan;
        })
        .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        });

        var trimmedGeminiKey = geminiKey.Trim();
        services.AddSingleton<IReceiptReader>(sp =>
        {
            var http = sp.GetRequiredService<IHttpClientFactory>().CreateClient(GeminiHttpClientName);
            var geminiLogger = sp.GetRequiredService<ILogger<GeminiReceiptReader>>();
            var twoTierLogger = sp.GetRequiredService<ILogger<TwoTierReceiptReader>>();

            var primary = new GeminiReceiptReader(http, trimmedGeminiKey, primaryModel, geminiLogger);
            IReceiptReader? fallback = hasFallback
                ? new GeminiReceiptReader(http, trimmedGeminiKey, fallbackModel!, geminiLogger)
                : null;

            return new TwoTierReceiptReader(primary, fallback, twoTierLogger);
        });

        return services;
    }
}
