# Bills Manager — Blazor Server

A bill tracking UI built with **Blazor Server** over an **ASP.NET Core Minimal
API**. Five pages — an overview that opens on what you owe, a grouped bills list
you edit in place, a spending ledger, a reports page with Pro CSV export, and a
billing & usage page — behind a collapsible sidebar with a space switcher, and
behind a sign-in page: every user starts with a Personal space and can create or
join named shared spaces.

**Zero external dependencies at runtime.** Bootstrap 5.3 and the Phosphor icon
font are vendored under `wwwroot/css/`, so the project carries no NuGet
`PackageReference` at all and the browser loads nothing from a CDN — check the
Network tab and you will see no third-party requests. The UI renders with the
network off, which is what lets the container run fully self-contained.

There is no `bootstrap.bundle.js` and no npm. Modals are conditional Blazor
markup (`modal fade show d-block` plus a backdrop colour) and toasts work because
Bootstrap hides `.toast` unless it also carries `.show` — both are driven by
component state instead of JavaScript. The charts are hand-rolled inline SVG, the
counting animation is CSS and a `Timer`, and the CSV download is a plain
`<a href>` rather than a JS-built blob.

There are two small scripts of our own under `wwwroot/js/`:

- `theme.js` — `_Host.cshtml` renders `ServerPrerendered`, where `IJSRuntime` is
  unusable until `OnAfterRenderAsync`, by which time the page has painted.
  Setting `data-mode` from a component would flash the wrong theme on every
  load, so this blocking `<script>` in `<head>` reads the stored choice and
  applies it before first paint.
- `spaces.js` — reads and writes the selected space id in `localStorage`
  (`billsManager.spaceId`, guarded for private/blocked storage) and copies
  generated invite links via `navigator.clipboard.writeText`.

### Colour

Every colour in the app is a token in `wwwroot/css/tokens.css`, defined twice —
once under `:root[data-mode="dark"]` and once under `:root[data-mode="light"]`.
That file is the only place a hex value is allowed to appear; components ask for
`var(--late)` or `var(--surface)` and get whichever mode is current. Light and
dark are therefore the same page rather than two designs to keep in step, and the
Light/Dark switch in the header changes one attribute on `<html>`.

## 🚀 Setup & run

The quickest path is Docker, which brings up the database, the API, and this UI
together — see the [root README](../../README.md). To run this project on the
host instead:

### 1. Clone the repository

```bash
git clone https://github.com/IbrahimKhatibDev/billManagementApi.git
cd billManagementApi
```

### 2. Start the database

```bash
docker compose up -d db
```

### 3. Run the backend API

```bash
dotnet run --project BillsMinimalApi
```

Listens on <http://localhost:5131>.

### 4. Run the frontend (Blazor Server)

In a second terminal, from the repo root:

```bash
dotnet run --project bills-frontend/BillsFrontEndBlazor
```

Then open <http://localhost:5254> and sign in with **`demo@billsapp.dev` /
`Demo12345`** — the account the API seeds, which owns the 25 generated bills and
about 30 generated purchases.

Both projects default to their `http` launch profile, so no HTTPS development
certificate is needed.

## ⚙️ Configuration

One setting, in `appsettings.json`:

```json
"BillsApi": {
  "BaseUrl": "http://localhost:5131/"
}
```

**The trailing slash is required.** `BillService` issues relative requests
(`restapi/BillDtos`), and `new Uri(baseAddress, "restapi/BillDtos")` only
resolves correctly when the base address ends in `/`. Drop it and the app starts
cleanly but every table comes up empty.

Docker Compose overrides the value with `BillsApi__BaseUrl=http://api:8080/`.
The URL is resolved over the Compose network rather than from the browser: this
is Blazor **Server**, so every `BillService` call originates inside this
container. Startup fails fast with a clear message if the setting is missing.

`Program.cs` also pins the culture to `en-US`. The container's default is the
invariant culture, where `decimal.ToString("C")` renders `¤42.50` instead of
`$42.50` — so without the pin every amount in the app formats differently in
Docker than on a developer machine.

## 🔐 Signing in

**Demo account: `demo@billsapp.dev` / `Demo12345`.** The login page prints it,
so nobody has to find this file first. Registering works too (with an optional
**Display name**, up to 60 characters, defaulting from the email address) and
gets you an empty Personal space — correct, and a duller first look.

Three Razor Pages under `Pages/Account/`, not Blazor components:
`Login`, `Register`, and `Logout`. They have to be pages, because signing in
means calling `HttpContext.SignInAsync`, and a live Blazor circuit has no
`HttpContext` to write a `Set-Cookie` header to. They share `_AccountLayout`,
which has no sidebar — there is nothing to navigate to yet.

`Logout` is a page with a confirmation and a POST rather than a link, so a
prefetch or a stray `GET` cannot sign anyone out.

### Two schemes, one sign-in

The browser and the API want different credentials, so the sign-in produces
both:

- The **browser** gets an encrypted, HttpOnly cookie — something it sends
  automatically on every navigation and cannot read from script.
- The **API** needs the stateless bearer token it issued, which it can validate
  without a session store.

`CookieSignIn` puts the second inside the first, as a claim named
`bills:api_token`. So "who is signed in" and "which token do we send" are
answered by the same object and cannot drift apart — and the JWT never reaches
the browser in a form anything can read.

