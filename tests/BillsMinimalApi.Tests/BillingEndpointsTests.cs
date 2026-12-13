using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BillsMinimalApi.Billing;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Models;
using BillsMinimalApi.Photos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BillsMinimalApi.Tests;

public sealed class BillingEndpointsTests : ApiTestBase
{
    private const string BillingRoute = "/restapi/billing";
    private const string CheckoutRoute = BillingRoute + "/checkout";
    private const string PortalRoute = BillingRoute + "/portal";
    private const string SyncRoute = CheckoutRoute + "/sync";
    private const string WebhookRoute = "/webhooks/stripe";
    private const string BillingLogCategory = "BillsMinimalApi.Billing";
    private const int MaxWebhookBodyBytes = 512 * 1024;

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public BillingEndpointsTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private sealed class ChunkedBytesContent(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(bytes, 0, bytes.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private async Task<(HttpClient Client, MeDto Me, long PersonalSpaceId)> RegisterFreshAsync(
        string? displayName = null)
    {
        var email = $"billing-{Guid.NewGuid():N}@tests.local";
        using var response = await Fixture.AnonymousClient.PostAsJsonAsync("/auth/register", new RegisterRequest
        {
            Email = email,
            Password = PostgresApiFixture.Password,
            DisplayName = displayName ?? "Billing Tester",
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
        var client = Fixture.CreateClientWithToken(auth.Token);
        var me = (await client.GetFromJsonAsync<MeDto>("/auth/me"))!;

        var personalSpaceId = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.Spaces
                .AsNoTracking()
                .Where(s => s.PersonalOwnerId == me.Id)
                .Select(s => s.Id)
                .SingleAsync();
        });

        return (client, me, personalSpaceId);
    }

    private async Task<HttpClient> LoginDemoAsync()
    {
        using var response = await Fixture.AnonymousClient.PostAsJsonAsync("/auth/login", new LoginRequest
        {
            Email = DbSeeder.DemoEmail,
            Password = DbSeeder.DemoPassword,
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
        return Fixture.CreateClientWithToken(auth.Token);
    }

    private async Task<HttpResponseMessage> PostWebhookAsync(
        string payload,
        string? signature = FakeBillingGateway.DefaultWebhookSignature)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, WebhookRoute)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };

        if (signature is not null)
        {
            request.Headers.Add("Stripe-Signature", signature);
        }

        return await Fixture.AnonymousClient.SendAsync(request);
    }

    private async Task<UserSubscription?> ReadUserSubscriptionAsync(string userId) =>
        await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.UserSubscriptions
                .AsNoTracking()
                .SingleOrDefaultAsync(s => s.UserId == userId);
        });

    private async Task<List<ProcessedStripeEvent>> ReadProcessedEventsAsync() =>
        await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.ProcessedStripeEvents
                .AsNoTracking()
                .OrderBy(e => e.ProcessedAt)
                .ToListAsync();
        });

    [Fact]
    public async Task Get_billing_returns_plan_limits_usage_and_demo_flag()
    {
        using var anonResponse = await Fixture.AnonymousClient.GetAsync(BillingRoute);
        Assert.Equal(HttpStatusCode.Unauthorized, anonResponse.StatusCode);

        using (var anonCheckout = await Fixture.AnonymousClient.PostAsync(CheckoutRoute, content: null))
            Assert.Equal(HttpStatusCode.Unauthorized, anonCheckout.StatusCode);
        using (var anonPortal = await Fixture.AnonymousClient.PostAsync(PortalRoute, content: null))
            Assert.Equal(HttpStatusCode.Unauthorized, anonPortal.StatusCode);
        using (var anonSync = await Fixture.AnonymousClient.PostAsJsonAsync(SyncRoute, new SyncCheckoutRequest("cs_1")))
            Assert.Equal(HttpStatusCode.Unauthorized, anonSync.StatusCode);

        Fixture.Clock.Set(new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc));
        var (client, me, personalSpaceId) = await RegisterFreshAsync();

        // Seed usage across all 4 metered dimensions for the Free account.
        using (var spaceRes = await client.PostAsJsonAsync("/restapi/spaces", new CreateSpaceRequest("Household")))
        {
            Assert.Equal(HttpStatusCode.Created, spaceRes.StatusCode);
        }

        using (var accountRes = await client.PostAsJsonAsync(
            Routes.BankAccounts,
            new BankAccountDto { Name = "Chequing", Kind = AccountKind.Chequing }))
        {
            Assert.Equal(HttpStatusCode.Created, accountRes.StatusCode);
        }

        var expense = await Fixture.CreateExpenseAsync(client: client);
        var currentMonth = PlanLimits.UsageMonthFor(Fixture.Clock.GetUtcNow().UtcDateTime);

        await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.ReceiptScanUsages.Add(new ReceiptScanUsage
            {
                UserId = me.Id,
                YearMonth = currentMonth,
                ScanCount = 3,
                UpdatedAt = Fixture.Clock.GetUtcNow().UtcDateTime,
            });
            db.ReceiptPhotos.Add(new ReceiptPhoto
            {
                ExpenseId = expense.Id,
                SpaceId = personalSpaceId,
                UploadedByUserId = me.Id,
                Position = 1,
                ContentType = "image/jpeg",
                StorageKey = PhotoStorageKeys.NewKey(),
                SizeBytes = 2_048,
            });
            await db.SaveChangesAsync();
        });

        var freeOverview = await client.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.NotNull(freeOverview);
        Assert.Equal(PlanTier.Free, freeOverview!.Plan);
        Assert.Equal(SubscriptionStatus.None, freeOverview.Status);
        Assert.Null(freeOverview.CurrentPeriodEnd);
        Assert.False(freeOverview.CancelAtPeriodEnd);
        Assert.True(freeOverview.BillingConfigured);
        Assert.False(freeOverview.HasBillingAccount);
        Assert.False(freeOverview.IsDemoAccount);
        Assert.Null(freeOverview.ProMonthlyPriceLabel);
        Assert.Equal(PlanLimits.For(PlanTier.Free), freeOverview.Limits);
        Assert.Equal(new BillingUsageDto(currentMonth, 3, 2_048, 1, 1), freeOverview.Usage);

        // Upgrade to Pro and confirm limits, status, period end, and cancel flag update.
        var periodEnd = new DateTime(2027, 1, 12, 12, 0, 0, DateTimeKind.Utc);
        await Fixture.SetUserSubscriptionAsync(
            me.Id,
            SubscriptionStatus.Active,
            stripeCustomerId: "cus_overview_1",
            stripeSubscriptionId: "sub_overview_1",
            currentPeriodEnd: periodEnd,
            cancelAtPeriodEnd: true);

        var proOverview = await client.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.NotNull(proOverview);
        Assert.Equal(PlanTier.Pro, proOverview!.Plan);
        Assert.Equal(SubscriptionStatus.Active, proOverview.Status);
        Assert.Equal(periodEnd, proOverview.CurrentPeriodEnd);
        Assert.True(proOverview.CancelAtPeriodEnd);
        Assert.True(proOverview.HasBillingAccount);
        Assert.False(proOverview.IsDemoAccount);
        Assert.Equal(PlanLimits.For(PlanTier.Pro), proOverview.Limits);

        // Demo account reports IsDemoAccount = true on Free tier.
        var demoClient = await LoginDemoAsync();
        var demoOverview = await demoClient.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.NotNull(demoOverview);
        Assert.True(demoOverview!.IsDemoAccount);
        Assert.Equal(PlanTier.Free, demoOverview.Plan);
        Assert.Equal(SubscriptionStatus.None, demoOverview.Status);
        Assert.False(demoOverview.HasBillingAccount);
    }

    [Fact]
    public async Task Demo_account_is_blocked_with_403_on_checkout_portal_and_sync()
    {
        var demoClient = await LoginDemoAsync();

        using var checkoutRes = await demoClient.PostAsync(CheckoutRoute, content: null);
        Assert.Equal(HttpStatusCode.Forbidden, checkoutRes.StatusCode);
        Assert.Equal("application/problem+json", checkoutRes.Content.Headers.ContentType?.MediaType);
        var checkoutBody = await checkoutRes.Content.ReadAsStringAsync();
        Assert.Contains("demo account", checkoutBody, StringComparison.OrdinalIgnoreCase);

        using var portalRes = await demoClient.PostAsync(PortalRoute, content: null);
        Assert.Equal(HttpStatusCode.Forbidden, portalRes.StatusCode);
        Assert.Equal("application/problem+json", portalRes.Content.Headers.ContentType?.MediaType);

        using var syncRes = await demoClient.PostAsJsonAsync(SyncRoute, new SyncCheckoutRequest("cs_demo_123"));
        Assert.Equal(HttpStatusCode.Forbidden, syncRes.StatusCode);
        Assert.Equal("application/problem+json", syncRes.Content.Headers.ContentType?.MediaType);

        Assert.Empty(Fixture.BillingGateway.CreateCustomerCalls);
        Assert.Empty(Fixture.BillingGateway.CheckoutSessionCalls);
        Assert.Empty(Fixture.BillingGateway.PortalSessionCalls);
    }

    [Fact]
    public async Task Checkout_creates_customer_once_reuses_it_and_returns_409_when_already_active()
    {
        var (client, me, _) = await RegisterFreshAsync("Alex");

        // First checkout creates a Stripe Customer and Checkout Session with server-built URLs.
        using var firstRes = await client.PostAsync(CheckoutRoute, content: null);
        Assert.Equal(HttpStatusCode.OK, firstRes.StatusCode);
        var firstRedirect = await firstRes.Content.ReadFromJsonAsync<BillingRedirectDto>();
        Assert.NotNull(firstRedirect);
        Assert.StartsWith("https://checkout.stripe.test/pay/", firstRedirect!.Url);

        var customerCall = Assert.Single(Fixture.BillingGateway.CreateCustomerCalls);
        Assert.Equal(me.Id, customerCall.UserId);
        Assert.Equal(me.Email, customerCall.Email);
        Assert.Equal("Alex", customerCall.DisplayName);

        var sessionCall = Assert.Single(Fixture.BillingGateway.CheckoutSessionCalls);
        Assert.Equal(me.Id, sessionCall.UserId);
        Assert.Equal(
            "http://localhost:5254/billing?checkout=success&session_id={CHECKOUT_SESSION_ID}",
            sessionCall.SuccessUrl);
        Assert.Equal("http://localhost:5254/billing?checkout=cancel", sessionCall.CancelUrl);

        var storedAfterFirst = await ReadUserSubscriptionAsync(me.Id);
        Assert.NotNull(storedAfterFirst);
        Assert.Equal(sessionCall.CustomerId, storedAfterFirst!.StripeCustomerId);
        Assert.Equal(SubscriptionStatus.None, storedAfterFirst.Status);

        // Second checkout reuses the stored StripeCustomerId without calling CreateCustomerAsync again.
        using var secondRes = await client.PostAsync(CheckoutRoute, content: null);
        Assert.Equal(HttpStatusCode.OK, secondRes.StatusCode);
        Assert.Single(Fixture.BillingGateway.CreateCustomerCalls);
        Assert.Equal(2, Fixture.BillingGateway.CheckoutSessionCalls.Count);
        Assert.All(Fixture.BillingGateway.CheckoutSessionCalls, c => Assert.Equal(sessionCall.CustomerId, c.CustomerId));

        // Active subscription returns 409 Conflict.
        await Fixture.SetUserSubscriptionAsync(
            me.Id,
            SubscriptionStatus.Active,
            stripeCustomerId: sessionCall.CustomerId,
            stripeSubscriptionId: "sub_active_1");

        using var activeRes = await client.PostAsync(CheckoutRoute, content: null);
        Assert.Equal(HttpStatusCode.Conflict, activeRes.StatusCode);
        Assert.Equal(2, Fixture.BillingGateway.CheckoutSessionCalls.Count);

        // PastDue subscription also returns 409 Conflict (user manages payment via Customer Portal).
        await Fixture.SetUserSubscriptionAsync(
            me.Id,
            SubscriptionStatus.PastDue,
            stripeCustomerId: sessionCall.CustomerId,
            stripeSubscriptionId: "sub_active_1");

        using var pastDueRes = await client.PostAsync(CheckoutRoute, content: null);
        Assert.Equal(HttpStatusCode.Conflict, pastDueRes.StatusCode);
        Assert.Equal(2, Fixture.BillingGateway.CheckoutSessionCalls.Count);

        // Canceled subscription can re-subscribe and still reuses the existing customer.
        await Fixture.SetUserSubscriptionAsync(
            me.Id,
            SubscriptionStatus.Canceled,
            stripeCustomerId: sessionCall.CustomerId,
            stripeSubscriptionId: "sub_active_1");

        using var resubscribeRes = await client.PostAsync(CheckoutRoute, content: null);
        Assert.Equal(HttpStatusCode.OK, resubscribeRes.StatusCode);
        Assert.Single(Fixture.BillingGateway.CreateCustomerCalls);
        Assert.Equal(3, Fixture.BillingGateway.CheckoutSessionCalls.Count);
    }

    [Fact]
    public async Task Portal_returns_400_without_customer_and_200_once_customer_exists()
    {
        var (client, me, _) = await RegisterFreshAsync();

        using var noCustomerRes = await client.PostAsync(PortalRoute, content: null);
        Assert.Equal(HttpStatusCode.BadRequest, noCustomerRes.StatusCode);
        Assert.Empty(Fixture.BillingGateway.PortalSessionCalls);

        // Create a customer via checkout (or prior subscription).
        using var checkoutRes = await client.PostAsync(CheckoutRoute, content: null);
        Assert.Equal(HttpStatusCode.OK, checkoutRes.StatusCode);
        var stored = await ReadUserSubscriptionAsync(me.Id);
        Assert.NotNull(stored?.StripeCustomerId);

        using var portalRes = await client.PostAsync(PortalRoute, content: null);
        Assert.Equal(HttpStatusCode.OK, portalRes.StatusCode);
        var redirect = await portalRes.Content.ReadFromJsonAsync<BillingRedirectDto>();
        Assert.NotNull(redirect);
        Assert.StartsWith("https://billing.stripe.test/session/", redirect!.Url);

        var portalCall = Assert.Single(Fixture.BillingGateway.PortalSessionCalls);
        Assert.Equal(stored!.StripeCustomerId, portalCall.CustomerId);
        Assert.Equal("http://localhost:5254/billing", portalCall.ReturnUrl);
    }

    [Fact]
    public async Task Checkout_sync_activates_pro_immediately_and_rejects_other_users_session_with_404()
    {
        var (clientA, meA, _) = await RegisterFreshAsync("User A");
        var (clientB, _, _) = await RegisterFreshAsync("User B");

        using var blankRes = await clientA.PostAsJsonAsync(SyncRoute, new SyncCheckoutRequest("   "));
        Assert.Equal(HttpStatusCode.BadRequest, blankRes.StatusCode);

        using var missingRes = await clientA.PostAsJsonAsync(SyncRoute, new SyncCheckoutRequest("cs_does_not_exist"));
        Assert.Equal(HttpStatusCode.NotFound, missingRes.StatusCode);

        var start = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2027, 1, 12, 10, 0, 0, DateTimeKind.Utc);

        Fixture.BillingGateway.CheckoutSessions["cs_user_a"] = new StripeCheckoutSnapshot(
            SessionId: "cs_user_a",
            Status: "complete",
            Mode: "subscription",
            CustomerId: "cus_sync_a",
            ClientReferenceId: meA.Id,
            SubscriptionId: "sub_sync_a",
            Subscription: new StripeSubscriptionSnapshot(
                SubscriptionId: "sub_sync_a",
                CustomerId: "cus_sync_a",
                PriceId: "price_pro_monthly",
                Status: SubscriptionStatus.Active,
                CurrentPeriodStart: start,
                CurrentPeriodEnd: end,
                CancelAtPeriodEnd: false,
                UserId: meA.Id,
                CreatedUtc: start),
            CreatedUtc: start);

        // Incomplete ("open") session owned by A must not grant Pro.
        Fixture.BillingGateway.CheckoutSessions["cs_open_a"] = new StripeCheckoutSnapshot(
            SessionId: "cs_open_a",
            Status: "open",
            Mode: "subscription",
            CustomerId: "cus_sync_a",
            ClientReferenceId: meA.Id,
            SubscriptionId: null,
            Subscription: null,
            CreatedUtc: start);

        // User B must never be able to sync or probe User A's checkout session.
        using var stolenRes = await clientB.PostAsJsonAsync(SyncRoute, new SyncCheckoutRequest("cs_user_a"));
        Assert.Equal(HttpStatusCode.NotFound, stolenRes.StatusCode);
        var bOverview = await clientB.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.Equal(PlanTier.Free, bOverview!.Plan);

        using var openRes = await clientA.PostAsJsonAsync(SyncRoute, new SyncCheckoutRequest("cs_open_a"));
        Assert.Equal(HttpStatusCode.OK, openRes.StatusCode);
        var openOverview = await openRes.Content.ReadFromJsonAsync<BillingOverviewDto>();
        Assert.Equal(PlanTier.Free, openOverview!.Plan);

        // User A syncs completed session -> Pro activates immediately.
        using var syncRes = await clientA.PostAsJsonAsync(SyncRoute, new SyncCheckoutRequest("cs_user_a"));
        Assert.Equal(HttpStatusCode.OK, syncRes.StatusCode);
        var syncedOverview = await syncRes.Content.ReadFromJsonAsync<BillingOverviewDto>();
        Assert.NotNull(syncedOverview);
        Assert.Equal(PlanTier.Pro, syncedOverview!.Plan);
        Assert.Equal(SubscriptionStatus.Active, syncedOverview.Status);
        Assert.Equal(end, syncedOverview.CurrentPeriodEnd);
        Assert.True(syncedOverview.HasBillingAccount);

        var meAfter = await clientA.GetFromJsonAsync<MeDto>("/auth/me");
        Assert.Equal(PlanTier.Pro, meAfter!.Plan);

        // Ownership also matches by StripeCustomerId when ClientReferenceId is omitted.
        Fixture.BillingGateway.CheckoutSessions["cs_customer_match"] = new StripeCheckoutSnapshot(
            SessionId: "cs_customer_match",
            Status: "complete",
            Mode: "subscription",
            CustomerId: "cus_sync_a",
            ClientReferenceId: null,
            SubscriptionId: "sub_sync_a",
            Subscription: new StripeSubscriptionSnapshot(
                SubscriptionId: "sub_sync_a",
                CustomerId: "cus_sync_a",
                PriceId: "price_pro_monthly",
                Status: SubscriptionStatus.Active,
                CurrentPeriodStart: start,
                CurrentPeriodEnd: end.AddMonths(1),
                CancelAtPeriodEnd: false,
                CreatedUtc: start.AddMinutes(5)),
            CreatedUtc: start.AddMinutes(5));

        using var customerMatchB = await clientB.PostAsJsonAsync(SyncRoute, new SyncCheckoutRequest("cs_customer_match"));
        Assert.Equal(HttpStatusCode.NotFound, customerMatchB.StatusCode);

        using var customerMatchA = await clientA.PostAsJsonAsync(SyncRoute, new SyncCheckoutRequest("cs_customer_match"));
        Assert.Equal(HttpStatusCode.OK, customerMatchA.StatusCode);
        var updatedOverview = await customerMatchA.Content.ReadFromJsonAsync<BillingOverviewDto>();
        Assert.Equal(end.AddMonths(1), updatedOverview!.CurrentPeriodEnd);
    }

    [Fact]
    public async Task Unconfigured_gateway_returns_503_on_checkout_portal_sync_and_webhook()
    {
        var (client, _, _) = await RegisterFreshAsync();
        Fixture.BillingGateway.IsConfigured = false;

        // Overview remains 200 with BillingConfigured = false.
        var overview = await client.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.NotNull(overview);
        Assert.False(overview!.BillingConfigured);

        using var checkoutRes = await client.PostAsync(CheckoutRoute, content: null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, checkoutRes.StatusCode);

        using var portalRes = await client.PostAsync(PortalRoute, content: null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, portalRes.StatusCode);

        using var syncRes = await client.PostAsJsonAsync(SyncRoute, new SyncCheckoutRequest("cs_unconfigured"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, syncRes.StatusCode);

        using var webhookRes = await PostWebhookAsync("{}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, webhookRes.StatusCode);
    }

    [Fact]
    public async Task Webhook_rejects_missing_or_invalid_signature_with_400()
    {
        var (_, me, _) = await RegisterFreshAsync();
        var evt = new StripeWebhookEvent(
            EventId: "evt_bad_sig",
            EventType: "customer.subscription.created",
            Kind: StripeWebhookEventKind.SubscriptionCreated,
            CreatedUtc: new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc),
            CustomerId: "cus_bad_sig",
            UserId: me.Id,
            SubscriptionId: "sub_bad_sig",
            Subscription: new StripeSubscriptionSnapshot(
                "sub_bad_sig",
                "cus_bad_sig",
                "price_pro",
                SubscriptionStatus.Active,
                new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc),
                new DateTime(2027, 1, 12, 12, 0, 0, DateTimeKind.Utc),
                CancelAtPeriodEnd: false,
                UserId: me.Id));

        var payload = JsonSerializer.Serialize(evt, WebJson);

        using var missingSigRes = await PostWebhookAsync(payload, signature: null);
        Assert.Equal(HttpStatusCode.BadRequest, missingSigRes.StatusCode);

        const string wrongSignature = "t=1700000000,v1=totally_wrong_signature_value";
        using var badSigRes = await PostWebhookAsync(payload, signature: wrongSignature);
        Assert.Equal(HttpStatusCode.BadRequest, badSigRes.StatusCode);

        Assert.Null(await ReadUserSubscriptionAsync(me.Id));
        Assert.Empty(await ReadProcessedEventsAsync());

        // Logs must never contain the signature, raw JSON payload, or user email.
        var allLogs = Fixture.Logs.All();
        Assert.DoesNotContain(allLogs, entry => entry.Message.Contains(wrongSignature, StringComparison.Ordinal));
        Assert.DoesNotContain(allLogs, entry => entry.Message.Contains(me.Email, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(allLogs, entry => entry.Message.Contains("cus_bad_sig", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Webhook_rejects_payload_over_512KB_with_413()
    {
        // Known Content-Length strictly over 512 KB (524,289 bytes) -> 413.
        var oversizedBytes = Encoding.UTF8.GetBytes(new string('a', MaxWebhookBodyBytes + 1));
        using (var request = new HttpRequestMessage(HttpMethod.Post, WebhookRoute)
        {
            Content = new ByteArrayContent(oversizedBytes),
        })
        {
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Headers.Add("Stripe-Signature", FakeBillingGateway.DefaultWebhookSignature);

            using var res = await Fixture.AnonymousClient.SendAsync(request);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, res.StatusCode);
        }

        // Chunked / unknown Content-Length strictly over 512 KB -> 413 without unbounded buffering.
        using (var chunkedRequest = new HttpRequestMessage(HttpMethod.Post, WebhookRoute)
        {
            Content = new ChunkedBytesContent(oversizedBytes),
        })
        {
            chunkedRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            chunkedRequest.Headers.Add("Stripe-Signature", FakeBillingGateway.DefaultWebhookSignature);

            using var chunkedRes = await Fixture.AnonymousClient.SendAsync(chunkedRequest);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, chunkedRes.StatusCode);
        }

        // Exact 512 KB (524,288 bytes) boundary is accepted (not 413).
        var ignoredEvent = new StripeWebhookEvent(
            EventId: "evt_exact_512kb",
            EventType: "customer.created",
            Kind: StripeWebhookEventKind.Ignored,
            CreatedUtc: new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc));
        var baseJson = JsonSerializer.Serialize(ignoredEvent, WebJson);
        var paddingNeeded = MaxWebhookBodyBytes - Encoding.UTF8.GetByteCount(baseJson);
        Assert.True(paddingNeeded > 0);
        var exact512KbPayload = baseJson + new string(' ', paddingNeeded);
        Assert.Equal(MaxWebhookBodyBytes, Encoding.UTF8.GetByteCount(exact512KbPayload));

        using var exactRes = await PostWebhookAsync(exact512KbPayload);
        Assert.Equal(HttpStatusCode.OK, exactRes.StatusCode);
    }

    [Fact]
    public async Task Webhook_full_lifecycle_checkout_updated_payment_failed_paid_deleted_and_duplicate_idempotency()
    {
        var (client, me, _) = await RegisterFreshAsync();
        var t1 = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var t2 = t1.AddMinutes(5);
        var t3 = t1.AddDays(30);
        var t4 = t3.AddDays(1);
        var t5 = t4.AddDays(5);
        var initialEnd = new DateTime(2027, 1, 12, 10, 0, 0, DateTimeKind.Utc);
        var renewedEnd = new DateTime(2027, 2, 12, 10, 0, 0, DateTimeKind.Utc);

        Fixture.BillingGateway.Subscriptions["sub_life"] = new StripeSubscriptionSnapshot(
            SubscriptionId: "sub_life",
            CustomerId: "cus_life",
            PriceId: "price_pro_monthly",
            Status: SubscriptionStatus.Active,
            CurrentPeriodStart: t1,
            CurrentPeriodEnd: initialEnd,
            CancelAtPeriodEnd: false,
            UserId: me.Id,
            CreatedUtc: t1);

        // 1. checkout.session.completed -> Active Pro.
        var evtCheckout = new StripeWebhookEvent(
            EventId: "evt_life_1",
            EventType: "checkout.session.completed",
            Kind: StripeWebhookEventKind.CheckoutSessionCompleted,
            CreatedUtc: t1,
            CustomerId: "cus_life",
            UserId: me.Id,
            Mode: "subscription",
            SubscriptionId: "sub_life");
        using (var res = await PostWebhookAsync(JsonSerializer.Serialize(evtCheckout, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var afterCheckout = await client.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.Equal(PlanTier.Pro, afterCheckout!.Plan);
        Assert.Equal(SubscriptionStatus.Active, afterCheckout.Status);
        Assert.Equal(initialEnd, afterCheckout.CurrentPeriodEnd);
        Assert.False(afterCheckout.CancelAtPeriodEnd);

        // 2. customer.subscription.updated (cancel at period end) -> still Active Pro.
        var evtUpdated = new StripeWebhookEvent(
            EventId: "evt_life_2",
            EventType: "customer.subscription.updated",
            Kind: StripeWebhookEventKind.SubscriptionUpdated,
            CreatedUtc: t2,
            CustomerId: "cus_life",
            SubscriptionId: "sub_life",
            Subscription: new StripeSubscriptionSnapshot(
                SubscriptionId: "sub_life",
                CustomerId: "cus_life",
                PriceId: "price_pro_monthly",
                Status: SubscriptionStatus.Active,
                CurrentPeriodStart: t1,
                CurrentPeriodEnd: initialEnd,
                CancelAtPeriodEnd: true));
        using (var res = await PostWebhookAsync(JsonSerializer.Serialize(evtUpdated, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var afterUpdate = await client.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.Equal(PlanTier.Pro, afterUpdate!.Plan);
        Assert.True(afterUpdate.CancelAtPeriodEnd);

        // 3. invoice.payment_failed -> PastDue (retains Pro during grace window).
        var evtFailed = new StripeWebhookEvent(
            EventId: "evt_life_3",
            EventType: "invoice.payment_failed",
            Kind: StripeWebhookEventKind.InvoicePaymentFailed,
            CreatedUtc: t3,
            CustomerId: "cus_life",
            SubscriptionId: "sub_life");
        using (var res = await PostWebhookAsync(JsonSerializer.Serialize(evtFailed, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var afterFailed = await client.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.Equal(SubscriptionStatus.PastDue, afterFailed!.Status);
        Assert.Equal(PlanTier.Pro, afterFailed.Plan);

        // 4. invoice.paid -> Active with updated CurrentPeriodEnd.
        var evtPaid = new StripeWebhookEvent(
            EventId: "evt_life_4",
            EventType: "invoice.paid",
            Kind: StripeWebhookEventKind.InvoicePaid,
            CreatedUtc: t4,
            CustomerId: "cus_life",
            SubscriptionId: "sub_life",
            InvoicePeriodEndUtc: renewedEnd);
        using (var res = await PostWebhookAsync(JsonSerializer.Serialize(evtPaid, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var afterPaid = await client.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.Equal(SubscriptionStatus.Active, afterPaid!.Status);
        Assert.Equal(PlanTier.Pro, afterPaid.Plan);
        Assert.Equal(renewedEnd, afterPaid.CurrentPeriodEnd);

        // 5. customer.subscription.deleted -> Canceled / Free.
        var evtDeleted = new StripeWebhookEvent(
            EventId: "evt_life_5",
            EventType: "customer.subscription.deleted",
            Kind: StripeWebhookEventKind.SubscriptionDeleted,
            CreatedUtc: t5,
            CustomerId: "cus_life",
            SubscriptionId: "sub_life",
            Subscription: new StripeSubscriptionSnapshot(
                SubscriptionId: "sub_life",
                CustomerId: "cus_life",
                PriceId: "price_pro_monthly",
                Status: SubscriptionStatus.Canceled,
                CurrentPeriodStart: initialEnd,
                CurrentPeriodEnd: renewedEnd,
                CancelAtPeriodEnd: false));
        using (var res = await PostWebhookAsync(JsonSerializer.Serialize(evtDeleted, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var afterDeleted = await client.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.Equal(SubscriptionStatus.Canceled, afterDeleted!.Status);
        Assert.Equal(PlanTier.Free, afterDeleted.Plan);
        Assert.False(afterDeleted.CancelAtPeriodEnd);
        Assert.True(afterDeleted.HasBillingAccount);

        // 6. Duplicate EventId replay (evt_life_4) is idempotent and does not reactivate.
        using (var dupRes = await PostWebhookAsync(JsonSerializer.Serialize(evtPaid, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, dupRes.StatusCode);
        }

        var afterDuplicate = await client.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.Equal(SubscriptionStatus.Canceled, afterDuplicate!.Status);
        Assert.Equal(PlanTier.Free, afterDuplicate.Plan);

        var processedIds = (await ReadProcessedEventsAsync()).Select(e => e.EventId).ToList();
        Assert.Equal(5, processedIds.Count);
        Assert.Contains("evt_life_1", processedIds);
        Assert.Contains("evt_life_5", processedIds);

        // Logs record event IDs, event types, and internal userId — never emails or raw payloads.
        var billingLogs = Fixture.Logs.Entries(BillingLogCategory);
        Assert.Contains(billingLogs, e =>
            e.Message.Contains("evt_life_1", StringComparison.Ordinal)
            && e.Message.Contains("checkout.session.completed", StringComparison.Ordinal)
            && e.Message.Contains(me.Id, StringComparison.Ordinal));
        Assert.DoesNotContain(Fixture.Logs.All(), e =>
            e.Message.Contains(me.Email, StringComparison.OrdinalIgnoreCase)
            || e.Message.Contains(FakeBillingGateway.DefaultWebhookSignature, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Webhook_out_of_order_older_event_does_not_regress_canceled_subscription()
    {
        var (client, me, _) = await RegisterFreshAsync();
        var tOld = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var tNew = tOld.AddMinutes(10);
        var end = new DateTime(2027, 1, 12, 10, 0, 0, DateTimeKind.Utc);

        // Newer deletion arrives first.
        var deleteEvent = new StripeWebhookEvent(
            EventId: "evt_ooo_delete",
            EventType: "customer.subscription.deleted",
            Kind: StripeWebhookEventKind.SubscriptionDeleted,
            CreatedUtc: tNew,
            CustomerId: "cus_ooo",
            UserId: me.Id,
            SubscriptionId: "sub_ooo",
            Subscription: new StripeSubscriptionSnapshot(
                SubscriptionId: "sub_ooo",
                CustomerId: "cus_ooo",
                PriceId: "price_pro_monthly",
                Status: SubscriptionStatus.Canceled,
                CurrentPeriodStart: tOld,
                CurrentPeriodEnd: end,
                CancelAtPeriodEnd: false,
                UserId: me.Id));

        using (var res = await PostWebhookAsync(JsonSerializer.Serialize(deleteEvent, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        // Delayed older subscription.updated (Active) arrives afterward and must not regress to Active.
        var olderActiveEvent = new StripeWebhookEvent(
            EventId: "evt_ooo_old_active",
            EventType: "customer.subscription.updated",
            Kind: StripeWebhookEventKind.SubscriptionUpdated,
            CreatedUtc: tOld,
            CustomerId: "cus_ooo",
            UserId: me.Id,
            SubscriptionId: "sub_ooo",
            Subscription: new StripeSubscriptionSnapshot(
                SubscriptionId: "sub_ooo",
                CustomerId: "cus_ooo",
                PriceId: "price_pro_monthly",
                Status: SubscriptionStatus.Active,
                CurrentPeriodStart: tOld,
                CurrentPeriodEnd: end,
                CancelAtPeriodEnd: false,
                UserId: me.Id));

        using (var res = await PostWebhookAsync(JsonSerializer.Serialize(olderActiveEvent, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var overview = await client.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.Equal(SubscriptionStatus.Canceled, overview!.Status);
        Assert.Equal(PlanTier.Free, overview.Plan);
    }

    [Fact]
    public async Task Webhook_late_delete_for_superseded_subscription_does_not_downgrade_active_subscription()
    {
        var (client, me, _) = await RegisterFreshAsync();
        var t1 = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var t2 = t1.AddMinutes(5);
        var t3 = t2.AddMinutes(5);
        var end = new DateTime(2027, 1, 12, 10, 0, 0, DateTimeKind.Utc);

        Fixture.BillingGateway.Subscriptions["sub_new"] = new StripeSubscriptionSnapshot(
            SubscriptionId: "sub_new",
            CustomerId: "cus_sup",
            PriceId: "price_pro_monthly",
            Status: SubscriptionStatus.Active,
            CurrentPeriodStart: t2,
            CurrentPeriodEnd: end,
            CancelAtPeriodEnd: false,
            UserId: me.Id,
            CreatedUtc: t2);

        // User now holds active replacement subscription "sub_new".
        var checkoutNew = new StripeWebhookEvent(
            EventId: "evt_sup_new_checkout",
            EventType: "checkout.session.completed",
            Kind: StripeWebhookEventKind.CheckoutSessionCompleted,
            CreatedUtc: t2,
            CustomerId: "cus_sup",
            UserId: me.Id,
            Mode: "subscription",
            SubscriptionId: "sub_new");

        using (var res = await PostWebhookAsync(JsonSerializer.Serialize(checkoutNew, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        // Late deletion event arrives for older superseded "sub_old" with newer timestamp t3.
        var lateDeleteOld = new StripeWebhookEvent(
            EventId: "evt_sup_late_delete_old",
            EventType: "customer.subscription.deleted",
            Kind: StripeWebhookEventKind.SubscriptionDeleted,
            CreatedUtc: t3,
            CustomerId: "cus_sup",
            UserId: me.Id,
            SubscriptionId: "sub_old",
            Subscription: new StripeSubscriptionSnapshot(
                SubscriptionId: "sub_old",
                CustomerId: "cus_sup",
                PriceId: "price_pro_monthly",
                Status: SubscriptionStatus.Canceled,
                CurrentPeriodStart: t1,
                CurrentPeriodEnd: t2,
                CancelAtPeriodEnd: false,
                UserId: me.Id));

        using (var res = await PostWebhookAsync(JsonSerializer.Serialize(lateDeleteOld, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var overview = await client.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.Equal(SubscriptionStatus.Active, overview!.Status);
        Assert.Equal(PlanTier.Pro, overview.Plan);

        var stored = await ReadUserSubscriptionAsync(me.Id);
        Assert.NotNull(stored);
        Assert.Equal("sub_new", stored!.StripeSubscriptionId);
    }

    [Fact]
    public async Task Webhook_same_second_invoice_paid_after_subscription_deleted_keeps_canceled_and_free()
    {
        var (client, me, _) = await RegisterFreshAsync();
        var t1 = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var tSame = t1.AddMinutes(5);
        var initialEnd = new DateTime(2027, 1, 12, 10, 0, 0, DateTimeKind.Utc);
        var renewedEnd = initialEnd.AddMonths(1);

        Fixture.BillingGateway.Subscriptions["sub_same_sec"] = new StripeSubscriptionSnapshot(
            SubscriptionId: "sub_same_sec",
            CustomerId: "cus_same_sec",
            PriceId: "price_pro_monthly",
            Status: SubscriptionStatus.Active,
            CurrentPeriodStart: t1,
            CurrentPeriodEnd: initialEnd,
            CancelAtPeriodEnd: false,
            UserId: me.Id,
            CreatedUtc: t1);

        var checkoutEvt = new StripeWebhookEvent(
            EventId: "evt_same_sec_checkout",
            EventType: "checkout.session.completed",
            Kind: StripeWebhookEventKind.CheckoutSessionCompleted,
            CreatedUtc: t1,
            CustomerId: "cus_same_sec",
            UserId: me.Id,
            Mode: "subscription",
            SubscriptionId: "sub_same_sec");

        using (var res = await PostWebhookAsync(JsonSerializer.Serialize(checkoutEvt, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        // customer.subscription.deleted arrives first at tSame.
        var deletedEvt = new StripeWebhookEvent(
            EventId: "evt_same_sec_deleted",
            EventType: "customer.subscription.deleted",
            Kind: StripeWebhookEventKind.SubscriptionDeleted,
            CreatedUtc: tSame,
            CustomerId: "cus_same_sec",
            UserId: me.Id,
            SubscriptionId: "sub_same_sec",
            Subscription: new StripeSubscriptionSnapshot(
                SubscriptionId: "sub_same_sec",
                CustomerId: "cus_same_sec",
                PriceId: "price_pro_monthly",
                Status: SubscriptionStatus.Canceled,
                CurrentPeriodStart: t1,
                CurrentPeriodEnd: initialEnd,
                CancelAtPeriodEnd: false,
                UserId: me.Id));

        using (var res = await PostWebhookAsync(JsonSerializer.Serialize(deletedEvt, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        // invoice.paid arrives afterwards with the exact same 1-second Stripe timestamp tSame.
        var invoicePaidEvt = new StripeWebhookEvent(
            EventId: "evt_same_sec_paid",
            EventType: "invoice.paid",
            Kind: StripeWebhookEventKind.InvoicePaid,
            CreatedUtc: tSame,
            CustomerId: "cus_same_sec",
            UserId: me.Id,
            SubscriptionId: "sub_same_sec",
            InvoicePeriodEndUtc: renewedEnd);

        using (var res = await PostWebhookAsync(JsonSerializer.Serialize(invoicePaidEvt, WebJson)))
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        var overview = await client.GetFromJsonAsync<BillingOverviewDto>(BillingRoute);
        Assert.NotNull(overview);
        Assert.Equal(SubscriptionStatus.Canceled, overview!.Status);
        Assert.Equal(PlanTier.Free, overview.Plan);
        Assert.Equal(initialEnd, overview.CurrentPeriodEnd);

        var stored = await ReadUserSubscriptionAsync(me.Id);
        Assert.NotNull(stored);
        Assert.Equal(SubscriptionStatus.Canceled, stored!.Status);
        Assert.Equal(initialEnd, stored.CurrentPeriodEnd);
    }
}
