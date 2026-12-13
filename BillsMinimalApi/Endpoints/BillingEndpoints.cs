using System.Buffers;
using System.Text;
using BillsMinimalApi.Auth;
using BillsMinimalApi.Billing;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BillsMinimalApi.Endpoints;

public static class BillingEndpoints
{
    public const string Route = "/restapi/billing";

    public const string WebhookRoute = "/webhooks/stripe";

    /// <summary>
    /// Where billing and webhook events log. Event IDs, event types, and internal
    /// user IDs only: never emails, signatures, or raw payloads.
    /// </summary>
    public const string LogCategory = "BillsMinimalApi.Billing";

    internal const int MaxWebhookBodyBytes = 512 * 1024; // 524,288 bytes

    private const string DemoForbiddenMessage =
        "The shared demo account cannot subscribe. Create your own account to upgrade.";

    private const string BillingUnavailableMessage =
        "Billing is not configured on this server.";

    public static void MapBillingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Route).WithTags("Billing");

        // BILLING OVERVIEW & LIVE USAGE
        group.MapGet("/", async (
            AppDbContext db,
            ICurrentUser currentUser,
            EntitlementService entitlements,
            IBillingGateway gateway,
            IOptions<BillingOptions> options,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
            {
                return Results.Unauthorized();
            }

            var user = await LoadCurrentUserAsync(db, userId, cancellationToken);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            var overview = await BuildOverviewAsync(
                db,
                entitlements,
                gateway,
                options.Value,
                user.Id,
                user.Email,
                cancellationToken);

            return Results.Ok(overview);
        });

        // CREATE STRIPE HOSTED CHECKOUT SESSION
        group.MapPost("/checkout", async (
            AppDbContext db,
            ICurrentUser currentUser,
            IBillingGateway gateway,
            IOptions<BillingOptions> options,
            TimeProvider time,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
            {
                return Results.Unauthorized();
            }

            var user = await LoadCurrentUserAsync(db, userId, cancellationToken);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            if (IsDemoUser(user.Email))
            {
                return DemoForbidden();
            }

            if (!gateway.IsConfigured)
            {
                return BillingUnavailable();
            }

            var existing = await db.UserSubscriptions
                .AsNoTracking()
                .SingleOrDefaultAsync(s => s.UserId == userId, cancellationToken);

            if (existing is not null && IsActiveOrPastDue(existing.Status))
            {
                return AlreadySubscribed();
            }

            var customerId = NullIfWhiteSpace(existing?.StripeCustomerId);
            if (customerId is null)
            {
                // Create the Stripe customer outside any DB transaction; the gateway's
                // per-user idempotency key prevents duplicate customers on concurrent clicks.
                var createdCustomerId = await gateway.CreateCustomerAsync(
                    userId,
                    user.Email,
                    user.DisplayName,
                    cancellationToken);

                var persisted = await PersistCustomerIdAsync(
                    db,
                    userId,
                    createdCustomerId,
                    time,
                    cancellationToken);

                if (persisted.AlreadySubscribed)
                {
                    return AlreadySubscribed();
                }

                customerId = persisted.CustomerId;
            }

            var baseUrl = options.Value.NormalizedAppBaseUrl();
            var successUrl = $"{baseUrl}/billing?checkout=success&session_id={{CHECKOUT_SESSION_ID}}";
            var cancelUrl = $"{baseUrl}/billing?checkout=cancel";

            var checkoutUrl = await gateway.CreateProCheckoutSessionAsync(
                customerId,
                userId,
                successUrl,
                cancelUrl,
                cancellationToken);

            loggers.CreateLogger(LogCategory).LogInformation(
                "Created Stripe checkout session for user {UserId}",
                userId);

            return Results.Ok(new BillingRedirectDto(checkoutUrl));
        });

        // CREATE STRIPE CUSTOMER PORTAL SESSION
        group.MapPost("/portal", async (
            AppDbContext db,
            ICurrentUser currentUser,
            IBillingGateway gateway,
            IOptions<BillingOptions> options,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
            {
                return Results.Unauthorized();
            }

            var user = await LoadCurrentUserAsync(db, userId, cancellationToken);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            if (IsDemoUser(user.Email))
            {
                return DemoForbidden();
            }

            if (!gateway.IsConfigured)
            {
                return BillingUnavailable();
            }

            var customerId = await db.UserSubscriptions
                .AsNoTracking()
                .Where(s => s.UserId == userId)
                .Select(s => s.StripeCustomerId)
                .SingleOrDefaultAsync(cancellationToken);

            var normalizedCustomerId = NullIfWhiteSpace(customerId);
            if (normalizedCustomerId is null)
            {
                return Results.BadRequest("No Stripe billing account exists for this user yet.");
            }

            var returnUrl = $"{options.Value.NormalizedAppBaseUrl()}/billing";
            var portalUrl = await gateway.CreateCustomerPortalSessionAsync(
                normalizedCustomerId,
                returnUrl,
                cancellationToken);

            loggers.CreateLogger(LogCategory).LogInformation(
                "Created Stripe portal session for user {UserId}",
                userId);

            return Results.Ok(new BillingRedirectDto(portalUrl));
        });

        // SYNCHRONIZE COMPLETED CHECKOUT SESSION ON RETURN
        group.MapPost("/checkout/sync", async (
            SyncCheckoutRequest request,
            AppDbContext db,
            ICurrentUser currentUser,
            IBillingGateway gateway,
            BillingSyncService syncService,
            EntitlementService entitlements,
            IOptions<BillingOptions> options,
            TimeProvider time,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
            {
                return Results.Unauthorized();
            }

            var user = await LoadCurrentUserAsync(db, userId, cancellationToken);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            if (IsDemoUser(user.Email))
            {
                return DemoForbidden();
            }

            if (!gateway.IsConfigured)
            {
                return BillingUnavailable();
            }

            if (string.IsNullOrWhiteSpace(request.SessionId))
            {
                return Results.BadRequest("SessionId is required.");
            }

            var sessionId = request.SessionId.Trim();
            var session = await gateway.GetCheckoutSessionAsync(sessionId, cancellationToken);
            if (session is null)
            {
                return Results.NotFound();
            }

            var existingCustomerId = await db.UserSubscriptions
                .AsNoTracking()
                .Where(s => s.UserId == userId)
                .Select(s => s.StripeCustomerId)
                .SingleOrDefaultAsync(cancellationToken);

            var hasClientReference = !string.IsNullOrWhiteSpace(session.ClientReferenceId);
            var clientReferenceMatches = hasClientReference
                && string.Equals(session.ClientReferenceId!.Trim(), userId, StringComparison.Ordinal);

            var normalizedUserCustomerId = NullIfWhiteSpace(existingCustomerId);
            var normalizedSessionCustomerId = NullIfWhiteSpace(session.CustomerId);
            var customerMatches = normalizedUserCustomerId is not null
                && normalizedSessionCustomerId is not null
                && string.Equals(normalizedUserCustomerId, normalizedSessionCustomerId, StringComparison.Ordinal);

            if ((hasClientReference && !clientReferenceMatches)
                || (!clientReferenceMatches && !customerMatches))
            {
                return Results.NotFound();
            }

            if (string.Equals(session.Mode, "subscription", StringComparison.OrdinalIgnoreCase)
                && string.Equals(session.Status, "complete", StringComparison.OrdinalIgnoreCase))
            {
                var subscriptionSnapshot = session.Subscription;
                if (subscriptionSnapshot is null && !string.IsNullOrWhiteSpace(session.SubscriptionId))
                {
                    subscriptionSnapshot = await gateway.GetSubscriptionAsync(
                        session.SubscriptionId.Trim(),
                        cancellationToken);
                }

                if (subscriptionSnapshot is not null)
                {
                    var eventCreatedUtc = subscriptionSnapshot.CreatedUtc
                        ?? session.CreatedUtc
                        ?? time.GetUtcNow().UtcDateTime;

                    await syncService.ApplySubscriptionSnapshotAsync(
                        userId,
                        normalizedSessionCustomerId ?? normalizedUserCustomerId,
                        subscriptionSnapshot,
                        eventCreatedUtc,
                        cancellationToken);

                    loggers.CreateLogger(LogCategory).LogInformation(
                        "Synchronized Stripe checkout session for user {UserId}",
                        userId);
                }
            }

            var overview = await BuildOverviewAsync(
                db,
                entitlements,
                gateway,
                options.Value,
                user.Id,
                user.Email,
                cancellationToken);

            return Results.Ok(overview);
        });

        // STRIPE WEBHOOK RECEIVER
        app.MapPost(WebhookRoute, async (
            HttpContext httpContext,
            AppDbContext db,
            IBillingGateway gateway,
            BillingSyncService syncService,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (!gateway.IsConfigured)
            {
                return BillingUnavailable();
            }

            if (httpContext.Request.ContentLength is > MaxWebhookBodyBytes)
            {
                return WebhookTooLarge();
            }

            var (tooLarge, payload) = await ReadBoundedBodyAsync(
                httpContext.Request.Body,
                MaxWebhookBodyBytes,
                cancellationToken);

            if (tooLarge)
            {
                return WebhookTooLarge();
            }

            var logger = loggers.CreateLogger(LogCategory);
            var signatureValues = httpContext.Request.Headers["Stripe-Signature"];
            if (signatureValues.Count != 1 || string.IsNullOrWhiteSpace(signatureValues[0]))
            {
                logger.LogWarning("Rejected Stripe webhook with missing Stripe-Signature header.");
                return Results.Problem(
                    "Missing Stripe-Signature header.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            StripeWebhookEvent webhookEvent;
            try
            {
                webhookEvent = gateway.VerifyAndParseWebhook(payload, signatureValues[0]!);
            }
            catch (BillingWebhookSignatureException)
            {
                logger.LogWarning("Rejected Stripe webhook with invalid signature.");
                return Results.Problem(
                    "Invalid Stripe webhook signature.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            await syncService.ApplyWebhookEventAsync(webhookEvent, cancellationToken);

            var resolvedUserId = NullIfWhiteSpace(webhookEvent.UserId);
            if (resolvedUserId is null && !string.IsNullOrWhiteSpace(webhookEvent.CustomerId))
            {
                var customerId = webhookEvent.CustomerId.Trim();
                resolvedUserId = await db.UserSubscriptions
                    .AsNoTracking()
                    .Where(s => s.StripeCustomerId == customerId)
                    .Select(s => s.UserId)
                    .SingleOrDefaultAsync(cancellationToken);
            }

            logger.LogInformation(
                "Processed Stripe webhook {EventId} ({EventType}) for user {UserId}",
                webhookEvent.EventId,
                webhookEvent.EventType,
                resolvedUserId ?? "unknown");

            return Results.Ok();
        })
        .AllowAnonymous()
        .DisableAntiforgery()
        .WithTags("Billing");
    }

    private sealed record CurrentUserInfo(string Id, string Email, string DisplayName);

    private static Task<CurrentUserInfo?> LoadCurrentUserAsync(
        AppDbContext db,
        string userId,
        CancellationToken cancellationToken) =>
        db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new CurrentUserInfo(u.Id, u.Email ?? string.Empty, u.DisplayName))
            .SingleOrDefaultAsync(cancellationToken);

    private static async Task<BillingOverviewDto> BuildOverviewAsync(
        AppDbContext db,
        EntitlementService entitlements,
        IBillingGateway gateway,
        BillingOptions options,
        string userId,
        string email,
        CancellationToken cancellationToken)
    {
        var subscription = await db.UserSubscriptions
            .AsNoTracking()
            .Where(s => s.UserId == userId)
            .Select(s => new
            {
                s.Status,
                s.CurrentPeriodEnd,
                s.CancelAtPeriodEnd,
                s.StripeCustomerId,
            })
            .SingleOrDefaultAsync(cancellationToken);

        var status = subscription?.Status ?? SubscriptionStatus.None;
        var plan = PlanLimits.EffectivePlan(status);
        var usage = await entitlements.GetUsageAsync(userId, cancellationToken);
        var priceLabel = NullIfWhiteSpace(options.ProMonthlyPriceLabel);

        return new BillingOverviewDto(
            Plan: plan,
            Status: status,
            CurrentPeriodEnd: UtcDateTime.Normalize(subscription?.CurrentPeriodEnd),
            CancelAtPeriodEnd: subscription?.CancelAtPeriodEnd ?? false,
            BillingConfigured: gateway.IsConfigured,
            HasBillingAccount: !string.IsNullOrWhiteSpace(subscription?.StripeCustomerId),
            IsDemoAccount: IsDemoUser(email),
            ProMonthlyPriceLabel: priceLabel,
            Limits: PlanLimits.For(plan),
            Usage: usage);
    }

    private static async Task<(bool AlreadySubscribed, string CustomerId)> PersistCustomerIdAsync(
        AppDbContext db,
        string userId,
        string createdCustomerId,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async ct =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var lockKey = FormattableString.Invariant($"user-billing:{userId}");
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
                ct);

            var existing = await db.UserSubscriptions
                .SingleOrDefaultAsync(s => s.UserId == userId, ct);

            if (existing is not null && IsActiveOrPastDue(existing.Status))
            {
                await tx.CommitAsync(ct);
                return (AlreadySubscribed: true, CustomerId: existing.StripeCustomerId ?? createdCustomerId);
            }

            var resolvedCustomerId = NullIfWhiteSpace(existing?.StripeCustomerId) ?? createdCustomerId.Trim();
            var now = UtcDateTime.Normalize(time.GetUtcNow().UtcDateTime);

            if (existing is null)
            {
                db.UserSubscriptions.Add(new UserSubscription
                {
                    UserId = userId,
                    StripeCustomerId = resolvedCustomerId,
                    Status = SubscriptionStatus.None,
                    UpdatedAt = now,
                });
            }
            else if (string.IsNullOrWhiteSpace(existing.StripeCustomerId))
            {
                existing.StripeCustomerId = resolvedCustomerId;
                existing.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return (AlreadySubscribed: false, CustomerId: resolvedCustomerId);
        }, cancellationToken);
    }

    private static async Task<(bool TooLarge, string Payload)> ReadBoundedBodyAsync(
        Stream body,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            var totalRead = 0;
            while (true)
            {
                var remainingAllowed = maxBytes - totalRead + 1;
                var toRead = Math.Min(chunk.Length, remainingAllowed);
                var read = await body.ReadAsync(chunk.AsMemory(0, toRead), cancellationToken);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
                if (totalRead > maxBytes)
                {
                    return (TooLarge: true, Payload: string.Empty);
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.TryGetBuffer(out var segment)
                ? (TooLarge: false, Payload: Encoding.UTF8.GetString(segment))
                : (TooLarge: false, Payload: Encoding.UTF8.GetString(buffer.ToArray()));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    private static bool IsDemoUser(string? email) =>
        string.Equals(email, DbSeeder.DemoEmail, StringComparison.OrdinalIgnoreCase);

    private static bool IsActiveOrPastDue(SubscriptionStatus status) =>
        status is SubscriptionStatus.Active or SubscriptionStatus.PastDue;

    private static IResult DemoForbidden() =>
        Results.Problem(DemoForbiddenMessage, statusCode: StatusCodes.Status403Forbidden);

    private static IResult BillingUnavailable() =>
        Results.Problem(BillingUnavailableMessage, statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult AlreadySubscribed() =>
        Results.Problem(
            "You already have an active Pro subscription.",
            statusCode: StatusCodes.Status409Conflict);

    private static IResult WebhookTooLarge() =>
        Results.Problem(
            "Webhook payload exceeds the 512 KB limit.",
            statusCode: StatusCodes.Status413PayloadTooLarge);

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
