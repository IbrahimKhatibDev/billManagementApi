using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BillsMinimalApi.Billing;

/// <summary>Maps raw Stripe subscription status strings to <see cref="SubscriptionStatus"/>.</summary>
public static class StripeStatusMapper
{
    public static SubscriptionStatus Map(string? stripeStatus) =>
        stripeStatus?.Trim().ToLowerInvariant() switch
        {
            "active" => SubscriptionStatus.Active,
            "trialing" => SubscriptionStatus.Active,
            "past_due" => SubscriptionStatus.PastDue,
            "canceled" => SubscriptionStatus.Canceled,
            "incomplete" => SubscriptionStatus.Incomplete,
            "incomplete_expired" => SubscriptionStatus.Incomplete,
            "unpaid" => SubscriptionStatus.Unpaid,
            "paused" => SubscriptionStatus.Unpaid,
            _ => SubscriptionStatus.None,
        };
}

/// <summary>Pure state-transition and ordering rules for Stripe billing sync.</summary>
public static class BillingSyncRules
{
    /// <summary>
    /// Rejects webhooks/syncs older than the latest event already applied so delayed
    /// retries cannot regress newer state; equal timestamps are allowed because Stripe
    /// event timestamps have 1-second resolution.
    /// </summary>
    public static bool ShouldApplyEvent(DateTime? lastEventCreatedUtc, DateTime incomingEventCreatedUtc)
    {
        if (!lastEventCreatedUtc.HasValue)
        {
            return true;
        }

        return UtcDateTime.Normalize(incomingEventCreatedUtc)
            >= UtcDateTime.Normalize(lastEventCreatedUtc.Value);
    }

    /// <summary>
    /// Prevents a delayed <c>customer.subscription.deleted</c> event for an older
    /// subscription from downgrading a newer replacement subscription.
    /// </summary>
    public static bool ShouldApplyDeletion(string? currentSubscriptionId, string? deletedSubscriptionId)
    {
        if (string.IsNullOrWhiteSpace(deletedSubscriptionId))
        {
            return false;
        }

        return string.IsNullOrWhiteSpace(currentSubscriptionId)
            || string.Equals(currentSubscriptionId, deletedSubscriptionId, StringComparison.Ordinal);
    }

    /// <summary>
    /// An <c>invoice.payment_failed</c> event moves <see cref="SubscriptionStatus.Active"/>
    /// or <see cref="SubscriptionStatus.Incomplete"/> to <see cref="SubscriptionStatus.PastDue"/>,
    /// without regressing already-terminal <see cref="SubscriptionStatus.Canceled"/> or
    /// <see cref="SubscriptionStatus.Unpaid"/> states.
    /// </summary>
    public static bool ShouldTransitionOnPaymentFailed(SubscriptionStatus currentStatus) =>
        currentStatus is SubscriptionStatus.Active or SubscriptionStatus.Incomplete;

    /// <summary>
    /// An <c>invoice.paid</c> event transitions non-canceled subscriptions to
    /// <see cref="SubscriptionStatus.Active"/>, without resurrecting an already-terminal
    /// <see cref="SubscriptionStatus.Canceled"/> subscription on same-second
    /// out-of-order webhook delivery.
    /// </summary>
    public static bool ShouldTransitionOnInvoicePaid(SubscriptionStatus currentStatus) =>
        currentStatus != SubscriptionStatus.Canceled;

    /// <summary>
    /// Allows a subscription snapshot update unless it is a non-Pro event for a different
    /// superseded subscription (e.g., an abandoned checkout expiring as <c>incomplete_expired</c>)
    /// while the user currently holds an active Pro subscription.
    /// </summary>
    public static bool ShouldApplySubscriptionUpdate(
        SubscriptionStatus currentStatus,
        string? currentSubscriptionId,
        StripeSubscriptionSnapshot incoming)
    {
        ArgumentNullException.ThrowIfNull(incoming);

        if (string.IsNullOrWhiteSpace(currentSubscriptionId)
            || string.Equals(currentSubscriptionId, incoming.SubscriptionId, StringComparison.Ordinal))
        {
            return true;
        }

        var currentIsPro = PlanLimits.EffectivePlan(currentStatus) == PlanTier.Pro;
        var incomingIsPro = PlanLimits.EffectivePlan(incoming.Status) == PlanTier.Pro;
        return !(currentIsPro && !incomingIsPro);
    }
}

