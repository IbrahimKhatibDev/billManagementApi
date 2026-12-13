# Subscriptions, Billing & Quotas (Project 8) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add Free and Pro monthly subscription tiers backed by Stripe Hosted Checkout, Stripe Customer Portal, HMAC-verified webhooks, durable PostgreSQL-enforced quotas across all six feature gates, and a phone-first Billing & Usage UI in Blazor Server.

**Architecture:** All plan enums, limits, and DTOs live in dependency-free `BillsMinimalApi.Contracts`. PostgreSQL stores `UserSubscriptions`, `ProcessedStripeEvents`, `ReceiptScanUsages`, and `ReceiptPhotos.UploadedByUserId`, enforced authoritatively by `EntitlementService` under deadlock-free advisory locks (`space:{id}` → `user-quota:{userId}`) returning `402 Payment Required` with machine-readable `QuotaErrorCodes`. Stripe calls sit behind `IBillingGateway` (`StripeBillingGateway` using `Stripe.net` when `STRIPE_SECRET_KEY` is set, `UnconfiguredBillingGateway` when unset) and Blazor adds `/billing` plus inline upgrade links wherever a `402` occurs.

**Tech Stack:** .NET 10, ASP.NET Core Minimal API, EF Core 10 + Npgsql (PostgreSQL 16), `Stripe.net`, Blazor Server, xUnit + Testcontainers, Playwright.

**Spec:** [docs/superpowers/specs/2026-12-12-subscriptions-billing-design.md](../specs/2026-12-12-subscriptions-billing-design.md)

## Global Constraints

- `BillsMinimalApi.Contracts` MUST remain 100% dependency-free with **no serializer attributes** (`PlanTier` and `SubscriptionStatus` cross the wire as integers, stored in Postgres as enum strings via EF `HasConversion<string>()`).
- `STRIPE_SECRET_KEY` and `STRIPE_WEBHOOK_SECRET` MUST be read strictly from environment variables (via injectable delegate for unit tests), never from `IConfiguration` or `appsettings.json`, and never logged.
- `success_url`, `cancel_url`, `return_url`, and `priceId` are constructed server-side from `BillingOptions` — never accepted from clients.
- Never hold a PostgreSQL transaction open during outbound HTTP calls to Stripe, Gemini/Claude, or Cloudflare R2.
- Strict advisory lock ordering: `space:{spaceId}` BEFORE `user-quota:{userId}`; `user-billing:{userId}` is never nested with either.
- Every quota gate returns HTTP `402 Payment Required` (`ProblemDetails`) with extensions `code`, `upgradeAvailable`, and (when numeric) `limit` and `used`.
- `demo@billsapp.dev` (`DbSeeder.DemoEmail`, case-insensitive) MUST be rejected with `403 Forbidden` on Checkout, Portal, and Checkout sync endpoints.
- All new Blazor UI MUST be built phone-first (`390px`, verified down to `320px`, widened with `min-width` container queries, ≥44px tap targets) inside the existing visual design tokens — no restyle of existing pages.
- Zero warnings on `dotnet build bills-frontend/BillsFrontEndBlazor` and all unit + integration tests passing (`dotnet test BillsMinimalApi/BillsMinimalApi.sln`).

## Review Focus

1. **Out-of-order Stripe webhook after newer state (or after Checkout sync):** A delayed `checkout.session.completed` or `customer.subscription.created` arriving with an older timestamp than `LastStripeEventCreated` must be recorded in `ProcessedStripeEvents` without regressing a newer `Canceled` or `PastDue` subscription (pinned in Tasks 3 & 5).
2. **Oversized or unsigned payload on anonymous `POST /webhooks/stripe`:** Requests exceeding 512 KB must return `413 Payload Too Large` without unbounded memory buffering; missing/bad `Stripe-Signature` must return `400 Bad Request` (pinned in Task 5).
3. **Late `customer.subscription.deleted` for a superseded subscription:** If a user cancels subscription A, resubscribes to subscription B, and a late delete event arrives for A, active subscription B must stay `Active` (pinned in Tasks 3 & 5).
4. **Photo upload quota race / mid-batch failure:** Concurrent uploads pushing a user past 50 MB must reject the losing request with `402` and leave zero orphaned objects in `IReceiptPhotoStore` (pinned in Task 4).
5. **Failed/unconfigured receipt scan and quota-rejected invite join:** Provider errors/timeouts or unconfigured readers must never consume a user's monthly scans, and a `402` rejection on `POST /restapi/invites/{token}/join` must leave the single-use invite token unconsumed so retrying after upgrading to Pro succeeds (pinned in Task 4).

---

## File Structure

### Created
- `BillsMinimalApi.Contracts/BillingContracts.cs` — `PlanTier`, `SubscriptionStatus`, `PlanEntitlements`, `PlanLimits`, `QuotaErrorCodes`, `BillingUsageDto`, `BillingOverviewDto`, `BillingRedirectDto`, `SyncCheckoutRequest`.
- `BillsMinimalApi/Models/UserSubscription.cs` — 1-to-1 subscription entity (`UserId` PK).
- `BillsMinimalApi/Models/ProcessedStripeEvent.cs` — webhook idempotency log (`EventId` PK).
- `BillsMinimalApi/Models/ReceiptScanUsage.cs` — monthly scan counter (`(UserId, YearMonth)` PK).
- `BillsMinimalApi/Migrations/<timestamp>_AddSubscriptionsAndQuotas.cs` (+ `.Designer.cs`) — schema migration + Personal-space `UploadedByUserId` backfill.
- `BillsMinimalApi/Billing/BillingOptions.cs` — `Billing` config section & env var names.
- `BillsMinimalApi/Billing/IBillingGateway.cs` — gateway seam, snapshot/webhook records, `BillingWebhookSignatureException`.
- `BillsMinimalApi/Billing/UnconfiguredBillingGateway.cs` — zero-config fallback (`IsConfigured = false`).
- `BillsMinimalApi/Billing/StripeBillingGateway.cs` — `Stripe.net` implementation.
- `BillsMinimalApi/Billing/BillingSetup.cs` — DI registration + fail-fast startup validation.
- `BillsMinimalApi/Billing/BillingSyncService.cs` — subscription upsert, webhook idempotency, out-of-order & superseded guards.
- `BillsMinimalApi/Billing/EntitlementService.cs` — effective plan lookup, usage queries, space member cap, scan reserve/refund, quota checks.
- `BillsMinimalApi/Billing/QuotaResults.cs` — consistent `402 Payment Required` `ProblemDetails` builder.
- `BillsMinimalApi/Endpoints/BillingEndpoints.cs` — `/restapi/billing/*` and `/webhooks/stripe`.
- `bills-frontend/BillsFrontEndBlazor/Services/QuotaError.cs` — parses `402` `ProblemDetails` extensions.
- `bills-frontend/BillsFrontEndBlazor/Services/BillingService.cs` — typed client for `/restapi/billing/*`.
- `bills-frontend/BillsFrontEndBlazor/Pages/Billing.razor` (+ `.razor.cs`, `.razor.css`) — phone-first Billing & Usage page.
- `tests/BillsMinimalApi.UnitTests/PlanLimitsTests.cs`
- `tests/BillsMinimalApi.UnitTests/BillingSetupTests.cs`
- `tests/BillsMinimalApi.UnitTests/StripeWebhookMappingTests.cs`
- `tests/BillsMinimalApi.Tests/FakeBillingGateway.cs`
- `tests/BillsMinimalApi.Tests/BillingQuotaTests.cs`
- `tests/BillsMinimalApi.Tests/BillingEndpointsTests.cs`