The cookie is issued with **the token's own expiry**, and `SlidingExpiration` is
off. That setting is load-bearing: sliding would keep renewing the cookie past
the token's life, leaving somebody who looks signed in holding a token the API
has stopped accepting — a session that is authenticated everywhere except where
it needs to be. `SameSite=Lax` rather than `Strict`, so following a bookmark or
an inbound link does not land on the login page while already signed in.

### Reading the token back

`ApiTokenAccessor` finds it, and looks in two places because this app renders in
two worlds:

- **`IHttpContextAccessor`** — the prerender pass and the `/reports/bills.csv`
  endpoint, which are ordinary HTTP requests with no circuit.
- **`AuthenticationStateProvider`** — a live SignalR circuit, which has no
  `HttpContext` at all.

`GetAuthenticationStateAsync` *throws* rather than returning an anonymous user
in a scope that is neither, so the second lookup is wrapped in a `catch` that
treats it as "no token", which is what it is.

A `DelegatingHandler` on the typed client would have been the tidier place for
this and does not work: `IHttpClientFactory` builds handler chains in a scope of
its own, so a handler injecting a scoped circuit service gets a different scope
than the circuit it is serving. Constructor injection into `BillService` resolves
correctly, because the typed client is activated from the calling scope.

`ApiAuthClient` is separate from `BillService` and has its own `HttpClient`,
because it is the one caller that must send requests *without* a token: it is how
the token is obtained.

### What is actually closed

`_Host.cshtml` carries `@attribute [Authorize]`, which covers the whole
component app — every Blazor route renders through that one page. Both routes
into it also say so out loud (`MapRazorPages` for `/`, and
`MapFallbackToPage("/_Host").RequireAuthorization()` for everything else),
because a fallback that renders the entire app is worth being able to check
without opening another file.

The CSV endpoint gets its own `.RequireAuthorization()`: it is a minimal-API
endpoint rather than a page, so `[Authorize]` on `_Host` does not reach it — and
without that line it would be a way to read somebody's whole bill list by URL.

`App.razor` wraps the router in `CascadingAuthenticationState` and uses
`AuthorizeRouteView`, whose `<NotAuthorized>` block is reachable in exactly one
situation: the cookie expired while the circuit was still open. Redirecting from
a component there would be a client-side navigation that never touches the
server's login path, so it says what happened and lets a reload do the work.

The sidebar's account block is an `<AuthorizeView>` with no `<NotAuthorized>`
half — nothing renders that menu unless you are signed in. Clicking your display
name opens a modal to edit it (`PUT /auth/me`), refreshing `SpaceState.Me` and
member lists. Sign out is a
`<button>` calling `NavigateTo(..., forceLoad: true)` rather than an anchor:
Blazor's router intercepts same-origin anchor clicks and looks for a matching
*component* route, and `/Account/Logout` is a Razor Page, so a plain link would
render "nothing at this address" without ever asking the server.

## 🚀 Features

### 🏠 Shared spaces

<p>
  <img src="../../docs/screenshots/shared-spaces-phone.png" width="300" alt="The space switcher sheet on a phone: Personal, the Home shared space with 2 members, Manage space, and New space">
  <img src="../../docs/screenshots/shared-balances-phone.png" width="300" alt="The Overview Balances card on a phone: net member balances, fewest-payment settle-up suggestions, and recent settlements">
</p>

- **Space switcher (`SpaceSwitcher`)** — lives in the mobile top bar and the
  desktop sidebar (including the collapsed icon rail). Lists your **Personal**
  space and any shared spaces with their member counts, lets you create a new
  shared space, and remembers the active space in `localStorage` via
  `wwwroot/js/spaces.js` (falling back to Personal if missing or no longer
  accessible). Switching spaces updates `SpaceState`, reloads the active page,
  and sends `X-Space-Id` on every space-scoped request.
- **Manage space sheet (`ManageSpaceSheet`)** — opened from the switcher when a
  shared space is active. Lets members rename the space, view the member list
  (showing email in parentheses if two members share a display name), generate,
  copy, or cancel single-use 7-day invite links, and leave the space (with a
  confirmation step, a `$0.00` balance guard surfacing
  `SpaceMessages.SettleBeforeLeaving` inline if you still owe or are owed money
  while others remain, and a last-member warning showing bill and expense counts
  before permanently deleting the space).
- **Invite join flow (`/join/{token}`)** — `[Authorize]` page (`Pages/Join.razor`)
  that previews the invite (`GET /restapi/invites/{token}`), shows the space
  name and member count (or an "already in this space" message), joins on
  confirmation (`POST /restapi/invites/{token}/join`), reloads `SpaceState`,
  switches the active space to the joined space, and navigates to `/`.
- **Balances & settle-ups (`BalancesCard`, `SettleUpSheet`)** — shown on the
  Overview when a shared space is active (never in Personal). `BalancesCard`
  shows each member's net balance pill ("You are owed", "You owe", "settled up")
  or "All settled up", greedy fewest-payment **Suggested settle-ups** with a
  one-tap **Settle** button, and collapsible **Recent settlements** with a
  two-step delete (disabled with a lock note if either party left the space).
  `SettleUpSheet` (`modal-fullscreen-sm-down`) opens pre-filled from a
  suggestion or blank from **Record settle-up**, with From/To selects, `$`
  amount (`inputmode="decimal"`), date, and optional note.
