namespace BillsMinimalApi.Billing;

/// <summary>
/// Configuration for Stripe subscription billing. Secret credentials
/// (<see cref="SecretKeyVariable"/> and <see cref="WebhookSecretVariable"/>)
/// come exclusively from environment variables and never from configuration files.
/// </summary>
public sealed class BillingOptions
{
    public const string SectionName = "Billing";

    public const string SecretKeyVariable = "STRIPE_SECRET_KEY";

    public const string WebhookSecretVariable = "STRIPE_WEBHOOK_SECRET";

    /// <summary>Stripe recurring monthly Price ID for the Pro plan.</summary>
    public string ProMonthlyPriceId { get; set; } = string.Empty;

    /// <summary>
    /// Server-controlled origin used to construct Checkout and Customer Portal
    /// redirect URLs without trusting client headers or payloads.
    /// </summary>
    public string AppBaseUrl { get; set; } = "http://localhost:5254";

    /// <summary>Optional display price string rendered in the Billing UI (e.g. "$5/month").</summary>
    public string ProMonthlyPriceLabel { get; set; } = string.Empty;

    /// <summary>Returns <see cref="AppBaseUrl"/> trimmed and without trailing slashes.</summary>
    public string NormalizedAppBaseUrl() =>
        (AppBaseUrl ?? string.Empty).Trim().TrimEnd('/');
}
