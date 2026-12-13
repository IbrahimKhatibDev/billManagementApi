using System.Collections.Concurrent;
using System.Text.Json;
using BillsMinimalApi.Billing;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Deterministic in-memory <see cref="IBillingGateway"/> for integration tests.
/// Ensures tests never reach Stripe even when Stripe credentials are present
/// in the host environment.
/// </summary>
public sealed class FakeBillingGateway : IBillingGateway
{
    public const string DefaultWebhookSignature = "t=1700000000,v1=fake_valid_sig";

    private int _nextId;

    public bool IsConfigured { get; set; } = true;

    public ConcurrentQueue<(string UserId, string Email, string DisplayName)> CreateCustomerCalls { get; } = new();

    public ConcurrentQueue<(string CustomerId, string UserId, string SuccessUrl, string CancelUrl)> CheckoutSessionCalls { get; } = new();

    public ConcurrentQueue<(string CustomerId, string ReturnUrl)> PortalSessionCalls { get; } = new();

    public ConcurrentDictionary<string, string> CustomersByUserId { get; } = new(StringComparer.Ordinal);

    public ConcurrentDictionary<string, StripeCheckoutSnapshot> CheckoutSessions { get; } = new(StringComparer.Ordinal);

    public ConcurrentDictionary<string, StripeSubscriptionSnapshot> Subscriptions { get; } = new(StringComparer.Ordinal);

    public ConcurrentDictionary<string, StripeWebhookEvent> WebhookEventsByPayload { get; } = new(StringComparer.Ordinal);

    public Func<string, string, StripeWebhookEvent>? CustomWebhookParser { get; set; }

    public string ExpectedWebhookSignature { get; set; } = DefaultWebhookSignature;

    public Task<string> CreateCustomerAsync(
        string userId,
        string email,
        string displayName,
        CancellationToken ct)
    {
        EnsureConfigured();
        CreateCustomerCalls.Enqueue((userId, email, displayName));
        var customerId = CustomersByUserId.GetOrAdd(
            userId,
            _ => $"cus_fake_{Interlocked.Increment(ref _nextId)}");
        return Task.FromResult(customerId);
    }

    public Task<string> CreateProCheckoutSessionAsync(
        string customerId,
        string userId,
        string successUrl,
        string cancelUrl,
        CancellationToken ct)
    {
        EnsureConfigured();
        CheckoutSessionCalls.Enqueue((customerId, userId, successUrl, cancelUrl));
        var sessionId = $"cs_fake_{Interlocked.Increment(ref _nextId)}";
        return Task.FromResult($"https://checkout.stripe.test/pay/{sessionId}");
    }

    public Task<string> CreateCustomerPortalSessionAsync(
        string customerId,
        string returnUrl,
        CancellationToken ct)
    {
        EnsureConfigured();
        PortalSessionCalls.Enqueue((customerId, returnUrl));
        var portalId = $"bps_fake_{Interlocked.Increment(ref _nextId)}";
        return Task.FromResult($"https://billing.stripe.test/session/{portalId}");
    }

    public Task<StripeCheckoutSnapshot?> GetCheckoutSessionAsync(string sessionId, CancellationToken ct)
    {
        EnsureConfigured();
        CheckoutSessions.TryGetValue(sessionId, out var snapshot);
        return Task.FromResult(snapshot);
    }

    public Task<StripeSubscriptionSnapshot?> GetSubscriptionAsync(string subscriptionId, CancellationToken ct)
    {
        EnsureConfigured();
        Subscriptions.TryGetValue(subscriptionId, out var snapshot);
        return Task.FromResult(snapshot);
    }

    public StripeWebhookEvent VerifyAndParseWebhook(string jsonPayload, string signatureHeader)
    {
        EnsureConfigured();

        if (CustomWebhookParser is { } parser)
        {
            return parser(jsonPayload, signatureHeader);
        }

        if (string.IsNullOrWhiteSpace(jsonPayload)
            || string.IsNullOrWhiteSpace(signatureHeader)
            || !string.Equals(signatureHeader, ExpectedWebhookSignature, StringComparison.Ordinal))
        {
            throw new BillingWebhookSignatureException("Invalid Stripe webhook signature.");
        }

        if (WebhookEventsByPayload.TryGetValue(jsonPayload, out var mapped))
        {
            return mapped;
        }

        var parsed = JsonSerializer.Deserialize<StripeWebhookEvent>(
            jsonPayload,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        return parsed ?? throw new BillingWebhookSignatureException("Webhook payload could not be parsed.");
    }

    public void Reset()
    {
        IsConfigured = true;
        Interlocked.Exchange(ref _nextId, 0);
        CreateCustomerCalls.Clear();
        CheckoutSessionCalls.Clear();
        PortalSessionCalls.Clear();
        CustomersByUserId.Clear();
        CheckoutSessions.Clear();
        Subscriptions.Clear();
        WebhookEventsByPayload.Clear();
        CustomWebhookParser = null;
        ExpectedWebhookSignature = DefaultWebhookSignature;
    }

    private void EnsureConfigured()
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("Stripe billing is not configured.");
        }
    }
}