- **Splits, editable payers, and departed-member locks (`SplitPicker`)** — in
  shared spaces, `SplitPicker` (used across `ExpenseForm`, the Bills **New
  bill** modal, and `RepeatSheet`) lets members tick who shares an item with a
  live summary (`N ways · $X.XX each`), blocks unchecking the last participant,
  and renders departed participants as disabled `Former member` chips. **Paid
  by** selects let members choose who paid on expenses, paid bills, and
  autopay repeating bills. Items involving a member who left show a `locked`
  badge and lock note, disabling financial edits (amount, payer, split, unpay,
  space move, and delete) while non-financial edits (category, payee/store,
  due date/date) remain open. Personal spaces render zero split, payer, or
  balance UI.
- **Display names** — optional at `/Account/Register` and editable from the
  sidebar account button (`MainLayout` / `NavMenu`).

### 💳 Billing & plan limits (`/billing`)

- **Sidebar link (`NavMenu`)** — **Billing** link with a `Pro` pill badge when
  `SpaceState.Me?.Plan == PlanTier.Pro` (hidden cleanly when collapsed to the
  desktop icon rail).
- **Billing & usage page (`Pages/Billing.razor*`)** — phone-first (`390px` base,
  safe at `320px`, 2-column plan comparison grid at `min-width: 640px`):
  - Handles Stripe Hosted Checkout return (`?checkout=success&session_id=...`
    synced once inside `OnAfterRenderAsync` via `BillingService.SyncCheckoutAsync`
    and `SpaceState.RefreshMeAsync()`, replacing the URL back to `/billing`),
    `?checkout=cancel`, and `?upgrade=...` contextual banners highlighting Pro.
  - **Current plan** card showing Free/Pro status, renewal or cancel-at-period-end
    dates, past-due warnings, `Upgrade to Pro` (disabled with clear copy on the
    shared demo account or when Stripe is unconfigured), and `Manage billing` /
    `Billing history` Customer Portal actions.
  - **Usage this month** card showing live bars for Receipt scans (with UTC
    monthly reset note), Photo storage, Shared spaces, and Bank accounts (or
    `X · Unlimited` on Pro), capped at 100% with warning state if over limit
    after a downgrade.
  - **Compare plans** card listing exact Free vs Pro entitlements.
- **Inline quota (`402`) upgrade touchpoints** — `QuotaError` parses `402`
  `ProblemDetails` across `BillService`, `ExpenseService`, `SpaceService`, and
  `ImportService`, and `QuotaNotice` surfaces the server message with a direct
  **Upgrade to Pro** link (`/billing?upgrade=...` when `UpgradeAvailable` is
  true) inline across:
  - `Reports.razor`: shows `Export CSV · Pro` linking to
    `/billing?upgrade=csv_export` when Free (subscribed to `SpaceState.OnChanged`
    so it updates immediately once `SpaceState.Me` loads), while `/reports/bills.csv`
    also redirects `402` responses to `/billing?upgrade=csv_export`.
  - `ReceiptScanSheet.razor` (monthly scan cap `receipt_scan_limit`).
  - `ExpenseForm.razor` & `Spending.razor`'s `.upload-notice` (photo storage cap
    `photo_storage_limit` without duplicating the saved expense).
  - `SpaceSwitcher.razor` (shared space cap `shared_space_limit`).
  - `ManageSpaceSheet.razor` (space member cap `space_member_limit`).
  - `Join.razor` (`space_member_limit` and `shared_space_limit`).
  - `ImportSheet.razor` (bank account cap `bank_account_limit`).

### 🖥️ Overview (`/`)

![The Overview: what you owe as a headline figure, an aging breakdown, a cash-flow timeline, and the late bills listed oldest first](../../docs/screenshots/dashboard.png)

The page answers one question and then explains its own answer:

- **What you owe** — one figure, counted up on load by `AnimatedCounter`, and
  under it a sentence built by `ObligationSentence`: how much is already late,
  across how many bills, how old the oldest is, and what falls due in the next 30
  days. The late clause is coloured, because it is the part that needs doing
  something about
- **Two links, not a menu** — straight into the overdue filter on Bills, or the
  whole list
- **How late it is** — every unpaid bill bucketed by age (not yet due, 1–30,
  31–60, 61–90, over 90 days) as a single stacked strip with a legend carrying
  counts and totals
- **Cash-flow timeline** — every bill on the books as weekly stacked bars, paid on
  the baseline and unpaid riding on top, with a marker for today and one label per
  month
- **Late — oldest first** — the late bills as a list you can clear from, each row
  carrying its own *Mark paid*
- **Balances (shared spaces only)** — `BalancesCard` renders net balances,
  suggested settle-ups, and recent settlements alongside `SettleUpSheet` when a
  shared space is active, and stays hidden in Personal space

Everything on the page is cut from one "today", read once per render, so no two
sections can disagree about where the boundary falls.

The charts are hand-rolled inline SVG rendered from C#, so there is no JS interop
and nothing fetched over the network. Their geometry is not computed here, though:
`TimelineLayout`, `StackedStrip` and `WeekBuckets` live in
`BillsMinimalApi.Contracts` — the one assembly this app and the unit test project
share — precisely so the arithmetic can be tested away from the renderer. A bar
drawn past its baseline or a "now" marker in the wrong week looks like a
rendering quirk rather than a bug, which is exactly how that class of error
ships. The axis rounds up to 1, 2 or 5 times a power of ten, the same ladder
charting libraries use, so the labels read as money at any data scale.

