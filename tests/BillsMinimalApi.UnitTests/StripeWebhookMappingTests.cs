using System.Security.Cryptography;
using System.Text;
using BillsMinimalApi.Billing;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;

namespace BillsMinimalApi.UnitTests;

public sealed class StripeWebhookMappingTests
{
    private const string TestWebhookSecret = "whsec_test_signing_secret";

    private static string SignPayload(string payload, string secret = TestWebhookSecret)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signedPayload = $"{timestamp}.{payload}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var signature = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(signedPayload)))
            .ToLowerInvariant();
        return $"t={timestamp},v1={signature}";
    }

    private static StripeBillingGateway CreateGateway() =>
        new("sk_test_dummy", TestWebhookSecret, "price_pro_monthly");

    [Theory]
    [InlineData("active", SubscriptionStatus.Active)]
    [InlineData("trialing", SubscriptionStatus.Active)]
    [InlineData("past_due", SubscriptionStatus.PastDue)]
    [InlineData("canceled", SubscriptionStatus.Canceled)]
    [InlineData("incomplete", SubscriptionStatus.Incomplete)]
    [InlineData("incomplete_expired", SubscriptionStatus.Incomplete)]
    [InlineData("unpaid", SubscriptionStatus.Unpaid)]
    [InlineData("paused", SubscriptionStatus.Unpaid)]
    [InlineData("unknown_status", SubscriptionStatus.None)]
    [InlineData("", SubscriptionStatus.None)]
    [InlineData(null, SubscriptionStatus.None)]
    public void StripeStatusMapper_maps_stripe_statuses(string? stripeStatus, SubscriptionStatus expected)
    {
        Assert.Equal(expected, StripeStatusMapper.Map(stripeStatus));
    }

    [Fact]
    public void ShouldApplyEvent_rejects_older_event_timestamp_and_accepts_equal_or_newer()
    {
        var baseline = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);

        Assert.True(BillingSyncRules.ShouldApplyEvent(null, baseline));
        Assert.False(BillingSyncRules.ShouldApplyEvent(baseline, baseline.AddSeconds(-1)));
        Assert.True(BillingSyncRules.ShouldApplyEvent(baseline, baseline));
        Assert.True(BillingSyncRules.ShouldApplyEvent(baseline, baseline.AddSeconds(1)));
    }

    [Fact]
    public void ShouldApplyDeletion_ignores_superseded_subscription_id()
    {
        Assert.False(BillingSyncRules.ShouldApplyDeletion("sub_new", "sub_old"));
        Assert.True(BillingSyncRules.ShouldApplyDeletion("sub_new", "sub_new"));
        Assert.True(BillingSyncRules.ShouldApplyDeletion(null, "sub_old"));
        Assert.False(BillingSyncRules.ShouldApplyDeletion("sub_new", null));
        Assert.False(BillingSyncRules.ShouldApplyDeletion("sub_new", ""));
    }

    [Theory]
    [InlineData(SubscriptionStatus.Active, true)]
    [InlineData(SubscriptionStatus.Incomplete, true)]
    [InlineData(SubscriptionStatus.Canceled, false)]
    [InlineData(SubscriptionStatus.Unpaid, false)]
    [InlineData(SubscriptionStatus.PastDue, false)]
    [InlineData(SubscriptionStatus.None, false)]
    public void InvoicePaymentFailed_only_transitions_active_or_incomplete_to_past_due(
        SubscriptionStatus currentStatus,
        bool expectedShouldTransition)
    {
        Assert.Equal(
            expectedShouldTransition,
            BillingSyncRules.ShouldTransitionOnPaymentFailed(currentStatus));
    }

    [Theory]
    [InlineData(SubscriptionStatus.Active, true)]
    [InlineData(SubscriptionStatus.Incomplete, true)]
    [InlineData(SubscriptionStatus.PastDue, true)]
    [InlineData(SubscriptionStatus.Unpaid, true)]
    [InlineData(SubscriptionStatus.None, true)]
    [InlineData(SubscriptionStatus.Canceled, false)]
    public void InvoicePaid_does_not_resurrect_canceled_subscription(
        SubscriptionStatus currentStatus,
        bool expectedShouldTransition)
    {
        Assert.Equal(
            expectedShouldTransition,
            BillingSyncRules.ShouldTransitionOnInvoicePaid(currentStatus));
    }

    [Fact]
    public void ApplySnapshotToEntity_clears_stale_price_and_period_dates_when_subscription_id_changes()
    {
        var oldStart = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var oldEnd = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var now = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);

        var entity = new UserSubscription
        {
            UserId = "user-1",
            StripeCustomerId = "cus_1",
            StripeSubscriptionId = "sub_old",
            StripePriceId = "price_old",
            Status = SubscriptionStatus.Canceled,
            CurrentPeriodStart = oldStart,
            CurrentPeriodEnd = oldEnd,
            CancelAtPeriodEnd = true,
            LastStripeEventCreated = oldStart,
            UpdatedAt = oldStart,
        };

        var newIncompleteSnapshot = new StripeSubscriptionSnapshot(
            SubscriptionId: "sub_new",
            CustomerId: null,
            PriceId: null,
            Status: SubscriptionStatus.Incomplete,
            CurrentPeriodStart: null,
            CurrentPeriodEnd: null,
            CancelAtPeriodEnd: false);

        BillingSyncService.ApplySnapshotToEntity(
            entity,
            customerId: null,
            newIncompleteSnapshot,
            eventCreatedUtc: now,
            now: now);

        Assert.Equal("cus_1", entity.StripeCustomerId);
        Assert.Equal("sub_new", entity.StripeSubscriptionId);
        Assert.Null(entity.StripePriceId);
        Assert.Equal(SubscriptionStatus.Incomplete, entity.Status);
        Assert.Null(entity.CurrentPeriodStart);
        Assert.Null(entity.CurrentPeriodEnd);
        Assert.False(entity.CancelAtPeriodEnd);
        Assert.Equal(now, entity.LastStripeEventCreated);
        Assert.Equal(now, entity.UpdatedAt);
    }

    [Fact]
    public void ApplySnapshotToEntity_preserves_existing_price_and_period_dates_when_subscription_id_matches()
    {
        var start = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var now = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);

        var entity = new UserSubscription
        {
            UserId = "user-1",
            StripeCustomerId = "cus_1",
            StripeSubscriptionId = "sub_same",
            StripePriceId = "price_pro_monthly",
            Status = SubscriptionStatus.Active,
            CurrentPeriodStart = start,
            CurrentPeriodEnd = end,
            CancelAtPeriodEnd = false,
            LastStripeEventCreated = start,
            UpdatedAt = start,
        };

        var partialSnapshot = new StripeSubscriptionSnapshot(
            SubscriptionId: "sub_same",
            CustomerId: "cus_1",
            PriceId: null,
            Status: SubscriptionStatus.PastDue,
            CurrentPeriodStart: null,
            CurrentPeriodEnd: null,
            CancelAtPeriodEnd: true);

        BillingSyncService.ApplySnapshotToEntity(
            entity,
            customerId: null,
            partialSnapshot,
            eventCreatedUtc: now,
            now: now);

        Assert.Equal("sub_same", entity.StripeSubscriptionId);
        Assert.Equal("price_pro_monthly", entity.StripePriceId);
        Assert.Equal(SubscriptionStatus.PastDue, entity.Status);
        Assert.Equal(start, entity.CurrentPeriodStart);
        Assert.Equal(end, entity.CurrentPeriodEnd);
        Assert.True(entity.CancelAtPeriodEnd);
    }

    [Fact]
    public void ShouldApplySubscriptionUpdate_blocks_non_pro_update_for_superseded_sub_when_pro_is_active()
    {
        var abandonedExpired = new StripeSubscriptionSnapshot(
            "sub_abandoned",
            "cus_1",
            "price_pro_monthly",
            SubscriptionStatus.Incomplete,
            null,
            null,
            false);

        Assert.False(BillingSyncRules.ShouldApplySubscriptionUpdate(
            SubscriptionStatus.Active,
            "sub_active",
            abandonedExpired));

        // Same subscription ID transitions (e.g., Active -> Canceled) always apply.
        var activeCanceled = abandonedExpired with
        {
            SubscriptionId = "sub_active",
            Status = SubscriptionStatus.Canceled,
        };
        Assert.True(BillingSyncRules.ShouldApplySubscriptionUpdate(
            SubscriptionStatus.Active,
            "sub_active",
            activeCanceled));

        // A new Active replacement subscription replaces an older Canceled/Incomplete one.
        var newActive = abandonedExpired with
        {
            SubscriptionId = "sub_new",
            Status = SubscriptionStatus.Active,
        };
        Assert.True(BillingSyncRules.ShouldApplySubscriptionUpdate(
            SubscriptionStatus.Canceled,
            "sub_old",
            newActive));
    }

    [Fact]
    public void VerifyAndParseWebhook_rejects_missing_or_invalid_signature()
    {
        var gateway = CreateGateway();
        const string payload = """{"id":"evt_1","object":"event","type":"customer.created","created":1735689600,"data":{"object":{"id":"cus_1"}}}""";

        Assert.Throws<BillingWebhookSignatureException>(() =>
            gateway.VerifyAndParseWebhook(payload, ""));

        Assert.Throws<BillingWebhookSignatureException>(() =>
            gateway.VerifyAndParseWebhook(payload, "t=123,v1=deadbeef"));
    }

    [Fact]
    public void VerifyAndParseWebhook_parses_subscription_items_period_and_legacy_top_level_period()
    {
        var gateway = CreateGateway();

        // Newer Stripe API shape: period dates live on subscription items.
        const string modernPayload = """
            {
              "id": "evt_modern",
              "object": "event",
              "api_version": "2026-11-18.endive",
              "created": 1735689600,
              "type": "customer.subscription.updated",
              "data": {
                "object": {
                  "id": "sub_modern",
                  "object": "subscription",
                  "customer": "cus_123",
                  "status": "active",
                  "cancel_at_period_end": true,
                  "metadata": { "userId": "user-1" },
                  "items": {
                    "object": "list",
                    "data": [
                      {
                        "id": "si_1",
                        "current_period_start": 1735689600,
                        "current_period_end": 1738368000,
                        "price": { "id": "price_pro_monthly" }
                      }
                    ]
                  }
                }
              }
            }
            """;

        var modernEvent = gateway.VerifyAndParseWebhook(modernPayload, SignPayload(modernPayload));
        Assert.Equal("evt_modern", modernEvent.EventId);
        Assert.Equal(StripeWebhookEventKind.SubscriptionUpdated, modernEvent.Kind);
        Assert.Equal("cus_123", modernEvent.CustomerId);
        Assert.Equal("user-1", modernEvent.UserId);
        Assert.NotNull(modernEvent.Subscription);
        Assert.Equal("sub_modern", modernEvent.Subscription.SubscriptionId);
        Assert.Equal("price_pro_monthly", modernEvent.Subscription.PriceId);
        Assert.Equal(SubscriptionStatus.Active, modernEvent.Subscription.Status);
        Assert.True(modernEvent.Subscription.CancelAtPeriodEnd);
        Assert.Equal(new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), modernEvent.Subscription.CurrentPeriodStart);
        Assert.Equal(new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc), modernEvent.Subscription.CurrentPeriodEnd);

        // Older Stripe API shape: period dates live on subscription root.
        const string legacyPayload = """
            {
              "id": "evt_legacy",
              "object": "event",
              "api_version": "2024-06-20",
              "created": 1735689600,
              "type": "customer.subscription.created",
              "data": {
                "object": {
                  "id": "sub_legacy",
                  "object": "subscription",
                  "customer": "cus_123",
                  "status": "trialing",
                  "cancel_at_period_end": false,
                  "current_period_start": 1735689600,
                  "current_period_end": 1738368000,
                  "items": {
                    "object": "list",
                    "data": [
                      {
                        "id": "si_1",
                        "price": { "id": "price_pro_monthly" }
                      }
                    ]
                  }
                }
              }
            }
            """;

        var legacyEvent = gateway.VerifyAndParseWebhook(legacyPayload, SignPayload(legacyPayload));
        Assert.Equal(StripeWebhookEventKind.SubscriptionCreated, legacyEvent.Kind);
        Assert.NotNull(legacyEvent.Subscription);
        Assert.Equal(SubscriptionStatus.Active, legacyEvent.Subscription.Status);
        Assert.Equal(new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), legacyEvent.Subscription.CurrentPeriodStart);
        Assert.Equal(new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc), legacyEvent.Subscription.CurrentPeriodEnd);
    }

    [Fact]
    public void VerifyAndParseWebhook_parses_checkout_invoice_and_ignored_events()
    {
        var gateway = CreateGateway();

        const string checkoutPayload = """
            {
              "id": "evt_checkout",
              "object": "event",
              "created": 1735689600,
              "type": "checkout.session.completed",
              "data": {
                "object": {
                  "id": "cs_123",
                  "object": "checkout.session",
                  "mode": "subscription",
                  "customer": "cus_123",
                  "client_reference_id": "user-42",
                  "subscription": "sub_123"
                }
              }
            }
            """;

        var checkoutEvent = gateway.VerifyAndParseWebhook(checkoutPayload, SignPayload(checkoutPayload));
        Assert.Equal(StripeWebhookEventKind.CheckoutSessionCompleted, checkoutEvent.Kind);
        Assert.Equal("subscription", checkoutEvent.Mode);
        Assert.Equal("cus_123", checkoutEvent.CustomerId);
        Assert.Equal("user-42", checkoutEvent.UserId);
        Assert.Equal("sub_123", checkoutEvent.SubscriptionId);

        const string invoicePaidPayload = """
            {
              "id": "evt_inv_paid",
              "object": "event",
              "created": 1735689605,
              "type": "invoice.paid",
              "data": {
                "object": {
                  "id": "in_123",
                  "object": "invoice",
                  "customer": "cus_123",
                  "period_start": 1735689600,
                  "period_end": 1735689600,
                  "parent": {
                    "type": "subscription_details",
                    "subscription_details": {
                      "subscription": "sub_123",
                      "metadata": { "userId": "user-42" }
                    }
                  },
                  "lines": {
                    "object": "list",
                    "data": [
                      {
                        "id": "il_1",
                        "period": { "start": 1735689600, "end": 1738368000 },
                        "parent": {
                          "type": "subscription_item_details",
                          "subscription_item_details": {
                            "subscription": "sub_123",
                            "subscription_item": "si_1"
                          }
                        }
                      }
                    ]
                  }
                }
              }
            }
            """;

        var invoicePaidEvent = gateway.VerifyAndParseWebhook(invoicePaidPayload, SignPayload(invoicePaidPayload));
        Assert.Equal(StripeWebhookEventKind.InvoicePaid, invoicePaidEvent.Kind);
        Assert.Equal("sub_123", invoicePaidEvent.SubscriptionId);
        Assert.Equal("user-42", invoicePaidEvent.UserId);
        Assert.Equal(new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc), invoicePaidEvent.InvoicePeriodEndUtc);

        const string invoiceFailedPayload = """
            {
              "id": "evt_inv_failed",
              "object": "event",
              "api_version": "2024-06-20",
              "created": 1735689610,
              "type": "invoice.payment_failed",
              "data": {
                "object": {
                  "id": "in_124",
                  "object": "invoice",
                  "customer": "cus_123",
                  "subscription": "sub_123"
                }
              }
            }
            """;

        var invoiceFailedEvent = gateway.VerifyAndParseWebhook(invoiceFailedPayload, SignPayload(invoiceFailedPayload));
        Assert.Equal(StripeWebhookEventKind.InvoicePaymentFailed, invoiceFailedEvent.Kind);
        Assert.Equal("sub_123", invoiceFailedEvent.SubscriptionId);

        const string deletedPayload = """
            {
              "id": "evt_deleted",
              "object": "event",
              "created": 1735689620,
              "type": "customer.subscription.deleted",
              "data": {
                "object": {
                  "id": "sub_123",
                  "object": "subscription",
                  "customer": "cus_123",
                  "status": "canceled",
                  "cancel_at_period_end": false
                }
              }
            }
            """;

        var deletedEvent = gateway.VerifyAndParseWebhook(deletedPayload, SignPayload(deletedPayload));
        Assert.Equal(StripeWebhookEventKind.SubscriptionDeleted, deletedEvent.Kind);
        Assert.Equal("sub_123", deletedEvent.SubscriptionId);
        Assert.Equal(SubscriptionStatus.Canceled, deletedEvent.Subscription?.Status);

        const string ignoredPayload = """
            {
              "id": "evt_ignored",
              "object": "event",
              "created": 1735689630,
              "type": "customer.created",
              "data": {
                "object": {
                  "id": "cus_123",
                  "object": "customer"
                }
              }
            }
            """;

        var ignoredEvent = gateway.VerifyAndParseWebhook(ignoredPayload, SignPayload(ignoredPayload));
        Assert.Equal(StripeWebhookEventKind.Ignored, ignoredEvent.Kind);
    }
}
