# Bill Management

[![CI](https://github.com/IbrahimKhatibDev/billManagementApi/actions/workflows/ci.yml/badge.svg)](https://github.com/IbrahimKhatibDev/billManagementApi/actions/workflows/ci.yml)

A bill tracking app: an ASP.NET Core Minimal API over PostgreSQL, a Blazor
Server UI — an overview that opens on what you owe, a grouped bills list you
edit in place, a spending ledger, and a reports page with CSV export — and an
integration test suite that runs against a real database. Everything runs in
Docker, on Apple Silicon and x86 alike, with no emulation.

The spending ledger records purchases, each with optional line items, filed
under a fixed set of categories. A bill you mark paid is recorded as spending
too, and a purchase put on a credit card counts as pending until the card is
paid off.

Every account starts with a **Personal** space and can create or join named
**shared spaces** to pool bills and spending with other people. Bills,
repeating series, expenses and receipt photos are scoped to the active space
(`X-Space-Id`) by an EF Core global query filter rather than by a `WHERE`
remembered at each call site — while bank accounts and CSV imports stay
per-user. See [Authentication & spaces](./BillsMinimalApi/README.md#authentication).

**Sign in with `demo@billsapp.dev` / `Demo12345`.** The account is seeded on
first boot and owns the 25 generated bills and about 30 generated purchases —
across several categories, some of them pending — so there is something to look
at before you have created anything. Its paid bills show up as spending as well.
It holds nothing but fake data.

## Architecture

```
browser ──▶ blazor :8080 ──▶ api :8080 ──▶ db :5432
                             (Minimal API)  (PostgreSQL 16)
```

| Service | Container port | Host port | What it is |
|---|---|---|---|
| `blazor` | 8080 | **5254** | Blazor Server UI — the frontend |
| `api` | 8080 | **5131** | Minimal API + Swagger |
| `db` | 5432 | **5432** | PostgreSQL 16 |

The one thing worth understanding about that diagram is that the browser never
talks to the API. This is Blazor *Server*: every `BillService` call originates
**inside** the blazor container and travels the Compose network to
`http://api:8080/`, while the browser holds a SignalR circuit to that container
and nothing else. The API's published port is there for Swagger, for `curl`, and
for anything you write against it yourself.

That shapes how the token is held. The Blazor app signs you in with a cookie and
keeps the API's bearer token in a claim inside it, because the browser has no use
for a token it never sends; `BillService` reads it back out of the circuit's
identity on each call.

Getting that token is rate limited to ten attempts a minute per IP and an account
stops answering after five wrong passwords, so the sign-in form can also meet a
**429**. The demo account is the one exception to the lockout: its password is
printed above, so there is nothing to guess and the lockout could only serve as a
fifteen-minute kill switch for any passer-by. See
[Rate limiting](./BillsMinimalApi/README.md#rate-limiting).

The host ports match the original `launchSettings.json`, so the same URLs work
whether you are running in Docker or on the host.

The UI asks the database for what it needs rather than for everything:
`GET /restapi/BillDtos` takes `page`, `pageSize`, `search`, `status`, `sort`,
`dir` and a due-date window and returns one page plus a total count, and
`GET /restapi/BillDtos/summary` computes the reports page's figures with EF
`GroupBy`. The query shapes live in `BillsMinimalApi.Contracts`, a small library
both the API and the Blazor app reference, so the client builds its query string
with the same type the server parses it into.

## The UI

The Blazor app: five pages behind a sidebar that collapses to an icon rail
with a space switcher — and, in front of all five, a sign-in page. Every page's
header carries a Refresh button and a Light/Dark switch. The Overview and Reports
print the date they are reasoning from underneath the title, because every
figure on those two pages is cut from it; the Bills list has no such date to
print, so it says what the grouping is instead. Reports carries one control more
than the other pages, an Export CSV link (gated to **Pro** accounts, redirecting
Free users to `/billing?upgrade=csv_export`).

| Page | Route | What it does |
|---|---|---|
| Sign in | `/Account/Login` | Email and password, or register a new account (with an optional display name) — the only pages an anonymous visitor can reach |
| Overview | `/` | What you owe, said in a sentence; how late it is; a cash-flow timeline; and the late bills in a list you can clear from |
| Bills | `/bills` | Every bill, grouped by when it falls due, edited in place |
| Spending | `/spending` | Everything spent, a month at a time: what it came to, what is still pending on credit, where it went by category, and every purchase with its items — searchable by store or item across every month |
| Reports | `/reports` | Headline figures, paid rate by month, and who you owe — all scoped to a date preset, and exportable as CSV on Pro |
| Billing | `/billing` | Current plan (**Free** / **Pro**), live monthly usage meters, Free vs Pro comparison, Stripe Checkout upgrade, and Customer Portal |

### Sign in

<img src="docs/screenshots/login.png" width="520" alt="The sign-in card: email, password, and the demo credentials printed underneath">

### Overview

![The Overview: what you owe as a headline figure, an aging breakdown, a cash-flow timeline, and the late bills listed oldest first](docs/screenshots/dashboard.png)

The page opens on one number and then explains it in a sentence — how much of the
total is already late, across how many bills, how old the oldest is, and what
falls due in the next 30 days. The figure counts up on load, and the late clause
is coloured because it is the part that needs doing something about. In shared
spaces, the Overview also shows a **Balances** card with who owes whom, fewest-payment
settle-up suggestions, and recent settlements.

Overdue is derived rather than stored — a bill is overdue when it is unpaid *and*
its due date has passed — so the headline, the aging strip, the "days late"
captions and the count on the Bills page's filter all fall out of one rule. Every
window on the page is cut from the same "today", read once per render.

Light mode is the same page, not a second design:

![The Overview in light mode](docs/screenshots/dashboard-light.png)

### Bills

![The bills list grouped into Late, Later and Paid, with a natural-language add box at the top](docs/screenshots/bills.png)

The list is grouped by when a bill falls due — **Late**, **Later**, **Paid** —
rather than paged, and each group carries its own count and total. Payee, due date
and amount are edited where they sit: click one, type, and the row saves itself.
The status pill asks before it flips a bill between paid and unpaid, because it is
a write that sits under the cursor by accident.

The box at the top takes a bill as a line of text — `Verizon 89.20 fri` — and
`POST /restapi/BillDtos/parse` reads it back to you before anything is created, so
a misread costs a keystroke rather than a row to hunt down. The modal survives
only for a bill you are entering from scratch.

**Repeating bills.** End the line with how often it comes back — `Rent 1850 1st monthly`,
`Gym 25 fri every 2 weeks`, `Insurance 640 15 mar yearly` — or tap a row's ↻ button. A
repeating bill makes its next one the next time the app is used, copying the latest bill's
payee, amount and category, so a rent increase is one edit. A bill that **pays itself** is
marked paid on its due date, with its spending dated that day; one you pay yourself shows up
unpaid as before. **Charged to a card** keeps a bill's spending pending until you pay the card.
Stopping a series removes the bills it made ahead of time and keeps the rest.
For non-repeating bills (when you belong to more than one space and the bill is
not a credit card payment), the ↻ sheet also lets you move the bill to another
space.

<img src="docs/screenshots/repeat-sheet-phone.png" width="300" alt="The repeat sheet on a phone: Repeats every month, Pays itself ticked, and the date of the next bill">

Selecting rows raises a bulk bar above the list, which marks the lot paid in one
call:

![The list filtered to overdue bills, with two selected and the bulk action bar above them](docs/screenshots/bills-overdue.png)

### Spending

<img src="docs/screenshots/spending-phone.png" width="300" alt="The Spending page on a phone: the month's total and what is pending, categories ranked by cost, and the month's purchases">

The page is built for a phone first: it is laid out at 390px, its own buttons,
chips, checkboxes and pickers are all at least 44px tall, and the wider layouts
are added on top of that. It shows one month at a time with two figures,
**Spent** and **Pending**, then the categories ranked by cost, then the month's
purchases, each with an items toggle to show what was on the receipt. Tap a
purchase to edit it; one recorded from a bill opens a form with only its date,
because everything else follows the bill.

**Scan receipt** takes a purchase from a photo instead of from typing. Choose up
to four photos — the phone offers its camera or its library, and a long receipt
can be taken top to bottom in several — and the vision model (two-tier Gemini by
default, or Claude when configured) reads the store, the date,
the total, a category and the line items. Nothing is saved at that point: the
reading opens in the same form as **Add expense**, marked as read from a
receipt, for you to check and correct. A date like 03/12/26, which could be read either way round, is taken as the one on or before today that is nearest to it. Uploaded images are normalized server-side (`SkiaSharp` EXIF orientation fix, scaled to at most 1,600px on the longest edge as JPEG) and sent to the configured provider's API (Google Gemini by default, or Anthropic if switched to Claude) to be read; nothing else about you goes with them. A receipt that looks like one you already
have — the same total within three days — says so, and lets you save anyway.

<img src="docs/screenshots/receipt-scan-phone.png" width="300" alt="The add-expense form on a phone, filled in from a photographed receipt, with the photo above the fields">

Saving keeps the photos with the expense: uploaded images are normalized
server-side (EXIF orientation fix, at most 1,600px on the longest edge as
baseline JPEG quality 80, passing small upright JPEGs under 250 KB through) and
written to object storage (`Local` disk storage by default, or Cloudflare R2 /
S3-compatible storage when configured) while Postgres keeps only the photo's
metadata (`StorageKey`, `SizeBytes`, `ContentType`). Its row shows a receipt
icon, the edit form shows the photos (served with
`X-Content-Type-Options: nosniff`) and opens one full size when tapped, and
deleting a photo, expense, or space fires a Postgres `AFTER DELETE` trigger into
a durable `PendingPhotoDeletions` outbox that removes the stored object in the
background. A receipt that cannot be read still opens the form, empty, with
the photos attached, so it can be typed in and kept.

A bill you mark paid records an expense of its own, dated the day you paid it,
and the page shows it as "from bill". It follows the bill's later edits, and it
can only be removed or changed by changing the bill — except its date, which you
can move when paying late put it in the wrong month, and which later bill edits
leave alone. In your Personal space, a bill ticked as a credit card payment
records nothing, because the purchases it pays for are already in the ledger;
that choice is hidden in shared spaces because cards are personal. Standalone
expenses can also be moved to another space from the edit form.

Pending means a purchase that is still on a card. It counts in the month's
total all the same, because the money is spent. The Pending figure covers every
month, since what you still owe on your cards does not reset on the 1st.

**Import** (in your Personal space) brings a month in from your bank's CSV export — RBC, TD, Scotiabank,
BMO, CIBC and others that export a CSV. Pick the account it came from (add your
chequing account and each card once), choose the file, and the first time an
account's file has a new shape you confirm its columns: which is the date, the
description and the amount, and which way round the dates are. After that, files
with the same header go straight to a preview in three groups:

- **New** — purchases to add into your Personal space, with a store name and a
  category you can change where they sit. A name you correct is remembered for
  that store next time, and a store you have recorded before lends its category.
- **Already recorded** — a charge you already entered is joined to its bank row
  rather than added twice, and a row that pays one of your unpaid bills marks
  the bill paid. Matches reach across all of your shared spaces as well as
  Personal (recognising expenses you paid and unpaid bills, labelled with the
  shared space name).
- **Left out** — pay and other money in on chequing, transfers, card payments and cash
  withdrawals. Tick one to add it after all.

Nothing is saved until **Import**, and a file that overlaps one you imported
before only brings in what is new. Rows from a card arrive pending; a refund is
kept as a refund and shows as −$42.99 with a *refund* tag, lowering the month's
total. The file itself is not kept.

<img src="docs/screenshots/import-preview-phone.png" width="300" alt="The import preview on a phone: a made-up chequing file sorted into New, Already recorded and Left out">

The search box reaches item names as well as stores, and looks across every
month rather than the one on screen, so while you are searching the month
switcher, the figures and the category ranking are hidden.

![The Spending page on a desktop](docs/screenshots/spending.png)

### Reports

![The reports page: four headline figures, the typical bill, paid rate by month, and a ranked payee breakdown](docs/screenshots/reports.png)

Reports also exports the current range as CSV for **Pro** accounts (Free accounts
see **Export CSV · Pro** linking to `/billing?upgrade=csv_export`). The download is served by the
Blazor app itself at `/reports/bills.csv?range=<slug>` (plus `&spaceId=<id>`
when a space is selected), which hits `GET /restapi/BillDtos/export` with the same
window the page is showing (and redirects Free users to `/billing?upgrade=csv_export`
on `402`), so an export can never cover a different set of bills than what you
were looking at.

There is no charting library or npm anywhere in the Blazor UI. The charts are
hand-rolled inline SVG whose geometry is computed in `BillsMinimalApi.Contracts`
and unit tested away from the renderer; the modals, toasts, counting animation
and CSV download are component state, CSS and plain HTML (with two small
browser helpers for theme pre-paint and space selection/clipboard).

### Shared spaces

<p>
  <img src="docs/screenshots/shared-spaces-phone.png" width="300" alt="The space switcher sheet on a phone: Personal, the Home shared space with 2 members, Manage space, and New space">
  <img src="docs/screenshots/shared-balances-phone.png" width="300" alt="The Overview Balances card on a phone: net member balances, fewest-payment settle-up suggestions, and recent settlements">
</p>

Every account begins with a **Personal** space and can create named **shared
spaces** from the space switcher in the phone top bar or desktop sidebar. The
selected space is remembered in the browser across reloads, and **Manage
space** lets members rename it, view who is in it, generate **single-use 7-day
invite links** (`/join/{token}`), cancel open links, or leave (warning the last
member before deleting the space and its bills and expenses).

Each user also has a display name — optional at registration and editable from
the sidebar account button, defaulting from the email address — so everyone in a
shared space sees who paid what. In shared spaces, bills, repeating series, and
expenses support **even member splits** (defaulting to all current members) with
deterministic integer-cent rounding so shares always sum to the exact total, plus
an editable **Paid by** member (and **Autopay paid by** on repeating bills that
pay themselves, whose generated bills inherit the latest bill's split).

The Overview **Balances** card tracks each member's net balance across shared
paid bills, expenses, refunds, and recorded settle-ups, suggests the **fewest
payments** needed to settle up, and lets members record (full or partial) or
delete settle-ups. Non-last members must settle their net balance to `$0.00`
before leaving a space; leaving removes them from unpaid bill splits (re-assigning
to remaining members if none would remain) and disables autopay on series they
paid. Historical paid items and settlements involving someone who has left stay
in the ledger with their amount, payer, split, and delete controls locked while
non-financial edits (such as category or payee) stay open. Personal spaces keep
no split, payer, or balance controls.

Non-repeating bills and standalone expenses
(along with their receipt photos) can be moved between Personal and shared
spaces; once paid in a shared space, only the person who paid can move an item
out. Bank accounts and CSV imports stay personal, while reading a statement
still matches unpaid bills and caller-paid expenses across every space you
belong to.

### Plans & billing

Every account starts on the **Free** plan and can subscribe to **Pro** via
Stripe Hosted Checkout from `/billing` (with self-serve cancellation, payment
method updates, and billing history in the Stripe Customer Portal):

| Capability | Free | Pro |
|---|---|---|
| Bills, repeating bills, manual expenses | Unlimited | Unlimited |
| Receipt scans (AI vision read, UTC calendar month) | 5 / month | 150 / month |
| Receipt photo storage (across spaces you belong to) | 50 MB | 2 GB |
| Shared spaces (beyond Personal) | 1 | Up to 5 |
| Members per shared space | Up to 2 | Up to 10 (if any current member or joiner is Pro) |
| Bank accounts (CSV import) | 1 | Unlimited |
| Reports CSV export | Not included | Included |

Exceeding a plan limit returns `402 Payment Required` with structured quota
details (`QuotaResults.Exceeded`) that the Blazor sheets and pages
(`ReceiptScanSheet`, `ExpenseForm` / `Spending`, `SpaceSwitcher`,
`ManageSpaceSheet`, `/join/{token}`, `ImportSheet`, and `Reports`) surface
inline alongside a direct **Upgrade to Pro** link to `/billing`. Unconfigured
or upstream-failed receipt scans do not count against the monthly scan limit,
and downgrading never deletes existing data — existing rows, spaces, photos, and
bank accounts stay viewable and deletable while new over-limit creation is blocked.

The public `demo@billsapp.dev` account stays on **Free** with checkout, portal,
and session-sync endpoints returning `403` so visitors cannot attach a real
payment method or consume 150 AI scans/month on the shared demo account;
register a new account to test upgrading.

### On a phone

<p>
  <img src="docs/screenshots/bills-phone.png" width="300" alt="The bills list on a phone: rows folded onto two lines, payee and amount above, due date, status and delete below">
  <img src="docs/screenshots/reports-phone.png" width="300" alt="Reports on a phone: Refresh beside the Light/Dark switch with Export CSV on its own line, the range presets as a wrapped grid, and the four figures two across">
</p>

Every screen works down to 320px. The layouts are driven by container queries
rather than media queries, so a card lays itself out against the width it
actually has — which is not the window's, since the sidebar spends 16rem of the
page and none of the viewport. A cramped column on a desktop gets the same
treatment as a phone. See the [frontend README](bills-frontend/BillsFrontEndBlazor/README.md#-narrow-widths).

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download) — only needed for `dotnet run` / `dotnet test`
- Docker Desktop (or any Docker engine with Compose v2)

## Run with Docker

```bash
docker compose up --build
```

Then open:

- **UI** — <http://localhost:5254>
- **Swagger** — <http://localhost:5131/swagger>

Sign in to either of them with **`demo@billsapp.dev` / `Demo12345`**, or register
your own account — a new one starts with no bills, which is correct but makes for
a duller first look.

Reading receipts defaults to two-tier Google Gemini (`gemini-2.5-flash-lite`
first, escalating to `gemini-2.5-flash` only on incomplete or failed reads) and
needs a Gemini API key, which the stack takes from your shell and from nowhere
else:

```bash
read -rs GEMINI_API_KEY && export GEMINI_API_KEY   # paste your key; it isn't shown, saved or kept in your shell history
docker compose up --build
```

To use Claude instead, set `Receipts__Provider=Claude` alongside
`ANTHROPIC_API_KEY` in your shell. Either key lasts as long as that terminal
session: open a new one and you paste it again.
Without the active provider's key everything else works, and **Scan receipt**
opens an empty form with your photos and "Receipt reading isn't set up on this
server."

Saved receipt photos default to local disk storage (`PhotoStorage:Provider =
"Local"`), persisted across container restarts in the `photo_data` Docker
volume mounted at `/app/data/receipt-photos`. To store them in Cloudflare R2 (or
another S3-compatible bucket) instead, set `PhotoStorage__Provider=R2`,
`PhotoStorage__Endpoint`, `PhotoStorage__Bucket`, `R2_ACCESS_KEY_ID`, and
`R2_SECRET_ACCESS_KEY` in your shell before running `docker compose up --build`
(credentials come from environment variables only, never `appsettings.json` or
`docker-compose.yml`).

Subscription billing uses **Stripe Checkout** and **Stripe Customer Portal**.
When `STRIPE_SECRET_KEY` is unset, the API runs with an unconfigured billing
gateway (`503` on checkout/portal/webhook calls) while `/billing` usage tracking
and all six Free/Pro quota gates still operate locally. To enable live Stripe
checkout and webhooks, export these environment variables in your shell before
`docker compose up --build` (secrets come from the environment only, never
`appsettings.json` or `docker-compose.yml`):

- `STRIPE_SECRET_KEY` — Stripe secret key (`sk_test_...` / `sk_live_...`)
- `STRIPE_WEBHOOK_SECRET` — Stripe webhook signing secret (`whsec_...`) for `POST /webhooks/stripe`
- `Billing__ProMonthlyPriceId` — recurring monthly Stripe Price ID (`price_...`; `docker-compose.yml` also reads `BILLING_PRO_PRICE_ID`)
- `Billing__AppBaseUrl` — server-controlled origin for Checkout/Portal redirects (defaults to `http://localhost:5254`; HTTPS required outside Development; `docker-compose.yml` also reads `BILLING_APP_BASE_URL`)
- `Billing__ProMonthlyPriceLabel` — optional display price label shown on `/billing`, e.g. `"$5/month"` (`docker-compose.yml` also reads `BILLING_PRO_PRICE_LABEL`)

The bills endpoints answer **401** without a token, so
<http://localhost:5131/restapi/BillDtos> is no longer something to open in a
browser tab. In Swagger, `POST /auth/login`, copy the `token` out of the
response, and paste it into the green **Authorize** button; every request after
that carries it. With `curl`:

```bash
TOKEN=$(curl -s -X POST http://localhost:5131/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"email":"demo@billsapp.dev","password":"Demo12345"}' | jq -r .token)

curl -s http://localhost:5131/restapi/BillDtos -H "Authorization: Bearer $TOKEN"
```

The API applies EF Core migrations on startup, creates the demo account if it is
missing, and seeds it 25 fake bills if it owns none — so the UI has data on first
load. It also seeds the demo account about 30 purchases over the last three
months if it has none, and records an expense for each of its paid bills.

To stop and **discard the database and photo volumes**:

```bash
docker compose down -v
```

Use `down -v` rather than plain `down` whenever you change a migration — the old
schema otherwise survives in the `pgdata` volume (alongside stored local photos
in `photo_data`) and the new migration fails against it.

## Run locally

Start only the database in Docker, then run the apps on the host. The default
connection string in `appsettings.json` already points at the published port, so
no extra configuration is needed:

```bash
docker compose up -d db

# terminal 1
dotnet run --project BillsMinimalApi

# terminal 2
dotnet run --project bills-frontend/BillsFrontEndBlazor
```

Same URLs as above. Both projects default to their `http` launch profile, so you
do not need `dotnet dev-certs https --trust`.

There is no token signing key to set up either: in Development the API invents a
throwaway one at startup if `Jwt__SigningKey` is unset. The cost is that
restarting the API invalidates every token it had issued, so you sign in again —
which is why `docker-compose.yml` pins a fixed development key instead. Outside
Development a missing key is a startup failure rather than a default, because the
alternative is an app that signs tokens with a secret nobody chose.

> If port 5432 is already taken by a local PostgreSQL, change the `db` port
> mapping in `docker-compose.yml` to `"5433:5432"` and update `Port=` in
> `BillsMinimalApi/appsettings.json` to match.

## Tests

```bash
dotnet test BillsMinimalApi/BillsMinimalApi.sln
```

1,412 tests in two projects, split by what they need to run:

**502 integration tests** covering the full API surface — CRUD, optimistic
concurrency, validation, UTC round-tripping, the paged list endpoint's paging,
filtering, searching and sorting, the bulk paid endpoint, the text parser, the
report aggregates, the expense routes, receipt photos in object storage (upload
normalization, four-photo cap, `X-Content-Type-Options: nosniff`, `404` on
missing objects, `503` on storage failures, mid-batch cleanup, and the Postgres
`AFTER DELETE` trigger → `PendingPhotoDeletions` outbox worker), reading a receipt through a stand-in for the model, the per-user read limit, changing the date of an expense a bill
recorded, the rules that turn a paid bill into spending, the backfill that does the same for bills paid before the ledger
existed, shared spaces, single-use 7-day invites and atomic joins, moving
non-repeating bills and expenses between spaces, shared-space splits and editable
payers (including repeating bill split inheritance and autopay payers), net
balances and fewest-payments settle-up suggestions, recording and deleting
settlements, the leave-space `$0.00` balance guard and departure cleanup,
departed-member `409` financial locks, bank accounts and importing a
bank file — reading, sorting (including cross-space matches), joining, paying
bills, refunds, overlaps and two imports at once — subscriptions and quotas
(`GET /restapi/billing`, Hosted Checkout, Customer Portal, synchronous checkout
return sync, demo `403` isolation, Stripe webhook signature/512 KB size guards,
idempotency and out-of-order protection, and all six Free/Pro `402` enforcement
gates plus downgrade behavior), the health probes, the
correlation-ID header, CORS, the rate limiter and the account lockout, and the
auth rules: registration, login and `/auth/me` display names, 401 without a token,
and one user getting **404** rather than 403 on another user's or non-member
space's bill or expense for GET, PUT and DELETE alike. 403 would confirm the row
or space exists, which is a thing user B should not be able to learn.

**910 unit tests** over the arithmetic underneath it: the report date presets,
the reports page's derived figures, the query-string writer, the UTC
normalisation rule, the natural-language bill parser, the spending categories,
the decision that turns a bill into spending, the month windows, the category
ranking, the demo purchases, what turns a model's reading of a receipt into something safe to put in a form, server-side `SkiaSharp` receipt image normalization, Gemini and Claude request/response handling, two-tier escalation heuristics and provider wiring, photo storage options, key validation, local/S3 stores, and deletion outbox backoff, reading bank CSV files — encodings, separators, dates, money, columns and
the sample exports of five banks — the rules that sort their rows (including
cross-space labels), space contracts and display-name normalization, invite
token hashing, invite-path log redaction, integer-cent split division, net
balance computation, greedy fewest-payments settlement planning, plan limit and
`EffectivePlan` rules, Stripe billing startup validation, webhook status mapping,
and the geometry behind every chart — bar heights,
the timeline's "now" marker, which month labels survive a crowded axis. These
are the parts an integration test cannot see, and the parts that fail silently:
a bar drawn past its baseline looks like a rendering quirk rather than a bug.

```bash
dotnet test tests/BillsMinimalApi.UnitTests   # no Docker, ~120ms
```

**The integration tests need a running Docker daemon.** They use
[Testcontainers](https://dotnet.testcontainers.org/) to start a throwaway
`postgres:16-alpine` and boot the real host against it, because a fake provider
cannot reproduce the `timestamp with time zone` behaviour that most of this
app's date handling depends on. With Docker down you get a connection error from
the container runtime, not a test failure. The unit project references neither
Testcontainers nor a test host, so it is unaffected either way.

The tests bring up their own container, so you do not need `docker compose up`
first — but there is no conflict if it is already running.

## Project layout

| Path | What |
|---|---|
| `BillsMinimalApi/` | Minimal API, EF Core, migrations, Identity + JWT, seeder |
| `BillsMinimalApi.Contracts/` | Query and response shapes — and chart geometry — shared by the API, the Blazor app and the unit tests |
| `bills-frontend/BillsFrontEndBlazor/` | Blazor Server UI |
| `tests/BillsMinimalApi.Tests/` | Integration tests — a real host over a real PostgreSQL |
| `tests/BillsMinimalApi.UnitTests/` | Unit tests — the arithmetic, with no I/O and no Docker |
| `docs/screenshots/` | Images used by these READMEs |
| `.github/workflows/ci.yml` | Build and test on every push and PR |

An earlier React client lived under `bills-frontend/FrontEndReact/` and has been
removed. It only ever covered sign-in and a plain CRUD table, it had stopped
keeping pace with the API, and a second frontend that nobody was updating was
worth less than the confusion it cost. The API's CORS policy stayed: it was never
only for that client, and it is what lets anything browser-based call this API
from another origin.

## Additional documentation

- [BillsMinimalApi README](./BillsMinimalApi/README.md) — endpoints, database, migrations
- [BillsFrontEndBlazor README](./bills-frontend/BillsFrontEndBlazor/README.md) — UI features, configuration

## License

[MIT](./LICENSE).