Light mode is the same page — the tokens change, nothing else does:

![The Overview in light mode](../../docs/screenshots/dashboard-light.png)

### 📄 Bills (`/bills`)

![The bills list grouped into Late, Later and Paid, with a natural-language add box at the top](../../docs/screenshots/bills.png)

The list is **grouped by when a bill falls due** — Late, Later, Paid — rather than
paged, each group carrying its own count and total. There is no pager and there
are no sortable headers: the page asks the server for one page at
`BillQuery.MaxPageSize` in due-date order and groups what comes back, because the
grouping *is* the sort and a second ordering control would only let the two
disagree.

- **Add a bill in words** — `Verizon 89.20 fri` goes to
  `POST /restapi/BillDtos/parse`, which reads the line back to you *without*
  creating anything. You correct the reading, and the bill is created through the
  ordinary `POST` — so a misread costs a keystroke rather than a row to hunt down
- **Edit in place** — payee, due date and amount are `InlineEdit` fields: click
  one, type, and the row saves itself. The create modal survives only for a bill
  you are entering from scratch
- **The status pill asks first** — it flips a bill between paid and unpaid, which
  is a write sitting where the cursor lands by accident, so the first click arms
  it and the second commits
- **Bulk actions** — select rows and a bar appears *above* the list, showing the
  count and total and marking the lot paid in one call. It sits above rather than
  below because it acts on what is under it, and it is `position: sticky`, so it
  rides at the top of the viewport while the list is long and settles above it when
  the list is short. That requires the viewport to be the scrollport: an
  `overflow-x: hidden` on the content pane had quietly made every page its own
  scroll container — CSS promotes the other axis from `visible` to `auto` the
  moment one axis is `hidden` — and the bar was sticky against a box that could
  never move, so it scrolled away with the rows. `overflow-x: clip` gives the same
  horizontal clamp without creating a scroll container
- **All / Unpaid / Overdue / Paid filters** with a live overdue count, plus
  free-text search on payee
- **Toasts** for every write, **loading indicators** during every API call, and a
  reload that dims the list rather than blanking it
- Errors surface as a toast plus an inline retry rather than tearing down the
  circuit

Filtering, searching and the due-date ordering are query-string parameters on
`GET /restapi/BillDtos`, so Postgres does that work rather than this page. Two
things follow:

- **The search box is debounced by 300 ms.** Every keystroke is a database query
  otherwise.
- **Responses can arrive out of order.** A slow request landing after a fast one
  would put the wrong rows on screen, so each load takes a generation number and
  a response that is not the newest is dropped.

Selecting rows, with the bulk bar above them:

![The list filtered to overdue bills, with two selected and the bulk action bar above them](../../docs/screenshots/bills-overdue.png)

Concurrent writes are kept off each other: a bill already being written by its own
row is excluded from the bulk call, so the two paths cannot race on the same row.

**Repeating bills** reach the page in four places:

<img src="../../docs/screenshots/repeat-sheet-phone.png" width="300" alt="The repeat sheet on a phone: Repeats every month, Pays itself ticked, and the date of the next bill">

- **A Repeats chip in the add box.** `Rent 1850 1st monthly` shows
  an **Every month** chip (titled Repeats) beside the payee, amount and date, and the chip is a
  select, so a misread frequency is one tap to correct. It wears the same
  outlined pill as the other three, and drops to its own line at 390px, because
  a native select is as wide as its longest option
- **A ↻ button on every row**, lit while the bill repeats. Its title says how:
  "Repeats every 2 months — Rent". It opens the **sheet** (`RepeatSheet`), which has
  `SplitPicker` and (when paid) **Paid by** in shared spaces, *Repeats*,
  *Pays itself*, **Autopay paid by** (in shared spaces when *Pays itself* is
  checked), *Charged to a card* and a preview line — "Next bill: …", "Adds 3
  bills: …" — built from the same `RepeatSchedule` the API uses, so the two cannot
  disagree about a date. For a bill that already repeats the preview shows the
  server's `nextDueDate`, which is the schedule as saved, so a change made in the
  sheet shows after Save. *Stop repeating* asks first and removes the unpaid bills
  due after today; paid and late ones stay. With Pays itself ticked, the preview
  adds "The one already due is marked paid." or "The 2 already due are marked
  paid." when some of the new bills are due today or earlier. For a
  non-repeating, non-card-payment bill when you belong to more than one space,
  the sheet also shows a **Space** dropdown to move the bill to another space
  (disabled if you pick a repeat schedule, if locked by a former member, or if
  the bill was paid by someone else in a shared space)
- **" · pays itself" on rows** that will be paid by themselves and are still ahead:
  "in 3 days · pays itself", and "pays itself" alone more than a week out. A bill
  due today reads just "due today": a series that pays itself is paid the moment
  it is read on or after its date, so one still unpaid is one you un-paid
- **Shared row labels & locks** — in shared spaces, `BillGroup` displays
  `N ways · paid by {name}` and a `locked` tag when `IsLockedByFormerMember` is
  true (disabling inline amount edits, unpaying, and delete while keeping
  payee, due date, and category editable)
