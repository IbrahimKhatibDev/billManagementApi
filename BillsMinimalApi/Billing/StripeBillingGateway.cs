using System.Net;
using System.Text.Json;
using BillsMinimalApi.Data;
using Microsoft.Extensions.Options;
using Stripe;

namespace BillsMinimalApi.Billing;

/// <summary>
/// Production <see cref="IBillingGateway"/> backed by <c>Stripe.net</c> using an
/// instance-scoped <see cref="StripeClient"/> (never global <see cref="StripeConfiguration.ApiKey"/>).
/// </summary>
public sealed class StripeBillingGateway : IBillingGateway
{
    private readonly CustomerService _customers;
    private readonly Stripe.Checkout.SessionService _checkoutSessions;
    private readonly Stripe.BillingPortal.SessionService _portalSessions;
    private readonly SubscriptionService _subscriptions;
    private readonly string _webhookSecret;
    private readonly string _proMonthlyPriceId;

    public StripeBillingGateway(
        string secretKey,
        string webhookSecret,
        IOptions<BillingOptions> options)
        : this(
            secretKey,
            webhookSecret,
            (options ?? throw new ArgumentNullException(nameof(options))).Value.ProMonthlyPriceId)
    {
    }

    internal StripeBillingGateway(string secretKey, string webhookSecret, string proMonthlyPriceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secretKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(webhookSecret);
        ArgumentException.ThrowIfNullOrWhiteSpace(proMonthlyPriceId);

        var client = new StripeClient(secretKey.Trim());
        _customers = new CustomerService(client);
        _checkoutSessions = new Stripe.Checkout.SessionService(client);
        _portalSessions = new Stripe.BillingPortal.SessionService(client);
        _subscriptions = new SubscriptionService(client);
        _webhookSecret = webhookSecret.Trim();
        _proMonthlyPriceId = proMonthlyPriceId.Trim();
    }

    public bool IsConfigured => true;

    public async Task<string> CreateCustomerAsync(
        string userId,
        string email,
        string displayName,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(email);

        var options = new CustomerCreateOptions
        {
            Email = email,
            Name = string.IsNullOrWhiteSpace(displayName) ? null : displayName,
            Metadata = new Dictionary<string, string>
            {
                ["userId"] = userId,
            },
        };

        var requestOptions = new RequestOptions
        {
            IdempotencyKey = $"bills-customer-{userId}",
        };

        var customer = await _customers.CreateAsync(options, requestOptions, ct);
        return customer.Id;
    }

