using BillsMinimalApi.Billing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Stripe;

namespace BillsMinimalApi.UnitTests;

public sealed class BillingSetupTests
{
    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "BillsMinimalApi";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration BuildConfig(Dictionary<string, string?> values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

    private static ServiceProvider BuildProvider(
        Dictionary<string, string?> configValues,
        Dictionary<string, string?> envValues,
        string environmentName = "Production")
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBilling(
            BuildConfig(configValues),
            new FakeHostEnvironment(environmentName),
            name => envValues.TryGetValue(name, out var value) ? value : null);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Missing_secret_key_registers_unconfigured_gateway()
    {
        using var provider = BuildProvider(
            new Dictionary<string, string?>
            {
                ["Billing:ProMonthlyPriceId"] = "",
                ["Billing:AppBaseUrl"] = "http://localhost:5254",
            },
            new Dictionary<string, string?>(),
            Environments.Production);

        var gateway = provider.GetRequiredService<IBillingGateway>();
        Assert.IsType<UnconfiguredBillingGateway>(gateway);
        Assert.False(gateway.IsConfigured);
        Assert.NotNull(provider.GetService<TimeProvider>());
    }

    [Fact]
    public void Secret_key_in_configuration_is_ignored_when_env_var_missing()
    {
        using var provider = BuildProvider(
            new Dictionary<string, string?>
            {
                ["Billing:SecretKey"] = "sk_test_from_config",
                ["Billing:WebhookSecret"] = "whsec_from_config",
                [$"Billing:{BillingOptions.SecretKeyVariable}"] = "sk_test_from_config",
                [$"Billing:{BillingOptions.WebhookSecretVariable}"] = "whsec_from_config",
                [BillingOptions.SecretKeyVariable] = "sk_test_from_config",
                [BillingOptions.WebhookSecretVariable] = "whsec_from_config",
                ["Billing:ProMonthlyPriceId"] = "price_pro_monthly",
            },
            new Dictionary<string, string?>(),
            Environments.Production);

        var gateway = provider.GetRequiredService<IBillingGateway>();
        Assert.IsType<UnconfiguredBillingGateway>(gateway);
        Assert.False(gateway.IsConfigured);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Secret_key_without_price_id_throws_at_startup(string? priceId)
    {
        var configValues = new Dictionary<string, string?>
        {
            ["Billing:AppBaseUrl"] = "https://app.example.com",
        };
        if (priceId is not null)
        {
            configValues["Billing:ProMonthlyPriceId"] = priceId;
        }

        var envValues = new Dictionary<string, string?>
        {
            [BillingOptions.SecretKeyVariable] = "sk_test_123",
            [BillingOptions.WebhookSecretVariable] = "whsec_123",
        };

        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() =>
            services.AddBilling(
                BuildConfig(configValues),
                new FakeHostEnvironment(Environments.Production),
                name => envValues.TryGetValue(name, out var value) ? value : null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Secret_key_without_webhook_secret_throws_at_startup(string? webhookSecret)
    {
        var configValues = new Dictionary<string, string?>
        {
            ["Billing:ProMonthlyPriceId"] = "price_pro_monthly",
            ["Billing:AppBaseUrl"] = "https://app.example.com",
        };

        var envValues = new Dictionary<string, string?>
        {
            [BillingOptions.SecretKeyVariable] = "sk_test_123",
        };
        if (webhookSecret is not null)
        {
            envValues[BillingOptions.WebhookSecretVariable] = webhookSecret;
        }

        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() =>
            services.AddBilling(
                BuildConfig(configValues),
                new FakeHostEnvironment(Environments.Production),
                name => envValues.TryGetValue(name, out var value) ? value : null));
    }

    [Fact]
    public void Http_app_base_url_allowed_in_development_rejected_in_production()
    {
        var envValues = new Dictionary<string, string?>
        {
            [BillingOptions.SecretKeyVariable] = "sk_test_123",
            [BillingOptions.WebhookSecretVariable] = "whsec_123",
        };

        // Development allows http://localhost:5254
        {
            using var provider = BuildProvider(
                new Dictionary<string, string?>
                {
                    ["Billing:ProMonthlyPriceId"] = "price_pro_monthly",
                    ["Billing:AppBaseUrl"] = "http://localhost:5254",
                },
                envValues,
                Environments.Development);

            var options = provider.GetRequiredService<IOptions<BillingOptions>>().Value;
            Assert.Equal("http://localhost:5254", options.NormalizedAppBaseUrl());
        }

        // Production rejects http://
        {
            var services = new ServiceCollection();
            Assert.Throws<InvalidOperationException>(() =>
                services.AddBilling(
                    BuildConfig(new Dictionary<string, string?>
                    {
                        ["Billing:ProMonthlyPriceId"] = "price_pro_monthly",
                        ["Billing:AppBaseUrl"] = "http://localhost:5254",
                    }),
                    new FakeHostEnvironment(Environments.Production),
                    name => envValues.TryGetValue(name, out var value) ? value : null));
        }

        // Production rejects malformed/non-http(s) URLs
        foreach (var badUrl in new[] { "", "   ", "not-a-uri", "ftp://app.example.com" })
        {
            var services = new ServiceCollection();
            Assert.Throws<InvalidOperationException>(() =>
                services.AddBilling(
                    BuildConfig(new Dictionary<string, string?>
                    {
                        ["Billing:ProMonthlyPriceId"] = "price_pro_monthly",
                        ["Billing:AppBaseUrl"] = badUrl,
                    }),
                    new FakeHostEnvironment(Environments.Production),
                    name => envValues.TryGetValue(name, out var value) ? value : null));
        }

        // Production accepts https:// and trims trailing slash
        {
            using var provider = BuildProvider(
                new Dictionary<string, string?>
                {
                    ["Billing:ProMonthlyPriceId"] = "price_pro_monthly",
                    ["Billing:AppBaseUrl"] = "https://app.example.com/",
                },
                envValues,
                Environments.Production);

            var options = provider.GetRequiredService<IOptions<BillingOptions>>().Value;
            Assert.Equal("https://app.example.com", options.NormalizedAppBaseUrl());
            Assert.Equal("https://app.example.com", options.AppBaseUrl);
        }
    }

    [Fact]
    public void Valid_stripe_env_and_options_registers_configured_gateway()
    {
        var previousGlobalKey = StripeConfiguration.ApiKey;
        try
        {
            StripeConfiguration.ApiKey = null;

            using var provider = BuildProvider(
                new Dictionary<string, string?>
                {
                    ["Billing:ProMonthlyPriceId"] = "  price_pro_monthly  ",
                    ["Billing:AppBaseUrl"] = "https://bills.example.com/",
                    ["Billing:ProMonthlyPriceLabel"] = "$5/month",
                },
                new Dictionary<string, string?>
                {
                    [BillingOptions.SecretKeyVariable] = "  sk_test_123  ",
                    [BillingOptions.WebhookSecretVariable] = "  whsec_123  ",
                },
                Environments.Production);

            var gateway = provider.GetRequiredService<IBillingGateway>();
            Assert.IsType<StripeBillingGateway>(gateway);
            Assert.True(gateway.IsConfigured);

            var options = provider.GetRequiredService<IOptions<BillingOptions>>().Value;
            Assert.Equal("price_pro_monthly", options.ProMonthlyPriceId);
            Assert.Equal("https://bills.example.com", options.NormalizedAppBaseUrl());
            Assert.Equal("$5/month", options.ProMonthlyPriceLabel);

            // Never relies on global StripeConfiguration.ApiKey.
            Assert.Null(StripeConfiguration.ApiKey);
        }
        finally
        {
            StripeConfiguration.ApiKey = previousGlobalKey;
        }
    }
}
