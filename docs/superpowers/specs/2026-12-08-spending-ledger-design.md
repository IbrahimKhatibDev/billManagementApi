# Spending ledger — design

**Date:** 2026-12-08
**Branch:** `spending-ledger`
**Build targets:** `BillsMinimalApi`, `BillsMinimalApi.Contracts`, `bills-frontend/BillsFrontEndBlazor`

## Goal

Turn the bills tracker into something that records **all** spending: purchases entered by hand, with
optional line items, sorted into a fixed set of categories, plus every bill once it is paid. The
result is a searchable record of what was bought, where, when and for how much, with per-category
totals for each month.

The app is used mainly on a phone, so the new screens are designed phone-first.

## Where this sits

The request ("host it, photograph receipts, sort spending into categories, track costs") is five
projects. Each gets its own spec → plan → build cycle, in this order:

1. **Spending ledger** — this document.
2. **Receipt scanning** — photograph a receipt; a model reads store, date, total, category and items;
   you confirm the reading; it saves a paid expense.
3. **Repeating bills** — rent and subscriptions set up once and recorded every month.
4. **Bank CSV import** — upload a debit or credit card export; rows matching something already
   recorded are joined to it rather than duplicated.
5. **Hosting** — real secrets, HTTPS, no public demo account or open registration, database backups.

Optional, unscheduled: a phone-first pass over the existing Overview, Bills and Reports pages. It is
a restyle, so it is its own change.

This spec has to leave room for 2–4 without building any of them. Where a decision below exists for
their sake, it says so.

## Decisions taken before design

| Question | Answer | Consequence |
|---|---|---|
| What is spending for? | A searchable record first; category totals second | No budgets. Search covers item names, not just stores. |
| Line items? | Yes, optional | Each item is a name and a price. The total is stored separately and is the figure that counts. |
| Category per receipt or per item? | Per receipt | One category per expense. A mixed Target run is one category. |
| Where do categories come from? | A fixed list in code | No settings screen. The receipt scanner (project 2) gets a known list to choose from. |
| Do paid bills count as spending? | Yes — all spending is tracked | Paying a bill records an expense. |
| Same charge arriving twice (receipt + bank row, bill + bank row)? | One entry per real charge; the import matches and joins | One ledger table, so project 4 has one table to match against. |
| Architecture | One `Expense` table; paying a bill writes a row to it | Not a query-time union of two tables, and not a rewrite of `Bill` into a general transaction. |
| Credit card purchases | Every expense is **paid** or **pending**. Pending = on a card not yet paid off. Pending still counts as spending. | Receipts, paid bills and manual entries default to paid. Bulk "mark paid". Project 4 imports debit rows as paid and credit rows as pending. |
| Paying the credit card bill itself | A bill can be ticked **credit card payment**; paying it records no spending | Avoids counting card spending twice. Pending charges are cleared with "mark paid". |
| Device | Phone first | New screens built at 390px first, then widened. |

## Data model

### Categories

An enum in `BillsMinimalApi.Contracts`, `SpendingCategory`, with a display name for each member. It
lives in Contracts because the API validates against it and the Blazor app renders it.

| Member | Shown as |
|---|---|
| `Groceries` | Groceries |
| `Dining` | Dining |
| `GasTransport` | Gas & Transport |
| `Shopping` | Shopping |
| `Household` | Household |
| `Health` | Health |
| `Entertainment` | Entertainment |
| `Travel` | Travel |
| `Housing` | Housing |
| `Utilities` | Utilities |
| `Subscriptions` | Subscriptions |
| `Insurance` | Insurance |
| `Other` | Other |

The last four before `Other` exist because bills now feed the ledger and most bills belong there.

Stored as the member **name** (EF `HasConversion<string>()`, max length 32), not its number. Adding a
category is then a code change with no migration, and reordering the enum cannot silently re-file
existing rows.

### `Expense` (new)

| Property | Type | Notes |
|---|---|---|
| `Id` | `long` | |
| `OwnerId` | `string` (450) | Stamped from the token in `StampAuditFields`, exactly as `Bill.OwnerId` is. FK to `AppUser`, cascade. |
| `Merchant` | `string` (255), required | Shown as "Store". For a bill-made expense, the payee. |
| `Date` | `DateTime` (UTC, date only) | Same `timestamptz` conversion as `Bill.DueDate`. |
| `Total` | `decimal(18,2)` | What was paid. Never derived from the items. |
| `Category` | `SpendingCategory` | |
| `Paid` | `bool` | `false` = pending on credit. |
| `BillId` | `long?` | Set only for an expense recorded by paying a bill. **Unique** index — at most one expense per bill. FK to `Bill`, `OnDelete(Cascade)`, so deleting a bill removes its expense at the database level. |
| `Items` | `List<ExpenseItem>` | Owned collection (`OwnsMany`, own table). |
| `Version` | `int` | Concurrency token, as on `Bill`. |
| `CreateTime`, `UpdateTime` | `DateTime`, `DateTime?` | Stamped as on `Bill`. |

