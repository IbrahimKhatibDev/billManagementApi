namespace BillsMinimalApi.Billing;

/// <summary>
/// Fallback gateway registered when <see cref="BillingOptions.SecretKeyVariable"/>
/// is unset so local development and CI run cleanly without Stripe credentials.
/// </summary>
public sealed class UnconfiguredBillingGateway : IBillingGateway
{
    public bool IsConfigured => false;

    public Task<string> CreateCustomerAsync(
        string userId,
        string email,
        string displayName,
        CancellationToken ct) =>
        throw new InvalidOperationException("Stripe billing is not configured.");

    public Task<string> CreateProCheckoutSessionAsync(
        string customerId,
        string userId,
        string successUrl,
        string cancelUrl,
        CancellationToken ct) =>
        throw new InvalidOperationException("Stripe billing is not configured.");

    public Task<string> CreateCustomerPortalSessionAsync(
        string customerId,
        string returnUrl,
        CancellationToken ct) =>
        throw new InvalidOperationException("Stripe billing is not configured.");

    public Task<StripeCheckoutSnapshot?> GetCheckoutSessionAsync(string sessionId, CancellationToken ct) =>
        throw new InvalidOperationException("Stripe billing is not configured.");

    public Task<StripeSubscriptionSnapshot?> GetSubscriptionAsync(string subscriptionId, CancellationToken ct) =>
        throw new InvalidOperationException("Stripe billing is not configured.");

    public StripeWebhookEvent VerifyAndParseWebhook(string jsonPayload, string signatureHeader) =>
        throw new InvalidOperationException("Stripe billing is not configured.");
}
