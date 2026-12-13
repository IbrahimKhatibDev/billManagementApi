# BillsMinimalApi — Backend REST API (Minimal API + .NET 10 + PostgreSQL)

Full CRUD over bills and a spending ledger of purchases, with DTO mapping, EF Core on PostgreSQL, optimistic
concurrency, DataAnnotations validation, JWT bearer authentication with Personal
and shared spaces (and per-user isolation for bank accounts and CSV imports),
Swagger/OpenAPI docs, and Bogus-based seeding.

The backend is lightweight and framework-agnostic. The Blazor Server UI is the
frontend it ships with, but nothing here is written for it: every endpoint is
plain HTTP and JSON, reachable from Swagger, `curl`, or a client of your own.

## Framework choice

### Why ASP.NET Core Minimal API?

- It provides the simplest way to build REST endpoints.
- Works naturally with EF Core.
- Default project template includes Swagger.
- It's a language I've used before and am familiar with.

## Project structure

```
BillsMinimalApi/
├── Auth/
│   ├── ICurrentSpace.cs          the active space, resolved from X-Space-Id
│   ├── ICurrentUser.cs           "who is asking", from the JWT's sub claim
│   ├── JwtOptions.cs             the Jwt config section, with a key-length rule
│   ├── JwtTokenService.cs        issues the bearer tokens
│   └── SpaceResolutionMiddleware.cs  resolves X-Space-Id on space-scoped routes
├── Billing/
│   ├── BillingOptions.cs         Stripe price, redirect origin, and env-var names
│   ├── BillingSetup.cs           DI registration and fail-fast startup validation
│   ├── BillingSyncService.cs     idempotent webhook + checkout subscription sync
│   ├── EntitlementService.cs     Free/Pro limits, usage, member caps, quota locks
│   ├── IBillingGateway.cs        Stripe gateway seam + webhook/session snapshots
│   ├── QuotaResults.cs           consistent 402 ProblemDetails quota responses
│   ├── StripeBillingGateway.cs   Stripe.net Checkout, Portal, and webhook impl
│   └── UnconfiguredBillingGateway.cs  no-op gateway when STRIPE_SECRET_KEY is unset
├── Data/
│   ├── AppDbContext.cs           EF model, UTC converters, audit stamping,
│   │                             space and owner query filters, Identity tables
│   ├── AppDbContextFactory.cs    design-time factory for `dotnet ef`
│   ├── UtcDateTime.cs            the one definition of "what UTC means" here
│   ├── DbSeeder.cs               the demo account, its 25 Bogus bills and purchases
│   ├── DemoPurchases.cs          the demo account's 30 generated purchases
│   └── ExpenseBackfill.cs        the SQL the AddExpenses migration runs
├── Dtos/
│   ├── AuthDtos.cs               register/login requests, the token response
│   ├── BillDto.cs                wire contract + validation attributes
│   ├── ExpenseDateDto.cs         the date-only change an expense a bill recorded allows
│   └── ExpenseDto.cs             the expense and its items
├── Endpoints/
│   ├── AuthEndpoints.cs          /auth/register, /auth/login, GET/PUT /auth/me
│   ├── BalanceEndpoints.cs       /restapi/balances and /restapi/settlements
│   ├── BankAccountEndpoints.cs   the bank accounts route group
│   ├── BillEndPoints.cs          the bills route group (including /export)
│   ├── BillingEndpoints.cs       /restapi/billing/* and /webhooks/stripe
│   ├── ExpenseEndpoints.cs       the expenses route group
│   ├── HealthEndpoints.cs        /health/live, /health/ready
│   ├── ImportEndpoints.cs        reading a bank file, and importing it
│   ├── InviteEndpoints.cs        space invites, preview, and atomic join
│   ├── ReceiptEndpoints.cs       receipt reading endpoint
│   ├── ReceiptPhotoEndpoints.cs  receipt photo upload, fetch, and delete
│   └── SpaceEndpoints.cs         list, create, rename, and leave spaces
├── Importing/
│   ├── CsvTable.cs               bytes to a table: encoding, separator, quotes, lines above
│   ├── ImportValues.cs           money and dates the way Canadian banks write them
│   ├── ImportText.cs             words, store names, keys and fingerprints
│   ├── LayoutGuess.cs            recognising the date, amount and description columns
│   ├── BankRowReader.cs          a table and a layout to rows
│   ├── ImportSorting.cs          New, Already recorded and Left out, and learning
│   ├── ImportReads.cs            what a file is sorted against
│   └── BankImporter.cs           the import transaction
├── Logging/
│   ├── CorrelationId.cs          the per-request id, and the header allowlist
│   └── LoggingSetup.cs           Serilog sinks, levels, request logging, token redaction
├── Mappers/                      DTO ⇄ entity, for bills and expenses
├── Migrations/                   EF Core migrations (PostgreSQL dialect)
├── Models/
│   ├── AppUser.cs                the Identity user (with DisplayName)
│   ├── BankAccount.cs            an account a bank file comes from
│   ├── BankRow.cs                one imported row, and what became of it
│   ├── bill.cs                   the entity
│   ├── BillSeries.cs             a repeating bill's schedule and anchor
│   ├── BillSplit.cs              shared-space participant on a bill
│   ├── Expense.cs                a purchase
│   ├── ExpenseItem.cs            one line of a purchase
│   ├── ExpenseSplit.cs           shared-space participant on an expense
│   ├── ISpaceRecord.cs           contract for space-scoped entities
│   ├── PendingPhotoDeletion.cs   outbox row for pending object-storage deletes
│   ├── ProcessedStripeEvent.cs   idempotency log for handled Stripe webhook events
│   ├── ReceiptPhoto.cs           receipt photo metadata (StorageKey, SizeBytes, UploadedByUserId)
│   ├── ReceiptScanUsage.cs       per-user UTC monthly receipt scan counter
│   ├── Settlement.cs             recorded settle-up transfer in a shared space
│   ├── Space.cs                  Personal or named shared space
│   ├── SpaceInvite.cs            hashed single-use 7-day invite token
│   ├── SpaceMember.cs            user membership in a space
│   ├── UserSubscription.cs       persisted Stripe customer/subscription state
│   └── bill.cs                   the entity
├── Photos/
│   ├── IReceiptPhotoStore.cs     object storage abstraction for receipt photos
│   ├── LocalFileReceiptPhotoStore.cs  atomic local disk photo store
│   ├── PhotoDeletionBackoff.cs   exponential retry backoff (30s to 1h)
│   ├── PhotoDeletionProcessor.cs leased FOR UPDATE SKIP LOCKED outbox drainer
│   ├── PhotoDeletionSignal.cs    wakeup signal for the background deletion worker
│   ├── PhotoDeletionWorker.cs    BackgroundService draining PendingPhotoDeletions
│   ├── PhotoStorageKeys.cs       opaque immutable storage keys + path validation
│   ├── PhotoStorageOptions.cs    PhotoStorage config (Local / R2 / S3)
│   ├── PhotoStorageSetup.cs      DI registration, validation, and S3 client setup
│   └── S3ReceiptPhotoStore.cs    Cloudflare R2 / S3-compatible photo store
├── Queries/
│   ├── BillQueryable.cs          composable IQueryable filters, search, sort
│   ├── BillSummaryBuilder.cs     the report aggregates, computed in Postgres
│   ├── ExpenseQueryable.cs       the month window, search, category, pending
│   ├── ExpenseSummaryBuilder.cs  the Spending page's figures
│   └── PayerNameQueryable.cs     lookup for payer display names
├── RateLimiting/
│   ├── RateLimitOptions.cs       the RateLimiting config section
│   └── RateLimitSetup.cs         the limits and the 429 response
├── Spaces/
│   ├── InviteTokens.cs           CSPRNG token generation + SHA-256 hashing
│   ├── SpaceBalances.cs          space balance queries and response builder
│   └── SplitRules.cs             split validation, payer resolution, and former-member locks
├── Spending/BillSpending.cs      the rule that turns a paid bill into an expense
├── BillsMinimalApi.http          ready-made requests for VS Code / Rider
└── Program.cs                    DI, migrate-on-startup, middleware
```

The request and response shapes for the list and summary endpoints live in
`../BillsMinimalApi.Contracts/`, a small class library with no dependencies that
this project and the Blazor UI both reference. Putting `BillQuery`,
`PagedResult<T>`, `BillSummary` and `ReportRange` there — along with
`ExpenseQuery`, `ExpenseSummary`, `SpendingCategory`, `BalanceDtos`, and the
pure Stage 5b math (`SplitCalculator`, `BalanceCalculator`, `SettlementPlanner`)
— means the client and server share the exact contracts and arithmetic, and the
math is unit tested directly.

## Database

PostgreSQL 16, via `Npgsql.EntityFrameworkCore.PostgreSQL`. Connection string in
`appsettings.json`:

```json
"ConnectionStrings": {
  "DefaultConnection": "Host=localhost;Port=5432;Database=billdb;Username=bills;Password=bills_dev_password"
}
```

That default points at the port `docker-compose.yml` publishes, so `dotnet run`
works against the containerised database with no extra setup. Compose overrides
it for the containerised API via the environment variable:

```
ConnectionStrings__DefaultConnection=Host=db;Port=5432;Database=billdb;Username=bills;Password=bills_dev_password
```

The double underscore is ASP.NET Core's separator for nested configuration keys,
so that variable overrides `ConnectionStrings:DefaultConnection`. The credentials
above are a local-development default and are deliberately committed; use a real
secret store for anything else.

### Migrations run on startup

`Program.cs` calls `db.Database.MigrateAsync()` before seeding, so a fresh
database is created and brought up to date whenever the API boots — one code
path for both `docker compose up` and bare `dotnet run`. There is no separate
migration step to remember and no migration sidecar container.

### Dates are always UTC

Npgsql maps `DateTime` to `timestamp with time zone` and **throws** on
`DateTimeKind.Unspecified` — which is exactly what a bare `"2026-03-15"` in a
JSON body deserialises to. Rather than patching each call site, `DueDate`,
`CreateTime` and `UpdateTime` all go through a value converter in
`AppDbContext`, and the mappers normalise on the way in. Both routes call
`UtcDateTime.Normalize`, so there is one rule rather than two that can drift.

That rule: `Unspecified` is treated as *already* UTC, not converted from local
time. A date-only payload carries no timezone, so `ToUniversalTime()` would shift
it by the host offset and store a different instant on a developer's Mac than in
the (UTC) container. `Local` values — which is what Bogus and any non-Zulu offset
produce — are converted properly.

### `Version` and `CreateTime` are server-owned

`AppDbContext` overrides both `SaveChanges` roots and stamps the audit fields:
`CreateTime` and `Version = 1` on insert, `UpdateTime` on update. Anything a
client sends for those fields is ignored. `Id` is ignored on POST too — see the
PUT/POST notes below.

## Setup

### Prerequisites

- .NET SDK 10.0
- Docker Desktop (for PostgreSQL — or point the connection string at your own)
- `dotnet ef` CLI, only if you are changing the schema: `dotnet tool install --global dotnet-ef`

### 1. Clone the repository