- Global query filter `e => e.OwnerId == _currentUser.Id`, the same fail-closed rule `Bill` has.
- Index `(OwnerId, Date)` — every list and summary query is "this user, this month".
- `StampAuditFields` is extended to cover `Expense` the way it covers `Bill`: version 1 on insert,
  owner from the token, `UpdateTime` on modify, `OwnerId` never modified.

### `ExpenseItem` (owned by `Expense`)

| Property | Type | Notes |
|---|---|---|
| `Position` | `int` | Receipt order. |
| `Name` | `string` (255), required | |
| `Amount` | `decimal(18,2)` | The line's price. May be negative (coupons, discounts). Quantity is folded in: "2 @ 3.49" is one item at 6.98. |

Owned rather than a free-standing entity because an item has no life outside its expense: it is
loaded with it, replaced with it, and deleted with it. That also means the owner's query filter
covers it — there is no separate filter to forget.

### `Bill` (changed)

| Property | Type | Notes |
|---|---|---|
| `Category` | `SpendingCategory` | Default `Other`. Existing rows migrate to `Other`. |
| `IsCardPayment` | `bool` | Default `false`. A bill that pays off a credit card. |

`BillDto` gains both. `BillMapper.ApplyEditableFields` copies both.

## Rules: how a bill becomes spending

A bill **should have** an expense exactly when `Paid && !IsCardPayment`.

When it should, the expense is:

| Expense field | Value |
|---|---|
| `Merchant` | `bill.PayeeName` |
| `Total` | `bill.PaymentDue` |
| `Category` | `bill.Category` |
| `Paid` | `true` |
| `Date` | Today (`UtcDateTime.Today`) **when the expense is created**. Never changed by later edits to the bill. |
| `BillId` | `bill.Id` |
| `Items` | none |

Every write to a bill reconciles against that rule:

| Before → after | Action |
|---|---|
| should not → should (marked paid; card tick removed from a paid bill; created already paid) | Add the expense, dated today |
| should → should (payee, amount or category edited on a paid bill) | Update `Merchant`, `Total`, `Category` on the existing expense. Leave `Date`. |
| should → should not (marked unpaid; card tick added to a paid bill) | Remove the expense |
| bill deleted | Expense removed by the FK cascade |

The decision is a pure function in the API project — given the bill and its current expense (or
none), return what to add, change or remove — so it is unit-tested without a database. The bill
`POST` and `PUT` handlers call it and then make one `SaveChangesAsync`, so the bill and its expense
commit in one transaction. Every route that changes a bill's paid status goes through those two
handlers; the Bills page's bulk "mark paid" is a series of `PUT`s.

**Bill-made expenses are read-only from the ledger.** `PUT` or `DELETE` on an expense with a
`BillId` returns **409** with "This was recorded by paying a bill — change the bill instead." The
Spending page never offers either action on one.

**Backfill.** The migration that adds these tables inserts an expense for every bill that is already
paid. It is dated the bill's **due date**, because nothing recorded when the bill was actually paid,
and categorised `Other`, since every existing bill migrates to `Other`.

**Seeder.** On a fresh database the seeder runs after the migration, so the backfill sees no bills.
The seeder therefore creates the expenses for the paid bills it seeds by applying the same rule.
It also seeds the demo account about 30 generated purchases over the last three months: a spread of
categories, some with items, a few pending. Without them the Spending page has nothing to show on
first look.

## API

A new group, `/restapi/expenses`, with the same conventions as `/restapi/BillDtos`: authorization
required, scoped by the query filter, **404** (never 403) for another user's expense.