### Modified
- `BillsMinimalApi.Contracts/SpaceDtos.cs` — add `PlanTier Plan = PlanTier.Free` to `MeDto`.
- `BillsMinimalApi/BillsMinimalApi.csproj` — add `Stripe.net`.
- `BillsMinimalApi/Models/ReceiptPhoto.cs` — add `string? UploadedByUserId`.
- `BillsMinimalApi/Data/AppDbContext.cs` — add DbSets, configurations, indexes, `HasConversion<string>()` on `SubscriptionStatus`.
- `BillsMinimalApi/Receipts/IReceiptReader.cs` — add `bool IsConfigured => true` (`false` on `UnconfiguredReceiptReader`) and `bool IsBillable => Reading is not null` on `ReceiptReaderResult`.
- `BillsMinimalApi/Endpoints/AuthEndpoints.cs` — return effective `Plan` in `GET /auth/me` and `PUT /auth/me`.
- `BillsMinimalApi/Endpoints/ReceiptEndpoints.cs` — enforce monthly scan quota (reserve before read, refund if `!result.IsBillable`).
- `BillsMinimalApi/Endpoints/ReceiptPhotoEndpoints.cs` — pre-check & locked commit check on photo storage quota, stamp `UploadedByUserId`.
- `BillsMinimalApi/Endpoints/SpaceEndpoints.cs` — enforce shared space cap on create.
- `BillsMinimalApi/Endpoints/InviteEndpoints.cs` — enforce member cap on invite create + join (incoming Pro joiner unlocks 10) and joiner shared-space cap without consuming invite on `402`.
- `BillsMinimalApi/Endpoints/BankAccountEndpoints.cs` — enforce bank account cap on create.
- `BillsMinimalApi/Endpoints/BillEndPoints.cs` — add Pro-only `GET /restapi/BillDtos/export`.
- `BillsMinimalApi/Program.cs`, `BillsMinimalApi/appsettings.json`, `docker-compose.yml` — register billing, map endpoints, wire env vars.
- `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs` — wire `FakeBillingGateway`, keep `Client`/`OtherClient` on Pro across `ResetAsync`, add `SetUserSubscriptionAsync`.
- `bills-frontend/BillsFrontEndBlazor/Program.cs` — register `BillingService`, route `/reports/bills.csv` through `GET /restapi/BillDtos/export` redirecting to `/billing?upgrade=csv_export` on `402`.
- `bills-frontend/BillsFrontEndBlazor/Services/SpaceState.cs` — add `RefreshMeAsync()`.
- `bills-frontend/BillsFrontEndBlazor/Services/BillService.cs`, `ExpenseService.cs`, `SpaceService.cs`, `ImportService.cs` — export endpoint call + `QuotaError` propagation on `402`.
- `bills-frontend/BillsFrontEndBlazor/Shared/NavMenu.razor` (+ `.css`) — Billing link + Pro badge.
- `bills-frontend/BillsFrontEndBlazor/Pages/Reports.razor` (+ `.cs`), `Pages/Join.razor`, `Shared/ReceiptScanSheet.razor`, `Shared/ExpenseForm.razor`, `Shared/SpaceSwitcher.razor`, `Shared/ManageSpaceSheet.razor`, `Shared/ImportSheet.razor` — inline quota messages + Upgrade to Pro links.
- `README.md`, `BillsMinimalApi/README.md`, `bills-frontend/BillsFrontEndBlazor/README.md` — document subscriptions, Stripe env vars, quotas, and updated test counts.

---

## Tasks

### Task 1: Shared Billing Contracts & Plan Limits

**Files:**
- Create: `BillsMinimalApi.Contracts/BillingContracts.cs`
- Modify: `BillsMinimalApi.Contracts/SpaceDtos.cs:3`
- Test: `tests/BillsMinimalApi.UnitTests/PlanLimitsTests.cs`

**Interfaces:**
- Consumes: none.
- Produces:
  - `enum PlanTier { Free = 0, Pro = 1 }`
  - `enum SubscriptionStatus { None = 0, Active = 1, PastDue = 2, Canceled = 3, Incomplete = 4, Unpaid = 5 }`
  - `sealed record PlanEntitlements(PlanTier Plan, int MonthlyReceiptScans, long PhotoStorageBytes, int MaxSharedSpaces, int MaxMembersPerSharedSpace, int? MaxBankAccounts, bool CanExportCsv)`
  - `static class PlanLimits` with `PlanTier EffectivePlan(SubscriptionStatus status)`, `PlanEntitlements For(PlanTier plan)`, `string UsageMonthFor(DateTime utcNow)`, `const long FreePhotoStorageBytes = 50L * 1024 * 1024`, `const long ProPhotoStorageBytes = 2L * 1024 * 1024 * 1024`, `const int FreeMonthlyReceiptScans = 5`, `const int ProMonthlyReceiptScans = 150`, `const int FreeMaxSharedSpaces = 1`, `const int ProMaxSharedSpaces = 5`, `const int FreeMaxMembersPerSharedSpace = 2`, `const int ProMaxMembersPerSharedSpace = 10`, `const int FreeMaxBankAccounts = 1`
  - `static class QuotaErrorCodes` with constants `ReceiptScanLimit`, `PhotoStorageLimit`, `SharedSpaceLimit`, `SpaceMemberLimit`, `BankAccountLimit`, `CsvExportProOnly`
  - `sealed record BillingUsageDto(string UsageMonth, int ScansUsedThisMonth, long PhotoStorageUsedBytes, int SharedSpacesCount, int BankAccountsCount)`
  - `sealed record BillingOverviewDto(PlanTier Plan, SubscriptionStatus Status, DateTime? CurrentPeriodEnd, bool CancelAtPeriodEnd, bool BillingConfigured, bool HasBillingAccount, bool IsDemoAccount, string? ProMonthlyPriceLabel, PlanEntitlements Limits, BillingUsageDto Usage)`
  - `sealed record BillingRedirectDto(string Url)`
  - `sealed record SyncCheckoutRequest(string SessionId)`
  - Updated `MeDto(string Id, string Email, string DisplayName, PlanTier Plan = PlanTier.Free)`

- [ ] **Step 1: Write the failing unit tests in `tests/BillsMinimalApi.UnitTests/PlanLimitsTests.cs`**

