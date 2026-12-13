# Subscriptions, Billing & Quotas (Project 8)

**Date:** 2026-12-12
**Status:** Approved — ready for implementation planning
**Branch (planned):** `subscriptions-billing` (off `main`)
**Build targets:** `BillsMinimalApi`, `BillsMinimalApi.Contracts`, `bills-frontend/BillsFrontEndBlazor`

---

## 1. Intent & Why

Projects 1–7 built the full personal and shared-household finance feature set and lowered per-user infrastructure costs (two-tier Gemini receipt scanning at fractions of a cent per scan, Cloudflare R2 object storage with `$0` egress and `SizeBytes` tracking). Project 8 turns the app into a **public multi-user SaaS** with **Free** and **Pro** tiers backed by **Stripe Checkout**, **Stripe Customer Portal**, and durable **PostgreSQL-enforced quotas**.

The Free tier gives anyone unlimited core tracking (bills, repeating bills, manual spending) plus a real taste of AI receipt scanning, photo storage, shared spaces, and bank CSV import. The Pro tier (monthly subscription, no free trial) unlocks higher cost-backed limits (scans and photo storage) and multi-household/multi-account value features (more shared spaces, larger groups, unlimited bank accounts, and Reports CSV export).

---

## 2. Tier Matrix & Rules

| Capability | Free | Pro (Monthly) |
| :--- | :--- | :--- |
| Bills, repeating bills, manual expenses | Unlimited | Unlimited |
| Receipt scans (AI vision read) | **5 / month** (UTC calendar month) | **150 / month** (UTC calendar month) |
| Receipt photo storage | **50 MB** (`52,428,800` bytes) | **2 GB** (`2,147,483,648` bytes) |
| Shared spaces (beyond Personal) | **1** | **Up to 5** |
| Members per shared space | **Up to 2** | **Up to 10** (if any current member is Pro) |
| Bank accounts (CSV import) | **1** | **Unlimited** |
| Reports CSV export | Not included | **Included** |