| Route | Does |
|---|---|
| `GET /restapi/expenses?month=2026-11&search=&category=&pending=` | The expenses for a month, newest first, items included. With `search`, the month is ignored: results come from every month, match on store **or any item name** (case-insensitive `ILIKE`), and are capped at the newest 200 with the total match count returned alongside. `category` and `pending=true` filter in both modes. |
| `GET /restapi/expenses/summary?month=2026-11` | The month's total spent, purchase count and per-category totals (ranked, with each category's share), plus the **all-months** pending total. |
| `GET /restapi/expenses/{id}` | One expense with its items. |
| `POST /restapi/expenses` | Create. Returns 201. |
| `PUT /restapi/expenses/{id}` | Replace the editable fields and the **whole** item list. Version check → 409 on conflict. 409 on a bill-made expense. |
| `DELETE /restapi/expenses/{id}` | Delete. 409 on a bill-made expense. |
| `POST /restapi/expenses/paid` `{ "ids": [...] }` | Mark each listed expense paid. Returns `{ marked, skipped }`. Skipped covers ids already paid and ids that are not yours, and does not say which: a count of "not found" would confirm other users' ids exist. Each marked expense's `Version` is incremented, so a form left open on one gets the conflict rather than overwriting the status. Exists as one call, not a `PUT` per row, because project 4's "mark the whole import paid" may cover hundreds of rows and a `PUT` must carry every item. |

**The pending figure covers every month on purpose.** "How much is pending" is useful as "what I still
owe on cards", and that does not reset on the 1st. The page labels it so ("Pending · all months").

**Month windows** are UTC calendar months, cut from the same "today" the rest of the API uses. The
query shapes (`ExpenseQuery`, `ExpenseSummary`, `ExpenseDto`, `ExpenseItemDto`) live in Contracts,
so the Blazor client builds its query string with the type the server parses it into. That is the
pattern `BillQuery` already follows.

### Validation (400, same problem-details shape as bills)

- `Merchant` required, at most 255 characters.
- `Date` required.
- `Total` greater than 0.
- `Category` a defined `SpendingCategory`.
- At most 200 items. Each item's `Name` required, at most 255 characters. `Amount` may be negative.
- On `Bill`: `Category` a defined `SpendingCategory`.

## Screens

### Spending page (`/spending`, new)

A sidebar entry between Bills and Reports. The page uses the existing look: tokens, cards, pills,
chips, the Refresh button and the Light/Dark switch in the header. It is **laid out for 390px first**.
Wider layouts are added with `min-width` container queries, the reverse of the existing pages'
`max-width` ones.

**Header and figures**
- Title "Spending", the Refresh button and the Light/Dark switch, like every other page.
- Month switcher: `‹ November 2026 ›`. The arrows are thumb-sized. Next is disabled on the current
  month.