```csharp
using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

public sealed class PlanLimitsTests
{
    [Theory]
    [InlineData(SubscriptionStatus.None, PlanTier.Free)]
    [InlineData(SubscriptionStatus.Active, PlanTier.Pro)]
    [InlineData(SubscriptionStatus.PastDue, PlanTier.Pro)]
    [InlineData(SubscriptionStatus.Canceled, PlanTier.Free)]
    [InlineData(SubscriptionStatus.Incomplete, PlanTier.Free)]
    [InlineData(SubscriptionStatus.Unpaid, PlanTier.Free)]
    public void EffectivePlan_maps_each_subscription_status(SubscriptionStatus status, PlanTier expected)
    {
        Assert.Equal(expected, PlanLimits.EffectivePlan(status));
    }

    [Fact]
    public void Free_entitlements_match_spec_limits()
    {
        var limits = PlanLimits.For(PlanTier.Free);

        Assert.Equal(PlanTier.Free, limits.Plan);
        Assert.Equal(5, limits.MonthlyReceiptScans);
        Assert.Equal(50L * 1024 * 1024, limits.PhotoStorageBytes);
        Assert.Equal(1, limits.MaxSharedSpaces);
        Assert.Equal(2, limits.MaxMembersPerSharedSpace);
        Assert.Equal(1, limits.MaxBankAccounts);
        Assert.False(limits.CanExportCsv);
    }

    [Fact]
    public void Pro_entitlements_match_spec_limits()
    {
        var limits = PlanLimits.For(PlanTier.Pro);

        Assert.Equal(PlanTier.Pro, limits.Plan);
        Assert.Equal(150, limits.MonthlyReceiptScans);
        Assert.Equal(2L * 1024 * 1024 * 1024, limits.PhotoStorageBytes);
        Assert.Equal(5, limits.MaxSharedSpaces);
        Assert.Equal(10, limits.MaxMembersPerSharedSpace);
        Assert.Null(limits.MaxBankAccounts);
        Assert.True(limits.CanExportCsv);
    }

    [Fact]
    public void UsageMonthFor_formats_utc_year_month_invariantly()
    {
        var month = PlanLimits.UsageMonthFor(new DateTime(2026, 12, 12, 23, 59, 59, DateTimeKind.Utc));
        Assert.Equal("2026-12", month);
    }

    [Fact]
    public void Enums_serialize_as_numbers_matching_contracts_convention()
    {
        Assert.Equal("1", JsonSerializer.Serialize(PlanTier.Pro));
        Assert.Equal("2", JsonSerializer.Serialize(SubscriptionStatus.PastDue));
    }

    [Fact]
    public void MeDto_defaults_plan_to_free_for_existing_callers()
    {
        var me = new MeDto("u1", "a@b.test", "Alice");
        Assert.Equal(PlanTier.Free, me.Plan);
    }
}
```

- [ ] **Step 2: Run unit tests to verify failure**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter PlanLimitsTests`
Expected: FAIL (compile error: `PlanTier`, `SubscriptionStatus`, `PlanLimits` not found).

- [ ] **Step 3: Implement `BillsMinimalApi.Contracts/BillingContracts.cs` and update `MeDto` in `BillsMinimalApi.Contracts/SpaceDtos.cs`**

Create `BillingContracts.cs` with all types and exact constants listed in Interfaces above (no NuGet references, no `[JsonConverter]` attributes). Update `MeDto` in `SpaceDtos.cs` to `public sealed record MeDto(string Id, string Email, string DisplayName, PlanTier Plan = PlanTier.Free);`.

- [ ] **Step 4: Run unit tests and solution build**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter PlanLimitsTests`
Expected: PASS (all 10 cases pass).

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi.Contracts/BillingContracts.cs BillsMinimalApi.Contracts/SpaceDtos.cs tests/BillsMinimalApi.UnitTests/PlanLimitsTests.cs
git commit -m "Add billing plan contracts, limits, and quota error codes"
```

---

### Task 2: Data Model, EF Core Migration, Receipt Reader Billability & Test Fixture Foundation

**Files:**
- Create: `BillsMinimalApi/Models/UserSubscription.cs`
- Create: `BillsMinimalApi/Models/ProcessedStripeEvent.cs`
- Create: `BillsMinimalApi/Models/ReceiptScanUsage.cs`
- Create: `BillsMinimalApi/Migrations/<timestamp>_AddSubscriptionsAndQuotas.cs` (+ `.Designer.cs`)
- Modify: `BillsMinimalApi/Models/ReceiptPhoto.cs`
- Modify: `BillsMinimalApi/Data/AppDbContext.cs`
- Modify: `BillsMinimalApi/Receipts/IReceiptReader.cs`
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`

**Interfaces:**
- Consumes: `PlanTier`, `SubscriptionStatus` (Task 1).
- Produces:
  - `UserSubscription` (`UserId`, `StripeCustomerId`, `StripeSubscriptionId`, `StripePriceId`, `Status`, `CurrentPeriodStart`, `CurrentPeriodEnd`, `CancelAtPeriodEnd`, `LastStripeEventCreated`, `UpdatedAt`)
  - `ProcessedStripeEvent` (`EventId`, `EventType`, `ProcessedAt`)
  - `ReceiptScanUsage` (`UserId`, `YearMonth`, `ScanCount`, `UpdatedAt`)
  - `ReceiptPhoto.UploadedByUserId` (`string?`)
  - `AppDbContext.UserSubscriptions`, `AppDbContext.ProcessedStripeEvents`, `AppDbContext.ReceiptScanUsages`
  - `IReceiptReader.IsConfigured` (default `true`; `false` on `UnconfiguredReceiptReader`)
  - `ReceiptReaderResult.IsBillable` (`=> Reading is not null`)
  - `PostgresApiFixture.SetUserSubscriptionAsync(string userId, SubscriptionStatus status, string? stripeCustomerId = null, string? stripeSubscriptionId = null, DateTime? currentPeriodEnd = null, bool cancelAtPeriodEnd = false)`

- [ ] **Step 1: Add the three entity classes and `ReceiptPhoto.UploadedByUserId`**

- `UserSubscription.cs`: properties matching spec Section 5.2 (`Status` defaults to `SubscriptionStatus.None`).
- `ProcessedStripeEvent.cs`: `EventId`, `EventType`, `ProcessedAt`.
- `ReceiptScanUsage.cs`: `UserId`, `YearMonth`, `ScanCount`, `UpdatedAt`.
- `ReceiptPhoto.cs`: add `public string? UploadedByUserId { get; set; }`.

- [ ] **Step 2: Configure entities in `AppDbContext.cs`**