```bash
git clone https://github.com/IbrahimKhatibDev/billManagementApi.git
cd billManagementApi
```

### 2. Start PostgreSQL

```bash
docker compose up -d db
```

### 3. Run the API

```bash
dotnet run --project BillsMinimalApi
```

It restores and builds on the way, migrates the database, seeds it, and opens
<http://localhost:5131/swagger>.

To run the API in Docker instead, use `docker compose up --build` from the repo
root — see the [root README](../README.md).

### Changing the schema

```bash
dotnet ef migrations add <Name> --project BillsMinimalApi --context AppDbContext
```

`AppDbContextFactory` supplies the design-time connection string, so `dotnet ef`
does not need to execute `Program.cs` (which now does startup database work) to
resolve the context. It reads `ConnectionStrings__DefaultConnection` from the
environment and falls back to `Host=localhost`.

To start over from an empty database:

```bash
docker compose down -v && docker compose up -d db
```

`down -v` is what removes the `pgdata` volume. Without it the old schema
survives and the new migration fails against it.

## Authentication

ASP.NET Core Identity for the user store, JWT bearer tokens for the wire. Bills
belong to accounts, and an account only ever sees its own.

### Getting a token

```
POST /auth/register   {"email": "...", "password": "...", "displayName": "..."}   → 200 + token, or 400
POST /auth/login      {"email": "...", "password": "..."}                         → 200 + token, or 401
GET  /auth/me                                                                     → 200 {id, email, displayName, plan}, or 401
PUT  /auth/me         {"displayName": "..."}                                      → 200 {id, email, displayName, plan}, or 400 / 401
```

`displayName` on `/auth/register` is optional (1–60 characters when supplied;
otherwise derived from the local part of the email, or `"User"`). Registration
also creates the user's **Personal** space and membership in the same
transaction. `PUT /auth/me` updates the caller's display name (required, 1–60
characters).

`/auth/register` returns a token rather than a bare 201 — the client's next move
after registering is always to log in, and making it do that round trip twice
buys nothing. Both responses look like:

```json
{
  "token": "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...",
  "expiresAtUtc": "2026-08-18T16:15:07Z",
  "email": "demo@billsapp.dev"
}
```

Send it as `Authorization: Bearer <token>` on everything else. Tokens last 60
minutes (`Jwt:LifetimeMinutes`) and carry the user id in `sub` — the id, not the
email, because that is what `SpaceMember.UserId`, `BankAccount.OwnerId`, and
payer stamps store, and it is the one thing about an account that never changes.

### Guessing at the sign-in endpoint

Login answers "no such account", "wrong password" and "account locked"
identically — same status, same body. Distinguishing them turns the endpoint into
a way to ask whether a given person has an account here.

Saying the same thing is not enough on its own, because taking a different amount
of time to say it leaks the same fact. A real account costs a PBKDF2 hash; a
made-up one costs an index lookup that misses. So the miss branch verifies the
password against a decoy hash it will never match, which puts the two paths
within a few milliseconds of each other:

| Attempt | Time |
|---|---|
| No such account | 34.8 ms |
| Account exists but is locked | 34.8 ms |
| Account exists, wrong password | 38.8 ms |

*(24 samples each over a local socket.)*

The residual 4 ms is not the lookup — that costs nothing measurable. It is the
database write that records the failed attempt, and that write is what makes the
leak self-limiting: after five failures the account is locked for 15 minutes and
joins the 34.8 ms group. With sign-in also capped at ten attempts a minute per
IP, that is not a budget an enumeration attack can work with.

Lockout is per **account**, not per caller, which is the half a rate limiter
cannot do: an attacker with a thousand hosts gets a thousand IP budgets but still
only five guesses per account. Pointed the other way it is a denial of service —
anyone who knows your email can lock you out — so the window is 15 minutes rather
than hours: long enough to make brute force hopeless at twenty guesses an hour,
short enough that being griefed is an annoyance rather than an eviction.

The seeded demo account carries `LockoutEnabled = false`, and that is the whole
of the exemption. Its password is published in the README, so the lockout is
guarding a door with the key taped to it — all it could do is let any visitor
close the demo for fifteen minutes. The flag is per user and `UserManager` reads
it before it looks at the failure count, so every account anyone actually
registers is protected exactly as described above.

> One thing this does **not** close: `/auth/register` still reports "email is
> already taken", because a registration form that cannot tell you why it
> refused you is a bad form. So the fact is obtainable there — just not silently,
> at ten attempts a minute, and only for addresses somebody tries to register.

### Everything is private by default

`Program.cs` sets an authorization **fallback policy** rather than putting
`RequireAuthorization()` on each group:

```csharp
options.FallbackPolicy = new AuthorizationPolicyBuilder()
    .RequireAuthenticatedUser()
    .Build();
```

A fallback policy applies to every endpoint that does not state a policy of its
own, so a route added tomorrow is private until somebody deliberately opens it.
The opposite arrangement — public unless annotated — fails in the direction where
the mistake is silent. `/auth` is the one group carrying `AllowAnonymous`.
(Swagger is middleware rather than a routed endpoint, so the policy does not
reach it either way; it is registered only in Development.)

Identity is registered with `AddIdentityCore` rather than `AddIdentity`, which
would wire up cookie schemes and an external-login story a bearer-token API has
no use for. Its rules: unique email, minimum eight characters, and no required
symbol — a mandatory symbol pushes people towards `Password1!` rather than
towards length, and length is what matters. A rejected registration returns
Identity's own messages as a `ValidationProblemDetails`, because "passwords must
have at least one digit" is more useful than "invalid".

### Scoping is a property of the model

`Bills`, `BillSeries`, `Expenses`, `ReceiptPhotos`, and `Settlements` implement
`ISpaceRecord` and carry a required `SpaceId` foreign key to `Spaces`.
`AppDbContext` scopes every query against them in one line per entity:

```csharp
bill.HasQueryFilter(b => b.SpaceId == _currentSpace.Id);
```

`SpaceResolutionMiddleware` runs immediately after `UseAuthorization()` for
space-scoped routes (`/restapi/BillDtos`, `/restapi/expenses`,
`/restapi/receipts`, `/restapi/receipt-photos`, `/restapi/balances`,
`/restapi/settlements`) and resolves `_currentSpace` from the optional
`X-Space-Id` header:

- **Omitted or blank** — selects the caller's Personal space.
- **Malformed** (non-integer or repeated header) — answers **400**.
- **Non-existent space, or one the caller does not belong to** — answers
  **404** before any endpoint runs, never 403.

Because EF appends the global query filter to *every* query touching those five
tables — paged lists, `CountAsync`, `GroupBy` aggregates, and `FindAsync`/single
lookups — asking for an id from another space answers **404** rather than 403,
because 403 would confirm the row or space exists. When no space is resolved,
`_currentSpace.Id` is `0`, so the filter fails closed and matches nothing. `BillSplits`
and `ExpenseSplits` link to `Bills` and `Expenses` with cascade delete (`UserId`
uses `Restrict` so historical splits stay intact if needed).

`SaveChanges` stamps `SpaceId` from `_currentSpace.Id` on insert alongside
`CreateTime` and `Version`. Unlike `IOwnedRecord.OwnerId`, `SpaceId` is *not*
marked immutable on update so `PUT` endpoints can explicitly move non-repeating
bills and standalone expenses between spaces the caller belongs to.

`BankAccounts` and `BankRows` remain per-user (`IOwnedRecord`), filtered by
`OwnerId == _currentUser.Id` with `OwnerId` stamped on insert and marked
immutable on update.

The leading index column on space-scoped tables is `SpaceId` — `(SpaceId, Paid,
DueDate)` on `Bills`, `(SpaceId, Stopped)` on `BillSeries`, `(SpaceId, Date)` on
`Expenses` — because after the query filter *every* query carries an equality
predicate on it.

### Configuring the signing key

`Jwt:SigningKey` is deliberately empty in `appsettings.json`: a signing key
committed to a public repository is a signing key everybody has. Supply it as
`Jwt__SigningKey`, at least 32 bytes (HMAC-SHA256 needs a key at least as long as
its output; `Program.cs` checks at startup so you get a configuration error
rather than an exception about key sizes at the first sign-in).

In **Development** only, a missing key is replaced by a random one generated at
startup — convenient for `dotnet run`, at the cost of invalidating every issued
token on restart. `docker-compose.yml` therefore pins a fixed development key so
the demo stack survives a `docker compose restart`. That key is in source control
and is public; outside Development a missing key is a startup failure.

### The demo account

`DbSeeder` creates `demo@billsapp.dev` / `Demo12345` if it does not exist and
gives it the 25 generated bills and about 30 generated purchases. The credentials are published on purpose: a
deployed demo nobody can get into is a link, not a demo. It is an ordinary
account with no elevated rights, holding nothing but fake data.

The seeder queries with `IgnoreQueryFilters()` and scopes to the demo user's
Personal space by hand, which is worth knowing if you touch it. Startup is not a
request, so `ICurrentSpace.Id` is 0 and the space filter would match nothing —
leaving "are there any bills?" permanently false and reseeding 25 rows on every
boot.

## Endpoints

Bills live under one base route:

```
/restapi/BillDtos
```

| Method | Route | Success | Failure |
|---|---|---|---|
| `POST` | `/auth/register` | 200 + token | 400, **429** |
| `POST` | `/auth/login` | 200 + token | 401, **429** |
| `GET` | `/auth/me` | 200 | 401 |
| `PUT` | `/auth/me` | 200 | 400, 401 |
| `GET` | `/restapi/spaces` | 200 + spaces | — |
| `POST` | `/restapi/spaces` | 201 + `Location` | 400, **402** |
| `PUT` | `/restapi/spaces/{id}` | 200 | 400, 404, **409** |
| `POST` | `/restapi/spaces/{id}/leave` | 204 | 400, 404, **409** |
| `GET` | `/restapi/spaces/{id}/invites` | 200 + active invites | 400, 404 |
| `POST` | `/restapi/spaces/{id}/invites` | 201 + invite token | 400, **402**, 404 |
| `DELETE` | `/restapi/spaces/{id}/invites/{inviteId}` | 204 | 400, 404 |
| `GET` | `/restapi/invites/{token}` | 200 + preview | 404, **429** |
| `POST` | `/restapi/invites/{token}/join` | 200 + join result | **402**, 404, **429** |
| `GET` | `/restapi/BillDtos` | 200 + one page | 400, 404 |
| `GET` | `/restapi/BillDtos/export` | 200 + all bills in range | 400, **402**, 404 |
| `GET` | `/restapi/BillDtos/summary` | 200 + aggregates | 400, 404 |
| `GET` | `/restapi/BillDtos/{id}` | 200 | 400, 404 |
| `POST` | `/restapi/BillDtos` | 201 + `Location` | 400, 404 |
| `PUT` | `/restapi/BillDtos/{id}` | 200 | 400, **403**, 404, **409** |
| `DELETE` | `/restapi/BillDtos/{id}` | 204 | 400, 404, **409** |
| `PUT` | `/restapi/BillDtos/{id}/repeat` | 200 | 400, 404, **409** |
| `DELETE` | `/restapi/BillDtos/{id}/repeat` | 204 | 400, 404 |
| `GET` | `/restapi/balances` | 200 + balances, suggestions, settlements | 400, 404 |
| `POST` | `/restapi/settlements` | 201 + `SettlementDto` | 400, 404 |
| `DELETE` | `/restapi/settlements/{id}` | 204 | 400, 404, **409** |
| `POST` | `/restapi/receipts/read` | 200 + a reading | 400, **402**, 404, **429** |
| `POST` | `/restapi/expenses/{id}/photos` | 201 + photo ids | 400, **402**, 404, **409**, 503 |
| `GET` | `/restapi/receipt-photos/{id}` | 200 + the image | 400, 404, 503 |
| `DELETE` | `/restapi/receipt-photos/{id}` | 204 | 400, 404 |
| `POST` | `/restapi/bank-accounts` | 201 + `BankAccountDto` | 400, **402**, **409** |
| `GET` | `/restapi/billing` | 200 + `BillingOverviewDto` | 401 |
| `POST` | `/restapi/billing/checkout` | 200 + `{ url }` | 401, **403**, **409**, 503 |
| `POST` | `/restapi/billing/portal` | 200 + `{ url }` | 400, 401, **403**, 503 |
| `POST` | `/restapi/billing/checkout/sync` | 200 + `BillingOverviewDto` | 400, 401, **403**, 404, 503 |
| `POST` | `/webhooks/stripe` | 200 | 400, **413**, 503 |
| `GET` | `/health/live` | 200 | — |
| `GET` | `/health/ready` | 200 | 503, **429** |