- **Fields in the New bill form:** Repeats, Pays itself, Charged to a card, and
  (in shared spaces) `SplitPicker` plus **Paid by** when marked already paid or
  set to pay itself, so a bill can start a series, be split, or be charged to a
  card as it is created

When the API refuses a write, the toast shows its own sentence — a schedule that
is out of range, a bill too far back, a bill that is both a card payment and
charged to a card, a date the series already has a bill on — rather than a
general "could not save". A stale series version still says the bill was changed
by someone else, because that one is fixed by reloading.

### 🛍️ Spending (`/spending`)

<img src="../../docs/screenshots/spending-phone.png" width="300" alt="The Spending page on a phone: the month's total and what is pending, categories ranked by cost, and the month's purchases">

A month of purchases, where the money went, and what is still on credit. It sits
between Bills and Reports in the sidebar.

- **Two figures** — **Spent** for the month, with the purchase count as its
  note, and **Pending · all months**. Pending is what is still on a card; it is
  in the month's spent figure too, but the pending figure does not reset on the
  1st
- **Where it went** — `CategoryBreakdown` ranks the month's categories by cost,
  each with its share of the month
- **The purchases** — `ExpenseGroup` lists them newest first, a month to a
  group, each with an items toggle to show what was on the receipt (and in
  shared spaces, split count, `paid by {name}`, and a `locked` tag when a
  former member is involved); tapping a
  row opens it for editing. Narrow them with the All / Pending chips and a
  category filter. A pending row carries a pill that asks before it marks the
  purchase paid, the same arm-then-commit the Bills page's status pill uses;
  select several (non-locked standalone rows) and the bulk bar above the list
  marks them paid or deletes them together
- **Search** reaches store names and item names, across every month. While you
  are searching, the month switcher, the figures and the category ranking are
  hidden, because the results are not from one month; the list says when it is
  showing the newest 200 of more
- **Add and edit** — `ExpenseForm` opens as a modal that fills a phone screen.
  It takes a store, date, total, category, whether it is paid, and any number of
  items; an item's amount can be negative for a discount line. In shared spaces,
  it also includes a **Paid by** select and `SplitPicker` (disabling total, payer,
  split, and delete with a lock note when `IsLockedByFormerMember` is true, while
  keeping store, date, category, and items editable when total matches). When
  you belong to more than one space, editing or adding a standalone expense also
  shows a **Space** dropdown to move it between spaces (disabled when locked by
  a former member, or with "Only {payer} can move this." when someone else paid
  it in a shared space)
- **From a bill** — a bill marked paid shows up here, tagged "from bill". Tapping
  it opens a date-only form: the store, total and category are shown as text,
  because the bill owns them (the API would answer 409 to a full edit or a
  delete, so the form does not offer either), and only the date can change. It
  has nothing to select. Change the bill and the rest of the expense follows;
  the date you chose stays

Categories are picked with `CategoryPicker`, a native `<select>`, so a phone
gets its own picker rather than a menu drawn in markup. In your Personal space,
the Bills page uses the same component on each row with "Credit card payment" as
a last choice (and a checkbox in the New bill modal): a bill marked that way
wears a dashed outline on its picker, and paying it records no spending. Picking
a category again unmarks it. That choice is hidden in shared spaces because
credit card accounts are personal.

The page's own buttons, chips, checkboxes and pickers are all at least 44px
tall.

**Scan receipt** sits beside **Add expense**. It is a `<label>` around an
`InputFile` (`accept="image/*"`, `multiple`, no `capture`), so the phone offers
its own Take Photo / Photo Library chooser and there is no script of ours
involved. What is chosen goes to `ReceiptScanSheet`, which:

- shrinks each photo in the browser with `IBrowserFile.RequestImageFileAsync` —
  a JPEG of at most 1600px to read and store, and one of 240px for the
  thumbnail — which is also what turns an iPhone's HEIC into a JPEG
- shows up to four thumbnails in order, each with an × to drop it, and
  **Add another photo** while there is room
- on **Read receipt**, sends them to `POST /restapi/receipts/read` and says
  "Reading your receipt…" until the reading is back

The reading opens in `ExpenseForm`, the same form **Add expense** uses, with the
thumbnails above the fields, "Read from your receipt — check it before saving.",
the model's note if it left one, and a warning when you may already have the
expense. A receipt that could not be read opens the form empty with the photos
and the reason. Reading stores nothing, so cancelling at any point leaves
nothing behind.

Saving creates the expense and then uploads the photos, which stay in the page's
memory until that succeeds. If the upload fails the expense is kept, and a
notice above the buttons offers **Try again** — the upload only, never a second
expense — or **Discard**.

<img src="../../docs/screenshots/receipt-photos-phone.png" width="300" alt="The edit form of a scanned expense on a phone, with its receipt photos above the fields">

An expense with photos shows a receipt icon on its row. Its edit form shows the
photos; tapping one opens it full size in a new tab, and each has a delete
button that asks first.