- Figures: **Spent** (that month), **Pending · all months**, **Purchases** (that month's count).
  Two across on a phone; one row of three when the card is wide enough.
- Category ranking: the month's categories by total, each with its share, in the style of
  `PayeePareto` on Reports. Full width on a phone, beside the figures when there is room.

**Controls**
- **Add expense**: a full-width button, like "Add bill".
- Search box: "Search stores and items…". While it has text, the month switcher is hidden and the
  list shows results from every month, grouped by month.
- Filter chips: **All** / **Pending** (with count). Category as a native `<select>`.

**List**
- Grouped by month (one group in month mode; several in search mode). Each group shows its count and
  total, like `BillGroup`.
- A row, phone layout: store and total on the first line; date, category and the Paid/Pending pill
  on the second. If the expense has items, the second line also shows "4 items", which expands the
  items in place. A bill-made expense shows a **from bill** tag and has no checkbox.
- The **Pending** pill asks before marking the expense paid, as the bill status pill does. A Paid
  pill is not a button — move an expense back to pending in its form.
- Tapping the row (outside the pill, checkbox and items toggle) opens the edit form.
- Selecting rows raises the existing `BulkActionBar` with **Mark paid** and **Delete**. Mark paid
  makes one `POST /paid`. Delete is one `DELETE` per row, reported with `BulkDeleteOutcome` as the
  Bills page does. Mark paid's result sentence gets an outcome type of its own, alongside
  `BulkPaidOutcome`.
- Every tap target (checkbox, pill, items toggle, chips, arrows) is at least 44px.

**Add / edit form**
- Full-screen on a phone; the usual Bootstrap modal when there is room.
- Fields: Store, Date (native date input, defaults to today), Total (`inputmode="decimal"`),
  Category (native `<select>`), Paid (checkbox, ticked by default).
- Items: an "Add item" button appends a name + price row; each row has a remove button. Below the
  list: "Items add up to $41.20 — $1.97 short of the total" when they differ. This is a hint, never
  an error, because tax and discounts make a gap normal.
- Save and Cancel stay pinned to the bottom of the form while the items scroll.
- Edit opens the same form, filled in. Delete is in the edit form too.

### Bills page (changed)

- Each row gets the bill's **category**, editable in place. `InlineEdit` gains a `Category` kind that
  renders a native `<select>`. On a phone it sits on the row's second line.
- A card-payment bill shows a **card payment** tag where its category would be. The category is kept
  but not shown.
- The new-bill modal gets a Category select and a **Credit card payment** checkbox.
- Bills added from the quick-add text box start as `Other`.

### Unchanged

Overview, Reports and the Reports CSV export. Spending does not appear on them yet.

## Errors

| Situation | Behaviour |
|---|---|
| Validation failure | 400 with field messages. The form shows them beside the fields. |
| Version conflict on an expense | 409 → toast "This expense changed since you opened it", form reloads with the current values. |
| Edit or delete of a bill-made expense | 409 with the "change the bill instead" message. The page never offers it. |
| Mark paid on a selection with some already paid | Marks the rest. The sentence reports how many were marked and how many were skipped. |
| Search matches more than 200 | Newest 200 shown, with "Showing the newest 200 of 534." |
| API unreachable / timeout | The same handling `BillService` already has for its write paths. |

## Testing

**Integration** (`tests/BillsMinimalApi.Tests`, Testcontainers Postgres):
- Expense create / read / update / delete; the item list replaced wholesale on `PUT`.
- Validation: each rule above.
- Ownership: user B gets 404 on user A's expense for GET, PUT and DELETE. A's id passed to
  `POST /paid` by B counts as skipped and is not marked.
- Concurrency: stale version → 409.
- Search matches item names as well as stores, case-insensitively, across months. Cap and total
  count.
- Month window boundaries (last moment of the month, first of the next), category and pending
  filters.
- Summary: month total, count, category ranking and shares, all-months pending.
- `POST /paid`: marked and skipped counts.
- Every bill rule: paying creates; editing payee, amount or category mirrors and keeps the date;
  unpaying removes; deleting cascades; card payment never creates; ticking and unticking card
  payment on a paid bill removes and adds; creating a bill already paid creates; 409 on PUT and
  DELETE of a bill-made expense.
- Backfill: a paid bill present before the migration gets an expense dated its due date.

**Unit** (`tests/BillsMinimalApi.UnitTests`):
- The bill → expense decision function, over every row of the reconcile table.
- Month window arithmetic and the `month=` parse.
- Category ranking and shares (ties, a single category, zero spending).
- The items-vs-total hint sentence.
- The mark-paid outcome sentence.
- `SpendingCategory` display names, and that every member has one.

**On screen:** Playwright screenshots of the Spending page and the changed Bills row at **390px**,
**320px** and desktop width, in light and dark, before calling it done.

## Docs

- Root `README.md`: the Spending page in the UI table and a section with a phone screenshot; the test
  counts.
- `BillsMinimalApi/README.md`: the expense endpoints.
- Frontend README: the Spending page and the phone-first layout.

## Not in this project

Receipt photos and the model call (project 2). Repeating bills (project 3). CSV import and duplicate
matching (project 4). Hosting and production configuration (project 5). Budgets. Editable
categories. Per-item categories. Spending on Overview or Reports. Refunds (negative totals) —
project 4 decides how a refund row in a bank export is represented.

## Decided after the final review (2026-12-09)

The whole-branch review raised gaps that touched real money; the owner settled them before merge.
These override the sections above where they differ.

- **Card payment on existing bills.** A bill row's category picker gains a last choice, **Credit card
  payment**. Choosing it ticks the bill as a card payment (its category becomes Other); choosing a
  category again unticks it. The picker keeps the dashed tag's look while ticked. Without this, only a
  new bill could be a card payment, and every card payment already paid (including those the
  migration backfilled) counted as spending with no way to correct it. In the new-bill modal, ticking
  the box resets the category to Other.
- **The date of a bill-made expense can be changed — only the date.** It still defaults to the day the
  bill was marked paid. `PUT /restapi/expenses/{id}/date` (body: date and version) changes it; later
  edits to the bill keep it. The full `PUT` and `DELETE` on a bill-made expense still return 409. On
  the Spending page a "from bill" row opens a date-only form. Unpaying the bill, or toggling card
  payment, still removes the expense, so a re-paid bill starts again at today's date.
- **Saving into another month shows where it went.** After an add, edit or date change in month mode,
  the page moves to the saved month and the toast names it, so the expense never seems to vanish
  (which invites adding it twice).
- **"Today" stays UTC for now.** A configured owner time zone for "today" and month windows belongs to
  the Hosting project, since it changes the rule for bills too.
- **Follow-ups, not this branch:** move the backfill SQL into the `AddExpenses` migration itself and add
  upper bounds to expense totals and item amounts (both before the first hosted deploy); an app-wide
  pass that brings the phone menu button and the Light/Dark switch to 44px (a restyle of every page,
  agreed separately).
