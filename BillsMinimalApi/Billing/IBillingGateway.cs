using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Billing;

/// <summary>Normalized snapshot of a Stripe Subscription mapped into app domain types.</summary>
public sealed record StripeSubscriptionSnapshot(
    string SubscriptionId,
    string? CustomerId,
    string? PriceId,
    SubscriptionStatus Status,
    DateTime? CurrentPeriodStart,
    DateTime? CurrentPeriodEnd,
    bool CancelAtPeriodEnd,
    string? UserId = null,
    DateTime? CreatedUtc = null);

/// <summary>Normalized snapshot of a Stripe Checkout Session.</summary>
public sealed record StripeCheckoutSnapshot(
    string SessionId,
    string? Status,
    string? Mode,
    string? CustomerId,
    string? ClientReferenceId,
    string? SubscriptionId,
    StripeSubscriptionSnapshot? Subscription,
    string? MetadataUserId = null,
    DateTime? CreatedUtc = null);

/// <summary>Subset of Stripe webhook event types handled by billing sync.</summary>
public enum StripeWebhookEventKind
{
    Ignored = 0,
    CheckoutSessionCompleted = 1,
    SubscriptionCreated = 2,
    SubscriptionUpdated = 3,
    SubscriptionDeleted = 4,
    InvoicePaymentFailed = 5,
    InvoicePaid = 6,
}

/// <summary>Verified and normalized Stripe webhook payload.</summary>
public sealed record StripeWebhookEvent(
    string EventId,
    string EventType,
    StripeWebhookEventKind Kind,
    DateTime CreatedUtc,
    string? CustomerId = null,
    string? UserId = null,
    string? Mode = null,
    string? SubscriptionId = null,
    StripeSubscriptionSnapshot? Subscription = null,
    DateTime? InvoicePeriodEndUtc = null);

/// <summary>Thrown when a Stripe webhook signature header is missing or fails HMAC verification.</summary>
public sealed class BillingWebhookSignatureException : Exception
{
    public BillingWebhookSignatureException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>Seam between the API and Stripe SDK so billing logic can be tested without network calls.</summary>
public interface IBillingGateway
{
    bool IsConfigured { get; }

    Task<string> CreateCustomerAsync(string userId, string email, string displayName, CancellationToken ct);

    Task<string> CreateProCheckoutSessionAsync(
        string customerId,
        string userId,
        string successUrl,
        string cancelUrl,
        CancellationToken ct);

    Task<string> CreateCustomerPortalSessionAsync(string customerId, string returnUrl, CancellationToken ct);

    Task<StripeCheckoutSnapshot?> GetCheckoutSessionAsync(string sessionId, CancellationToken ct);

    Task<StripeSubscriptionSnapshot?> GetSubscriptionAsync(string subscriptionId, CancellationToken ct);

    StripeWebhookEvent VerifyAndParseWebhook(string jsonPayload, string signatureHeader);
}