### Cross-Feature & Edge-Case Rules (Agreed with Owner)
1. **Billing cadence & trial:** Monthly Pro subscription only; no free trial.
2. **Shared space cap (`1` Free / `5` Pro):** Counts non-personal spaces the user currently belongs to; enforced on both creating a shared space (`POST /restapi/spaces`) and joining one (`POST /restapi/invites/{token}/join`).
3. **Members per shared space (`2` Free / `10` Pro):** A shared space allows up to **10 members** whenever **at least one current member** (or, on join, the incoming member) has effective plan `Pro`; otherwise **2 members**. Fits the existing equal-members space design (no owner role), lets one Pro organizer invite Free friends to a group trip, and ensures a Free user who hits the 2-member cap on `/join/{token}` and upgrades to Pro can immediately complete the join *(builder-check call: incoming Pro joiner also unlocks 10)*.
4. **Photo storage quota (`50 MB` Free / `2 GB` Pro):** Counted **per uploader** (`ReceiptPhoto.UploadedByUserId`) across all spaces the user currently belongs to (`ReceiptPhotos` joined with `SpaceMembers` on `(SpaceId, UserId)`), computed live via `SUM("SizeBytes")` so deleting a photo, expense, or space — or leaving a shared space where you no longer have delete access — frees quota immediately *(builder-check call: join `SpaceMembers` so leaving a shared space never strands un-deletable bytes against a user's quota)*.
5. **Downgrade / cancellation:** Never delete user data when a Pro subscription ends. Existing spaces, photos, and bank accounts stay viewable, editable, and deletable; only *adding new* items above the Free limit (and Reports CSV export) is blocked until the user re-upgrades or trims below Free limits.
6. **Monthly scan reset:** Resets on the **1st of each calendar month (UTC)** (`YYYY-MM`) for everyone. Upgrading mid-month immediately raises the current month's ceiling from `5` to `150` without losing the current count.

---

## 3. Goals, Non-Goals & Anti-Goals

**Goals:**
- Enforce all six Free/Pro gates authoritatively on the API with consistent `402 Payment Required` `ProblemDetails` responses carrying machine-readable error codes.
- Integrate Stripe monthly subscriptions via **Stripe Hosted Checkout** and **Stripe Customer Portal** behind an `IBillingGateway` seam (`Stripe.net`), with HMAC-verified webhook syncing, idempotent event recording, and synchronous Checkout return sync.
- Preserve zero-config local development and CI tests: when `STRIPE_SECRET_KEY` is unset, `UnconfiguredBillingGateway` allows the app and full quota engine to run without a Stripe account.
- Keep `BillsMinimalApi.Contracts` 100% dependency-free.
- Deliver a phone-first (390px → 320px → desktop) **Billing & Usage** page (`/billing`) and lightweight inline upgrade touchpoints inside the existing visual design tokens — no restyle of existing pages.

**Non-Goals:**
- Annual billing, free trials, multi-tier paid plans, seat-based/team billing, or usage-based overage billing.
- Embedded Stripe.js / Payment Element card forms inside Blazor.
- Hosting/deployment hardening (HTTPS/Caddy, token refresh, Data Protection key persistence, time zone config, global daily AI cap — tracked in Hosting).
- Deleting or locking read/edit access to existing data after downgrade.
- Automated email notifications for billing events (Stripe's own receipt/payment-failure emails handle this).

**Anti-Goals:**
- Reading `STRIPE_SECRET_KEY` or `STRIPE_WEBHOOK_SECRET` from `IConfiguration` or `appsettings.json`, or logging secret keys, webhook signatures, or customer email/payment details.
- Accepting client-supplied `successUrl`, `cancelUrl`, `returnUrl`, or `priceId` when creating Checkout or Portal sessions (prevents open redirects and price tampering).
- Trusting client-side UI checks alone for CSV export or quotas — every gate must be enforced server-side.
- Holding a PostgreSQL transaction open while making outbound HTTP calls to Stripe or Cloudflare R2.
- Introducing a production config flag that silently disables quota enforcement.
- Burning a user's monthly scan quota on invalid uploads (`400`), burst rate limits (`429`), unconfigured AI keys (`NotSetUp`), or upstream provider outages/timeouts.

---

## 4. Approaches Considered

| Approach | Summary | Trade-offs |
| :--- | :--- | :--- |
| **A. Stripe Hosted Checkout + Customer Portal + Postgres Quota Engine *(Chosen by owner)*** | `IBillingGateway` seam using `Stripe.net` (with `UnconfiguredBillingGateway` fallback). Redirect to Stripe Hosted Checkout for subscribing and Customer Portal for card/invoice/cancellation self-service. Postgres stores subscription state, idempotent processed webhook IDs, monthly scan counts, and photo uploaders. | Adds `Stripe.net` and a webhook endpoint (`stripe listen` needed for local real-webhook testing); users briefly redirect to Stripe's domain. Zero Stripe.js/PCI surface in Blazor, native Apple Pay / Google Pay / Link on phones, matches Projects 6 & 7 seam conventions. |
| **B. Embedded Stripe Elements inside Blazor** | Same Postgres quota engine and webhooks, but embeds Stripe.js + Payment Element inside Blazor modals so users stay on-domain. | Pulls Stripe.js and complex JS interop into a Blazor Server app that intentionally avoids npm/JS interop, and forces building custom card-update, 3DS/SCA, and invoice UIs. |
| **C. Quota & Plan Engine Now, Wire Stripe Later** | Build Postgres quotas and Billing UI behind `IBillingGateway` with only a local dev toggle; defer `Stripe.net` and webhooks. | Faster locally, but cannot charge users until a second follow-up project wires real payments. |

---

## 5. Design

### 5.1 Shared Contracts (`BillsMinimalApi.Contracts`)

All billing enums, plan limits, error codes, and DTOs live in `BillsMinimalApi.Contracts` (zero NuGet dependencies):

- **`PlanTier` enum:** `Free = 0`, `Pro = 1`.
- **`SubscriptionStatus` enum:** `None = 0`, `Active = 1`, `PastDue = 2`, `Canceled = 3`, `Incomplete = 4`, `Unpaid = 5`.
- *Wire & storage convention:* Matching `BillsMinimalApi.Contracts.csproj` (*"Plain types and arithmetic only — no EF, no ASP.NET, no serializer attributes"*) and `SpendingCategory`, `PlanTier` and `SubscriptionStatus` carry **no serializer attributes** and cross the wire as integers; EF Core stores `SubscriptionStatus` in Postgres as its enum member name via `HasConversion<string>()`.
- **`PlanEntitlements` record & `PlanLimits` static class:**
  - `EffectivePlan(SubscriptionStatus status)` returns `PlanTier.Pro` for `Active` and `PastDue` (retains Pro during Stripe's Smart Retry grace window until Stripe moves the subscription to `Canceled` or `Unpaid`), and `PlanTier.Free` otherwise.
  - `PlanLimits.For(PlanTier plan)` returns `PlanEntitlements`:
    - `Free`: `MonthlyReceiptScans = 5`, `PhotoStorageBytes = 52_428_800` (50 MiB), `MaxSharedSpaces = 1`, `MaxMembersPerSharedSpace = 2`, `MaxBankAccounts = 1`, `CanExportCsv = false`.
    - `Pro`: `MonthlyReceiptScans = 150`, `PhotoStorageBytes = 2_147_483_648` (2 GiB), `MaxSharedSpaces = 5`, `MaxMembersPerSharedSpace = 10`, `MaxBankAccounts = null`, `CanExportCsv = true`.
  - `PlanLimits.UsageMonthFor(DateTime utcNow)` → `utcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture)`.
- **`QuotaErrorCodes` static class:**
  - `ReceiptScanLimit = "receipt_scan_limit"`
  - `PhotoStorageLimit = "photo_storage_limit"`
  - `SharedSpaceLimit = "shared_space_limit"`
  - `SpaceMemberLimit = "space_member_limit"`
  - `BankAccountLimit = "bank_account_limit"`
  - `CsvExportProOnly = "csv_export_pro_only"`
- **DTOs:**
  - `BillingUsageDto(string UsageMonth, int ScansUsedThisMonth, long PhotoStorageUsedBytes, int SharedSpacesCount, int BankAccountsCount)`
  - `BillingOverviewDto(PlanTier Plan, SubscriptionStatus Status, DateTime? CurrentPeriodEnd, bool CancelAtPeriodEnd, bool BillingConfigured, bool HasBillingAccount, bool IsDemoAccount, string? ProMonthlyPriceLabel, PlanEntitlements Limits, BillingUsageDto Usage)`
  - `BillingRedirectDto(string Url)`
  - `SyncCheckoutRequest(string SessionId)`
  - **`MeDto` update:** extend `MeDto(string Id, string Email, string DisplayName, PlanTier Plan = PlanTier.Free)` (default parameter keeps backward source compatibility for callers).

### 5.2 Database Schema & Migration (`AddSubscriptionsAndQuotas`)

New EF Core migration on PostgreSQL 16 (`AppDbContext`):

1. **`UserSubscriptions` table (`UserSubscription` — not space-scoped, 1-to-1 with `AppUser`):**
   - `UserId` (`character varying(450)`, PK, FK → `AspNetUsers.Id` `ON DELETE CASCADE`)
   - `StripeCustomerId` (`character varying(255)`, nullable, unique filtered index `IX_UserSubscriptions_StripeCustomerId` where `"StripeCustomerId" IS NOT NULL`)
   - `StripeSubscriptionId` (`character varying(255)`, nullable, unique filtered index `IX_UserSubscriptions_StripeSubscriptionId` where `"StripeSubscriptionId" IS NOT NULL`)
   - `StripePriceId` (`character varying(255)`, nullable)
   - `Status` (`character varying(32)`, NOT NULL, stored as enum string, default `"None"`)
   - `CurrentPeriodStart` (`timestamp with time zone`, nullable, `NullableUtcConverter`)
   - `CurrentPeriodEnd` (`timestamp with time zone`, nullable, `NullableUtcConverter`)
   - `CancelAtPeriodEnd` (`boolean`, NOT NULL, default `false`)
   - `LastStripeEventCreated` (`timestamp with time zone`, nullable, `NullableUtcConverter`)
   - `UpdatedAt` (`timestamp with time zone`, NOT NULL, `UtcConverter`)
   - *Design note:* A missing `UserSubscription` row represents `SubscriptionStatus.None` → `PlanTier.Free`, so existing users require no backfill and ASP.NET Identity's `UserManager` concurrency stamp is never contended by webhook writes.

2. **`ProcessedStripeEvents` table (`ProcessedStripeEvent` — webhook idempotency log):**
   - `EventId` (`character varying(255)`, PK)
   - `EventType` (`character varying(100)`, NOT NULL)
   - `ProcessedAt` (`timestamp with time zone`, NOT NULL, `UtcConverter`)

3. **`ReceiptScanUsages` table (`ReceiptScanUsage` — durable monthly scan counter):**
   - Composite PK `(UserId, YearMonth)`
   - `UserId` (`character varying(450)`, FK → `AspNetUsers.Id` `ON DELETE CASCADE`)
   - `YearMonth` (`character(7)`, fixed length, e.g. `"2026-12"`)
   - `ScanCount` (`integer`, NOT NULL, check constraint `CK_ReceiptScanUsages_ScanCount` `>= 0`)
   - `UpdatedAt` (`timestamp with time zone`, NOT NULL, `UtcConverter`)

4. **`ReceiptPhotos` table addition:**
   - Add `UploadedByUserId` (`character varying(450)`, nullable, FK → `AspNetUsers.Id` `ON DELETE SET NULL`).
   - Add index `IX_ReceiptPhotos_UploadedByUserId_SpaceId` on `("UploadedByUserId", "SpaceId")` to support the live `SpaceMembers`-joined quota sum efficiently.
   - Migration backfill SQL: for any existing rows in Personal spaces, set `"UploadedByUserId" = s."PersonalOwnerId"` via join on `"Spaces"`. (Shared-space pre-existing photos remain `NULL` and do not penalize any user's quota.)
   - `POST /restapi/expenses/{id}/photos` stamps `UploadedByUserId = currentUser.Id` on every new `ReceiptPhoto`.

### 5.3 Stripe Integration & Configuration (`BillsMinimalApi/Billing/`)

- **Package:** Add `Stripe.net` to `BillsMinimalApi.csproj` only.
- **`BillingOptions`** (`SectionName = "Billing"`):
  - `public const string SecretKeyVariable = "STRIPE_SECRET_KEY";`
  - `public const string WebhookSecretVariable = "STRIPE_WEBHOOK_SECRET";`
  - `ProMonthlyPriceId` (`string`, default `""`) — Stripe recurring monthly Price ID (`price_...`).
  - `AppBaseUrl` (`string`, default `"http://localhost:5254"`) — origin used to build `success_url`, `cancel_url`, and portal `return_url` server-side. Must be a valid absolute `https://` URI (`http://` allowed only when `IHostEnvironment.IsDevelopment()`).
  - `ProMonthlyPriceLabel` (`string`, default `""`) — optional display string shown on `/billing` (e.g. `"$5/month"` or `"$6.99 CAD/month"`); when empty and Stripe is configured, `StripeBillingGateway` may optionally leave price display generic (`"Monthly Pro"`) or show the configured label. *(Our call: keep `ProMonthlyPriceLabel` as a simple config string rather than making an extra Stripe Price API round-trip on every page load, defaulting to `""` so the UI says `"Pro"` / `"Monthly plan"` cleanly until configured.)*
- **`BillingSetup.AddBilling(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)`** (plus `internal` overload accepting `Func<string, string?> getEnvironmentVariable` for unit tests):
  - Reads `STRIPE_SECRET_KEY` and `STRIPE_WEBHOOK_SECRET` strictly from `getEnvironmentVariable(...)` (never `IConfiguration`).
  - If `STRIPE_SECRET_KEY` is null or whitespace: registers `UnconfiguredBillingGateway` (`IsConfigured = false`). No Stripe network calls possible; local dev and CI work with zero secrets.
  - If `STRIPE_SECRET_KEY` is present: validates `ProMonthlyPriceId` (non-empty), `STRIPE_WEBHOOK_SECRET` (non-empty), and `AppBaseUrl` (scheme rules above, trailing slash trimmed). Throws `InvalidOperationException` on startup if invalid (fail-fast). Registers `StripeBillingGateway` (`IsConfigured = true`) using a configured `StripeClient(secretKey.Trim())`.
  - Registers scoped `EntitlementService` and `BillingSyncService`.
- **`docker-compose.yml`:** Forward `STRIPE_SECRET_KEY: ${STRIPE_SECRET_KEY:-}`, `STRIPE_WEBHOOK_SECRET: ${STRIPE_WEBHOOK_SECRET:-}`, `Billing__ProMonthlyPriceId: ${BILLING_PRO_PRICE_ID:-}`, `Billing__AppBaseUrl: ${BILLING_APP_BASE_URL:-http://localhost:5254}`, and `Billing__ProMonthlyPriceLabel: ${BILLING_PRO_PRICE_LABEL:-}` to the `api` service.
- **`IBillingGateway` seam:**
  ```csharp
  public interface IBillingGateway
  {
      bool IsConfigured { get; }
      Task<string> CreateCustomerAsync(string userId, string email, string displayName, CancellationToken ct);
      Task<string> CreateProCheckoutSessionAsync(string customerId, string userId, string successUrl, string cancelUrl, CancellationToken ct);
      Task<string> CreateCustomerPortalSessionAsync(string customerId, string returnUrl, CancellationToken ct);
      Task<StripeCheckoutSnapshot?> GetCheckoutSessionAsync(string sessionId, CancellationToken ct);
      Task<StripeSubscriptionSnapshot?> GetSubscriptionAsync(string subscriptionId, CancellationToken ct);
      StripeWebhookEvent VerifyAndParseWebhook(string jsonPayload, string signatureHeader);
  }
  ```
  - `StripeBillingGateway`:
    - `CreateCustomerAsync`: calls `CustomerService.CreateAsync` with `Email`, `Name = displayName`, `Metadata = { ["userId"] = userId }`, and `RequestOptions { IdempotencyKey = $"bills-customer-{userId}" }`.
    - `CreateProCheckoutSessionAsync`: calls `Checkout.SessionService.CreateAsync` with `Mode = "subscription"`, `Customer = customerId`, `ClientReferenceId = userId`, `LineItems = [{ Price = ProMonthlyPriceId, Quantity = 1 }]`, `AllowPromotionCodes = true`, `SuccessUrl`, `CancelUrl`, `Metadata = { ["userId"] = userId }`, `SubscriptionData = { Metadata = { ["userId"] = userId } }`.
    - `CreateCustomerPortalSessionAsync`: calls `BillingPortal.SessionService.CreateAsync` with `Customer = customerId`, `ReturnUrl = returnUrl`.
    - `GetCheckoutSessionAsync`: retrieves session with `Expand = ["subscription"]` and maps to `StripeCheckoutSnapshot` (`SessionId`, `Status`, `Mode`, `CustomerId`, `ClientReferenceId`, `SubscriptionId`, `Subscription`).
    - `VerifyAndParseWebhook`: uses `EventUtility.ConstructEvent(jsonPayload, signatureHeader, webhookSecret)` (throwing `BillingWebhookSignatureException` on invalid signature) and maps relevant Stripe events into internal `StripeWebhookEvent` records.

### 5.4 Webhook & Sync State Machine (`BillingSyncService`)

All subscription mutations go through `BillingSyncService` using `pg_advisory_xact_lock(hashtext('user-billing:' || userId))` inside `db.Database.CreateExecutionStrategy()`:

- **Stripe status → `SubscriptionStatus` mapping:**
  - `"active"` → `Active` *(also map `"trialing"` → `Active` defensively even though trials are disabled)*
  - `"past_due"` → `PastDue`
  - `"canceled"` → `Canceled`
  - `"incomplete"`, `"incomplete_expired"` → `Incomplete`
  - `"unpaid"`, `"paused"` → `Unpaid`
- **Handled webhook events (`POST /webhooks/stripe`):**
  - `checkout.session.completed` (only when `Mode == "subscription"` and `SubscriptionId` is present): resolves user (`StripeCustomerId` first, then `ClientReferenceId` / `Metadata["userId"]`), fetches latest subscription snapshot via `IBillingGateway.GetSubscriptionAsync` (outside DB transaction!) before applying under lock so period dates and status are authoritative.
  - `customer.subscription.created`, `customer.subscription.updated`: applies `StripeSubscriptionId`, `StripePriceId`, `Status`, `CurrentPeriodStart`, `CurrentPeriodEnd`, `CancelAtPeriodEnd`.
  - `customer.subscription.deleted`: marks matching subscription `Status = Canceled`, `CancelAtPeriodEnd = false`. (Ignores deletion of an older superseded subscription ID if the user already has a newer `StripeSubscriptionId`.)
  - `invoice.payment_failed`: if matching current `StripeSubscriptionId`, sets `Status = PastDue` (only when current status is `Active` or `Incomplete`).
  - `invoice.paid`: if matching current `StripeSubscriptionId`, refreshes `Status = Active` and `CurrentPeriodEnd` if present.
  - Any other event type: returns `200 OK` without DB writes.
- **Idempotency & out-of-order protection:**
  - Before applying a webhook event, insert `ProcessedStripeEvent(EventId, EventType, now)` inside the transaction. If already present (checked or unique PK violation), return `200 OK` without modifying `UserSubscription`.
  - If `UserSubscription.LastStripeEventCreated` is non-null and `event.CreatedUtc < LastStripeEventCreated`, record the `ProcessedStripeEvent` and skip overwriting subscription fields (prevents an old retried webhook from regressing a newer state).
  - Always advance `LastStripeEventCreated = event.CreatedUtc` when applying.
- **Webhook HTTP hardening:**
  - `.AllowAnonymous()`, `.DisableAntiforgery()`.
  - Enforce max request body size of `512 KB` (`524_288` bytes) before reading body (`413 Payload Too Large` if exceeded).
  - Missing or invalid `Stripe-Signature` header → `400 Bad Request`.
  - Unconfigured billing gateway → `503 Service Unavailable`.
  - Transient Stripe API / DB failures → `500` so Stripe automatically retries with exponential backoff.
  - Logs event ID, event type, and internal user ID only — never raw payloads, emails, or signatures.
- **Synchronous Checkout return sync (`POST /restapi/billing/checkout/sync`):**
  - Requires authenticated user.
  - Fetches checkout session from Stripe (outside DB transaction), verifies `session.ClientReferenceId == userId` OR `session.CustomerId == user.StripeCustomerId` (otherwise `404 Not Found` — never lets user A probe user B's checkout session).
  - If session is complete with a subscription, applies the subscription snapshot under `user-billing:{userId}` lock (respecting `LastStripeEventCreated` so it never regresses newer webhook state) and returns the updated `BillingOverviewDto`.

### 5.5 Quota Enforcement & Locking Rules (`EntitlementService`)

Every quota rejection returns **`402 Payment Required`** using `Results.Problem(...)` with `extensions`:
- `code`: value from `QuotaErrorCodes`
- `limit`: numeric limit (omitted for boolean features like CSV export)
- `used`: current usage (omitted for boolean features)
- `upgradeAvailable`: `true` when user's effective plan is `Free`, `false` when already `Pro`.

**Strict advisory lock DAG (zero deadlocks):**
- `space:{spaceId}` → `user-quota:{userId}` (only `POST /restapi/invites/{token}/join` acquires both, always in this order).
- `user-billing:{userId}` is never nested with `space:{spaceId}` or `user-quota:{userId}`.

**All 6 enforcement points:**
1. **Receipt scans (`POST /restapi/receipts/read`):**
   - Runs after upload validation (`400`) and hourly burst rate limit (`429`).
   - Add `bool IsBillable` (or `bool ProviderAttempted`) to `ReceiptReaderResult`:
     - `UnconfiguredReceiptReader`: returns `IsBillable = false` (no API key configured — never consumes quota).
     - Completed model response (readable or unreadable image): `IsBillable = true`.
     - Upstream HTTP/network error, timeout, or unhandled exception: `IsBillable = false`.
   - Before calling `IReceiptReader`, if `reader` is configured (expose `bool IsConfigured` on `IReceiptReader`, defaulting to `true` on real/fake readers and `false` on `UnconfiguredReceiptReader`):
     - Acquire `user-quota:{userId}` lock in a short transaction, load effective plan and current `ReceiptScanUsage(userId, currentYearMonth)`.
     - If `ScanCount >= entitlements.MonthlyReceiptScans`, return `402` (`receipt_scan_limit`).
     - Otherwise atomically upsert/increment `ScanCount += 1` and commit BEFORE calling the vision model (so no Postgres transaction is held during the Gemini/Claude HTTP call, and concurrent requests cannot race past 5/month).
   - After `reader.ReadAsync(...)` returns: if `!result.IsBillable` (or `OperationCanceledException` / unexpected exception), run a short compensation transaction decrementing `ScanCount` (`GREATEST("ScanCount" - 1, 0)`).
   - *Note:* The existing in-memory `ReceiptReadLimiter` (30/hr) stays active as burst abuse protection alongside the durable monthly quota.

2. **Photo storage (`POST /restapi/expenses/{id}/photos`):**
   - After `ReceiptImageNormalizer.Normalize(...)` computes exact `incomingBytes = prepared.Sum(p => (long)p.Image.Bytes.Length)`:
   - **Step 1 (pre-check before R2 upload):** Query `usedBytes = SUM(p.SizeBytes)` across `ReceiptPhotos p` inner-joined with `SpaceMembers m` on `p.SpaceId == m.SpaceId && m.UserId == userId` where `p.UploadedByUserId == userId` (`IgnoreQueryFilters()`). If `usedBytes + incomingBytes > entitlements.PhotoStorageBytes`, return `402` (`photo_storage_limit`) immediately without uploading to R2/disk.
   - **Step 2:** Upload objects to `IReceiptPhotoStore` outside any DB transaction (unchanged from Project 7).
   - **Step 3 (authoritative commit check):** Inside the DB insert transaction, acquire `user-quota:{userId}` lock, re-query `usedBytes`, verify `usedBytes + incomingBytes <= entitlements.PhotoStorageBytes`. If exceeded (concurrent upload race), roll back, call existing `CleanupUploadedAsync(...)` so zero R2 objects orphan, and return `402` (`photo_storage_limit`). Otherwise insert `ReceiptPhoto` rows with `UploadedByUserId = userId` and commit.

3. **Shared space creation (`POST /restapi/spaces`):**
   - Inside the create transaction, acquire `user-quota:{userId}` lock, count non-personal spaces the user belongs to (`SpaceMembers` ⋈ `Spaces` where `!s.IsPersonal`), and if `count >= entitlements.MaxSharedSpaces`, roll back and return `402` (`shared_space_limit`).

4. **Shared space invite creation & join (`POST /restapi/spaces/{id}/invites` and `POST /restapi/invites/{token}/join`):**
   - Helper `GetSpaceMemberCapAsync(db, spaceId, candidateUserId = null)`: returns `10` if any current member in `SpaceMembers` for `spaceId` — or `candidateUserId` when provided — has a `UserSubscription` with effective plan `Pro`, else `2`.
   - On **create invite (`POST /restapi/spaces/{id}/invites`)**: inside the existing `space:{id}` lock, check `currentMemberCount >= GetSpaceMemberCapAsync(db, id)`. If full, return `402` (`space_member_limit`, with `upgradeAvailable = maxMembers == 2`) before generating an invite link.
   - On **join (`POST /restapi/invites/{token}/join`)**: inside the existing `space:{spaceId}` lock, AFTER checking invite validity and `alreadyMember` (an existing member always gets `200 OK` idempotently), BEFORE consuming `UsedAt`:
     1. Acquire `user-quota:{userId}` lock (respecting `space` → `user-quota` order).
     2. Compute `maxMembers = GetSpaceMemberCapAsync(db, invite.SpaceId, candidateUserId: userId)`. If `currentMemberCount >= maxMembers`, roll back (invite stays unused!) and return `402` (`space_member_limit`, with `upgradeAvailable = (maxMembers == 2)` — which is only `true` when the joiner is also Free, so upgrading to Pro genuinely unlocks the join).
     3. Check joiner's shared space cap: count non-personal spaces `userId` belongs to; if `count >= joinerEntitlements.MaxSharedSpaces`, roll back (invite stays unused!) and return `402` (`shared_space_limit`).
     4. Otherwise consume invite and insert `SpaceMember` as today.

5. **Bank account creation (`POST /restapi/bank-accounts`):**
   - Inside a transaction with `user-quota:{userId}` lock, if `entitlements.MaxBankAccounts is { } cap` and current `db.BankAccounts.CountAsync() >= cap`, roll back and return `402` (`bank_account_limit`).

6. **Reports CSV export (`GET /restapi/BillDtos/export` + Blazor `/reports/bills.csv`):**
   - Add `GET /restapi/BillDtos/export` (accepts `dueFrom`, `dueTo` UTC `DateTime?`, space-scoped via `SpaceResolutionMiddleware`):
     - Checks `entitlements.CanExportCsv`; if `false`, returns `402` (`csv_export_pro_only`).
     - If `true`, returns all bills in the date window ordered identically to `Reports` (capped safely or streamed in a single sorted list, matching `BillService.GetAllInRangeAsync`).
   - Update Blazor's `GET /reports/bills.csv` to fetch from `GET /restapi/BillDtos/export`:
     - On `402 Payment Required`, redirect browser to `/billing?upgrade=csv_export` (`302 Found`).
     - Keeps existing `401`, `404`, `502` handling intact.

### 5.6 API Endpoints Summary

| Route | Auth | Purpose |
| :--- | :--- | :--- |
| `GET /restapi/billing` | JWT | Returns `BillingOverviewDto` (effective plan, subscription status, period end, cancel flag, config status, limits, live usage). |
| `POST /restapi/billing/checkout` | JWT | Ensures Stripe Customer exists, creates Hosted Checkout session for monthly Pro, returns `{ url }`. (`403` for demo account; `409` if already Active/PastDue; `503` if unconfigured.) |
| `POST /restapi/billing/portal` | JWT | Creates Stripe Customer Portal session, returns `{ url }`. (`403` for demo account; `400` if user has no Stripe Customer yet; `503` if unconfigured.) |
| `POST /restapi/billing/checkout/sync` | JWT | Verifies session ownership and syncs subscription immediately after Checkout redirect; returns `BillingOverviewDto`. (`403` for demo account.) |
| `POST /webhooks/stripe` | Anonymous (HMAC) | Verifies `Stripe-Signature`, idempotently updates `UserSubscriptions`. |
| `GET /restapi/BillDtos/export` | JWT + `X-Space-Id` | Pro-only bills export for Reports CSV (`402` for Free). |
| `GET /auth/me` *(extended)* | JWT | Now includes `Plan` (`Free`/`Pro`) in `MeDto`. |

### 5.7 Blazor Frontend UI (`BillsFrontEndBlazor`)

All new UI is built **phone-first (390px, verified down to 320px, widened with `min-width` container queries)** using the existing CSS design tokens, card classes, and ≥44px tap targets (`keep-the-existing-visual-design.md`, `phone-first-app.md`).

- **Typed API client & state:**
  - Add `BillingService` (`AddHttpClient<BillingService>`) calling `/restapi/billing`, `/restapi/billing/checkout`, `/restapi/billing/portal`, `/restapi/billing/checkout/sync`, plus a shared `QuotaError` parser that reads `402` `ProblemDetails` (`detail`, `code`, `upgradeAvailable`) across `ExpenseService`, `SpaceService`, `ImportService`, and `BillService`.
  - `SpaceState.Me.Plan` exposes the current effective plan to the shell and pages; `SpaceState.RefreshMeAsync()` refreshes it after Checkout return sync.
- **Navigation (`NavMenu.razor`):**
  - Add a **Billing** `<NavLink href="billing">` (`ph-credit-card`) in the sidebar nav links (works in desktop rail and mobile drawer), showing a subtle `Pro` badge when on Pro.
- **Billing & Usage page (`/billing`, `Pages/Billing.razor`):**
  - **Checkout return banner:** If `?checkout=success&session_id=...`, calls `BillingService.SyncCheckoutAsync(sessionId)`, refreshes `SpaceState`, strips query params via `NavigationManager.NavigateTo("/billing", replace: true)`, and shows a success banner. If `?checkout=cancel`, shows a dismissed-checkout note. If `?upgrade=...`, highlights the Pro comparison card with a contextual note (e.g. `"Reports CSV export is included in Pro."`).
  - **Current Plan card:** Plan badge (`Free` / `Pro`), status copy (`Active — renews MMM d, yyyy`, `Cancels on MMM d, yyyy`, `Payment past due — please update your payment method`), and action buttons (≥44px height):
    - On Free: **Upgrade to Pro** (`POST /restapi/billing/checkout` → `Nav.NavigateTo(url, forceLoad: true)`). When `IsDemoAccount`, button is disabled with `"The shared demo account cannot subscribe — register your own account to upgrade."`. When `!BillingConfigured`, button is disabled with `"Billing isn't set up on this server yet."`. If `HasBillingAccount` is true (former Pro subscriber), also shows a secondary **Billing history** link to Customer Portal.
    - On Pro: **Manage billing** (`POST /restapi/billing/portal` → `Nav.NavigateTo(url, forceLoad: true)`).
  - **Usage this month card:** Progress bars + exact figures for:
    - Receipt scans (`X / 5` or `X / 150`, caption `"Resets on the 1st of each month (UTC)"`)
    - Photo storage (`X MB / 50 MB` or `X MB / 2 GB`)
    - Shared spaces (`X / 1` or `X / 5`)
    - Bank accounts (`X / 1` or `X · Unlimited`)
    - Over-limit bars (e.g. after downgrade) render cleanly capped at 100% fill with warning styling.
  - **Plan Comparison card:** Stacked cards on phone, 2-column grid at `min-width: 640px`, listing the exact Free vs Pro features.
- **Inline upgrade touchpoints (no restyle of existing screens):**
  - `Reports.razor`: When `SpaceState.Me?.Plan == PlanTier.Free`, the Export CSV control shows a lock icon and navigates to `/billing?upgrade=csv_export` instead of downloading; when `Pro`, keeps the exact `<a href="@CsvHref" download>` behavior.
  - `ReceiptScanSheet.razor`: Displays `402` quota message with a direct **Upgrade to Pro** link (`/billing`) when `upgradeAvailable` is true.
  - `ExpenseForm.razor`, `SpaceSwitcher.razor`, `ManageSpaceSheet.razor`, `Join.razor`, `ImportSheet.razor`: Surface `402` quota messages cleanly with an **Upgrade to Pro** link (`/billing`) when `upgradeAvailable` is true (instead of generic error toasts).

### 5.8 Demo Account & Test Strategy

- **Demo account (`DbSeeder`):** `demo@billsapp.dev` has no `UserSubscription` row, so it starts on **Free**. Its seeded data (1 Personal space, 0 shared spaces, 0 bank accounts, 0 photos, 0 scans) fits cleanly inside Free limits and prevents public demo visitors from consuming 150 AI scans/month. *(Builder-check security call:)* `POST /restapi/billing/checkout`, `POST /restapi/billing/portal`, and `POST /restapi/billing/checkout/sync` reject `demo@billsapp.dev` (case-insensitive email match against `DbSeeder.DemoEmail`) with `403 Forbidden` so nobody can attach a real Stripe Customer/card or unlock 150 AI scans/month on the shared public demo account. `GET /restapi/billing` sets `IsDemoAccount = true` so the UI disables Upgrade with a clear explanation.
- **Existing integration tests (`PostgresApiFixture`):**
  - `PostgresApiFixture` replaces `IBillingGateway` with a deterministic `FakeBillingGateway` (matching `FakeReceiptReader`) so tests never contact Stripe even if `STRIPE_SECRET_KEY` is exported locally.
  - `PostgresApiFixture` provisions `Client` (`user-a@tests.local`) and `OtherClient` (`user-b@tests.local`) with an active `Pro` `UserSubscription` row in `InitializeAsync` and `ResetAsync` (while keeping real enforcement 100% enabled!) so all 472 existing integration tests stay green without disabling quota logic.
  - `PostgresApiFixture` exposes a `SetUserSubscriptionAsync(userId, status, ...)` helper for tests.
- **New unit tests (`BillsMinimalApi.UnitTests`):**
  - `PlanLimitsTests`: `EffectivePlan` across all `SubscriptionStatus` values, exact Free vs Pro limits, `UsageMonthFor`.
  - `BillingSetupTests`: missing `STRIPE_SECRET_KEY` registers `UnconfiguredBillingGateway`; key present without `ProMonthlyPriceId`, `STRIPE_WEBHOOK_SECRET`, or valid `AppBaseUrl` throws at startup; `http://` allowed only in Development; secrets never read from `IConfiguration`.
  - `StripeWebhookMappingTests`: status mapping, out-of-order timestamp rules, unknown event handling.
- **New integration tests (`BillsMinimalApi.Tests`):**
  - `BillingQuotaTests`: newly registered Free user hits every Free boundary (`5` scans → 6th is `402`, unconfigured/failed scan doesn't burn quota, month rollover resets to 0; `50 MB` photo storage → over-cap is `402` with zero orphaned objects in local photo store, deleting photo frees quota; `1` shared space → 2nd create or join is `402` and leaves invite unused; `2`-member space cap → 3rd join/invite is `402` when all Free, allowed up to `10` when any member is Pro; `1` bank account → 2nd is `402`; CSV export `402` on Free, `200` on Pro), plus downgrade behavior (existing data stays editable/deletable, new over-limit creation blocked).
  - `BillingEndpointsTests`: `GET /restapi/billing` usage math, `POST /restapi/billing/checkout` (reuses customer, `409` if already Pro, `503` if unconfigured), `POST /restapi/billing/portal` (`400` without customer), `POST /restapi/billing/checkout/sync` (ownership check `404` on other user's session, immediate Pro activation), `POST /webhooks/stripe` (bad signature `400`, >512 KB `413`, idempotent duplicate `EventId`, out-of-order event ignored, full lifecycle `checkout.session.completed` → `updated` → `payment_failed` → `paid` → `deleted`).
- **Live UI verification:** Playwright screenshots at 390px, 320px, and desktop of `/billing` (Free + Pro states) and the gated Export CSV / quota error prompts, confirming zero horizontal overflow and ≥44px phone tap targets.

---

## 6. What's Left to the Builder

- Exact file names/organization inside `BillsMinimalApi/Billing/` and `BillsMinimalApi.Contracts/Billing*.cs`.
- Exact CSS class names and spacing inside `Billing.razor.css` (using existing theme tokens in `app.css`/`site.css`).
- Exact copy of quota error messages as long as each names the current limit clearly and pairs with its `QuotaErrorCodes` constant.
- Whether `ReceiptScanUsage` uses `ExecuteSqlAsync` `INSERT ... ON CONFLICT DO UPDATE` or EF Core tracked upsert inside the `user-quota` advisory-locked transaction.
- Whether `BillingService` caches `BillingOverviewDto` briefly or loads fresh on `/billing` navigation (loading fresh on `/billing` is simplest and avoids stale usage counts).