Add `DbSet<UserSubscription>`, `DbSet<ProcessedStripeEvent>`, `DbSet<ReceiptScanUsage>` and configure in `OnModelCreating`:
- `UserSubscription`: PK `UserId` (`max 450`), FK → `AppUser` Cascade, unique filtered indexes on `StripeCustomerId` (`"StripeCustomerId" IS NOT NULL`, max 255) and `StripeSubscriptionId` (`"StripeSubscriptionId" IS NOT NULL`, max 255), `StripePriceId` max 255, `Status` stored via `.HasConversion<string>().HasMaxLength(32)`, UTC converters on `CurrentPeriodStart`, `CurrentPeriodEnd`, `LastStripeEventCreated`, `UpdatedAt`.
- `ProcessedStripeEvent`: PK `EventId` (max 255), `EventType` required max 100, `ProcessedAt` required UTC converter.
- `ReceiptScanUsage`: composite PK `(UserId, YearMonth)`, `UserId` max 450 FK → `AppUser` Cascade, `YearMonth` fixed length 7, check constraint `CK_ReceiptScanUsages_ScanCount` (`"ScanCount" >= 0`), `UpdatedAt` required UTC converter.
- `ReceiptPhoto`: `UploadedByUserId` max 450, FK → `AppUser` `OnDelete(DeleteBehavior.SetNull)`, index `IX_ReceiptPhotos_UploadedByUserId_SpaceId` on `("UploadedByUserId", "SpaceId")`.

- [ ] **Step 3: Add `IsConfigured` to `IReceiptReader` and `IsBillable` to `ReceiptReaderResult`**

In `BillsMinimalApi/Receipts/IReceiptReader.cs`:
- Add `public bool IsBillable => Reading is not null;` on `ReceiptReaderResult`.
- Add `bool IsConfigured => true;` on `IReceiptReader` and `public bool IsConfigured => false;` on `UnconfiguredReceiptReader`.

- [ ] **Step 4: Generate EF Core migration `AddSubscriptionsAndQuotas` and add Personal-space backfill SQL**

Run: `dotnet ef migrations add AddSubscriptionsAndQuotas --project BillsMinimalApi`
In the generated migration's `Up` method, after adding `UploadedByUserId` to `"ReceiptPhotos"`, add:
```sql
UPDATE "ReceiptPhotos" p
SET "UploadedByUserId" = s."PersonalOwnerId"
FROM "Spaces" s
WHERE p."SpaceId" = s."Id" AND s."PersonalOwnerId" IS NOT NULL AND p."UploadedByUserId" IS NULL;
```

- [ ] **Step 5: Update `PostgresApiFixture.cs` to truncate new tables in `ResetAsync` and seed Pro for `Client`/`OtherClient`**

- In `ResetAsync`, truncate `"ProcessedStripeEvents"`, `"ReceiptScanUsages"`, `"UserSubscriptions"` alongside existing tables (not `AspNetUsers`).
- Add `SetUserSubscriptionAsync(...)` helper.
- In `InitializeAsync` and `ResetAsync`, upsert active `Pro` `UserSubscription` rows for `OwnerId` and `OtherOwnerId` so existing non-billing integration tests exercise real enforcement without tripping Free caps (newly registered users in tests still start `Free`).

- [ ] **Step 6: Verify migration + full existing test suite**

Run: `dotnet test BillsMinimalApi/BillsMinimalApi.sln`
Expected: PASS (all existing unit + integration tests pass against the real migrated PostgreSQL 16 container).

- [ ] **Step 7: Commit**

```bash
git add BillsMinimalApi/Models/ BillsMinimalApi/Data/AppDbContext.cs BillsMinimalApi/Migrations/ BillsMinimalApi/Receipts/IReceiptReader.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs
git commit -m "Add subscription and quota schema, migration, and fixture support"
```

---

### Task 3: Stripe Gateway Seam, Startup Validation & Billing Sync Service

**Files:**
- Modify: `BillsMinimalApi/BillsMinimalApi.csproj` (add `Stripe.net`)
- Create: `BillsMinimalApi/Billing/BillingOptions.cs`
- Create: `BillsMinimalApi/Billing/IBillingGateway.cs`
- Create: `BillsMinimalApi/Billing/UnconfiguredBillingGateway.cs`
- Create: `BillsMinimalApi/Billing/StripeBillingGateway.cs`
- Create: `BillsMinimalApi/Billing/BillingSetup.cs`
- Create: `BillsMinimalApi/Billing/BillingSyncService.cs`
- Test: `tests/BillsMinimalApi.UnitTests/BillingSetupTests.cs`
- Test: `tests/BillsMinimalApi.UnitTests/StripeWebhookMappingTests.cs`

**Interfaces:**
- Consumes: `UserSubscription`, `ProcessedStripeEvent`, `AppDbContext`, `PlanTier`, `SubscriptionStatus` (Tasks 1–2).
- Produces:
  - `BillingOptions` (`SectionName = "Billing"`, `SecretKeyVariable = "STRIPE_SECRET_KEY"`, `WebhookSecretVariable = "STRIPE_WEBHOOK_SECRET"`, `ProMonthlyPriceId`, `AppBaseUrl`, `ProMonthlyPriceLabel`, `string NormalizedAppBaseUrl()`)
  - `IBillingGateway` (`IsConfigured`, `CreateCustomerAsync`, `CreateProCheckoutSessionAsync`, `CreateCustomerPortalSessionAsync`, `GetCheckoutSessionAsync`, `GetSubscriptionAsync`, `VerifyAndParseWebhook`)
  - Records: `StripeSubscriptionSnapshot`, `StripeCheckoutSnapshot`, `StripeWebhookEvent`, `StripeWebhookEventKind`, `BillingWebhookSignatureException`
  - `StripeStatusMapper.Map(string? stripeStatus)` → `SubscriptionStatus`
  - `BillingSetup.AddBilling(this IServiceCollection, IConfiguration, IHostEnvironment)` (+ internal `Func<string, string?>` overload)
  - `BillingSyncService` (`ApplyWebhookEventAsync(StripeWebhookEvent, CancellationToken)`, `ApplySubscriptionSnapshotAsync(string userId, string? customerId, StripeSubscriptionSnapshot snapshot, DateTime eventCreatedUtc, CancellationToken)`)

- [ ] **Step 1: Add `Stripe.net` NuGet package to `BillsMinimalApi`**

Run: `dotnet add BillsMinimalApi/BillsMinimalApi.csproj package Stripe.net`

- [ ] **Step 2: Write failing unit tests in `BillingSetupTests.cs` and `StripeWebhookMappingTests.cs`**

In `BillingSetupTests.cs`:
- `Missing_secret_key_registers_unconfigured_gateway()` — asserts `IBillingGateway.IsConfigured == false` even if `Billing:ProMonthlyPriceId` is blank.
- `Secret_key_in_configuration_is_ignored_when_env_var_missing()` — puts `Billing:SecretKey` / `STRIPE_SECRET_KEY` in `IConfiguration` only, env delegate returns `null` → asserts `UnconfiguredBillingGateway`.
- `Secret_key_without_price_id_throws_at_startup()` — asserts `InvalidOperationException`.
- `Secret_key_without_webhook_secret_throws_at_startup()` — asserts `InvalidOperationException`.
- `Http_app_base_url_allowed_in_development_rejected_in_production()` — asserts `http://localhost:5254` passes in Development and throws `InvalidOperationException` in Production; `https://app.example.com/` passes in Production and trims trailing slash.
- `Valid_stripe_env_and_options_registers_configured_gateway()` — asserts `IBillingGateway.IsConfigured == true` and concrete type `StripeBillingGateway`.