Every `/restapi` row also answers **401** without a bearer token — only
`/auth/register`, `/auth/login`, `/webhooks/stripe` (authenticated by
`Stripe-Signature` HMAC verification), and the two `/health` routes are anonymous.
Requests under `/restapi/BillDtos`, `/restapi/expenses`, `/restapi/receipts`,
`/restapi/receipt-photos`, `/restapi/balances`, and `/restapi/settlements` accept
an optional `X-Space-Id` header (defaulting to Personal), answer **400** if the
header is malformed, and answer **404** for a space you do not belong to or an
item in another space, rather than 403. See
[Scoping is a property of the model](#scoping-is-a-property-of-the-model).

Every row except `/health/live` can also answer **429**; `RateLimiting:Auth`
gives `/auth/register`, `/auth/login`, and invite token preview/join
(`/restapi/invites/{token}` and `/restapi/invites/{token}/join`) a far tighter
budget than the rest, and `/health/ready` has a generous one that nothing else
can spend. See [Rate limiting](#rate-limiting).

`BillsMinimalApi.http` has a ready-made request for each of these.

### Health checks

Two probes, because liveness and readiness are different questions and an
orchestrator does different things with the answers:

| Route | Asks | Checks | A failure means |
|---|---|---|---|
| `/health/live` | Is this process working? | nothing | restart the container |
| `/health/ready` | Should traffic come here? | Postgres | pull it from the load balancer, leave it running |

Pointing both at the database is the tempting mistake. If liveness depended on
Postgres, a brief database blip would restart every API instance at once —
turning a recoverable outage into a herd of cold starts hitting a database that
is already unwell. So `/health/live` deliberately runs no checks: answering at
all is the proof.

Both are `AllowAnonymous`, which is load-bearing rather than lax. The fallback
authorization policy closes every endpoint that does not open itself, and
Docker's healthcheck presents no bearer token — so without it the probes answer
401, the `api` container never becomes healthy, and the `blazor` service that
waits on it never starts. `HealthCheckTests` asserts this so the line cannot be
quietly dropped.

The response is JSON with the per-check breakdown, rather than the bare word
`Healthy` the default writer emits:

```json
{
  "status": "Healthy",
  "durationMs": 4.21,
  "checks": [{ "name": "postgres", "status": "Healthy", "durationMs": 4.10, "error": null }]
}
```

`error` is **null outside Development**, and never carries a stack trace
anywhere. The message alone is enough to be worth withholding: a failed Npgsql
connection names the host, the port, the database and the login role, and this
endpoint answers anyone who can reach it. In Development that detail is the
point — it is usually the answer to "why will this not start" — so the line is
drawn at the environment rather than at the field.

Nothing is lost by it. Outside Development the exception is written to the log
at `Warning` instead, correlated by request id and readable only by someone who
can already read the logs, and `status` still names the check that failed —
which is the part a caller is entitled to. `HealthDetailTests` boots a host in
each environment against a check that always fails and asserts both halves.

### Logging

Serilog replaces the default console logger, and the framework's several lines
per request are replaced by one summary line carrying the same facts:

```
[20:54:21 INF] my-trace-0001 HTTP GET /restapi/BillDtos responded 401 in 1.57 ms
```

That is the Development format. Everywhere else the same event is compact JSON
on stdout, one object per line, for a log shipper to pick up:

```json
{"@t":"2026-08-19T02:55:08.03Z","@mt":"HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms","RequestMethod":"GET","RequestPath":"/restapi/BillDtos","StatusCode":401,"Elapsed":2.645,"CorrelationId":"prod-check-1","UserId":"…"}
```

Levels live in `appsettings.json` under `Serilog:MinimumLevel`; sinks live in
`Logging/LoggingSetup.cs`. The `Logging:LogLevel` section is deliberately gone —
with Serilog installed, keeping both means two sets of rules that both apply, and
working out which one silenced a message is a bad afternoon.

**Health probes do not appear above.** Docker polls `/health/ready` every ten
seconds, forever; at `Information` that is 8,640 lines a day saying nothing
happened, burying the ones that mean something and costing real money once logs
are shipped somewhere that charges by volume. `LoggingSetup.GetLevel` drops
`/health` to `Verbose` — available when you lower the level to chase a problem,
invisible otherwise — and promotes anything that threw, or answered 5xx, to
`Error`.

**Invite tokens are redacted from logs.** `LoggingSetup.SanitizeRequestPath` and
`SanitizeRequestPathEnricher` rewrite `/restapi/invites/<token>` (and
`.../join`) to `/restapi/invites/{token}` in both Serilog's request log and
`FromLogContext` application events, so raw single-use invite tokens never land
on stdout or in JSON logs. Space and invite lifecycle logs record numeric IDs
and counts only — never space names, display names, or emails. Similarly,
`BillsMinimalApi.Billing` logs Stripe event IDs, event types, and internal user
IDs only — never emails, Stripe signatures, or raw webhook payloads.

#### Correlation IDs

Every response carries an `X-Correlation-ID` header, and every log line the
request produced carries the same value. That is what makes "it failed at about
four o'clock" answerable: the id the user read off the response pulls the whole
request out of the log, including the stack trace that never left the server.

An inbound `X-Correlation-ID` is honoured so a chain of services shares one id;
otherwise the request falls back to ASP.NET's own trace identifier rather than
minting a second id nothing joins to.

Inbound values are attacker-controlled and land in log output, so they are
accepted only if short (≤ 64 characters) and drawn from letters, digits, `-`,
`_`, `.` and `:`. Anything else is dropped in favour of the trusted fallback.
A bare newline in that header would otherwise let a caller end the current log
line and write one of their own — the classic log-injection trick — and while
the JSON sink escapes it, the plain-text one used in development does not.
`CorrelationIdTests` covers the round trip and the rejections, including the one
easy to get wrong: the ids this app generates contain a colon, so it has to
accept its own output back.

### CORS

`Program.cs` registers an `AllowAll` policy — any origin, header and method.
Nothing in this repo exercises it: the Blazor UI is Blazor **Server**, so its
requests originate server-side and never meet a preflight. It is here for the
browser clients that are not in this repo — a page on another host, a `fetch`
from a notebook, a Swagger UI running somewhere else. `AllowAnyHeader` is what
lets their `Authorization` header through; a policy naming its allowed headers
would have to list that one explicitly. It is a development-time default: narrow
it to known origins before this is exposed anywhere real.

`AllowAnyHeader` governs the *request*, though, and the response has a rule of
its own: a browser hands script only a short safelist of response headers unless
the server names the rest. So the policy also carries
`WithExposedHeaders("Retry-After", "X-Correlation-ID")` — the two headers this
API adds. Without it both are on the wire and visible in DevTools but unreachable
from `fetch`, which is the worst version of the bug: `curl` says it works. That
would leave a browser client unable to read how long to wait after a 429, or to
quote a correlation id into a bug report.

`UseCors` runs before `UseAuthentication`, because a preflight `OPTIONS` carries
no `Authorization` header and would be rejected before it could be answered
otherwise.

### Rate limiting

Four limits, because sign-in, the readiness probe, reading a receipt and everything else are not
the same problem:

| Limit | Applies to | Budget | Shape |
|---|---|---|---|
| `RateLimiting:Auth` | `/auth/login`, `/auth/register`, `GET /restapi/invites/{token}`, `POST /restapi/invites/{token}/join` | 10 / minute | sliding window, 6 segments |
| `RateLimiting:Ready` | `/health/ready` | 60 / minute | fixed window |
| `RateLimiting:Global` | everything else | 300 / minute | fixed window |
| `RateLimiting:ReceiptReads` | `POST /restapi/receipts/read` | 30 / hour **per user** | fixed window |

Ten a minute is generous for a person mistyping a password and hopeless for
anything working through a list. Three hundred is far above what using the app
costs — the bills table issues a handful of requests per page view — and far
below what scripting it does. Sixty is two orders of magnitude above what a
prober asks for — Docker's default healthcheck interval is 30 seconds,
Kubernetes' readiness probe 10 — so no real orchestrator can meet it, while a
script pointed at the endpoint stops being able to open database connections
faster than one a second.

Reading a receipt is the one request here that costs money — a few cents to the
model each time — so it is counted per signed-in user rather than per address,
and by the hour. It is also the one limit that is not a rate-limiter policy. The
limiter middleware runs before authentication, so that a flood is refused before
any token is validated, which means it cannot know who is asking;
`ReceiptReadLimitFilter` is an endpoint filter that runs after authorization and
asks `ReceiptReadLimiter` for a permit under the user's id. The answer over the
limit is the same 429 problem document, and the general limit still applies on
top.

The sign-in limiter slides and the general one does not, which is the whole
difference between the two: a fixed window lets a caller spend a full budget at
11:59:59 and another at 12:00:00, doubling the guesses per minute for free. That
boundary burst is a non-event at 300 requests and exactly the thing being
prevented at 10.

Both are counted **per client IP, per instance**. Per instance means the real
ceiling is the limit times the number of replicas; per IP means
`Connection.RemoteIpAddress`, which is the caller's own address only when nothing
sits in front of the app. Behind a reverse proxy every request arrives from the
same address and one client's budget becomes everybody's, so a real deployment
has to add `UseForwardedHeaders` with the proxy explicitly trusted — reading
`X-Forwarded-For` without that is worse than not reading it, since the header is
caller-supplied and anyone can spend a fresh budget per made-up address.

`UseRateLimiter` sits after `UseCors` and before `UseAuthentication`: after CORS
so a browser can see a 429 as a 429 rather than an opaque network error, before
authentication so a flood is refused without first paying to validate the token
attached to it.

**Neither probe is counted against the global budget**, and that is the property
the whole arrangement is arranged around. A throttled probe reads as a failed
probe, so if the probes shared the general budget then under exactly the traffic
spike a rate limiter exists to survive, Docker would start getting 429s and
restart the container — turning a slow ten minutes into a restart loop. Behind a
proxy it is worse still: every caller shares one partition, so somebody else's
flood would be what takes this instance out of the load balancer.

The two get there differently, because they cost differently:

- **`/health/live`** uses `DisableRateLimiting()`, which skips endpoint policies
  *and* the global limiter. It runs no checks and touches nothing, so there is
  no budget worth counting.
- **`/health/ready`** opens a connection and asks Postgres a question, on an
  endpoint with no token in front of it — so it is bounded, just separately. The
  global limiter returns a no-op partition for anything under `/health`, and the
  route carries `RequireRateLimiting("ready")` on top. Both are needed:
  `RequireRateLimiting` *composes with* the global limiter rather than replacing
  it, so the policy alone would leave the probe still spending the general
  budget.

`HealthEndpoints.IsProbe` is what the global limiter asks, so "what counts as a
probe" has one definition rather than a path prefix written out in two files.

A refusal is a problem document like every other error, with the wait attached:

```
HTTP/1.1 429 Too Many Requests
Retry-After: 60
Content-Type: application/problem+json

{ "title": "Too many requests.", "status": 429, "detail": "…Try again shortly." }
```

That header does not come for free. `SlidingWindowRateLimiter` is the one limiter
in `System.Threading.RateLimiting` that advertises `RETRY_AFTER` in its
`MetadataNames` and then never supplies a value — so the sign-in limiter, whose
429s a real client is far likelier to meet, is precisely the one that would go
out bare. `RateLimitSetup` falls back to the configured window, which overstates
the wait for a sliding window that frees a sixth of its budget at a time; making
a well-behaved client wait too long is the safe direction to be wrong in.

### GET — a page of bills

This used to be `db.Bills.ToListAsync()`: every row, every request, with the
client left to filter, sort and paginate the array it got back. That works until
the table is bigger than a screen and stops working shortly after. The filters
now compose into a single SQL statement, and its `LIMIT` is what bounds the
response.

Every parameter is optional:

| Parameter | Values | Default | Notes |
|---|---|---|---|
| `page` | 1-based | `1` | Past the last page, you get the last page — not an empty one |
| `pageSize` | 1–100 | `10` | Clamped, so asking for the whole table is not an option a client has |
| `search` | any text | — | Case-insensitive substring of the payee **or** the id: `2` finds bills 2 and 12 |
| `status` | `all`, `paid`, `unpaid`, `overdue` | `all` | `overdue` means unpaid and due before today |
| `sort` | `id`, `payee`, `dueDate`, `amount`, `paid` | `id` | Always with `id` as a tiebreak |
| `dir` | `asc`, `desc` | `asc` | |
| `from`, `to` | `yyyy-MM-dd` | — | Inclusive due-date window |

Unrecognised values fall back to the default rather than returning 400. These
arrive on a URL anyone can type anything into, and rejecting
`?dir=descending` helps nobody.

```
GET /restapi/BillDtos?page=2&pageSize=10&status=overdue&sort=amount&dir=desc
```

```json
{
  "items": [ { "id": 3, "payeeName": "Graham Group", "dueDate": "2026-08-17T00:00:00Z", "paymentDue": 50.04, "paid": false, "version": 1 } ],
  "page": 2,
  "pageSize": 10,
  "totalCount": 26,
  "totalPages": 3,
  "firstRowNumber": 11,
  "lastRowNumber": 20,
  "hasPrevious": true,
  "hasNext": true
}
```

`totalCount` is the count of everything matching the filters, not of `items` —
without it a client cannot render "page 3 of 12", and "is there a next page"
degenerates into fetching one more row to find out. The last five fields are
computed from the first four, so they cannot disagree with them.

Two details in `Queries/BillQueryable.cs` are worth knowing:

- **The sort always ends with `id`.** Postgres gives no ordering guarantee
  between rows that tie on the sort key, so sorting by `paid` without a
  tiebreak can show the same bill on two consecutive pages and never show
  another. It is the columns with the *fewest* distinct values that break.
- **`search` uses `ILIKE`,** which no index can serve. That is a deliberate
  trade at this size; a trigram index is the fix if the table ever justifies one.

The `IX_Bills_Paid_DueDate` index, added in the `AddBillPaidDueDateIndex`
migration, backs the status filters and the due-date sort.

### GET — the report summary

```
GET /restapi/BillDtos/summary?from=2026-05-18&to=2026-08-18
```

Both bounds are optional; omitting them reports on every bill on record. The
response carries the headline figures (billed, paid, outstanding, overdue, due
within 30 days, average, median, largest), monthly buckets, a payee breakdown,
five aging buckets, five size bands, and a six-bill "pay these next" shortlist —
all aggregated with EF `GroupBy` so the arithmetic happens in Postgres.

It is one endpoint rather than several because every section describes the same
window: split up, the headline figures and the month table could be computed a
second apart and disagree across midnight or a concurrent write. `asOf` is the
date the server computed against, sent back so the client renders the server's
idea of "today" rather than the browser's.

This endpoint is why the list endpoint could start paging safely. A reports page
built on "fetch everything and add it up" would have quietly started reporting
on the first ten bills instead.

### GET — a bill by ID

```csharp
group.MapGet("/{id:long}", async (long id, AppDbContext db) =>
{
    var bill = await db.Bills.FindAsync(id);
    return bill is null ? Results.NotFound() : Results.Ok(BillMapper.ToDto(bill));
});
```

### POST — create a bill

```csharp
group.MapPost("/", async (BillDto dto, AppDbContext db) =>
{
    // ToNewEntity, not ToEntity: a client-supplied Id must never reach the
    // identity column.
    var entity = BillMapper.ToNewEntity(dto);
    db.Bills.Add(entity);
    await db.SaveChangesAsync();

    return Results.Created($"/restapi/BillDtos/{entity.Id}", BillMapper.ToDto(entity));
});
```

`ToNewEntity` drops `Id` deliberately. PostgreSQL's `GENERATED BY DEFAULT AS
IDENTITY` **accepts** an explicit value and leaves the sequence behind, so a
client posting `{"id": 500}` would succeed and every later insert would
eventually collide on a duplicate key.

Example body — `id`, `version`, and the audit fields are all server-owned, so
you can omit them:

```json
{
  "payeeName": "Rogers",
  "dueDate": "2026-01-15",
  "paymentDue": 120.50,
  "paid": false
}
```

Requests are validated (`AddValidation()` in `Program.cs` makes the
`[Required]`/`[Range]` attributes on `BillDto` real): an empty `payeeName` or a
`paymentDue` of zero or less returns **400** with a `ValidationProblemDetails`
body and persists nothing. In a shared space, `isCardPayment: true` is refused
with **400** (`SpaceMessages.NoCardPaymentInShared`), `splitUserIds` defaults to
all current space members when omitted (`null`), and `paidByUserId` is writable
for paid bills (must be a current member; defaults to the authenticated user).
Personal spaces reject non-empty `splitUserIds` and foreign payers with **400**.

### PUT — update a bill, with optimistic concurrency

```csharp
group.MapPut("/{id:long}", async (long id, BillDto dto, AppDbContext db) =>
{
    if (id != dto.Id)
        return Results.BadRequest("ID mismatch");

    var existing = await db.Bills.FindAsync(id);
    if (existing is null)
        return Results.NotFound();

    BillMapper.ApplyEditableFields(dto, existing);

    db.Entry(existing).Property(b => b.Version).OriginalValue = dto.Version;
    existing.Version = dto.Version + 1;

    try
    {
        await db.SaveChangesAsync();
    }
    catch (DbUpdateConcurrencyException)
    {
        return Results.Conflict("The data has changed since your last read.");
    }

    return Results.Ok(BillMapper.ToDto(existing));
});
```

`Version` is the concurrency token. EF builds the `UPDATE`'s `WHERE` clause from
the **original** value of that token, and `FindAsync` loaded it microseconds
ago — so assigning `existing.Version` alone can never conflict. Overwriting
`OriginalValue` with what the *client* believed the version to be is what makes
the check real.

So: send back the `version` you read. If someone else has written since, the
`UPDATE` matches no rows and you get **409 Conflict** — reload and retry. Send a
current `version` and you get 200 with `version` incremented.

**Moving a bill between spaces.** `PUT` also accepts an optional `targetSpaceId`.
When it differs from the active `X-Space-Id`:

- The bill must not belong to a repeating series (`400` `SpaceMessages.CannotMoveRepeating`).
- The caller must belong to the target space (`404` otherwise).
- A paid bill locked by a former member cannot be moved (`409` `SpaceMessages.LockedByFormerMember`).
- A credit card payment bill (`isCardPayment`) cannot move into a shared space (`400` `SpaceMessages.NoCardPaymentInShared`).
- A bill that was already paid in a shared space can only be moved out by the user who paid it (`403` `SpaceMessages.OnlyPayerCanMoveOut`).
- Moving into Personal clears `BillSplits`; moving into a shared space assigns all current target members by default (or validates explicit `splitUserIds`).
- If the bill has a bill-recorded expense, `BillSpending.ReconcileAsync` keeps its `SpaceId`, payer, and `ExpenseSplits` aligned in the same `SaveChanges`.

**Shared splits and departed-member financial lock.** On shared-space `PUT`
(without moving spaces), `splitUserIds: null` preserves the existing split,
`paidByUserId` is editable when paid (must be a current member), and reads
include `splitUserIds`, `paidByUserId`, `paidByName`, and
`isLockedByFormerMember`. Once a paid bill in a shared space involves someone who
has left (either as payer or in `BillSplits`), `isLockedByFormerMember` is
`true`: changing the amount, payer, or split, unpaying, moving spaces, or
deleting returns **409** (`SpaceMessages.LockedByFormerMember`), while
non-financial edits (payee, due date, category, card flag) remain allowed.

### DELETE — remove a bill

```csharp
group.MapDelete("/{id:long}", async (long id, AppDbContext db) =>
{
    var existing = await db.Bills.FindAsync(id);
    if (existing is null) return Results.NotFound();

    db.Bills.Remove(existing);
    await db.SaveChangesAsync();

    return Results.NoContent();
});
```

### Expenses

The spending ledger lives under a second route, with the same conventions as the
bills: a bearer token is required, every query is scoped to the active space
(`X-Space-Id`) by the same global query filter, and an expense in a space you
do not belong to is **404**, never 403. Reads return `paidByUserId`,
`paidByName`, `splitUserIds`, `isLockedByFormerMember`, and `photoIds`
(`paidByName`, `isLockedByFormerMember`, and `photoIds` are server-owned and
ignored on input; `paidByUserId` and `splitUserIds` are writable in shared
spaces).

```
/restapi/expenses
```

| Method | Route | What it does |
|---|---|---|
| `GET` | `/restapi/expenses` | The expenses for a month, newest first, items included — or, with `search`, a search across every month |
| `GET` | `/restapi/expenses/summary` | The month's total and purchase count, its per-category totals, and what is pending across every month |
| `GET` | `/restapi/expenses/{id}` | One expense with its items |
| `POST` | `/restapi/expenses` | Create an expense; answers 201 with a `Location` |
| `PUT` | `/restapi/expenses/{id}` | Replace the editable fields and the whole item list (and optionally move a standalone expense via `targetSpaceId`); 403 if moving someone else's paid item out of a shared space, 404 for unknown target space, 409 on a stale `version`, bill-recorded expense, or former-member financial lock |
| `PUT` | `/restapi/expenses/{id}/date` | Change only the date: `{ "date": "2026-10-15", "version": 3 }`; 409 on a stale `version`. The one write an expense recorded by a bill allows |
| `DELETE` | `/restapi/expenses/{id}` | Delete an expense and its items; 204, or 409 if bill-recorded or locked by a former member |
| `POST` | `/restapi/expenses/paid` | Mark a set of expenses paid in one call: `{ "ids": [1, 2, 3] }` answers `{ "marked": 2, "skipped": 1 }` |

**The list.** `month` is `yyyy-MM` and defaults to the current UTC month. With
`search`, the month is ignored: the match is a case-insensitive substring of the
store **or any item name**, it spans every month, and it returns the newest 200.
`category` (a member name such as `Groceries`) and `pending=true` filter in both
modes. As on the bills list, a value that is not recognised falls back to the
default rather than returning 400. The body is the page and the real size of the
match, so a client can say "showing the newest 200 of 534":

```json
{ "items": [ { "id": 41, "merchant": "Corner Grocery", "date": "2026-11-28T00:00:00Z", "total": 64.18, "category": 1, "paid": true, "billId": null, "items": [ { "name": "Whole milk", "amount": 3.49 } ], "version": 1 } ],
  "totalCount": 1 }
```

**The summary** is `spent`, `count`, per-category `categories` (unranked — the
client ranks them), and `pendingTotal` / `pendingCount`. The pending figures
ignore `month` on purpose: what is still owed on cards does not reset on the 1st.
Month windows are UTC calendar months.

**Marking paid.** `/paid` takes at most 1000 ids and answers 400 beyond that.
`skipped` counts ids that were already paid and ids that are not yours, and does
not say which, because a count of "not found" would confirm that other people's
ids exist. Each marked expense has its `version` incremented, so a form left open
on one gets the 409 instead of writing the old status back. It is one call rather
than a `PUT` per row because a `PUT` has to carry every item.

**Refunds.** A total may be negative — money back — but never zero: the API
answers 400 with "The total can't be zero." A refund counts against the month's
spending and its category, and lowers the pending figure when it is pending.

**Moving a standalone expense.** Passing `targetSpaceId` on `PUT /restapi/expenses/{id}`
moves a standalone expense (`billId == null`) and atomically updates `SpaceId` on
all of its `ReceiptPhotos` in one transaction without touching or copying stored
objects (whose `StorageKey` is opaque and space-independent). A
bill-recorded expense returns **409** (move the bill instead), an expense locked
by a former member returns **409** (`SpaceMessages.LockedByFormerMember`), a
target space the caller does not belong to returns **404**, and moving someone
else's paid expense out of a shared space returns **403**
(`SpaceMessages.OnlyPayerCanMoveOut`). Moving into Personal clears
`ExpenseSplits`; moving into a shared space resets to all current target members
unless `splitUserIds` is provided. On in-space shared `PUT`, changing `total`,
`paidByUserId`, or `splitUserIds` when `isLockedByFormerMember` is true returns
**409** (`SpaceMessages.LockedByFormerMember`), while non-financial edits
(merchant, date, category, paid flag, items when total matches) remain allowed.

**Validation** is the same 400 problem document as for bills: `merchant` is
required and at most 255 characters, `date` is required, `total` must not be
zero, `category` must be a defined category, and there are at most 200 items,
each with a required `name` of at most 255 characters. An item's `amount` may be
negative, for a coupon or a discount line.

#### Receipts

A receipt becomes an ordinary purchase, in two steps that do not depend on each
other: **read** the photos, then — once the expense has been saved the usual
way — **store** them on it.

| Method | Route | What it does |
|---|---|---|
| `POST` | `/restapi/receipts/read` | Multipart, field `photos`, 1–4 images. Asks the model to read them as one receipt. Stores nothing. 200 with a reading |
| `POST` | `/restapi/expenses/{id}/photos` | Multipart, field `photos`, 1–4 images. Normalizes (`<= 1600px` upright JPEG q=80) and stores them in object storage; 201 with all of the expense's photo ids (or 503 if storage is unavailable) |
| `GET` | `/restapi/receipt-photos/{id}` | Streams the image with its content type, `Cache-Control: private, no-cache`, and `X-Content-Type-Options: nosniff` (404 if missing, 503 on storage error) |
| `DELETE` | `/restapi/receipt-photos/{id}` | Deletes the row (firing the outbox trigger for async object cleanup); 204 |

Both upload routes apply the same rules and answer 400 with a sentence saying
which one failed: 1–4 files, each `image/jpeg`, `image/png` or `image/webp`, none
empty, none over 5 MB. An expense holds at most 4 photos in all. Photos go on
purchases: an expense a bill recorded answers **409**. Somebody else's expense or
photo is **404**. Every expense the API returns carries `photoIds`; it is
read-only, and ignored on `POST` and `PUT`.

**The reading** is always a 200 once the photos pass those rules — a receipt
that could not be read is an answer, not an error:

```json
{ "readable": true, "merchant": "Corner Grocery", "date": "2026-12-03T00:00:00Z", "total": 47.49,
  "category": 1, "items": [ { "name": "Whole milk", "amount": 3.49 }, { "name": "Coupon", "amount": -1.00 } ],
  "note": null,
  "possibleDuplicates": [ { "id": 41, "merchant": "Corner Grocery", "date": "2026-12-03T00:00:00Z", "total": 47.49 } ] }
```

`readable` is false when the model could not be used, or read no store, no total
and no items; `note` then says why ("Couldn't read this receipt.", "Receipt
reading isn't set up on this server."). `merchant` is trimmed to 255 characters,
`date` is UTC midnight — and when the receipt's numbers could be day/month or month/day (Canadian receipts use both), the model says so and the server takes the reading on or before today that is nearest to it, and when both readings are possible it says so in `note` ('The date could also be 2 Jan 2026 — check it.'), `total` and every item's `amount` are rounded to cents and always carry two decimal places, `total` is null below 0.01,
`category` is `Other` when it was not one of the thirteen, and `items` are capped
at 200 with unnamed lines dropped and discounts negative.
`possibleDuplicates` is up to three of your expenses with the same total dated
within three days either side, newest first, and is empty unless both a date and
a total were read. It is a warning for the client to show; nothing is refused.

**The model** sits behind `IReceiptReader`. By default, `TwoTierReceiptReader`
normalizes uploaded images server-side with `ReceiptImageNormalizer`
(`SkiaSharp` EXIF orientation fix, longest edge capped at 1,600px, baseline JPEG
quality 80, passing small upright JPEGs under 250 KB through untouched) and
calls `GeminiReceiptReader` with `gemini-2.5-flash-lite` under a 25-second
primary deadline and 60-second total deadline. `GeminiReceiptRequest` posts to
Gemini's REST `generateContent` endpoint with thinking disabled
(`thinkingBudget: 0`), `systemInstruction` separated for implicit prompt caching,
and a JSON Schema (`responseJsonSchema`) constraining `category` to the
thirteen names. When `ReceiptReadQuality.ShouldEscalate` sees an incomplete or
failed read (without penalizing Canadian receipts whose total includes tax/tip
above the item sum), `TwoTierReceiptReader` escalates once to
`gemini-2.5-flash` (unless `Receipts:GeminiFallbackModel` is blank or matches
`GeminiModel`). Setting `Receipts:Provider = "Claude"` switches to
`ClaudeReceiptReader` — wrapped in `TwoTierReceiptReader` with `fallback = null`
so it receives the same image normalization — sending one Messages request
through Anthropic's C# SDK at low effort with a 60-second deadline. A refusal, a
timeout, an API error and a missing key for the active provider all come back as
`readable: false`. `ReceiptReadings.FromRaw`, in `BillsMinimalApi.Contracts`, is
what turns the model's answer into the reading above, and it is unit tested
there. The log line for a read has the photo count, the model, whether it
escalated, the input token count (with cached token count), the output token
count, the duration and readable or not — never anything the receipt said.

**Configuration.**

| Setting | Where | Default |
|---|---|---|
| `Receipts:Provider` | `appsettings.json` | `Gemini` (`Gemini` or `Claude`) |
| `GEMINI_API_KEY` | the environment only — never `appsettings.json` | none: when `Gemini` is active, reading answers "isn't set up" |
| `Receipts:GeminiModel` | `appsettings.json` | `gemini-2.5-flash-lite` |
| `Receipts:GeminiFallbackModel` | `appsettings.json` | `gemini-2.5-flash` (blank or equal to `GeminiModel` disables escalation) |
| `ANTHROPIC_API_KEY` | the environment only — never `appsettings.json` | none: when `Claude` is active, reading answers "isn't set up" |
| `Receipts:Model` | `appsettings.json` | `claude-sonnet-5-5` (used when `Provider` is `Claude`) |
| `RateLimiting:ReceiptReads` | `appsettings.json` | 30 per 3600 seconds, per user |

`docker-compose.yml` passes both `GEMINI_API_KEY` and `ANTHROPIC_API_KEY` through from your shell.

**Photo storage configuration.**

| Setting | Where | Default |
|---|---|---|
| `PhotoStorage:Provider` | `appsettings.json` / `PhotoStorage__Provider` | `Local` (`Local`, `R2`, or `S3`) |
| `PhotoStorage:LocalPath` | `appsettings.json` | `data/receipt-photos` (backed by the `photo_data` volume at `/app/data/receipt-photos` in `docker-compose.yml`) |
| `PhotoStorage:Endpoint` | `appsettings.json` / `PhotoStorage__Endpoint` | empty (required for `R2`/`S3`; HTTPS required outside Development) |
| `PhotoStorage:Bucket` | `appsettings.json` / `PhotoStorage__Bucket` | empty (required for `R2`/`S3`) |
| `PhotoStorage:Region` | `appsettings.json` | `auto` |
| `PhotoStorage:ForcePathStyle` | `appsettings.json` | `true` |
| `R2_ACCESS_KEY_ID` | the environment only — never `appsettings.json` | none (required when `Provider` is `R2` or `S3`) |
| `R2_SECRET_ACCESS_KEY` | the environment only — never `appsettings.json` | none (required when `Provider` is `R2` or `S3`) |

`docker-compose.yml` passes `PhotoStorage__Provider` (defaulting to `Local`),
`PhotoStorage__Endpoint`, `PhotoStorage__Bucket`, `R2_ACCESS_KEY_ID`, and
`R2_SECRET_ACCESS_KEY` through from your shell and mounts `photo_data` at
`/app/data/receipt-photos`.

**Storage.** `ReceiptPhotos` holds metadata only — an opaque immutable
`StorageKey` (`receipt-photos/{uuid}`), `SizeBytes` (`> 0`), `ContentType`, a
position from 1 to 4 unique within the expense, and its `SpaceId` — rather than
`bytea` image bytes in Postgres. On upload, images are normalized server-side
(`ReceiptImageNormalizer`: EXIF orientation fix, longest edge `<= 1600px` as
baseline JPEG q=80, passing small upright JPEGs under 250 KB through) and
written to `IReceiptPhotoStore` (`LocalFileReceiptPhotoStore` by default, or
`S3ReceiptPhotoStore` for Cloudflare R2 / S3-compatible buckets) outside any
database transaction; mid-batch or `SaveChangesAsync` failures clean up already
uploaded objects (or enqueue them in `PendingPhotoDeletions` if immediate
delete fails). Reads stream directly from storage with `Cache-Control: private,
no-cache` and `X-Content-Type-Options: nosniff`, answering **404** if the object
is missing and **503** if storage fails. Deleting a `ReceiptPhotos` row — via
`DELETE /restapi/receipt-photos/{id}` or by cascade from deleting an expense or
space — fires a Postgres `AFTER DELETE` trigger
(`trg_receipt_photos_enqueue_deletion`) that inserts into
`PendingPhotoDeletions`; `PhotoDeletionWorker` (woken immediately by
`PhotoDeletionSignal` or every 30s) drains due rows through
`PhotoDeletionProcessor` using `FOR UPDATE SKIP LOCKED` 5-minute leases and
exponential backoff (`PhotoDeletionBackoff`: 30s up to 1h).

#### Categories

`SpendingCategory` is a fixed list: Groceries, Dining, GasTransport, Shopping,
Household, Health, Entertainment, Travel, Housing, Utilities, Subscriptions,
Insurance and Other. A bill carries one as well as an expense. On the wire it is
the enum's number, like every other enum here; in the database it is stored **by
name**, so reordering or extending the list never re-files a stored row. `Other`
is `0`, so anything that leaves the category out lands there.

#### How a bill becomes spending

A bill has an expense exactly when it is paid and is **not** ticked as a credit
card payment (`isCardPayment`) — a card payment settles purchases that are
already in the ledger, so counting it too would count that money twice. Every
`POST` and `PUT` on a bill reconciles against that rule, and the bill and its
expense commit in one `SaveChanges`:

| Change to the bill | Effect on the expense |
|---|---|
| Created paid, marked paid, or a card tick removed from a paid bill | One is added, dated today, with the bill's payee, amount and category, and `billId` set |
| Payee, amount or category edited on a paid bill | The existing one follows; its date is left alone |
| Marked unpaid, or a card tick added to a paid bill | It is removed |
| The bill is deleted | It is removed by the foreign-key cascade |
| Charged to a card (`chargedToCard`) | The expense is Pending (`paid: false`) until it is marked paid with `POST /restapi/expenses/paid`; turning the flag off makes it Paid, turning it on makes it Pending again, and other edits leave it alone |

The decision is a pure function (`Spending/BillSpending.cs`), unit tested without
a database. Bulk "mark paid" from the Bills page is a series of `PUT`s, so it
goes through the same rule.

An expense a bill recorded is read-only here, except for its date. `PUT` or
`DELETE` on one answers **409** — "This was recorded by paying a bill — change
the bill instead." — and a `billId` sent in a request body is ignored. The date
is the exception because it is the one thing the bill cannot know: it defaults to
the day the bill was marked paid, and paying late can put it in the wrong month.
`PUT /restapi/expenses/{id}/date` changes it (any expense, purchase or
bill-made), using the same `version` check as the full `PUT`, and later edits to
the bill leave the chosen date alone.

#### Repeating bills

A bill can belong to a **series**, which makes the bill after it. Every bill read
carries a `repeat` object, or `null` when the bill is in no series or its series
has stopped:

| Field | Meaning |
|---|---|
| `unit` | `0` for weeks, `1` for months. A year is 12 months |
| `every` | 1 to 4 when the unit is weeks, 1 to 12 when it is months |
| `paysItself` | The bank pays it, so the app marks each bill paid on its due date |
| `paidByUserId` | In shared spaces, which member is recorded as payer when autopay marks a bill paid; null in Personal or when `paysItself` is false |
| `paidByName` | Display name of `paidByUserId`. Read-only |
| `nextDueDate` | The date of the next bill the series will make. Read-only |
| `version` | The series' version, which `PUT /{id}/repeat` checks. Read-only |

A bill also carries `chargedToCard`. It cannot be set together with
`isCardPayment`: a card payment settles purchases that are already in the ledger,
so both `POST` and `PUT` answer **400** if a request ticks the two.

**`POST /restapi/BillDtos` with `repeat`** creates the bill and starts a series
from it in one write. Only `unit`, `every`, `paysItself`, and (when `paysItself`
is true) `paidByUserId` are read; the other three (`paidByName`, `nextDueDate`,
and `version`) are ignored.

**`PUT /restapi/BillDtos/{id}/repeat`** takes a `RepeatRequest` — `unit`, `every`,
`paysItself`, optional `paidByUserId`, and `version` — and answers the bill. What it does depends on the
bill:

- A bill in no series, or in one that has stopped, starts a new series from
  itself. `version` is not read.
- A bill in a running series changes that series. `version` must be the series'
  version from the read, or the answer is **409**. The new schedule and
  `paysItself` apply from the next bill made; a bill that exists keeps its date.
  A series that moves from weeks to months takes the day of month it had reached;
  otherwise it keeps the day it had. A series anchored on the 31st falls on the
  last day of a shorter month and on the 31st again after it.

**`DELETE /restapi/BillDtos/{id}/repeat`** stops the series. Its unpaid bills due
after today are removed; paid and late ones stay, and an unpaid bill has no
expense, so the ledger does not change. Stopping a bill that does not repeat is
not an error: it answers **204** and does nothing.

**Catch-up.** There is no background job. An endpoint filter runs before every
`GET` under `/restapi/BillDtos`, `/restapi/expenses`, and `/restapi/balances`, so the Bills page, the
dashboard, Spending and Reports all see repeating bills up to date. Most reads
find nothing to do, and one query is all they cost. When there is work, it runs in
one transaction, behind `pg_advisory_xact_lock` keyed on the space
(`space:{spaceId}`), so a space's simultaneous dashboard reads make each bill
once: the first does the work and the rest wait, then find nothing left. For each
series whose last date has come, or that pays itself and whose `autoPaidThrough` is
before today, it makes a bill for every date up to today and for the first date
after it, copying the latest bill's payee, amount, category, card flags, and
shared-space `BillSplits` — so a rent increase or split change is one edit to
the latest bill. A bill you moved onto a date already
stands for it, and a unique index on the series and the due date refuses two. A
series left with no bill has nothing to copy and ends.

If catch-up fails, the transaction rolls back and the read is answered without
it; the next read tries again. The log line is fixed text plus the exception. It
carries no payee, amount or series id.

**Autopay.** In a series that `paysItself`, an unpaid bill is marked paid by the
first catch-up on or after its due date, stamped with the series' `PaidByUserId`
(falling back to the latest bill's payer or space creator if unset), and its
expense is dated that **due date**, not the day the app was opened. A bill made for a date that has already
come is paid when it is made. `autoPaidThrough` on the series is the last day
autopay has covered, which is what keeps a bill you mark unpaid unpaid. A series
starts with it at yesterday, so a bill that is already late when the series
starts stays for you to tick off; turning Pays itself on later does the same.

**Moving the latest bill.** A `PUT` that changes the due date of the series'
latest bill moves the series: the next bill is made one step after the new date,
on its day of the month. A date more than a year back is refused as below.
Moving any other bill moves only that bill, and a date the series already has a
bill on answers **409** with the date message below.

**The one-year limit.** A series never reaches back more than a year. Starting
one from a bill due before `today.AddYears(-1)`, or moving its latest bill there,
answers **400**; otherwise a typo of a year could make hundreds of bills.

**Too far ahead.** A series whose next date would fall after 31 December 9999
cannot be stored: `POST` with `repeat`, `PUT /{id}/repeat` and a `PUT` that moves
a series' latest bill answer **400** with the `TooFarAhead` message, before
anything is saved. `nextDueDate` is worked out from the series' last date under
its schedule, so a change to a running series is checked against the new one.

**Invalid schedules** are refused in code as well as by validation:
`RepeatSchedule.DatesToCreate` throws `InvalidOperationException` for one, since
an `every` of 0 or less would never move the date forward.

The refusals are plain strings in `BillMessages`, in `BillsMinimalApi.Contracts`,
so the web app can tell a date clash from a stale version, which are both **409**:

| Constant | Status | Text |
|---|---|---|
| `Changed` | 409 | The data has changed since your last read. |
| `InvalidSchedule` | 400 | Choose how often it repeats: every 1 to 4 weeks, or every 1 to 12 months. |
| `TooOld` | 400 | A repeating bill can't go back more than a year. |
| `BothCardFlags` | 400 | A credit card payment can't also be charged to a card. |
| `TooFarAhead` | 400 | A repeating bill can't be due that far ahead. |
| `DateTaken` | 409 | This series already has a bill on that date. |

"Today" is the UTC date, as everywhere else here, until the Hosting project sets
a time zone.

#### Bank accounts and imports

`BankAccounts` and `BankRows` remain per-user (`OwnerId`), not per-space, and
newly imported (`Add`) expenses always land in the caller's Personal space.
Reading and importing still recognise matching bills and caller-paid expenses
across every shared space the caller belongs to.

| Method | Route | What it does |
|---|---|---|
| `GET` | `/restapi/bank-accounts` | Your accounts by name: `id`, `name`, `kind` (0 chequing, 1 credit card), `hasLayout`, `version` |
| `POST` | `/restapi/bank-accounts` | Add one; 400 for a name outside 1–60 characters or an unknown kind, **402** (`bank_account_limit`) above Free cap (1), 409 for a name you already use (ignoring case) |
| `PUT` | `/restapi/bank-accounts/{id}` | Rename it and set its kind; 409 on a stale `version` or a name you already use |
| `DELETE` | `/restapi/bank-accounts/{id}` | Delete it and its imported rows. The expenses it added and the bills it paid stay; 204 |
| `POST` | `/restapi/imports/read` | Read a file and sort its rows. Stores nothing; 404 for an account that isn't yours |
| `POST` | `/restapi/imports` | Import a previewed file in one transaction; 404 for an account that isn't yours |

**Reading** takes `multipart/form-data` with `file`, `accountId` and,
optionally, `layout` (an `ImportLayout` as JSON). It brings repeating bills up to
date across all spaces the caller belongs to first, as a GET of bills would. The file may be UTF-8 or Windows-1252, with
commas, semicolons or tabs, and lines above the table. Dates may be numeric in
any order, year first, or with month names; money may carry `$`, thousands
separators, parentheses or a trailing minus. The columns are recognised from
their values and headers. A layout the account has saved is reused when the
header matches, and otherwise the answer has `needsConfirming: true` with
`columns` and a five-row `sample` to confirm. Inside the import money out is
positive and money in negative, as an expense total is.

**Sorting.** Each row is checked in this order, and the first rule that fits
decides (queries across `Bills`, `Expenses` and `BankRows` explicitly bypass the
single-space query filter and scope to the caller's spaces):

1. Already imported — the same date, amount, description and occurrence is
   stored for this account. It is counted, not listed.
2. Money in — left out on chequing; on a card, a payment onto the card is left
   out, and anything else is a refund, which may still join a refund you have
   recorded (rule 4).
3. Pays an unpaid bill of the same amount due within 7 days either way across
   any space the caller belongs to (matches in shared spaces carry `spaceName`
   and include the space name in `reason`).
4. Matches an unjoined expense paid by the caller across any member space, of
   the same total dated from 4 days before to 1 day after, that no bank row has
   added or joined, and whose bill, if a bill made it, no bank row has paid
   (shared-space matches carry `spaceName` and include it in `reason`).
5. Chequing money out whose words make it a transfer, a card payment or a cash
   withdrawal is left out. "BILL PAYMENT" stays spending.
6. Otherwise new, with a store name cleaned from the description and a category
   learned from the newest import of that store (while the expense still lives
   in a space the caller belongs to), or from your newest Personal or
   caller-paid shared expense of that store, or Other.

**Importing** posts the account, the confirmed layout and every row with its
decision: `Add`, `Join`, `PayBill` or `Skip`. It runs in one transaction under a
per-user advisory lock (`pg_advisory_xact_lock` on `ownerId`), so two imports of
one file at once save it once. The second answers 200 with everything already
imported. Each row is stored with a SHA-256 fingerprint, unique per account, so
no row is imported twice, a skipped one included. `Add` creates the expense in
the caller's Personal space. `Join` and `PayBill` verify membership in the
matched item's space (and `PaidByUserId == ownerId` for `Join`), stamping the
caller as payer when paying a bill. Joining from a card turns a paid expense
pending, or charges the bill that made it to a card. A bill paid from a card is
charged to it, unless it is a credit card payment. Paying a bill goes through
the bill's own rules, so its spending is recorded once, dated the bank row's
date, and none for a credit card payment. An expense or bill that changed since
the read, that is not in one of your spaces, or whose amount differs from the
row's, is 409 and nothing is saved.
The answer is `{ "added": 3, "joined": 2, "billsPaid": 1, "skipped": 2, "alreadyImported": 0 }`.

| Message | When |
|---|---|
| That file is too large. Export a shorter date range. | Over 1 MB or over 5,000 rows (400) |
| Couldn't find dates and amounts in this file. Is it your bank's CSV export? | Empty, not text, no date and amount columns, an unreadable `layout`, or a request that isn't a form (400) |
| Something changed while you were checking. Read the file again. | A stale or claimed match (409) |
| You already have an account with that name. | Adding or renaming an account (409) |
| Give the account a name of 1 to 60 characters. | Adding or renaming an account (400) |
| Choose Chequing or Credit card. | Adding or renaming an account (400) |
| Some rows can't be imported as sent. Read the file again. | A row, or a layout too big to save, that the preview would never send (400) |

Logs hold counts and milliseconds only, never a description, store name, payee,
amount or file name.

#### Spaces and invites

| Method | Route | What it does |
|---|---|---|
| `GET` | `/restapi/spaces` | List the spaces you belong to (Personal first, then shared by name), with members and `version` |
| `POST` | `/restapi/spaces` | Create a named shared space (`{"name": "..."}`, 1–60 chars); `201` with `SpaceDto`, or **402** (`shared_space_limit`) above plan cap |
| `PUT` | `/restapi/spaces/{id}` | Rename a shared space (`{"name": "...", "version": n}`); `400` on Personal or bad name, `404` for non-member, `409` on stale `version` |
| `POST` | `/restapi/spaces/{id}/leave` | Leave a shared space (`204`, `400` on Personal, `404` for non-member, `409` if balance ≠ `$0.00` or last member); see guards below |
| `GET` | `/restapi/spaces/{id}/invites` | List active (unused, uncancelled, unexpired) invites for a shared space; never returns raw tokens |
| `POST` | `/restapi/spaces/{id}/invites` | Create a single-use 7-day invite link (`201` with raw `token` once); capped at 20 active invites (`400`) and space member cap (**402** `space_member_limit`) |
| `DELETE` | `/restapi/spaces/{id}/invites/{inviteId}` | Cancel an invite (`204`, idempotent) |
| `GET` | `/restapi/invites/{token}` | Preview an invite (`spaceId`, `spaceName`, `memberCount`, `alreadyMember`); `404` if invalid, used, cancelled or expired |
| `POST` | `/restapi/invites/{token}/join` | Accept an invite (`spaceId`, `spaceName`, `alreadyMember`); idempotent `200` if already a member, **402** (`space_member_limit` or `shared_space_limit`, leaving invite unused), `404` if invalid/used/cancelled/expired |

- **Leave-space guards & departure cleanup.** `POST /restapi/spaces/{id}/leave`
  acquires `pg_advisory_xact_lock(hashtext('space:{id}'))` (shared with
  `POST /restapi/invites/{token}/join`, `POST /restapi/settlements`,
  `DELETE /restapi/settlements/{id}`, shared-space bill and expense writes,
  repeating catch-up, and bank imports touching shared spaces) so concurrent
  leaves, joins, settlements, and shared financial writes serialize per space.
  When the caller is the last member, it
  returns **409** with `LeaveSpaceConflict` (`billCount`, `expenseCount`,
  `message`) unless `{"confirmDelete": true}` is sent, which deletes the space
  and cascades to its bills, series, expenses, photos, settlements, and invites.
  When other members remain, the caller's net balance must be `$0.00` —
  otherwise it returns **409** (`SpaceMessages.SettleBeforeLeaving`). On a
  valid departure, the leaver is stripped from all unpaid `BillSplits` (any
  unpaid bill left with zero participants is reassigned to all remaining
  members) and any active repeating `BillSeries` they paid has `PaysItself`
  turned off and `PaidByUserId` cleared.
- **Hashed single-use invite tokens.** `InviteTokens.Generate()` creates a
  256-bit CSPRNG URL-safe token; only its SHA-256 hex digest (`TokenHash`) is
  stored in `SpaceInvites`. `POST /restapi/invites/{token}/join` acquires the
  same per-space advisory lock and consumes the invite atomically with a
  conditional `ExecuteUpdateAsync` (`UsedAt == null && CancelledAt == null &&
  ExpiresAt > now`). Invite preview and join are both covered by
  `RateLimiting:Auth` (10 requests/minute per IP).

#### Splits, balances, and settlements

| Method | Route | What it does |
|---|---|---|
| `GET` | `/restapi/balances` | Net balance per member, greedy fewest-payments suggestions, and settlement history newest first (`400` in Personal) |
| `POST` | `/restapi/settlements` | Record a settle-up (`fromUserId`, `toUserId`, `amount > 0`, optional `date` and `note` up to 140 chars); `201` (`400` in Personal or invalid member/amount) |
| `DELETE` | `/restapi/settlements/{id}` | Delete a settlement (`204`); `409` (`SpaceMessages.LockedByFormerMember`) if either party has left the space |

- **Integer-cent rounding & fewest-payments planning.** `SplitCalculator.Divide`
  in `BillsMinimalApi.Contracts` deduplicates and sorts participant IDs by
  `StringComparer.Ordinal`, converts the total to integer cents (`AwayFromZero`),
  and distributes any odd cent(s) (`|remainder|`) to the first participants in
  ordinal order so shares always sum to the exact total (including negative
  totals for refunds). `BalanceCalculator.Compute` aggregates shared expenses
  (paid bills count through their synced `Expense`) and `Settlements`, and
  `SettlementPlanner.Suggest` greedily matches the largest debtor with the
  largest creditor (ordinal tiebreak) to produce a minimal transfer list.
- **Advisory lock & privacy-safe logs.** `GET /restapi/balances` runs
  `CatchUpFilter` first so autopay bills due today appear in balances
  immediately. Both `POST` and `DELETE` on `/restapi/settlements` acquire
  `pg_advisory_xact_lock(hashtext('space:{id}'))`, and `BillsMinimalApi.Balances`
  logs only `SpaceId` and `SettlementId` — never member names, emails, notes,
  or amounts.

#### Subscriptions, billing & quotas

Plan definitions (`PlanTier`, `SubscriptionStatus`, `PlanLimits`, `QuotaErrorCodes`) live in `BillsMinimalApi.Contracts/BillingContracts.cs` so the API, Blazor UI, and unit tests share exact limits:

| Limit / capability | Free | Pro (`Active` or `PastDue`) | Quota code (`402`) |
|---|---|---|---|
| Receipt scans (UTC month) | 5 | 150 | `receipt_scan_limit` |
| Photo storage (uploader bytes across member spaces) | 50 MB | 2 GB | `photo_storage_limit` |
| Shared spaces | 1 | 5 | `shared_space_limit` |
| Members per shared space | 2 | 10 (if any current member or joiner is Pro) | `space_member_limit` |
| Bank accounts (CSV import) | 1 | Unlimited | `bank_account_limit` |
| Reports CSV export (`GET /restapi/BillDtos/export`) | Blocked (`402`) | Included | `csv_export_pro_only` |

- **Structured `402 Payment Required` refusals.** `QuotaResults.Exceeded` returns `ProblemDetails` (`title: "Plan limit reached"`, `status: 402`) with `extensions`: `code`, `upgradeAvailable` (`true` on Free, `false` when already at Pro limits), and optional `limit` / `used`.
- **Advisory lock DAG (zero deadlocks).** `EntitlementService` serializes per-user quota checks with `pg_advisory_xact_lock(hashtext('user-quota:{userId}'))`. When `POST /restapi/invites/{token}/join` checks both space capacity and the joiner's shared-space cap, locks always follow `space:{spaceId}` → `user-quota:{userId}`. `BillingSyncService` acquires `user-billing:{userId}` independently and never nests it with `space` or `user-quota`.
- **Scan reservation & compensation.** `POST /restapi/receipts/read` reserves one scan under `user-quota:{userId}` before calling the AI reader and commits immediately (no DB lock held across network I/O). Unconfigured readers (`!reader.IsConfigured`), timeouts, upstream errors, and cancellations refund the reserved count (`GREATEST("ScanCount" - 1, 0)`).
- **Photo storage pre-check & commit check.** `POST /restapi/expenses/{id}/photos` normalizes images first, checks `SUM(SizeBytes)` before writing objects to storage, then re-checks under `user-quota:{userId}` before committing `ReceiptPhotos` (cleaning up any uploaded objects if a concurrent race pushed the user over cap).
- **Stripe Checkout, Portal, and Webhooks (`BillingEndpoints`).**
  - `GET /restapi/billing` returns `BillingOverviewDto` (plan, status, `currentPeriodEnd`, `cancelAtPeriodEnd`, `billingConfigured`, `hasBillingAccount`, `isDemoAccount`, `proMonthlyPriceLabel`, `limits`, and live `usage`).
  - `POST /restapi/billing/checkout` creates/reuses a Stripe Customer (with idempotency key `bills-customer-{userId}`) and returns a Hosted Checkout URL (`403` for `demo@billsapp.dev`, `409` if already `Active` or `PastDue`, `503` when unconfigured).
  - `POST /restapi/billing/portal` returns a Stripe Customer Portal URL (`400` if no `StripeCustomerId` yet, `403` for demo account, `503` when unconfigured).
  - `POST /restapi/billing/checkout/sync` verifies `session.ClientReferenceId == userId` or matching `StripeCustomerId` (`404` otherwise), applies the subscription snapshot, and returns updated `BillingOverviewDto` (`403` for demo account).
  - `POST /webhooks/stripe` verifies `Stripe-Signature` against `STRIPE_WEBHOOK_SECRET`, enforces a 512 KB (`524,288`-byte) payload cap (`413`), deduplicates events in `ProcessedStripeEvents`, and guards against out-of-order delivery using `LastStripeEventCreated` (plus ignoring `customer.subscription.deleted` for older superseded subscription IDs).

**Stripe billing configuration.**

| Setting / env var | Source | Default / behavior |
|---|---|---|
| `STRIPE_SECRET_KEY` | environment variable only — never `appsettings.json` | unset: registers `UnconfiguredBillingGateway` (`503` on Checkout/Portal/Webhook) |
| `STRIPE_WEBHOOK_SECRET` | environment variable only — never `appsettings.json` | required at startup when `STRIPE_SECRET_KEY` is set |
| `Billing:ProMonthlyPriceId` (`Billing__ProMonthlyPriceId`) | `appsettings.json` / env var | required at startup when `STRIPE_SECRET_KEY` is set |
| `Billing:AppBaseUrl` (`Billing__AppBaseUrl`) | `appsettings.json` / env var | `http://localhost:5254` (valid absolute URI required when Stripe is set; HTTPS required outside Development) |
| `Billing:ProMonthlyPriceLabel` (`Billing__ProMonthlyPriceLabel`) | `appsettings.json` / env var | empty (optional UI display string such as `"$5/month"`) |

`docker-compose.yml` forwards `STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET`, `Billing__ProMonthlyPriceId` (falling back to `BILLING_PRO_PRICE_ID`), `Billing__AppBaseUrl` (falling back to `BILLING_APP_BASE_URL`), and `Billing__ProMonthlyPriceLabel` (falling back to `BILLING_PRO_PRICE_LABEL`) from your shell.

#### Migrations

Subsequent migrations extend the schema beyond `InitialCreate`, `AddBillPaidDueDateIndex`, and `AddIdentityAndBillOwner`:

- **`AddBillCategory`** adds `Category` and `IsCardPayment` to `Bills`. Every
  bill that already exists becomes `Other`, and none is a card payment.
- **`AddExpenses`** creates the `Expenses` and `ExpenseItems` tables, then
  backfills an expense for every bill that is already paid and not a card
  payment. It is dated the bill's **due date**, because nothing recorded when the
  bill was actually paid, and it is `Other` because every existing bill is. The
  SQL lives in `Data/ExpenseBackfill.cs` and is skipped for any bill that already
  has an expense.
- **`AddReceiptPhotos`** creates the `ReceiptPhotos` table and touches no
  existing row.
- **`AddRepeatingBills`** adds `BillSeries`, `SeriesId`, and `ChargedToCard` for
  repeating bills, autopay, and credit-card-charged bills.
- **`AddBankImport`** creates `BankAccounts` and `BankRows` for per-user CSV
  statement reading and deduplicated bank import.
- **`AddSpaces`** adds `DisplayName` to `AspNetUsers` (backfilled from the email
  local part), creates `Spaces`, `SpaceMembers` and `SpaceInvites`, provisions a
  Personal space for every existing user, and backfills `SpaceId` and
  `PaidByUserId` onto existing bills, series, expenses and receipt photos.
- **`AddSplitsAndSettlements`** creates `BillSplits`, `ExpenseSplits`, and
  `Settlements` (with `Amount > 0` and `FromUserId <> ToUserId` check
  constraints) and backfills equal splits across all current space members for
  every existing bill and expense in shared spaces (Personal spaces keep no
  split rows).
- **`MoveReceiptPhotosToObjectStorage`** clears legacy `bytea` rows from
  `ReceiptPhotos`, drops `Bytes`, adds unique `StorageKey` and positive
  `SizeBytes`, creates the `PendingPhotoDeletions` outbox table, and installs
  the `trg_receipt_photos_enqueue_deletion` `AFTER DELETE` trigger on
  `ReceiptPhotos`.
- **`AddSubscriptionsAndQuotas`** adds `UploadedByUserId` to `ReceiptPhotos`
  (backfilled for Personal spaces) with index `(UploadedByUserId, SpaceId)`,
  and creates `UserSubscriptions`, `ReceiptScanUsages`, and `ProcessedStripeEvents`.

The demo seeder runs after the migrations, when there are no bills to backfill,
so it applies the same rule to the paid bills it creates.

## Testing

### Swagger

With the API running, go to <http://localhost:5131/swagger>. You can view all
endpoints, send test requests, and confirm the CRUD operations work.

Everything under `/restapi` needs a token first, so the order is: `POST
/auth/login` with `demo@billsapp.dev` / `Demo12345`, copy the `token` out of the
response, click the green **Authorize** button, and paste it in. Swagger then
attaches it to every request for the rest of the session. The security scheme is
declared in `AddSwaggerGen` purely so that button exists — without it you would
be reduced to `curl` for anything authenticated.

Swagger is registered only in the Development environment, which is why
`docker-compose.yml` sets `ASPNETCORE_ENVIRONMENT=Development` on the `api`
service.

### Automated tests

```bash
dotnet test BillsMinimalApi.sln
```

1,403 tests across two projects, split by what they need to run:

| Project | Tests | Needs Docker | Covers |
|---|---|---|---|
| `../tests/BillsMinimalApi.UnitTests/` | 902 | no | Arithmetic, parsing, spending rules, space contracts, invite tokens, log redaction, split/balance/settle-up math, receipt image normalization, Gemini/Claude request & reader logic, two-tier escalation & provider setup, photo storage options/keys/stores/outbox backoff, plan limits, billing startup validation, Stripe webhook mapping, and chart geometry, with no I/O in it |
| `../tests/BillsMinimalApi.Tests/` | 501 | **yes** | The API end to end, against a real PostgreSQL |

The split is about feedback rather than about taxonomy. Everything in the second
project boots a host and a container, so the fastest it can be is seconds and
the answer with the daemon down is an error rather than a result. The first
project references no test host and no Testcontainers at all — it cannot start
one by accident — and runs in about 120ms, which makes it the thing to run while
editing a `switch` expression.

What is in the unit project is what the integration suite cannot see: computed
getters that never cross the wire (`PagedResult`'s row numbers and page count,
`BillSummary`'s outstanding and paid-percent figures), `BillQuery.ToQueryString`
— the integration tests spell their query strings out by hand on purpose, so the
half of that type which *writes* one had no coverage — the `ReportRanges` window
arithmetic that the Reports page, the CSV export and the API's `from`/`to`
filtering all read from, and `UtcDateTime.Normalize`, whose two branches agree
with each other on a machine set to UTC and therefore cannot be told apart by a
test running in the container.

The Blazor UI's charts are in there too, for the same reason. Their geometry is
computed in `BillsMinimalApi.Contracts` — the only assembly the UI and this test
project share — precisely so it can be tested away from the renderer: a bar drawn
past its baseline or a "now" marker in the wrong week reads as a rendering quirk
rather than a bug, and would otherwise ship.

#### Integration tests

501 tests in `../tests/BillsMinimalApi.Tests/`, running against a
throwaway PostgreSQL container. Most of them cover the list endpoint's paging,
filtering, searching and sorting, and the summary aggregates, because that is
where the behaviour a caller depends on now lives. The expense routes have their
own, along with receipt photos in object storage (normalization on upload,
`X-Content-Type-Options: nosniff`, `404` on missing objects, `503` on storage
failures, mid-batch cleanup, and the Postgres `AFTER DELETE` trigger →
`PendingPhotoDeletions` outbox drain), the bill-to-spending rules, the backfill (run against arranged
data), and shared spaces: `X-Space-Id` scoping and `404` for non-member spaces,
display names on register and `PUT /auth/me`, creating/renaming/leaving spaces
with the `$0.00` balance guard, departure cleanup (unpaid splits & autopay), and
last-member delete guard, single-use 7-day invite links and atomic join,
moving non-repeating bills and expenses (with photos) between spaces, shared
splits and editable payers (including repeating bill split inheritance and
autopay payers), `GET /restapi/balances`, `POST / DELETE /restapi/settlements`,
departed-member `409` financial locks, cross-space bank CSV import matching,
and subscriptions/quotas (`BillingEndpointsTests` for `/restapi/billing*`,
`/webhooks/stripe` signature/size/idempotency/out-of-order rules, and demo `403`,
plus `BillingQuotaTests` covering every Free/Pro `402` boundary and downgrade
rule). The rest cover the auth
rules: registration and login, 401 without a bearer token, and one user getting
**404** rather than 403 on another user's or non-member space's bill — for GET,
PUT and DELETE alike, since a 403 on any one of the three would confirm the row
or space exists — plus the things that are invisible until they break: that the
health probes answer without a token and never say why a check failed outside
Development, that a hostile `X-Correlation-ID` never reaches the log, that a
locked account is indistinguishable from a wrong password, that the demo account
is the one account five wrong passwords cannot close, and that a 429 arrives as
a problem document with a `Retry-After` header.

The fixture registers two accounts once per run and hands out an authenticated
`HttpClient` for each: `Client`, which every pre-existing test already used and
which now simply arrives with a bearer token attached, and `OtherClient`, whose
only job is to be a different owner. `ResetAsync` truncates `Bills` between
tests but deliberately leaves `AspNetUsers` alone — clearing it would invalidate
the two tokens already handed out and force a re-login before every test.
**A running Docker daemon is required.** See the
[root README](../README.md#tests).

Two consequences of that shared host are worth knowing before you add a test.
`TestServer` has no socket, so `Connection.RemoteIpAddress` is null and the
limiter files the entire run into one partition — the fixture therefore raises
all three limits out of the way, and `RateLimitTests` builds a host of its own
with limits small enough to reach on purpose. `HealthDetailTests` does the same
for a different reason: the probe's behaviour branches on the environment, and
the shared host has exactly one. And because `AspNetUsers` survives
`ResetAsync`, `LoginHardeningTests` registers a throwaway account per test rather
than borrowing the shared one: locking that user out would fail every later test
that signs in.

## Database seeding

At startup the seeder creates the demo account if it is missing, then gives it
25 fake bills if it owns none, using [Bogus](https://github.com/bchavez/Bogus).
Due dates are spread from five months back to one month ahead so the dashboard's
monthly chart has something real to plot.

The demo account also gets about 30 generated purchases over the last three
months, in a spread of categories, some with items and a few pending, and an
expense for each of its paid bills. Without them the Spending page would open
empty. They are seeded only when the account has no purchases of its own.

The condition is "if the demo user owns none", not "if the table is empty" —
otherwise a single bill created by anyone would suppress seeding for everybody.
See [The demo account](#the-demo-account) for why that count has to be taken
with `IgnoreQueryFilters()`.
