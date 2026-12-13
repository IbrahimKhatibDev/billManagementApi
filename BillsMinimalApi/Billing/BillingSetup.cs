using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BillsMinimalApi.Billing;

public static class BillingSetup
{
    /// <summary>
    /// Registers Stripe billing services, startup option validation, and
    /// <see cref="BillingSyncService"/>. When <c>STRIPE_SECRET_KEY</c> is unset,
    /// registers <see cref="UnconfiguredBillingGateway"/> so local dev and CI run
    /// cleanly without Stripe credentials.
    /// </summary>
    public static IServiceCollection AddBilling(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment) =>
        services.AddBilling(configuration, environment, Environment.GetEnvironmentVariable);

    internal static IServiceCollection AddBilling(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        var section = configuration.GetSection(BillingOptions.SectionName);
        services.Configure<BillingOptions>(section);
        services.PostConfigure<BillingOptions>(options =>
        {
            options.ProMonthlyPriceId = (options.ProMonthlyPriceId ?? string.Empty).Trim();
            options.ProMonthlyPriceLabel = (options.ProMonthlyPriceLabel ?? string.Empty).Trim();
            options.AppBaseUrl = options.NormalizedAppBaseUrl();
        });

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<BillingSyncService>();
        services.AddScoped<EntitlementService>();

        var options = section.Get<BillingOptions>() ?? new BillingOptions();

        // Environment variables only — never IConfiguration, so secrets cannot land in appsettings files.
        var secretKey = getEnvironmentVariable(BillingOptions.SecretKeyVariable);
        if (string.IsNullOrWhiteSpace(secretKey))
        {
            services.AddSingleton<IBillingGateway, UnconfiguredBillingGateway>();
            return services;
        }

        if (string.IsNullOrWhiteSpace(options.ProMonthlyPriceId))
        {
            throw new InvalidOperationException(
                "Billing:ProMonthlyPriceId must not be blank when STRIPE_SECRET_KEY is configured.");
        }

        var webhookSecret = getEnvironmentVariable(BillingOptions.WebhookSecretVariable);
        if (string.IsNullOrWhiteSpace(webhookSecret))
        {
            throw new InvalidOperationException(
                $"Missing required Stripe webhook secret: set environment variable '{BillingOptions.WebhookSecretVariable}'.");
        }

        var normalizedBaseUrl = options.NormalizedAppBaseUrl();
        if (string.IsNullOrWhiteSpace(normalizedBaseUrl)
            || !Uri.TryCreate(normalizedBaseUrl, UriKind.Absolute, out var baseUri)
            || string.IsNullOrWhiteSpace(baseUri.Host))
        {
            throw new InvalidOperationException(
                "Billing:AppBaseUrl must be a valid absolute URI when STRIPE_SECRET_KEY is configured.");
        }

        var schemeAllowed = environment.IsDevelopment()
            ? baseUri.Scheme == Uri.UriSchemeHttps || baseUri.Scheme == Uri.UriSchemeHttp
            : baseUri.Scheme == Uri.UriSchemeHttps;

        if (!schemeAllowed)
        {
            throw new InvalidOperationException(
                "Billing:AppBaseUrl must use HTTPS outside the Development environment.");
        }

        var trimmedSecretKey = secretKey.Trim();
        var trimmedWebhookSecret = webhookSecret.Trim();

        services.AddSingleton<IBillingGateway>(sp => new StripeBillingGateway(
            trimmedSecretKey,
            trimmedWebhookSecret,
            sp.GetRequiredService<IOptions<BillingOptions>>()));

        return services;
    }
}