The browser never holds the API token, so an `<img>` cannot point at the API.
`GET /receipt-photo/{id}` (with `?spaceId={id}` when a space is active) is an
endpoint of this app, behind its sign-in cookie:
it fetches the photo from the API with the signed-in user's token and `X-Space-Id`
header and streams it back with the same content type and
`Cache-Control: private, no-cache`, because a photo can be deleted and the
browser should ask again rather than show it from its cache. It
is the `/reports/bills.csv` pattern again — a plain request with no circuit,
whose token comes from `HttpContext.User`.

![The Spending page on a desktop](../../docs/screenshots/spending.png)

**Import** sits beside **Scan receipt** in your Personal space (hidden in shared
spaces because bank accounts are personal), with **Add expense** under both on a
phone. It opens `ImportSheet`, full screen on a phone and a centred dialog on a
desktop, in three steps:

- **From and File** — a select of your bank accounts ending in **+ New
  account…**, which adds one in place (a name, and Chequing or Credit card). The
  **⋯** beside it renames or deletes the chosen account; deleting asks first and
  keeps the expenses it imported. Choosing a `.csv` reads it at once. The file
  is sent to the API as `statement.csv`, whatever its own name.
- **Is this right?** — shown when an account's file has a shape it has not
  confirmed: the first five rows as read, each column with its first value and
  a role, the date order, and for one amount column which way money out is
  signed. Each change reads the file again.
- **Preview** — New, Already recorded and Left out as groups with counts, and
  a ticked total for New and Already recorded, New open. A row's tick follows
  the rules in `ImportPreviewRow`; in New the store name is an `InlineEdit` and
  the category a `CategoryPicker`. **Import {n}** stays in view at the foot of
  the sheet.