In `StripeWebhookMappingTests.cs`:
- `[Theory]` covering `"active"` → `Active`, `"trialing"` → `Active`, `"past_due"` → `PastDue`, `"canceled"` → `Canceled`, `"incomplete"` → `Incomplete`, `"incomplete_expired"` → `Incomplete`, `"unpaid"` → `Unpaid`, `"paused"` → `Unpaid`, unknown/null → `None`.
- `ShouldApplyEvent_rejects_older_event_timestamp_and_accepts_equal_or_newer()` — pins **Review Focus #1** pure rule (`BillingSyncRules.ShouldApplyEvent(lastEventCreated, incomingEventCreated)`).
- `ShouldApplyDeletion_ignores_superseded_subscription_id()` — pins **Review Focus #3** pure rule (`BillingSyncRules.ShouldApplyDeletion(currentSubId, deletedSubId)`).
- `InvoicePaymentFailed_only_transitions_active_or_incomplete_to_past_due()` — asserts `Canceled` or `Unpaid` does not regress to `PastDue`.

- [ ] **Step 3: Run unit tests to verify failure**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "BillingSetupTests|StripeWebhookMappingTests"`
Expected: FAIL (compile error).

- [ ] **Step 4: Implement `BillingOptions`, `IBillingGateway`, `UnconfiguredBillingGateway`, `StripeBillingGateway`, `BillingSetup`, and `BillingSyncService`**

Key implementation rules:
- `StripeBillingGateway` uses `new StripeClient(secretKey.Trim())` passed into `CustomerService`, `Checkout.SessionService`, `BillingPortal.SessionService`, and `SubscriptionService` (never global `StripeConfiguration.ApiKey`).
- `CreateCustomerAsync` passes `RequestOptions { IdempotencyKey = $"bills-customer-{userId}" }`.
- `CreateProCheckoutSessionAsync` sets `Mode = "subscription"`, `Customer = customerId`, `ClientReferenceId = userId`, `LineItems = [{ Price = priceId, Quantity = 1 }]`, `AllowPromotionCodes = true`, `Metadata = { ["userId"] = userId }`, `SubscriptionData = { Metadata = { ["userId"] = userId } }`.
- `VerifyAndParseWebhook` calls `EventUtility.ConstructEvent(jsonPayload, signatureHeader, webhookSecret, throwOnApiVersionMismatch: false)` and catches `StripeException` → throws `BillingWebhookSignatureException`. Maps `checkout.session.completed`, `customer.subscription.created`, `customer.subscription.updated`, `customer.subscription.deleted`, `invoice.payment_failed`, `invoice.paid`; any other event returns `StripeWebhookEventKind.Ignored`.
- `BillingSyncService.ApplyWebhookEventAsync`:
  - For `checkout.session.completed` (subscription mode), fetches `GetSubscriptionAsync(subscriptionId)` BEFORE opening the DB transaction so no DB lock is held during Stripe HTTP calls.
  - Resolves `userId` by `StripeCustomerId` first, falling back to `ClientReferenceId` / `Metadata["userId"]`. If user doesn't exist in `AspNetUsers`, logs warning (event ID & type only, no PII) and returns without throwing.
  - Opens execution-strategy transaction, acquires `pg_advisory_xact_lock(hashtext('user-billing:' || userId))`, checks/inserts `ProcessedStripeEvent` (idempotent on existing `EventId` or unique PK violation), checks `BillingSyncRules.ShouldApplyEvent` and `ShouldApplyDeletion`, upserts `UserSubscription`, advances `LastStripeEventCreated`, and commits.

- [ ] **Step 5: Run unit tests to verify pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "BillingSetupTests|StripeWebhookMappingTests"`
Expected: PASS.

- [ ] **Step 6: Commit**

```bash
git add BillsMinimalApi/BillsMinimalApi.csproj BillsMinimalApi/Billing/ tests/BillsMinimalApi.UnitTests/BillingSetupTests.cs tests/BillsMinimalApi.UnitTests/StripeWebhookMappingTests.cs
git commit -m "Add Stripe billing gateway seam, startup validation, and webhook sync service"
```

---

### Task 4: Entitlement Service & Enforcement Across All 6 API Gates