/// <summary>
/// Serializes subscription updates per user under <c>user-billing:{userId}</c> advisory
/// locks, enforces webhook idempotency via <see cref="ProcessedStripeEvent"/>, and guards
/// against out-of-order or superseded Stripe events.
/// </summary>
public sealed class BillingSyncService
{
    private const string ProcessedEventPrimaryKey = "PK_ProcessedStripeEvents";

    private readonly AppDbContext _db;
    private readonly IBillingGateway _gateway;
    private readonly TimeProvider _time;
    private readonly ILogger<BillingSyncService> _logger;

    public BillingSyncService(
        AppDbContext db,
        IBillingGateway gateway,
        TimeProvider time,
        ILogger<BillingSyncService> logger)
    {
        _db = db;
        _gateway = gateway;
        _time = time;
        _logger = logger;
    }

    public async Task ApplyWebhookEventAsync(StripeWebhookEvent webhookEvent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(webhookEvent);

        if (webhookEvent.Kind == StripeWebhookEventKind.Ignored)
        {
            return;
        }

        // Fetch authoritative subscription state outside any DB transaction so we never
        // hold PostgreSQL locks across outbound Stripe HTTP calls.
        StripeSubscriptionSnapshot? fetchedSubscription = null;
        if (webhookEvent.Kind == StripeWebhookEventKind.CheckoutSessionCompleted)
        {
            if (!string.Equals(webhookEvent.Mode, "subscription", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(webhookEvent.SubscriptionId))
            {
                return;
            }

            fetchedSubscription = await _gateway.GetSubscriptionAsync(webhookEvent.SubscriptionId, ct);
            if (fetchedSubscription is null)
            {
                _logger.LogWarning(
                    "Ignoring Stripe webhook event {EventId} ({EventType}) because the subscription could not be loaded.",
                    webhookEvent.EventId,
                    webhookEvent.EventType);
                return;
            }
        }

        var strategy = _db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async innerCt =>
        {
            _db.ChangeTracker.Clear();
            await using var tx = await _db.Database.BeginTransactionAsync(innerCt);

            var customerId = NullIfWhiteSpace(webhookEvent.CustomerId)
                ?? NullIfWhiteSpace(fetchedSubscription?.CustomerId);

            var userId = await ResolveUserIdAsync(
                customerId,
                NullIfWhiteSpace(webhookEvent.UserId) ?? NullIfWhiteSpace(fetchedSubscription?.UserId),
                innerCt);

            if (userId is null)
            {
                _logger.LogWarning(
                    "Ignoring Stripe webhook event {EventId} ({EventType}) because no matching user exists.",
                    webhookEvent.EventId,
                    webhookEvent.EventType);
                await tx.RollbackAsync(innerCt);
                return;
            }

            await AcquireUserBillingLockAsync(userId, innerCt);

            if (await _db.ProcessedStripeEvents.AsNoTracking()
                .AnyAsync(e => e.EventId == webhookEvent.EventId, innerCt))
            {
                await tx.CommitAsync(innerCt);
                return;
            }

            var now = UtcDateTime.Normalize(_time.GetUtcNow().UtcDateTime);
            _db.ProcessedStripeEvents.Add(new ProcessedStripeEvent
            {
                EventId = webhookEvent.EventId,
                EventType = webhookEvent.EventType,
                ProcessedAt = now,
            });

            var subscription = await _db.UserSubscriptions
                .SingleOrDefaultAsync(s => s.UserId == userId, innerCt);

            var eventCreatedUtc = UtcDateTime.Normalize(webhookEvent.CreatedUtc);

            if (BillingSyncRules.ShouldApplyEvent(subscription?.LastStripeEventCreated, eventCreatedUtc))
            {
                ApplyEventToSubscription(
                    userId,
                    customerId,
                    webhookEvent,
                    fetchedSubscription,
                    subscription,
                    eventCreatedUtc,
                    now);
            }

            try
            {
                await _db.SaveChangesAsync(innerCt);
                await tx.CommitAsync(innerCt);
            }
            catch (DbUpdateException ex) when (IsProcessedEventDuplicate(ex))
            {
                await tx.RollbackAsync(innerCt);
            }
        }, ct);
    }

