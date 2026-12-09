using Anthropic;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BillsMinimalApi.Receipts;

public static class ReceiptSetup
{
    /// <summary>
    /// Registers whatever reads receipts: Claude when there is an API key in
    /// the environment, and otherwise a reader that says reading is not set
    /// up. No key is not a startup failure — everything but the reading still
    /// works, and a developer without a key should be able to run the app.
    /// </summary>
    public static IServiceCollection AddReceiptReading(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ReceiptOptions>(configuration.GetSection(ReceiptOptions.SectionName));

        // The read route settles an unclear date against the clock, key or no key.
        services.TryAddSingleton(TimeProvider.System);

        // The environment and nowhere else — not IConfiguration, which would
        // also read it out of appsettings.json if somebody put it there.
        var apiKey = Environment.GetEnvironmentVariable(ReceiptOptions.ApiKeyVariable);

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            services.AddSingleton<IReceiptReader, UnconfiguredReceiptReader>();
            return services;
        }

        // One client for the process: it owns an HttpClient.
        services.AddSingleton(new AnthropicClient { ApiKey = apiKey.Trim() });
        services.AddSingleton<IReceiptReader, ClaudeReceiptReader>();

        return services;
    }
}