**Files:**
- Create: `BillsMinimalApi/Billing/QuotaResults.cs`
- Create: `BillsMinimalApi/Billing/EntitlementService.cs`
- Create: `tests/BillsMinimalApi.Tests/FakeBillingGateway.cs`
- Create: `tests/BillsMinimalApi.Tests/BillingQuotaTests.cs`
- Modify: `BillsMinimalApi/Endpoints/AuthEndpoints.cs` (`GET /auth/me`, `PUT /auth/me`)
- Modify: `BillsMinimalApi/Endpoints/ReceiptEndpoints.cs`
- Modify: `BillsMinimalApi/Endpoints/ReceiptPhotoEndpoints.cs`
- Modify: `BillsMinimalApi/Endpoints/SpaceEndpoints.cs`
- Modify: `BillsMinimalApi/Endpoints/InviteEndpoints.cs`
- Modify: `BillsMinimalApi/Endpoints/BankAccountEndpoints.cs`
- Modify: `BillsMinimalApi/Endpoints/BillEndPoints.cs` (`GET /restapi/BillDtos/export`)
- Modify: `BillsMinimalApi/Program.cs` (register `AddBilling` — endpoints come in Task 5)
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs` (wire `FakeBillingGateway`)

**Interfaces:**
- Consumes: `PlanLimits`, `QuotaErrorCodes`, `AppDbContext`, `IReceiptReader.IsConfigured`, `ReceiptReaderResult.IsBillable`, `BillingSetup` (Tasks 1–3).
- Produces:
  - `QuotaResults.Exceeded(string code, string detail, bool upgradeAvailable, long? limit = null, long? used = null)` → `402 Payment Required` `ProblemDetails`
  - `EntitlementService`:
    - `Task<PlanTier> GetEffectivePlanAsync(string userId, CancellationToken ct)`
    - `Task<BillingUsageDto> GetUsageAsync(string userId, CancellationToken ct)`
    - `Task<long> GetPhotoStorageUsedBytesAsync(string userId, CancellationToken ct)` (`ReceiptPhotos` inner-joined with `SpaceMembers` for `userId` where `UploadedByUserId == userId`, `IgnoreQueryFilters()`)
    - `Task<int> GetSpaceMemberCapAsync(long spaceId, string? candidateUserId, CancellationToken ct)` (`10` if any current member or `candidateUserId` is `Pro`, else `2`)
    - `Task<IResult?> TryReserveReceiptScanAsync(string userId, CancellationToken ct)` (under `user-quota:{userId}` lock)
    - `Task RefundReceiptScanAsync(string userId, string yearMonth, CancellationToken ct)`
    - `Task LockUserQuotaAsync(string userId, CancellationToken ct)` (`SELECT pg_advisory_xact_lock(hashtext('user-quota:' || userId))`)
  - `GET /restapi/BillDtos/export?from=...&to=...` (space-scoped, Pro-only `402` `csv_export_pro_only`)
  - `FakeBillingGateway` registered in `PostgresApiFixture`

- [ ] **Step 1: Write failing integration tests in `tests/BillsMinimalApi.Tests/BillingQuotaTests.cs`**

Register fresh `Free` users per test so every boundary is exercised cleanly:
- **Receipt scans:**
  - `Free_user_can_scan_5_receipts_and_6th_returns_402_with_receipt_scan_limit()`
  - `Failed_provider_read_does_not_consume_monthly_scan_quota()` (**Review Focus #5**)
  - `Unconfigured_reader_does_not_consume_monthly_scan_quota()` (**Review Focus #5**)
  - `Month_rollover_resets_monthly_scan_quota_to_zero()` (advances `PostgresApiFixture.Clock` into next UTC month)
  - `Upgrading_mid_month_raises_scan_cap_immediately_from_5_to_150()`
- **Photo storage:**
  - `Free_user_photo_upload_exceeding_50MB_returns_402_and_leaves_no_orphaned_files()` (seed existing `ReceiptPhoto` rows totaling `50MB - 100` bytes for the user, attempt upload → `402` `photo_storage_limit`, assert `Directory.GetFiles(PhotoStorageDirectory, "*", SearchOption.AllDirectories)` has zero new files — **Review Focus #4**)
  - `Deleting_photo_or_leaving_shared_space_frees_photo_storage_quota()` (user uploads photo in shared space up to cap, leaves space, can upload again in Personal)
- **Shared spaces & members:**
  - `Free_user_can_create_1_shared_space_and_2nd_returns_402_shared_space_limit()`
  - `Free_user_already_in_1_shared_space_cannot_join_another_and_invite_remains_unused()` (**Review Focus #5**: after upgrading to Pro, retrying the exact same invite token succeeds!)
  - `Free_space_at_2_members_blocks_3rd_free_join_and_invite_create_with_402_space_member_limit()`
  - `Pro_joiner_unlocks_10_member_cap_on_2_member_free_space()` (2 Free members + Pro joiner succeeds; once Pro is in space, Free friends can join up to 10; 11th returns `402` with `upgradeAvailable: false`)
  - `Pro_user_can_belong_to_5_shared_spaces_and_6th_returns_402_with_upgradeAvailable_false()`
- **Bank accounts:**
  - `Free_user_can_create_1_bank_account_and_2nd_returns_402_bank_account_limit()`
  - `Pro_user_can_create_multiple_bank_accounts()`
- **Reports CSV export:**
  - `Free_user_export_returns_402_csv_export_pro_only_and_Pro_user_gets_200()`
- **Downgrade behavior:**
  - `Downgraded_user_keeps_read_edit_delete_on_existing_spaces_and_bank_accounts_but_cannot_add_new_over_free_cap()`
- **Me endpoint:**
  - `Auth_me_returns_effective_plan_for_free_and_pro_users()`

- [ ] **Step 2: Run `BillingQuotaTests` to verify failure**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter BillingQuotaTests`
Expected: FAIL (compile error / missing `EntitlementService` and `FakeBillingGateway`).

- [ ] **Step 3: Implement `QuotaResults`, `EntitlementService`, `FakeBillingGateway`, and wire `AddBilling` in `Program.cs` + `PostgresApiFixture.cs`**

Follow exact lock rules and formulas from Spec Section 5.5. In `PostgresApiFixture`, replace `IBillingGateway` with `FakeBillingGateway` and reset it in `ResetAsync`.

- [ ] **Step 4: Wire all 6 enforcement points + `GET/PUT /auth/me` `Plan`**

- `AuthEndpoints.cs`: populate `MeDto.Plan` via `EntitlementService.GetEffectivePlanAsync`.
- `ReceiptEndpoints.cs`: skip reservation when `!reader.IsConfigured`; reserve before `reader.ReadAsync`; on `!result.IsBillable` or caught exception, call `RefundReceiptScanAsync` (use `CancellationToken.None` on refund so client abort during provider failure still refunds cleanly).
- `ReceiptPhotoEndpoints.cs`: pre-check `usedBytes + incomingBytes > limit` before R2 put; inside commit transaction acquire `user-quota:{userId}` lock, re-check `usedBytes + incomingBytes > limit` (if exceeded, rollback, call `CleanupUploadedAsync`, return `402`), set `UploadedByUserId = userId`.
- `SpaceEndpoints.cs`: inside `POST /restapi/spaces` transaction, acquire `user-quota:{userId}` lock and check non-personal space count against `entitlements.MaxSharedSpaces`.
- `InviteEndpoints.cs`:
  - `POST /restapi/spaces/{id}/invites`: under existing `space:{id}` lock, check `currentMemberCount >= GetSpaceMemberCapAsync(id, null)` → `402` (`space_member_limit`, `upgradeAvailable = cap == FreeMaxMembersPerSharedSpace`).
  - `POST /restapi/invites/{token}/join`: under existing `space:{spaceId}` lock, after checking invite validity and `alreadyMember`, BEFORE `ExecuteUpdateAsync` consumes `UsedAt`: acquire `user-quota:{userId}` lock; check member cap via `GetSpaceMemberCapAsync(invite.SpaceId, userId)` (`upgradeAvailable = cap == FreeMaxMembersPerSharedSpace`); check joiner shared-space count against `joinerEntitlements.MaxSharedSpaces`; return `402` on either failure without modifying `SpaceInvites`.
- `BankAccountEndpoints.cs`: wrap `POST /restapi/bank-accounts` in execution-strategy transaction with `user-quota:{userId}` lock, check `db.BankAccounts.CountAsync() >= cap` when `MaxBankAccounts` is non-null → `402` (`bank_account_limit`).
- `BillEndPoints.cs`: add `GET /restapi/BillDtos/export` (accepts `DateTime? from = null, DateTime? to = null`), checks `entitlements.CanExportCsv` → `402` (`csv_export_pro_only`), else returns ordered `List<BillDto>` matching `BillQuery` date window & sort (`dueDate asc, id asc`).

- [ ] **Step 5: Run `BillingQuotaTests` and full test suite**

Run: `dotnet test BillsMinimalApi/BillsMinimalApi.sln`
Expected: PASS (all existing + new quota tests green).

- [ ] **Step 6: Commit**