    public async Task ApplySubscriptionSnapshotAsync(
        string userId,
        string? customerId,
        StripeSubscriptionSnapshot snapshot,
        DateTime eventCreatedUtc,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(snapshot);

        var normalizedEventCreated = UtcDateTime.Normalize(eventCreatedUtc);
        var normalizedCustomerId = NullIfWhiteSpace(customerId) ?? NullIfWhiteSpace(snapshot.CustomerId);

        var strategy = _db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async innerCt =>
        {
            _db.ChangeTracker.Clear();
            await using var tx = await _db.Database.BeginTransactionAsync(innerCt);

            await AcquireUserBillingLockAsync(userId, innerCt);

            var subscription = await _db.UserSubscriptions
                .SingleOrDefaultAsync(s => s.UserId == userId, innerCt);

            if (!BillingSyncRules.ShouldApplyEvent(subscription?.LastStripeEventCreated, normalizedEventCreated))
            {
                await tx.CommitAsync(innerCt);
                return;
            }

            if (subscription is not null
                && !BillingSyncRules.ShouldApplySubscriptionUpdate(
                    subscription.Status,
                    subscription.StripeSubscriptionId,
                    snapshot))
            {
                await tx.CommitAsync(innerCt);
                return;
            }

            var now = UtcDateTime.Normalize(_time.GetUtcNow().UtcDateTime);
            var entity = GetOrAddSubscription(userId, subscription);
            ApplySnapshotToEntity(entity, normalizedCustomerId, snapshot, normalizedEventCreated, now);

            await _db.SaveChangesAsync(innerCt);
            await tx.CommitAsync(innerCt);
        }, ct);
    }

    private void ApplyEventToSubscription(
        string userId,
        string? customerId,
        StripeWebhookEvent webhookEvent,
        StripeSubscriptionSnapshot? fetchedSubscription,
        UserSubscription? existing,
        DateTime eventCreatedUtc,
        DateTime now)
    {
        switch (webhookEvent.Kind)
        {
            case StripeWebhookEventKind.CheckoutSessionCompleted:
                if (fetchedSubscription is not null
                    && (existing is null || BillingSyncRules.ShouldApplySubscriptionUpdate(
                        existing.Status,
                        existing.StripeSubscriptionId,
                        fetchedSubscription)))
                {
                    var entity = GetOrAddSubscription(userId, existing);
                    ApplySnapshotToEntity(entity, customerId, fetchedSubscription, eventCreatedUtc, now);
                }
                break;

            case StripeWebhookEventKind.SubscriptionCreated:
            case StripeWebhookEventKind.SubscriptionUpdated:
                if (webhookEvent.Subscription is { } subSnapshot
                    && (existing is null || BillingSyncRules.ShouldApplySubscriptionUpdate(
                        existing.Status,
                        existing.StripeSubscriptionId,
                        subSnapshot)))
                {
                    var entity = GetOrAddSubscription(userId, existing);
                    ApplySnapshotToEntity(entity, customerId, subSnapshot, eventCreatedUtc, now);
                }
                break;

            case StripeWebhookEventKind.SubscriptionDeleted:
                if (webhookEvent.Subscription is { } deletedSnapshot
                    && BillingSyncRules.ShouldApplyDeletion(
                        existing?.StripeSubscriptionId,
                        deletedSnapshot.SubscriptionId))
                {
                    var entity = GetOrAddSubscription(userId, existing);
                    var canceledSnapshot = deletedSnapshot with
                    {
                        Status = SubscriptionStatus.Canceled,
                        CancelAtPeriodEnd = false,
                    };
                    ApplySnapshotToEntity(entity, customerId, canceledSnapshot, eventCreatedUtc, now);
                }
                break;

            case StripeWebhookEventKind.InvoicePaymentFailed:
                if (existing is not null
                    && MatchesSubscription(existing.StripeSubscriptionId, webhookEvent.SubscriptionId)
                    && BillingSyncRules.ShouldTransitionOnPaymentFailed(existing.Status))
                {
                    existing.Status = SubscriptionStatus.PastDue;
                    existing.LastStripeEventCreated = eventCreatedUtc;
                    existing.UpdatedAt = now;
                }
                break;

            case StripeWebhookEventKind.InvoicePaid:
                if (existing is not null
                    && MatchesSubscription(existing.StripeSubscriptionId, webhookEvent.SubscriptionId)
                    && BillingSyncRules.ShouldTransitionOnInvoicePaid(existing.Status))
                {
                    existing.Status = SubscriptionStatus.Active;
                    if (webhookEvent.InvoicePeriodEndUtc is { } periodEnd)
                    {
                        existing.CurrentPeriodEnd = UtcDateTime.Normalize(periodEnd);
                    }
                    existing.LastStripeEventCreated = eventCreatedUtc;
                    existing.UpdatedAt = now;
                }
                break;
        }
    }

    private UserSubscription GetOrAddSubscription(string userId, UserSubscription? existing)
    {
        if (existing is not null)
        {
            return existing;
        }

        var created = new UserSubscription
        {
            UserId = userId,
        };
        _db.UserSubscriptions.Add(created);
        return created;
    }

    internal static void ApplySnapshotToEntity(
        UserSubscription entity,
        string? customerId,
        StripeSubscriptionSnapshot snapshot,
        DateTime eventCreatedUtc,
        DateTime now)
    {
        var sameSubscription = string.Equals(
            entity.StripeSubscriptionId,
            snapshot.SubscriptionId,
            StringComparison.Ordinal);
        var normalizedStart = UtcDateTime.Normalize(snapshot.CurrentPeriodStart);
        var normalizedEnd = UtcDateTime.Normalize(snapshot.CurrentPeriodEnd);

        entity.StripeCustomerId = NullIfWhiteSpace(customerId)
            ?? NullIfWhiteSpace(snapshot.CustomerId)
            ?? entity.StripeCustomerId;
        entity.StripeSubscriptionId = snapshot.SubscriptionId;
        entity.StripePriceId = sameSubscription
            ? snapshot.PriceId ?? entity.StripePriceId
            : snapshot.PriceId;
        entity.Status = snapshot.Status;
        entity.CurrentPeriodStart = sameSubscription
            ? normalizedStart ?? entity.CurrentPeriodStart
            : normalizedStart;
        entity.CurrentPeriodEnd = sameSubscription
            ? normalizedEnd ?? entity.CurrentPeriodEnd
            : normalizedEnd;
        entity.CancelAtPeriodEnd = snapshot.CancelAtPeriodEnd;
        entity.LastStripeEventCreated = eventCreatedUtc;
        entity.UpdatedAt = now;
    }

    private async Task<string?> ResolveUserIdAsync(
        string? customerId,
        string? fallbackUserId,
        CancellationToken ct)
    {
        string? userId = null;
        if (!string.IsNullOrWhiteSpace(customerId))
        {
            userId = await _db.UserSubscriptions
                .AsNoTracking()
                .Where(s => s.StripeCustomerId == customerId)
                .Select(s => s.UserId)
                .SingleOrDefaultAsync(ct);
        }

        userId ??= fallbackUserId;

        if (string.IsNullOrWhiteSpace(userId))
        {
            return null;
        }

        var exists = await _db.Users
            .AsNoTracking()
            .AnyAsync(u => u.Id == userId, ct);

        return exists ? userId : null;
    }

    private Task AcquireUserBillingLockAsync(string userId, CancellationToken ct)
    {
        var lockKey = FormattableString.Invariant($"user-billing:{userId}");
        return _db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
            ct);
    }

    private static bool MatchesSubscription(string? currentSubscriptionId, string? eventSubscriptionId) =>
        !string.IsNullOrWhiteSpace(currentSubscriptionId)
        && !string.IsNullOrWhiteSpace(eventSubscriptionId)
        && string.Equals(currentSubscriptionId, eventSubscriptionId, StringComparison.Ordinal);

    private static bool IsProcessedEventDuplicate(DbUpdateException ex) =>
        ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: ProcessedEventPrimaryKey,
        };

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