After Import the sheet closes, a toast says what happened ("Imported 3 · joined
2 · 1 bill paid"), and the page reloads. A refusal shows the API's own sentence
in the sheet, which stays open, with **Read again** when something changed.

A refund is an expense with a negative total. The form's **Refund** tick stores
it that way, and the list shows it as **−$42.99** with a *refund* tag.

#### Phone first

The Spending page's base CSS is the 390px layout, and it widens with `min-width`
container queries. That is the opposite of the older pages, which are written
for a wide card and narrow with `max-width` queries. The page's root is a
`container-type: inline-size` like theirs, so it still asks how much room it has
rather than how big the window is — but it asks from the small end, and the
phone layout is the one that is never overridden.

### 📊 Reports page (`/reports`)

Everything on this page is scoped to one date window, picked from presets — All
time, This year, Last 6 months, Last 3 months, Next 3 months — with a caption
spelling out the exact dates, because "Last 6 months" alone does not say whether
today is in it.

![The reports page: range presets, four headline figures, the typical bill, paid rate by month, and a ranked payee breakdown](../../docs/screenshots/reports.png)

- **Four headline figures**: total billed, paid, outstanding and overdue, each
  with a note underneath saying what it is made of. They count up on load and
  replay whenever the range changes
- **The typical bill** — median, mean, and the largest with its payee. Median
  first, because a single large bill drags the mean somewhere no bill actually is
- **Bill sizes as a sentence** — "Fifteen of 23 bills sit between $250 and $499 —
  that band is 86% of the money." A chart of the bands was a lot of ink for one
  fact
- **Paid rate by month** — the share of each month's money that has actually been
  paid, one block per month with the month's total underneath
- **Who you owe** — every payee ranked by outstanding, with a running share of
  the total and a sentence naming how few payees account for most of it
- **CSV export** of the current range

Bills with no due date cannot be placed on a timeline, so any bounded window
drops them — and the page says how many it left out rather than quietly
under-reporting.

Presets rather than a pair of date pickers: every section has to agree on one
window, and a free-form range gives a hundred ways to ask a question nobody asks.

### 📥 CSV export

For **Pro** accounts, the Export CSV button is a plain
`<a href="reports/bills.csv?range=..." download>` (carrying `&spaceId={id}` when
a space is active) pointing at a Minimal API endpoint mapped in this app's own
`Program.cs` (while Free accounts see **Export CSV · Pro** linking to
`/billing?upgrade=csv_export`). It re-parses the range through the same
`ReportRanges` helper the page uses, and forwards `spaceId` as `X-Space-Id`, so
an export can never cover a different set of bills or a different space than the
page it was downloaded from.

That endpoint calls `BillService.GetExportInRangeAsync`, which hits the API's
Pro-only `GET /restapi/BillDtos/export` endpoint rather than filtering or paging
through the list endpoint here: Postgres does the filtering and due-date
ordering in one call, `/reports/bills.csv` redirects `402 Payment Required`
responses to `/billing?upgrade=csv_export`, and unknown/non-member spaces return
**404**.

The file is RFC 4180 with CRLF line endings and a UTF-8 BOM — Excel on Windows
otherwise decodes it as the system code page and mangles any payee name that is
not pure ASCII. Dates go out as ISO `yyyy-MM-dd` and amounts as bare numbers, so
a spreadsheet parses and sums them instead of treating `$1,234.56` as text. Payee
names are quoted when they need to be; "Sanford, Turcotte and Farrell" unquoted
would silently shift every later column of that row by one.

### 📱 Narrow widths

<p>
  <img src="../../docs/screenshots/bills-phone.png" width="300" alt="The bills list on a phone: rows folded onto two lines, payee and amount above, due date, status and delete below">
  <img src="../../docs/screenshots/reports-phone.png" width="300" alt="Reports on a phone: Refresh beside the Light/Dark switch with Export CSV on its own line, the range presets as a wrapped grid, and the four figures two across">
</p>

The bills list and Reports at 390px: rows folded onto two lines, the figures two
across, the presets wrapped into a grid, and Refresh left beside the colour mode
with Export CSV on the line below.

Every screen works down to 320px — the narrowest phone still in use — and it is
checked by measurement rather than by eye: at each width, nothing may stick out
past the viewport, and no box may be wider than the box it sits in.

**Container queries, not media queries**, everywhere the question is about a
component rather than the window. The distinction is load-bearing here because
the sidebar takes 16rem of the page and none of the viewport: a 900px window is
596px of content with the sidebar open and 780px with it railed. A media query
gives both the same answer, and one of the two answers is wrong. So the cards ask
how much room *they* have — `.group`, `.reports`, `.bills`, `.overview` and the
chart components are all `container-type: inline-size`, and their thresholds are
in `rem`, so they move with a reader who has turned their text up.

Three exceptions are deliberately media queries, because they genuinely are about
the window: the sidebar becoming a drawer, the mobile top bar appearing, and the
bulk bar's sticky offset clearing it. All three sit at 640.98px and have to
agree.

What actually changes:

- **A bills row folds onto two lines** below 40rem of card — who and how much,
  then when, what state it is in, and the way to be rid of it. Every cell keeps
  its markup and its behaviour; the two lines are a placement, not a second row
  component
- **The bulk action bar folds** below 26rem, with the two buttons wrapped in one
  element so they move as a pair and keep the right edge they sit against in the
  wide bar. Auto margins do not participate in line-breaking, so a bare
  `flex-wrap` would have dropped *Clear* onto the second line alone
- **The Overview goes to one column** below 56rem of row — the width at which the
  aging card stops being wide enough for "Over 90 days late · 5 bills ·
  $1,732.78" on one line, which is the whole reason that card has a column
- **The report figures** go four across, then two, then one; the range presets
  become a two-column grid whose dividers are rewritten so a wrapped row's edges
  do not double the control's own border
- **The paid-rate strip shrinks its type twice** rather than wrapping. It is a
  shape to read across, and wrapping it would make it two shapes
- **The timeline's axis labels moved out of the SVG** into HTML, so they stay at
  a readable size instead of scaling with the viewBox
- **The Reports header drops Export CSV to its own line** below 24rem of column,
  rather than the colour-mode switcher. Reports carries one control more than the
  other two pages, and whatever is last in the markup is what wraps — which left a
  two-tab segmented control sitting alone under the buttons, reading as something
  that had come loose from the header. Sending the link down instead leaves Refresh
  beside the colour mode, the same header shape the other two pages already show at
  that width, and what wraps is a plain button that looks no different for being on
  its own line. Between there and about 1070px the same control was orphaned for a
  different reason — the head is a row at those widths and both sides were shrinking
  in proportion — so the buttons now hold their width and the lede takes the
  squeeze, since a sentence takes another line and reads the same while a row of
  buttons breaks

Since the thresholds are asked of the card and not the window, a wide window with
the sidebar open gets the narrow layout exactly where it needs it — the same
rules cover a phone and a cramped column on a desktop.

### 🧭 Sidebar navigation

Two independent behaviours, because the sensible defaults at the two breakpoints
disagree:

- **Wide** — always on screen, collapsible to an icon rail. Collapsed, each
  icon's `title` names its destination
- **Narrow** — an overlay drawer that starts closed, opens from a hamburger in
  the top bar, and closes on navigation or on a tap outside

### 🔄 Real-time UI updates

A custom **BillEventService** notifies pages when bills change — event-driven, no
polling and no timers. Every page subscribes, so a bill created on one page
updates the others without a manual reload, and publishing once is enough because
the publishing page is a subscriber too.

### 🏗️ Backend API

A RESTful ASP.NET Core Minimal API (`/restapi/BillDtos`) supporting GET, POST,
PUT, and DELETE. See the [API README](../../BillsMinimalApi/README.md).

`BillService`, `ExpenseService`, and `BalanceService` forward the active space
from `SpaceState.ActiveSpaceId` via the `X-Space-Id` header (or `?spaceId=` on
the HTTP proxy endpoints `/reports/bills.csv` and `/receipt-photo/{id}`);
`SpaceService`, `ImportService`, and `BillingService` call user-scoped routes
(`/auth/me`, `/restapi/spaces`, `/restapi/invites`, `/restapi/bank-accounts`,
`/restapi/imports`, `/restapi/billing`) without `X-Space-Id`. Data is
scoped server-side by an EF Core global query filter, so asking for a space you
do not belong to or an item in another space comes back **404**, which
`BillService` already handles as "it's gone".

Writes go through `BillService`, which returns a `BillWriteResult` rather than a
bool: the UI has to say something different for "you lost a race, reload" (409,
which the API returns when the concurrency token is stale), "bad input" (400),
"it's gone" (404), and "the API is unreachable". A 409 or 404 also triggers a
refresh, because whatever is on screen is now wrong.

`BillService.GetExportInRangeAsync`, `ExpenseService`, `SpaceService`, and
`ImportService` also parse HTTP `402 Payment Required` payloads via
`QuotaError.TryReadAsync` so quota-gated flows render inline upgrade prompts
instead of generic error toasts. Receipts go through `ExpenseService` too:
`ReadReceiptAsync` returns a `ReceiptReadResult` handling both `402` (monthly
scan quota) and `429` ("Too many receipts read in the last hour — try again
later."), and `UploadPhotosAsync` and `DeletePhotoAsync` return
`ExpenseWriteResult` (carrying `QuotaError? Quota` on `402`).

## 🧩 Tech stack

### Frontend

- **Blazor Server (.NET 10)**
- **Bootstrap 5.3.8**, the **Phosphor** icon font and **Inter**, all vendored
  under `wwwroot/` — no NuGet packages, no CDN, no npm
- **Design tokens** in `wwwroot/css/tokens.css`; component styles are scoped
  `.razor.css` files
- **Blazor `EditForm` validation**
- **Event-driven updates using a pub/sub service**
- **Two small scripts of our own**: `wwwroot/js/theme.js` (so the theme is on
  `<html>` before first paint) and `wwwroot/js/spaces.js` (for `localStorage`
  space persistence and invite clipboard copy)
- Charts are hand-rolled inline SVG — no charting library, and no JS charting or
  UI dependencies anywhere else

### Backend

- **ASP.NET Core Minimal API (.NET 10)**
- **HttpClient-based `BillService`**
- **Cookie authentication**, carrying the API's JWT as a claim — Razor Pages for
  sign-in, `[Authorize]` on `_Host` for everything else
- **`BillsMinimalApi.Contracts`** — query and response shapes referenced by both
  this app and the API, so `BillQuery` writes the query string that the endpoint
  parses back into a `BillQuery`

---

## 📡 Event-driven updates

A scoped service notifies components:

```csharp
public class BillEventService
{
    public event Action? OnBillsChanged;
    public void NotifyBillsChanged() => OnBillsChanged?.Invoke();
}
```

Scoped, not singleton. In Blazor Server, scoped means per-circuit — one browser
tab — which is the intended semantics here. As a singleton it would fire
`OnBillsChanged` on every connected circuit and hold references to components
from circuits that had already ended.

`ToastService` is scoped for the same reason: it holds the live toast list and
raises `OnToastsChanged`, which `ToastHost` renders as Bootstrap `.toast` markup
from `MainLayout` — outside `@Body`, so a toast survives navigation between
pages. Toasts dismiss themselves after four seconds.

---

## ✅ What is here

- [x] Sign in, register (with optional display name), edit display name, and sign
      out — cookie auth carrying the API's bearer token, with every page,
      `/receipt-photo/{id}`, and the CSV endpoint closed to anonymous visitors
- [x] Shared spaces — space switcher (phone top bar + desktop sidebar,
      remembered in `localStorage`), Manage Space sheet (rename, members,
      single-use 7-day invite links, leave with `$0.00` balance guard and
      last-member delete guard), `/join/{token}` invite flow, moving
      non-repeating bills and standalone expenses between spaces, shared-space
      splits (`SplitPicker`) and editable payers (`ExpenseForm`, New Bill modal,
      `RepeatSheet`), Overview `BalancesCard` & `SettleUpSheet`, and
      departed-member lock UX (with zero split/payer/balance UI in Personal)
- [x] Overview built around one sentence: what you owe, how much of it is late,
      how old the oldest is, what lands in the next 30 days
- [x] Overdue as a derived first-class state — filter, count, aging strip,
      relative due dates
- [x] Bills grouped by when they fall due, with per-group counts and totals
- [x] Inline editing of payee, due date and amount
- [x] A status pill that arms before it commits, so a stray click cannot flip a
      bill
- [x] Natural-language add box, parsed server-side and shown back before anything
      is created
- [x] Multi-select with a bulk action bar above the list
- [x] Spending — a month of purchases with items, a category ranking, pending on
      credit, and search by store or item across every month; paid bills count
      as spending
- [x] A category on every bill, and a "Credit card payment" choice in its row
      picker that keeps it out of the ledger
- [x] Reports — headline figures, the typical bill, size bands, paid rate by
      month, and who you owe
- [x] CSV export of the selected report range (Pro-only, with `Export CSV · Pro`
      and `/reports/bills.csv` redirecting Free accounts to `/billing?upgrade=csv_export`)
- [x] Billing & Usage (`/billing`) — Free vs Pro comparison, live monthly usage
      meters, Stripe Hosted Checkout + Customer Portal, and inline `402` quota
      upgrade prompts across receipt scanning, photo uploads, shared spaces,
      space invites/joins, and bank accounts
- [x] Light and dark, chosen at the top of every page and applied before first
      paint
- [x] Counting animation on the Overview figure, replayed on every refresh
- [x] Toasts for every write, and loading indicators during API calls
- [x] Collapsible sidebar rail, and an overlay drawer at narrow widths
- [x] Every screen down to 320px, laid out against the width of the card rather
      than the width of the window

**Removed by the redesign**, so that a reader coming from an older revision is
not looking for them: sortable table headers, the pager, the sort dropdown, and
the paid-vs-unpaid donut. Sorting and paging still exist in the API — see
`BillQuery` — the list page simply asks for one full page ordered by due date and
groups it.

The old Bootstrap table's phone card layout is gone too, but not unreplaced: a
narrow bills row now folds onto two lines in the grid itself. See
[Narrow widths](#-narrow-widths).