```bash
git add BillsMinimalApi/Billing/ BillsMinimalApi/Endpoints/ BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/
git commit -m "Enforce Free and Pro quotas across all six API gates"
```

---

### Task 5: Billing & Stripe Webhook Endpoints + Docker/App Config

**Files:**
- Create: `BillsMinimalApi/Endpoints/BillingEndpoints.cs`
- Modify: `BillsMinimalApi/Program.cs` (call `app.MapBillingEndpoints()`)
- Modify: `BillsMinimalApi/appsettings.json` (add `Billing` section)
- Modify: `docker-compose.yml` (forward `STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET`, `Billing__ProMonthlyPriceId`, `Billing__AppBaseUrl`, `Billing__ProMonthlyPriceLabel`)
- Test: `tests/BillsMinimalApi.Tests/BillingEndpointsTests.cs`

**Interfaces:**
- Consumes: `IBillingGateway`, `BillingOptions`, `BillingSyncService`, `EntitlementService`, `DbSeeder.DemoEmail` (Tasks 1–4).
- Produces:
  - `GET /restapi/billing` → `200 BillingOverviewDto`
  - `POST /restapi/billing/checkout` → `200 BillingRedirectDto` (`403` demo account, `409` already Active/PastDue, `503` unconfigured)
  - `POST /restapi/billing/portal` → `200 BillingRedirectDto` (`403` demo account, `400` no Stripe customer yet, `503` unconfigured)
  - `POST /restapi/billing/checkout/sync` → `200 BillingOverviewDto` (`403` demo account, `400` blank sessionId, `404` session belongs to another user or missing, `503` unconfigured)
  - `POST /webhooks/stripe` → `200` (`400` missing/bad signature, `413` >512 KB, `503` unconfigured)

- [ ] **Step 1: Write failing integration tests in `tests/BillsMinimalApi.Tests/BillingEndpointsTests.cs`**