    public async Task<string> CreateProCheckoutSessionAsync(
        string customerId,
        string userId,
        string successUrl,
        string cancelUrl,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(successUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(cancelUrl);

        var options = new Stripe.Checkout.SessionCreateOptions
        {
            Mode = "subscription",
            Customer = customerId,
            ClientReferenceId = userId,
            SuccessUrl = successUrl,
            CancelUrl = cancelUrl,
            AllowPromotionCodes = true,
            LineItems =
            [
                new Stripe.Checkout.SessionLineItemOptions
                {
                    Price = _proMonthlyPriceId,
                    Quantity = 1,
                },
            ],
            Metadata = new Dictionary<string, string>
            {
                ["userId"] = userId,
            },
            SubscriptionData = new Stripe.Checkout.SessionSubscriptionDataOptions
            {
                Metadata = new Dictionary<string, string>
                {
                    ["userId"] = userId,
                },
            },
        };

        var session = await _checkoutSessions.CreateAsync(options, cancellationToken: ct);
        return session.Url
            ?? throw new InvalidOperationException("Stripe Checkout session did not include a redirect URL.");
    }

    public async Task<string> CreateCustomerPortalSessionAsync(
        string customerId,
        string returnUrl,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(returnUrl);

        var options = new Stripe.BillingPortal.SessionCreateOptions
        {
            Customer = customerId,
            ReturnUrl = returnUrl,
        };

        var session = await _portalSessions.CreateAsync(options, cancellationToken: ct);
        return session.Url
            ?? throw new InvalidOperationException("Stripe Customer Portal session did not include a redirect URL.");
    }

    public async Task<StripeCheckoutSnapshot?> GetCheckoutSessionAsync(string sessionId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        try
        {
            var options = new Stripe.Checkout.SessionGetOptions
            {
                Expand = ["subscription"],
            };

            var session = await _checkoutSessions.GetAsync(sessionId, options, cancellationToken: ct);
            if (session is null)
            {
                return null;
            }

            return new StripeCheckoutSnapshot(
                SessionId: session.Id,
                Status: session.Status,
                Mode: session.Mode,
                CustomerId: NullIfWhiteSpace(session.CustomerId) ?? NullIfWhiteSpace(session.Customer?.Id),
                ClientReferenceId: NullIfWhiteSpace(session.ClientReferenceId),
                SubscriptionId: NullIfWhiteSpace(session.SubscriptionId) ?? NullIfWhiteSpace(session.Subscription?.Id),
                Subscription: session.Subscription is not null ? MapSubscription(session.Subscription) : null,
                MetadataUserId: GetMetadataValue(session.Metadata, "userId"),
                CreatedUtc: NormalizeStripeTimestamp(session.Created));
        }
        catch (StripeException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<StripeSubscriptionSnapshot?> GetSubscriptionAsync(string subscriptionId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subscriptionId);

        try
        {
            var subscription = await _subscriptions.GetAsync(subscriptionId, cancellationToken: ct);
            return subscription is not null ? MapSubscription(subscription) : null;
        }
        catch (StripeException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public StripeWebhookEvent VerifyAndParseWebhook(string jsonPayload, string signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(jsonPayload))
        {
            throw new BillingWebhookSignatureException("Webhook payload is empty.");
        }

        if (string.IsNullOrWhiteSpace(signatureHeader))
        {
            throw new BillingWebhookSignatureException("Missing Stripe-Signature header.");
        }

        Event stripeEvent;
        try
        {
            stripeEvent = EventUtility.ConstructEvent(
                jsonPayload,
                signatureHeader,
                _webhookSecret,
                throwOnApiVersionMismatch: false);
        }
        catch (StripeException ex)
        {
            throw new BillingWebhookSignatureException("Invalid Stripe webhook signature or payload.", ex);
        }

        var createdUtc = UtcDateTime.Normalize(stripeEvent.Created);

        return stripeEvent.Type switch
        {
            EventTypes.CheckoutSessionCompleted => MapCheckoutCompleted(stripeEvent, createdUtc),
            EventTypes.CustomerSubscriptionCreated => MapSubscriptionEvent(
                stripeEvent,
                StripeWebhookEventKind.SubscriptionCreated,
                createdUtc),
            EventTypes.CustomerSubscriptionUpdated => MapSubscriptionEvent(
                stripeEvent,
                StripeWebhookEventKind.SubscriptionUpdated,
                createdUtc),
            EventTypes.CustomerSubscriptionDeleted => MapSubscriptionEvent(
                stripeEvent,
                StripeWebhookEventKind.SubscriptionDeleted,
                createdUtc),
            EventTypes.InvoicePaymentFailed => MapInvoiceEvent(
                stripeEvent,
                StripeWebhookEventKind.InvoicePaymentFailed,
                createdUtc),
            EventTypes.InvoicePaid => MapInvoiceEvent(
                stripeEvent,
                StripeWebhookEventKind.InvoicePaid,
                createdUtc),
            _ => new StripeWebhookEvent(
                EventId: stripeEvent.Id,
                EventType: stripeEvent.Type,
                Kind: StripeWebhookEventKind.Ignored,
                CreatedUtc: createdUtc),
        };
    }

    private static StripeWebhookEvent MapCheckoutCompleted(Event stripeEvent, DateTime createdUtc)
    {
        var session = stripeEvent.Data.Object as Stripe.Checkout.Session;
        var customerId = NullIfWhiteSpace(session?.CustomerId) ?? NullIfWhiteSpace(session?.Customer?.Id);
        var userId = NullIfWhiteSpace(session?.ClientReferenceId)
            ?? GetMetadataValue(session?.Metadata, "userId");
        var subscriptionId = NullIfWhiteSpace(session?.SubscriptionId)
            ?? NullIfWhiteSpace(session?.Subscription?.Id);

        return new StripeWebhookEvent(
            EventId: stripeEvent.Id,
            EventType: stripeEvent.Type,
            Kind: StripeWebhookEventKind.CheckoutSessionCompleted,
            CreatedUtc: createdUtc,
            CustomerId: customerId,
            UserId: userId,
            Mode: NullIfWhiteSpace(session?.Mode),
            SubscriptionId: subscriptionId);
    }

    private static StripeWebhookEvent MapSubscriptionEvent(
        Event stripeEvent,
        StripeWebhookEventKind kind,
        DateTime createdUtc)
    {
        var sub = stripeEvent.Data.Object as Stripe.Subscription;
        var snapshot = sub is not null ? MapSubscription(sub) : null;

        return new StripeWebhookEvent(
            EventId: stripeEvent.Id,
            EventType: stripeEvent.Type,
            Kind: kind,
            CreatedUtc: createdUtc,
            CustomerId: snapshot?.CustomerId,
            UserId: snapshot?.UserId,
            SubscriptionId: snapshot?.SubscriptionId,
            Subscription: snapshot);
    }

    private static StripeWebhookEvent MapInvoiceEvent(
        Event stripeEvent,
        StripeWebhookEventKind kind,
        DateTime createdUtc)
    {
        var invoice = stripeEvent.Data.Object as Stripe.Invoice;
        var customerId = NullIfWhiteSpace(invoice?.CustomerId) ?? NullIfWhiteSpace(invoice?.Customer?.Id);
        var subscriptionId = ExtractInvoiceSubscriptionId(invoice);
        var userId = GetMetadataValue(invoice?.Parent?.SubscriptionDetails?.Metadata, "userId")
            ?? GetMetadataValue(invoice?.Metadata, "userId");
        var periodEnd = kind == StripeWebhookEventKind.InvoicePaid
            ? ExtractInvoicePeriodEnd(invoice)
            : null;

        return new StripeWebhookEvent(
            EventId: stripeEvent.Id,
            EventType: stripeEvent.Type,
            Kind: kind,
            CreatedUtc: createdUtc,
            CustomerId: customerId,
            UserId: userId,
            SubscriptionId: subscriptionId,
            InvoicePeriodEndUtc: periodEnd);
    }

    private static StripeSubscriptionSnapshot MapSubscription(Subscription sub)
    {
        var (periodStart, periodEnd) = ExtractSubscriptionPeriod(sub);
        var priceId = sub.Items?.Data?
            .Select(item => NullIfWhiteSpace(item.Price?.Id))
            .FirstOrDefault(id => id is not null);

        return new StripeSubscriptionSnapshot(
            SubscriptionId: sub.Id,
            CustomerId: NullIfWhiteSpace(sub.CustomerId) ?? NullIfWhiteSpace(sub.Customer?.Id),
            PriceId: priceId,
            Status: StripeStatusMapper.Map(sub.Status),
            CurrentPeriodStart: periodStart,
            CurrentPeriodEnd: periodEnd,
            CancelAtPeriodEnd: sub.CancelAtPeriodEnd,
            UserId: GetMetadataValue(sub.Metadata, "userId"),
            CreatedUtc: NormalizeStripeTimestamp(sub.Created));
    }

    /// <summary>
    /// Stripe API 2025-03-31+ stores billing period timestamps on <see cref="SubscriptionItem"/>
    /// rather than directly on <see cref="Subscription"/>; older webhook API versions still place
    /// them on the subscription root, which is preserved in <see cref="StripeEntity.RawJsonElement"/>.
    /// </summary>
    private static (DateTime? Start, DateTime? End) ExtractSubscriptionPeriod(Subscription sub)
    {
        var itemStarts = sub.Items?.Data?
            .Select(i => NormalizeStripeTimestamp(i.CurrentPeriodStart))
            .OfType<DateTime>()
            .ToList();
        var itemEnds = sub.Items?.Data?
            .Select(i => NormalizeStripeTimestamp(i.CurrentPeriodEnd))
            .OfType<DateTime>()
            .ToList();

        DateTime? periodStart = itemStarts is { Count: > 0 } ? itemStarts.Min() : null;
        DateTime? periodEnd = itemEnds is { Count: > 0 } ? itemEnds.Max() : null;

        periodStart ??= TryReadRawUnixTimestamp(sub.RawJsonElement, "current_period_start");
        periodEnd ??= TryReadRawUnixTimestamp(sub.RawJsonElement, "current_period_end");

        return (periodStart, periodEnd);
    }

    private static string? ExtractInvoiceSubscriptionId(Invoice? invoice)
    {
        if (invoice is null)
        {
            return null;
        }

        return NullIfWhiteSpace(invoice.Parent?.SubscriptionDetails?.SubscriptionId)
            ?? NullIfWhiteSpace(invoice.Parent?.SubscriptionDetails?.Subscription?.Id)
            ?? TryReadRawString(invoice.RawJsonElement, "subscription")
            ?? invoice.Lines?.Data?
                .Select(line =>
                    NullIfWhiteSpace(line.Parent?.SubscriptionItemDetails?.Subscription)
                    ?? NullIfWhiteSpace(line.SubscriptionId)
                    ?? NullIfWhiteSpace(line.Subscription?.Id))
                .FirstOrDefault(id => id is not null);
    }

    /// <summary>
    /// On modern Stripe invoices, <see cref="Invoice.PeriodEnd"/> is the invoice cutoff timestamp
    /// (often the period start), while <see cref="InvoiceLineItem.Period"/> holds the billed service window.
    /// </summary>
    private static DateTime? ExtractInvoicePeriodEnd(Invoice? invoice)
    {
        if (invoice is null)
        {
            return null;
        }

        var lineItems = invoice.Lines?.Data;
        if (lineItems is { Count: > 0 })
        {
            var subscriptionLineEnd = lineItems
                .Where(line => line.Parent?.SubscriptionItemDetails is not null
                    || !string.IsNullOrWhiteSpace(line.SubscriptionId)
                    || line.Subscription is not null)
                .Select(line => line.Period is not null ? NormalizeStripeTimestamp(line.Period.End) : null)
                .OfType<DateTime>()
                .DefaultIfEmpty()
                .Max();

            if (subscriptionLineEnd > DateTime.MinValue)
            {
                return subscriptionLineEnd;
            }

            var anyLineEnd = lineItems
                .Select(line => line.Period is not null ? NormalizeStripeTimestamp(line.Period.End) : null)
                .OfType<DateTime>()
                .DefaultIfEmpty()
                .Max();

            if (anyLineEnd > DateTime.MinValue)
            {
                return anyLineEnd;
            }
        }

        return NormalizeStripeTimestamp(invoice.PeriodEnd);
    }

    private static DateTime? NormalizeStripeTimestamp(DateTime value) =>
        value > DateTime.UnixEpoch ? UtcDateTime.Normalize(value) : null;

    private static DateTime? TryReadRawUnixTimestamp(JsonElement? raw, string propertyName)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } obj
            || !obj.TryGetProperty(propertyName, out var prop)
            || prop.ValueKind != JsonValueKind.Number
            || !prop.TryGetInt64(out var unixSeconds)
            || unixSeconds <= 0)
        {
            return null;
        }

        return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime;
    }

    private static string? TryReadRawString(JsonElement? raw, string propertyName)
    {
        if (raw is not { ValueKind: JsonValueKind.Object } obj
            || !obj.TryGetProperty(propertyName, out var prop)
            || prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return NullIfWhiteSpace(prop.GetString());
    }

    private static string? GetMetadataValue(Dictionary<string, string>? metadata, string key) =>
        metadata is not null && metadata.TryGetValue(key, out var value)
            ? NullIfWhiteSpace(value)
            : null;

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