- `Get_billing_returns_plan_limits_usage_and_demo_flag()`
- `Demo_account_is_blocked_with_403_on_checkout_portal_and_sync()`
- `Checkout_creates_customer_once_reuses_it_and_returns_409_when_already_active()`
- `Portal_returns_400_without_customer_and_200_once_customer_exists()`
- `Checkout_sync_activates_pro_immediately_and_rejects_other_users_session_with_404()`
- `Unconfigured_gateway_returns_503_on_checkout_portal_sync_and_webhook()`
- `Webhook_rejects_missing_or_invalid_signature_with_400()` (**Review Focus #2**)
- `Webhook_rejects_payload_over_512KB_with_413()` (**Review Focus #2**)
- `Webhook_full_lifecycle_checkout_updated_payment_failed_paid_deleted_and_duplicate_idempotency()`
- `Webhook_out_of_order_older_event_does_not_regress_canceled_subscription()` (**Review Focus #1**)
- `Webhook_late_delete_for_superseded_subscription_does_not_downgrade_active_subscription()` (**Review Focus #3**)

- [ ] **Step 2: Run `BillingEndpointsTests` to verify failure**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter BillingEndpointsTests`
Expected: FAIL (404 on `/restapi/billing` and `/webhooks/stripe`).

- [ ] **Step 3: Implement `BillingEndpoints.cs`, register in `Program.cs`, and update `appsettings.json` + `docker-compose.yml`**

Key details:
- Demo check helper: `string.Equals(user.Email, DbSeeder.DemoEmail, StringComparison.OrdinalIgnoreCase)` → `Results.Problem("The shared demo account cannot subscribe. Create your own account to upgrade.", statusCode: StatusCodes.Status403Forbidden)`.
- Customer creation in `POST /restapi/billing/checkout`: check existing `UserSubscription` (if `Active` or `PastDue` → `409`); if `StripeCustomerId` is null, call `gateway.CreateCustomerAsync(...)` outside any DB transaction (idempotency key prevents duplicate Stripe Customers on concurrent clicks), then persist `StripeCustomerId` under `user-billing:{userId}` lock before calling `gateway.CreateProCheckoutSessionAsync(...)` using server-built `successUrl` (`{base}/billing?checkout=success&session_id={CHECKOUT_SESSION_ID}`) and `cancelUrl` (`{base}/billing?checkout=cancel`).
- Webhook body size guard: check `Request.ContentLength > 524_288` early AND stream-read at most `524_289` bytes so chunked bodies over 512 KB also return `413 Payload Too Large` without buffering unbounded memory.
- Add `Billing` section to `BillsMinimalApi/appsettings.json` (commenting that `STRIPE_SECRET_KEY` and `STRIPE_WEBHOOK_SECRET` come from env vars only) and forward env vars in `docker-compose.yml`.

- [ ] **Step 4: Run `BillingEndpointsTests` and full solution tests**

Run: `dotnet test BillsMinimalApi/BillsMinimalApi.sln`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi/Endpoints/BillingEndpoints.cs BillsMinimalApi/Program.cs BillsMinimalApi/appsettings.json docker-compose.yml tests/BillsMinimalApi.Tests/BillingEndpointsTests.cs
git commit -m "Add billing endpoints, Stripe webhook receiver, and Docker env wiring"
```

---

### Task 6: Blazor Billing Service, `/billing` Page, Sidebar Link & CSV Export Gate

**Files:**
- Create: `bills-frontend/BillsFrontEndBlazor/Services/QuotaError.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Services/BillingService.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Pages/Billing.razor`
- Create: `bills-frontend/BillsFrontEndBlazor/Pages/Billing.razor.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Pages/Billing.razor.css`
- Modify: `bills-frontend/BillsFrontEndBlazor/Program.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Services/SpaceState.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Services/BillService.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/NavMenu.razor` (+ `NavMenu.razor.css`)

**Interfaces:**
- Consumes: `BillingOverviewDto`, `BillingRedirectDto`, `SyncCheckoutRequest`, `PlanTier`, `SubscriptionStatus`, `QuotaErrorCodes`, `GET /restapi/BillDtos/export` (Tasks 1, 4, 5).
- Produces:
  - `QuotaError` record (`string Code`, `string Message`, `bool UpgradeAvailable`, `long? Limit`, `long? Used`) + `QuotaError.TryReadAsync(HttpResponseMessage, CancellationToken)`
  - `BillingService` (`GetOverviewAsync`, `StartCheckoutAsync`, `OpenPortalAsync`, `SyncCheckoutAsync`)
  - `SpaceState.RefreshMeAsync()` (re-fetches `GET /auth/me` and invokes `OnChanged`)
  - `BillService.GetExportInRangeAsync(DateTime? from, DateTime? to, long? spaceId, CancellationToken ct)` returning a result distinguishing `402 Payment Required` from success/other failures
  - `/billing` route + `/reports/bills.csv` server-side `402` → `302 /billing?upgrade=csv_export`

- [ ] **Step 1: Implement `QuotaError.cs` and `BillingService.cs`, and register `BillingService` in Blazor `Program.cs`**

`BillingService` uses the per-request bearer header pattern from `SpaceService` (never throws out of Blazor event handlers; returns typed `BillingResult<T>`).

- [ ] **Step 2: Add `SpaceState.RefreshMeAsync()` and wire `BillService.GetExportInRangeAsync` + Blazor `/reports/bills.csv` gate**

Update `/reports/bills.csv` in `bills-frontend/BillsFrontEndBlazor/Program.cs` to call `bills.GetExportInRangeAsync(from, to, spaceId, ct)` hitting `GET /restapi/BillDtos/export`; on `402 Payment Required`, return `Results.Redirect("/billing?upgrade=csv_export")`.

- [ ] **Step 3: Add Billing nav link to `NavMenu.razor` / `NavMenu.razor.css`**

Add `<NavLink class="nav-link" href="billing" title="Billing" @onclick="HandleNavigate">` with `<i class="ph ph-credit-card"></i>`, `<span class="nav-label">Billing</span>`, and a subtle `Pro` pill when `SpaceState.Me?.Plan == PlanTier.Pro` (hidden cleanly when railed).

- [ ] **Step 4: Build phone-first `Pages/Billing.razor` (+ `.razor.cs`, `.razor.css`)**

Follow existing design tokens (`--bg`, `--surface`, `--ink`, `--muted`, `--accent`, `--border`, etc.) and phone-first container queries (`390px` base, clean at `320px`, 2-column comparison grid at `min-width: 640px`, all buttons ≥44px):
- Handles `?checkout=success&session_id=...` (calls `SyncCheckoutAsync`, calls `SpaceState.RefreshMeAsync()`, replaces URL to `/billing`, shows confirmation banner), `?checkout=cancel`, and `?upgrade=...` contextual banner.
- Current plan card: tier badge, status & renewal/cancel date, `Upgrade to Pro` (disabled with clear copy on `IsDemoAccount` or `!BillingConfigured`), `Manage billing` / `Billing history` via Customer Portal.
- Usage card: 4 progress rows (Receipt scans this month + UTC reset caption, Photo storage formatted in MB/GB, Shared spaces, Bank accounts) with over-cap warning state (`>= 100%`).
- Plan comparison card: Free vs Pro feature list matching Spec Section 2 verbatim.

- [ ] **Step 5: Build Blazor app with zero warnings**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor/BillsFrontEndBlazor.csproj`
Expected: Build succeeded, `0 Warning(s)`, `0 Error(s)`.

- [ ] **Step 6: Commit**

```bash
git add bills-frontend/BillsFrontEndBlazor/
git commit -m "Add Blazor Billing & Usage page, sidebar link, and server-side CSV export gate"
```

---

### Task 7: Inline Quota & Upgrade Touchpoints, Live Phone/Desktop Verification & Docs

**Files:**
- Modify: `bills-frontend/BillsFrontEndBlazor/Services/ExpenseService.cs` (carry `QuotaError?` on `ReceiptReadResult` & photo upload result)
- Modify: `bills-frontend/BillsFrontEndBlazor/Services/SpaceService.cs` (carry `QuotaError?` on `SpaceResult<T>`)
- Modify: `bills-frontend/BillsFrontEndBlazor/Services/ImportService.cs` (carry `QuotaError?` on `ImportResult<T>`)
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Reports.razor` (+ `Reports.razor.cs`)
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ReceiptScanSheet.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/SpaceSwitcher.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ManageSpaceSheet.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Join.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ImportSheet.razor`
- Modify: `README.md`, `BillsMinimalApi/README.md`, `bills-frontend/BillsFrontEndBlazor/README.md`

**Interfaces:**
- Consumes: `QuotaError`, `SpaceState.Me.Plan`, `/billing` route (Task 6).
- Produces: Inline quota error display + `/billing` upgrade link across all 6 gated UI flows, verified live in Docker + Playwright, and up-to-date READMEs.

- [ ] **Step 1: Extend Blazor service result types to capture `QuotaError` on `402 Payment Required`**

Update `ExpenseService`, `SpaceService`, and `ImportService` so any `402` response parses `QuotaError.TryReadAsync` and exposes `QuotaError? Quota` (and uses `Quota.Message` in `ToMessage`).

- [ ] **Step 2: Wire inline quota/upgrade UI in all 6 screens (preserving existing layout & design)**

- `Reports.razor`: when `SpaceState.Me?.Plan == PlanTier.Pro`, render the existing `<a class="ghost" href="@CsvHref" download>Export CSV</a>`; otherwise render `<a class="ghost" href="billing?upgrade=csv_export"><Icon Name="lock-simple" Size="16" Class="me-1" />Export CSV · Pro</a>`. Subscribe to `SpaceState.OnChanged` in `Reports.razor.cs` so the link updates immediately after `SpaceState` loads.
- `ReceiptScanSheet.razor`, `ExpenseForm.razor`, `SpaceSwitcher.razor`, `ManageSpaceSheet.razor`, `Join.razor`, `ImportSheet.razor`: whenever a write/read returns `Quota is { } q`, render its message inline with an **Upgrade to Pro** link (`href="billing"`) when `q.UpgradeAvailable` is true.

- [ ] **Step 3: Build & run full test suite**

Run:
- `dotnet build bills-frontend/BillsFrontEndBlazor/BillsFrontEndBlazor.csproj` (0 warnings)
- `dotnet test BillsMinimalApi/BillsMinimalApi.sln` (all unit + integration tests pass)

- [ ] **Step 4: Live verification in Docker Compose + Playwright screenshots**

Start stack (`docker compose up --build -d`), inspect via Playwright:
- `/billing` at `390px`, `320px`, and `1280px` (signed in as `demo@billsapp.dev` — confirm demo notice + disabled Upgrade button + usage bars + zero horizontal overflow + ≥44px buttons; also register a fresh Free account and verify enabled/unconfigured state, Reports `Export CSV · Pro` link, direct `/reports/bills.csv` redirect to `/billing?upgrade=csv_export`, and hitting the 1-shared-space or 1-bank-account `402` inline Upgrade link).
- Save clean phone/desktop screenshots to `docs/screenshots/` if updating README visuals, and tear down or leave stack clean.

- [ ] **Step 5: Update documentation**

Update `README.md`, `BillsMinimalApi/README.md`, and `bills-frontend/BillsFrontEndBlazor/README.md` with Free/Pro tiers, Billing endpoints, Stripe environment variables (`STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET`, `Billing__ProMonthlyPriceId`, `Billing__AppBaseUrl`, `Billing__ProMonthlyPriceLabel`), and final exact unit/integration test counts.

- [ ] **Step 6: Commit**

```bash
git add bills-frontend/BillsFrontEndBlazor/ README.md BillsMinimalApi/README.md bills-frontend/BillsFrontEndBlazor/README.md docs/screenshots/
git commit -m "Add inline quota upgrade touchpoints and document Project 8 subscriptions"
```
