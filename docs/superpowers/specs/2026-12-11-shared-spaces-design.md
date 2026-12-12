# Shared spaces — design

**Date:** 2026-12-11
**Branch:** `shared-spaces` (Stage 5a from `main` after PR #3 merged, `62d1d43`; Stage 5b from `main` after 5a merges)
**Build targets:** `BillsMinimalApi`, `BillsMinimalApi.Contracts`, `bills-frontend/BillsFrontEndBlazor`

## Goal

Let people pool household or trip bills and spending in shared spaces while keeping personal finances completely separate. Each person signs in with their own account, starts with a private **Personal** space, and can create or join any number of **shared spaces** (Home, Cottage, Banff trip). Inside a shared space everyone sees the same bills, repeating series, expenses, receipt photos, overview, and reports, splits costs evenly among the members involved, sees who owes whom in the fewest payments, and records settle-ups.

## Why now and where this sits

This is **Project 5 of 6** on the roadmap (after Spending ledger, Receipt scanning, Repeating bills, and Bank CSV import; Hosting was deferred to Project 6 so the data model changes before the first hosted deploy).

Today every record (`Bill`, `BillSeries`, `Expense`, `ReceiptPhoto`, `BankAccount`, `BankRow`) belongs to a single user via `OwnerId` and EF Core global query filters (`e => e.OwnerId == _currentUser.Id`). Because sharing touches that ownership boundary across every query, it is designed as **one unified specification** and built in **two shippable stages**:

- **Stage 5a (Spaces & sharing):** Personal-as-a-space migration, display names, space switcher, creating/renaming/leaving spaces, single-use 7-day invite links, shared bills/repeating bills/expenses/photos/overview/reports, moving non-repeating bills and expenses between spaces, and cross-space bank import recognition. Usable on its own for a household or group pooling bills and expenses.
- **Stage 5b (Splits, balances & settle-ups):** Member split checkboxes and payer picker on shared bills, repeating series, and expenses; split labels on rows; net balances and fewest-payments settle-up suggestions on Overview; recording/deleting settle-ups; and the `$0` balance requirement before leaving a space.

## Goals, non-goals, and anti-goals

**Goals**
- Every user has one private **Personal** space (cannot be shared, renamed, or left) plus zero or more **shared spaces**.
- Keep the single-rule privacy guarantee of the original app: one global EF query filter scopes every space-owned table automatically.
- Keep Personal unchanged in UX — no payer picker, no split checkboxes, no balances card, no visual clutter.
- All existing API callers and all 408 existing integration tests keep working without rewriting URLs.
- Phone-first design for all new UI (390px first, then 320px, then desktop) inside the existing visual design tokens and modal/sheet patterns.

**Non-goals**
- Unequal splits (percentages, exact dollar shares, weighted shares) — splits are always even among ticked members.
- Name-only / non-account participants in splits — every member has an account.
- Roles or admin permissions inside a space — every member is equal.
- Shared bank accounts or shared CSV import history — bank accounts and bank rows stay personal.
- Sending invitation emails from the app — links are copied and shared by text/WhatsApp/etc.
- Hosting, Tailscale, registration lock-down, or real-time push sync across browsers (members see changes on refresh/navigation, with optimistic concurrency `409` guarding against silent overwrites).

**Anti-goals**
- Never leak whether a space ID or invite token exists to someone who shouldn't see it (`404` for non-member spaces; uniform generic message for invalid/expired/used/cancelled invite tokens).
- Never let a bank import duplicate a shared expense you already recorded, or let someone else move an item you paid for out of a shared space.
- Never bundle a restyle of existing pages with this feature.

## Decisions taken before design

| Question | Decision | Consequence |
|---|---|---|
| Same login or separate logins? | Separate logins | Each person has an `AppUser` account and joins spaces via invite links. |
| What can be shared? | Bills and expenses (plus repeating series & receipt photos); bank accounts stay personal | `Bill`, `BillSeries`, `Expense`, `ReceiptPhoto` move to `SpaceId`; `BankAccount` and `BankRow` stay `OwnerId`. |
| One household or several groups? | Several spaces (Home, Cottage, Banff trip, etc.) | Dedicated `Spaces` + `SpaceMembers` tables; space switcher in the shell. |
| How does someone join? | Single-use 7-day invite link | Token hashed at rest; `/join/{token}` handles sign-in/register via `ReturnUrl` and joins. |
| View spaces mixed or one at a time? | One space at a time | Space switcher at the top; every page, total, and report reflects only the active space. |
| Balances / who owes whom? | Yes — net totals + fewest payments to settle | Built in two stages from one spec (5a spaces & sharing, 5b splits & balances). |
| Who can be in splits? | Accounts only (no name-only people) | Every split participant and payer is a real `AppUser` member. *(Hosting note recorded for Tailscale access.)* |
| Who is an item split between? | Everyone in the space by default, untick who skipped (even split) | Checkbox row on shared forms; at least 1 member must remain ticked. |
| Personal bills split label? | No — Personal stays unsplit | Zero split UI or labels in Personal. |
| Leaving a space with a balance? | Must settle to `$0` first | Leave refused until net balance is `0.00` (enforced in 5b); last member leaving deletes the space after confirmation. |
| How does bank CSV import treat spaces? | Recognise what you paid across any space; add new rows to Personal | Matching queries across all spaces the caller belongs to; new rows always land in Personal. |
| Architecture | Approach 1: Personal becomes a space too | Single `SpaceId` global query filter; `X-Space-Id` header defaults to Personal. |

## Approaches considered

1. **Personal becomes a space too (chosen).** Every user gets a Personal `Space` (`IsPersonal = true`) created at registration (and backfilled for existing users in one migration). `Bill`, `BillSeries`, `Expense`, and `ReceiptPhoto` replace `OwnerId` with `SpaceId`. Requests pass an optional `X-Space-Id` header (omitting it resolves to the caller's Personal space). Middleware/filter validates membership once per request and populates `ICurrentSpace.Id`; EF global query filters become `e => e.SpaceId == _currentSpace.Id`.
   - *Pros:* Preserves the single fail-closed privacy rule across all endpoints; zero URL rewrites; all 408 existing integration tests keep working unmodified; cross-space queries (bank import) are explicit via `IgnoreQueryFilters()`.
   - *Trade-off:* One data migration to move existing rows into Personal spaces, and `X-Space-Id` header / `?spaceId=` propagation in Blazor services and proxy endpoints (`/reports/bills.csv`, `/receipt-photo/{id}`).
2. **Keep `OwnerId` and add nullable `SpaceId`.**
   - *Rejected:* Splits every query, filter, index, and endpoint into two branches ("mine and personal, or in a space I belong to"), creating ongoing bug surface and asymmetric behavior.
3. **Put `spaceId` in every route URL (`/spaces/{spaceId}/bills`, etc.).**
   - *Rejected:* Forces rewriting every endpoint, every Blazor service URL, and most of the 408 existing integration tests with no user-facing benefit.

---

## Detailed design

### 1. Spaces, members, and display names

#### Display names *(author's call — starts in 5a)*
`AppUser` currently stores only `Email` / `UserName`. Add `DisplayName` (`string`, required, max 60 chars) to `AppUser`:
- **Registration (`POST /auth/register` and `/Account/Register`):** optional `DisplayName` field (trimmed, 1–60 chars if provided). If omitted or blank, defaults to the local part of `Email` before `@`, trimmed to 60 chars.
- **Migration:** backfills existing users' `DisplayName` from the part of `Email` before `@` (e.g. `demo@billsapp.dev` → `demo`; `DbSeeder` sets `"Demo"` for newly created demo user).
- **Editing:** `PUT /auth/me` (authenticated) lets the signed-in user update their `DisplayName` (1–60 chars after trimming) and `GET /auth/me` returns `{ id, email, displayName }`. In Blazor, tapping the user name in the sidebar/account menu opens a small inline or modal rename for display name.
- **Display rule:** Everywhere a member is shown (`paid by Sam`, balances, member list), show `DisplayName`. If two members in the same space happen to share the exact same `DisplayName` (case-insensitive), disambiguate in the UI by appending ` (email)` next to the colliding names.

#### Space entity & rules
- **`Space`:**
  - `Id` (`long`, PK)
  - `Name` (`string`, required, 1–60 chars after trimming)
  - `IsPersonal` (`bool`, immutable)
  - `Version` (`int`, concurrency token, starts at 1)
  - `CreateTime` (`DateTime`, UTC), `UpdateTime` (`DateTime?`, UTC)
- **`SpaceMember`:**
  - Composite PK `(SpaceId, UserId)`
  - `SpaceId` (`long`, FK → `Spaces`, Cascade)
  - `UserId` (`string`, max 450, FK → `AppUser`, Cascade)
  - `JoinedAt` (`DateTime`, UTC)
  - Unique filtered index on `Spaces` / `SpaceMembers`: each user has **exactly one** Personal space. Enforced by a `PersonalOwnerId` (`string?`, max 450, FK → `AppUser` Cascade, unique filtered index where `PersonalOwnerId IS NOT NULL`) on `Spaces` (null for shared spaces, set to `UserId` for Personal). This guarantees at the database level that a user can never end up with two Personal spaces, and makes resolving a user's Personal space an O(1) indexed lookup.
- **Personal space:** created automatically inside `POST /auth/register` (same transaction / immediately after `CreateAsync`, before returning the JWT) and by `DbSeeder` for `demo@billsapp.dev`. Named `"Personal"`, `IsPersonal = true`. Cannot be renamed, invited to, or left (`400`).
- **Shared spaces:** any user can create a shared space (`POST /restapi/spaces`, body `{ name }`), becoming its initial member. Any member can rename it (`PUT /restapi/spaces/{id}`, body `{ name, version }` with optimistic concurrency `409`). Space names do not have to be unique globally or per user.
- **Equal permissions:** every member of a shared space can view, create, edit, delete, mark paid/unpaid, create/cancel invite links, and rename the space. Concurrency conflicts use the existing `Version` token (`409`).
- **Leaving a space (`POST /restapi/spaces/{id}/leave`):**
  - Refused with `400` on Personal.
  - **In 5b:** refused with `409` if the caller's net balance in the space is non-zero (`"Settle your balance before leaving this space."`), **unless** the caller is the last remaining member (since deleting the space removes everything in it).
  - **Last member:** if the caller is the only remaining member, the API requires `{ "confirmDelete": true }` (otherwise answers `409` with `{ billCount, expenseCount }` so the UI can warn `"You're the last member. Leaving will permanently delete {Name}, including {N} bills and {M} expenses."`). When confirmed, deleting the `Space` cascades to `SpaceMembers`, `SpaceInvites`, `Bills`, `BillSeries`, `Expenses` (and their `ExpenseItems`), `ReceiptPhotos`, and (in 5b) `Settlements` / splits. Any `BankRow` pointing at a deleted bill or expense keeps its row with `BillId`/`ExpenseId` set to `NULL` (already `OnDelete(DeleteBehavior.SetNull)`).
  - **Not the last member:** inside the per-space advisory-locked transaction, removes the caller's `SpaceMember` row. In **5b**, also strips the leaver from every **unpaid `BillSplit`** in the space (if a split would become empty, reassigns it to all remaining members) and turns off autopay (`PaysItself = false`, `PaidByUserId = null`) on any active `BillSeries` whose `PaidByUserId == leaver`, so no future bill or debt can land on a departed member. Historical paid bills, expenses, and settlements keep the leaver's `PaidByUserId` / split rows intact (FK to `AppUser` with `Restrict`) so history still shows their display name, and those past items' financial fields are locked (see §3).
  - Nobody can remove another member.
- **Deleting a user account:** not exposed in the app today; `AppUser` FK behavior is documented in Data Model so cascade/restrict rules remain valid in Postgres.

#### Invites *(5a)*
- **`SpaceInvite`:**
  - `Id` (`long`, PK)
  - `SpaceId` (`long`, FK → `Spaces`, Cascade)
  - `TokenHash` (`string`, 64-char fixed lowercase hex SHA-256 of the raw 32-byte URL-safe random token; unique index)
  - `CreatedByUserId` (`string`, max 450, FK → `AppUser`, Cascade)
  - `CreateTime` (`DateTime`, UTC)
  - `ExpiresAt` (`DateTime`, UTC — `CreateTime + 7 days`)
  - `UsedAt` (`DateTime?`, UTC)
  - `UsedByUserId` (`string?`, max 450, FK → `AppUser`, SetNull)
  - `CancelledAt` (`DateTime?`, UTC)
- **Creating an invite (`POST /restapi/spaces/{id}/invites`):**
  - Refused with `400` on Personal, `404` if caller is not a member.
  - Generates 32 random bytes (`RandomNumberGenerator`), encodes URL-safe base64 (no padding), stores only `SHA256(token)` in `TokenHash`, returns the raw token **once** in the response along with `{ id, token, expiresAt, createdByName }`.
  - Cap: at most **20 active (unused, uncancelled, unexpired) invites per space** (`400` if exceeded) to prevent spam.
- **Listing active invites (`GET /restapi/spaces/{id}/invites`):**
  - Returns active invites (`UsedAt == null && CancelledAt == null && ExpiresAt > now`) with `{ id, createdByName, createTime, expiresAt }` — **never** returns the raw token again.
- **Cancelling an invite (`DELETE /restapi/spaces/{id}/invites/{inviteId}`):**
  - Sets `CancelledAt = now` (idempotent if already cancelled; `404` if not found or not in this space).
- **Previewing an invite (`GET /restapi/invites/{token}` — authenticated, rate-limited):**
  - Hashes `token` and looks up `SpaceInvite`.
  - If missing, expired (`ExpiresAt <= now`), used (`UsedAt != null`), or cancelled (`CancelledAt != null`): answers **`404`** with one uniform message (`"This invite link is no longer valid."`) — never reveals space name or why it failed.
  - If valid: returns `{ spaceId, spaceName, memberCount, alreadyMember }`.
- **Accepting an invite (`POST /restapi/invites/{token}/join` — authenticated, rate-limited):**
  - Runs in a transaction under a per-invite/per-space check.
  - If invalid/expired/used/cancelled: answers **`404`** with `"This invite link is no longer valid."`.
  - If caller is **already a member**: does **not** consume the invite; returns `200` with `{ spaceId, spaceName, alreadyMember: true }` so the UI switches straight into the space.
  - Otherwise: inserts `SpaceMember`, sets `UsedAt = now` and `UsedByUserId = callerId`, commits, and returns `200` with `{ spaceId, spaceName, alreadyMember: false }`.
  - Uses conditional update (`WHERE "UsedAt" IS NULL AND "CancelledAt" IS NULL AND "ExpiresAt" > @now`) so two people tapping the same link simultaneously can never both consume it (the loser gets `404`).
- **Blazor `/join/{token}` flow:**
  - Protected by `[Authorize]` like all app pages. An unauthenticated visitor is redirected to `/Account/Login?ReturnUrl=%2Fjoin%2F{token}`.
  - `Login.cshtml` forwards `ReturnUrl` on its "Create an account" link to `/Account/Register?ReturnUrl=...`, and both `Login` and `Register` already `LocalRedirect(ReturnUrl)`.
  - Once signed in, `/join/{token}` calls `GET /restapi/invites/{token}`:
    - Valid & not yet a member: shows *"Join **{SpaceName}**? You'll see its bills and spending, and costs can be split with you."* with **Join** and **Cancel** buttons. Tapping **Join** posts `/join`, refreshes the space list, switches active space to `SpaceId`, and navigates to `/`.
    - Already a member: shows *"You're already in **{SpaceName}**."* with a **Go to space** button.
    - Invalid/expired/used/cancelled: shows *"This invite link is no longer valid."* with a **Go home** button.

---

### 2. Bills, repeating bills, expenses, and moving between spaces

#### Ownership & payer columns
- **`Bill`**, **`BillSeries`**, **`Expense`**, **`ReceiptPhoto`**:
  - Replace `OwnerId` with `SpaceId` (`long`, required, FK → `Spaces`, Cascade).
  - Global EF query filter becomes `e => e.SpaceId == _currentSpace.Id` (failing closed when `_currentSpace.Id == 0`, matching the old `_currentUser.Id == null` behavior).
- **Recording who paid (`PaidByUserId`, starts silently in 5a, editable in 5b):**
  - `Expense.PaidByUserId` (`string`, required, max 450, FK → `AppUser`, Restrict): set to `_currentUser.Id` on creation (or the space's owner in migration/seeder). In 5a this is server-assigned and hidden in the UI; in 5b it becomes editable via the **Paid by** picker on shared expenses.
  - `Bill.PaidByUserId` (`string?`, max 450, FK → `AppUser`, Restrict): `null` while unpaid; set to `_currentUser.Id` when marked paid (and cleared to `null` if marked unpaid). When `BillSpending` creates/reconciles the paid bill's `Expense`, `Expense.PaidByUserId` mirrors `Bill.PaidByUserId`. In 5b it becomes editable when marking paid or editing a paid bill in a shared space.
  - `BillSeries.PaidByUserId` (`string?`, max 450, FK → `AppUser`, Restrict): `null` if not autopay; set to `_currentUser.Id` when autopay (`PaysItself = true`) is enabled (editable in 5b). When catch-up auto-pays a bill in a shared space, it stamps `Bill.PaidByUserId = series.PaidByUserId` (and the resulting `Expense.PaidByUserId`).
  - *Why populate `PaidByUserId` in 5a?* It powers two 5a features immediately with zero guesswork: (a) **moving an item out of a shared space** only allows the payer (`PaidByUserId == _currentUser.Id`), and (b) **cross-space bank import recognition** matches only expenses and paid bills *you* paid.

#### Shared-space rules on bills & expenses
- **No credit card payment bills in shared spaces (`IsCreditCardPayment`):**
  - In a shared space (`!_currentSpace.IsPersonal`), creating or updating a bill (or repeating series) with `IsCreditCardPayment = true` is refused with `400` (`"Credit card payment bills can only live in Personal."`).
  - The "Credit card payment" checkbox is hidden on the bill/repeat form in shared spaces.
  - Moving a bill with `IsCreditCardPayment = true` from Personal into a shared space is refused with `400` with the same message.
- **Bills & expenses in Personal:** completely unchanged. No payer picker, no split checkboxes, no split labels, no balances card.

#### Moving bills and expenses between spaces *(5a, extended in 5b)*
- **What can move:**
  - Any standalone **Expense** (`BillId == null`). Its `ReceiptPhoto` rows move with it in the same transaction (`ReceiptPhoto.SpaceId = targetSpaceId`).
  - Any non-repeating **Bill** (`SeriesId == null`). If it is paid and has a linked `Expense` (and any photos on it — though paid-bill expenses don't have receipt photos), that linked `Expense` moves with it in the same transaction.
  - **Cannot move (`400`):**
    - An expense created by paying a bill (`BillId != null`) — `"This was recorded by paying a bill — change the bill instead."` (move the bill instead).
    - A repeating bill (`SeriesId != null`) — `"Repeating bills can't move between spaces."`
    - A credit card payment bill moving into a shared space — `"Credit card payment bills can only live in Personal."`
- **Permission to move:**
  - Caller must be a member of both the current space and `targetSpaceId` (otherwise `404` on target space).
  - **Moving out of a shared space** (shared → Personal or shared → another shared space):
    - Allowed for an expense only if `expense.PaidByUserId == callerId` (otherwise `403` with `"Only the person who paid can move this out of the space."`).
    - Allowed for a bill if it is **unpaid**, or if it is paid and `bill.PaidByUserId == callerId` (otherwise `403` with the same message).
  - **Moving into a shared space** (Personal → shared): always allowed by the Personal owner.
- **How moving is requested:**
  - Add optional `TargetSpaceId` (`long?`) to `PUT /restapi/expenses/{id}` and `PUT /restapi/BillDtos/{id}` (carrying the existing `Version` concurrency token, so concurrent edits still return `409`). When `TargetSpaceId` is null or equals the current space, no move happens.
  - **In 5b:** moving into a shared space sets `PaidByUserId = callerId` and creates default even-split rows for all current members of the target space (for a bill, unpaid keeps `PaidByUserId = null` and splits among all current members). Moving into Personal clears split rows; moving between two shared spaces replaces split rows with all current members of the target space and sets `PaidByUserId = callerId` (if paid/expense).
- **UI:**
  - **Expense form:** shows a **Space** `<select>` dropdown listing the user's spaces (only shown if the user belongs to at least one shared space). Disabled with a short hint (`"Only {Payer} can move this."`) when viewing someone else's expense in a shared space.
  - **Existing bills (no separate edit modal):** existing bill rows keep their exact current layout (inline editors + status pill + the per-row options button that opens `RepeatSheet`). Broaden `RepeatSheet` into a **Bill options sheet** holding Repeat schedule, Pays itself, Charged to a card (Personal only), and — for non-repeating bills when the user has at least one shared space — the **Space** `<select>` dropdown (disabled with the same payer hint if someone else paid the bill). Quick-pay paths (row status pill, bulk Mark Paid, Overview's Late-bill Mark Paid) keep committing immediately with `PaidByUserId = current user`.

---

### 3. Splits, balances, and settle-ups *(Stage 5b)*

#### Split storage
- **`ExpenseSplit`:** `(ExpenseId, UserId)` composite PK; FK `ExpenseId` → `Expenses` (Cascade), FK `UserId` → `AppUser` (Restrict).
- **`BillSplit`:** `(BillId, UserId)` composite PK; FK `BillId` → `Bills` (Cascade), FK `UserId` → `AppUser` (Restrict).
- *(No separate `BillSeriesSplit` table: matching how `RepeatingBills.CatchUpAsync` already copies `PayeeName`, `PaymentDue`, `Category`, and `ChargedToCard` from the latest bill of a series, catch-up copies the **latest bill's `BillSplit`** onto each new generated bill. `BillSeries.PaidByUserId` stays on `BillSeries` specifically for autopay, edited in the Bill options sheet and applied to future auto-paid bills.)*
- **Rules:**
  - In Personal spaces, split tables have **0 rows** (any non-empty `SplitUserIds` sent on a Personal request is rejected with `400`).
  - In shared spaces, every bill and expense has **at least 1** `SplitUserId` (otherwise `400`: `"Pick at least one person to split with."`).
  - When creating in a shared space with `SplitUserIds` omitted/null, defaults to **all current members** of the space.
  - Every user in `SplitUserIds` and `PaidByUserId` must be a **current member** of the space.
  - **Historical financial lock for departed members:** If an existing paid `Bill`, `Expense`, or `Settlement` in a shared space references any user who is no longer a current `SpaceMember` (as `PaidByUserId`, in its split rows, or as `FromUserId`/`ToUserId`), its financial fields are locked: changing `Total`/`PaymentDue`, `Paid` (unpaying), `PaidByUserId`, `SplitUserIds`, moving it (`TargetSpaceId`), or deleting the item/settlement is refused with **`409 Conflict`** (`"This item involves someone who has left the space, so its amount and split are locked."`). Non-financial edits (merchant/payee name, category, items, date, pending/card flag, receipt photos) remain allowed. This guarantees a departed member's balance stays `$0.00` forever and remaining members can never be deadlocked out of settling or leaving.
  - When a paid bill is reconciled into its `Expense` (`BillSpending`), the `Expense`'s `PaidByUserId` and `ExpenseSplit` rows mirror the `Bill`'s.
  - When a repeating series creates a new bill in catch-up, it copies the latest bill's `BillSplit` into the new bill's `BillSplit` (and if autopay, copies `BillSeries.PaidByUserId` into `Bill.PaidByUserId` and the resulting expense). Editing `SplitUserIds` on an individual bill edits that bill; if it is the latest bill of a series, future generated bills inherit it on catch-up. Someone joining the space later is **not** retroactively added to existing series.
  - When upgrading from 5a → 5b (migration): any existing bills and expenses already living in shared spaces get split rows seeded for all current members of their space (and `PaidByUserId` is already populated from 5a!).

#### Rounding & balance math (pure unit-tested domain logic in `BillsMinimalApi.Contracts`)
- **Per-item share calculation (`SplitCalculator`):**
  - Given `decimal amount` (signed, 2 decimal places — positive for charges, negative for refunds) and `IReadOnlyList<string> participantIds` (sorted deterministically by `StringComparer.Ordinal` on `UserId`, deduplicated):
  - Work in integer cents: `long totalCents = (long)decimal.Round(amount * 100m, 0, MidpointRounding.AwayFromZero)`.
  - `long baseCents = totalCents / n;` (truncated toward zero)
  - `long remainder = totalCents - baseCents * n;` (`|remainder| < n`, same sign as `totalCents`)
  - First `|remainder|` participants in sorted order receive `baseCents + Math.Sign(remainder)`; the rest receive `baseCents`.
  - Property guaranteed: `sum(shares) == amount` always, for both purchases and refunds.
- **What counts toward a space's balances:**
  - All `Expense` rows in the space — this automatically covers manual expenses, scanned receipts, pending card expenses, negative refunds, AND paid bills (since every paid non-card-payment bill has exactly one synced `Expense` with matching `Total`, `PaidByUserId`, and `ExpenseSplit`, and shared spaces have no credit-card-payment bills). Unpaid bills have no `Expense` and therefore do not affect balances!
  - Plus all `Settlement` rows in the space.
- **Net balance per member (`BalanceCalculator`):**
  - Positive net = **is owed** money; negative net = **owes** money.
  - For each `Expense` in the space:
    - `net[expense.PaidByUserId] += expense.Total`
    - For each `(userId, share)` from `SplitCalculator.Divide(expense.Total, expense.SplitUserIds)`:
      - `net[userId] -= share`
  - For each `Settlement` (`FromUserId` paid `ToUserId` `Amount > 0`):
    - `net[FromUserId] += Amount` (debtor's negative balance moves toward 0)
    - `net[ToUserId] -= Amount` (creditor's positive balance moves toward 0)
  - Invariant: `sum(net.Values) == 0.00m` always.
- **Fewest suggested payments (`SettlementPlanner`):**
  - Filter out members with `net == 0`.
  - Separate into debtors (`net < 0`, sorted by largest debt descending, tie-break by `UserId`) and creditors (`net > 0`, sorted by largest credit descending, tie-break by `UserId`).
  - Greedy matching: match largest debtor with largest creditor for `min(|debt|, credit)`, emit `(from, to, amount)`, reduce both, repeat until empty. Produces at most `k - 1` payments for `k` non-zero members.
  - *(Note: greedy matching gives minimal payments for all 2–4 person groups and near-optimal/minimal for larger groups in O(k log k) with zero exponential search risk.)*

#### Settlements entity & endpoints *(5b)*
- **`Settlement`:**
  - `Id` (`long`, PK)
  - `SpaceId` (`long`, FK → `Spaces`, Cascade; global query filter `s => s.SpaceId == _currentSpace.Id`)
  - `FromUserId` (`string`, max 450, FK → `AppUser`, Restrict)
  - `ToUserId` (`string`, max 450, FK → `AppUser`, Restrict)
  - `Amount` (`decimal(18,2)`, check constraint `> 0`)
  - `Date` (`DateTime`, UTC midnight)
  - `Note` (`string?`, max 140)
  - `CreateTime` (`DateTime`, UTC)
- **Endpoints (all scoped to active shared space; return `400` in Personal):**
  - `GET /restapi/balances` — returns `{ members: [{ userId, displayName, netAmount }], suggestions: [{ fromUserId, fromName, toUserId, toName, amount }], settlements: [{ id, fromUserId, fromName, toUserId, toName, amount, date, note }] }`.
  - `POST /restapi/settlements` — `{ fromUserId, toUserId, amount, date?, note? }`. Validates `fromUserId != toUserId`, both are current members of the space, `amount > 0` (2 decimal places, `< 10_000_000_000m`), `date` defaults to `UtcDateTime.TodayFrom(TimeProvider)`.
  - `DELETE /restapi/settlements/{id}` — deletes a mistaken settlement (`404` if not in active space).
- **Leave-space balance check (5b):** runs inside a transaction under the per-space advisory lock so a concurrent expense or settlement can't race with leaving. Computes the caller's net balance; if `!= 0`, refuses with `409`.

---

### 4. Bank CSV import across spaces *(5a, refined in 5b)*

- **Personal scope for accounts & rows:** `BankAccount` and `BankRow` keep `OwnerId == _currentUser.Id`. Bank import endpoints (`POST /restapi/imports/read`, `POST /restapi/imports`) ignore `X-Space-Id` — they always read the caller's own bank accounts/rows and always add `ImportDecision.Add` expenses into the caller's **Personal** space (`SpaceId = personalSpaceId`, `PaidByUserId = callerId`).
- **UI entry point:** The **Import** button on the Spending page is shown only in **Personal** (avoiding confusion about where new rows land).
- **Cross-space recognition (`ImportReads` & `BankImporter`):**
  - Before reading, catch up repeating bills across **all spaces the caller belongs to** (so a shared repeating bill due today is ready to match).
  - Load caller's space IDs (`memberSpaces = [(spaceId, spaceName, isPersonal)]`).
  - Match candidates across `memberSpaces` using `IgnoreQueryFilters()`:
    - **Unpaid bills:** `b => memberSpaceIds.Contains(b.SpaceId) && !b.Paid && ...` (any unpaid bill in any of your spaces — if your bank file pays it, you are the payer!).
    - **Unjoined expenses:** `e => memberSpaceIds.Contains(e.SpaceId) && e.PaidByUserId == callerId && ...` (only expenses **you** paid — so Sam's `$45` grocery run in Home doesn't falsely join your `$45` charge!).
    - **Store/category learning history:** expenses where `e.SpaceId == personalSpaceId || (memberSpaceIds.Contains(e.SpaceId) && e.PaidByUserId == callerId)` plus your own `BankRows`.
  - **Preview labels:** when a matched bill or expense lives in a shared space, `ImportRowDto` carries `SpaceName` (null for Personal) and the reason appends the space name:
    - `joined to {Merchant} · {SpaceName}` (and `· becomes pending` / `· bill becomes charged to a card` if applicable)
    - `pays {Payee} · {SpaceName} (due {MMM d})` (plus `· charged to a card` when applicable)
  - **Applying the import (`BankImporter`):**
    - Locks on the caller's user advisory lock (same as today) to prevent overlapping imports from the same user.
    - `Add`: inserts into caller's Personal space (`SpaceId = personalSpaceId`, `PaidByUserId = callerId`).
    - `Join`: verifies `memberSpaceIds.Contains(expense.SpaceId)` and `expense.PaidByUserId == callerId` and `expense.Version == row.Version` and `expense.Total == row.Amount` (refuses with `409 Changed` if the user left the space or anything changed).
    - `PayBill`: verifies `memberSpaceIds.Contains(bill.SpaceId)`, `!bill.Paid`, version/amount match; marks the bill paid with `PaidByUserId = callerId`, and `BillSpending` creates its `Expense` in `bill.SpaceId` with `PaidByUserId = callerId` (and in 5b, copies `bill`'s split into `ExpenseSplit`).
    - If a card file pays a bill in a shared space, `ChargedToCard` is set on the bill as usual (pending expense in that shared space, still counted in balances).

---

### 5. API architecture, scoping, locks, and migration

#### Space resolution (`ICurrentSpace` + middleware)
- Add scoped `ICurrentSpace` (`long Id { get; }`, `bool IsPersonal { get; }`, `string? Name { get; }`).
- `NoCurrentSpace` (`Id = 0`, `IsPersonal = true`) for seeder / design-time factory — mirrors `NoCurrentUser`.
- Add `SpaceResolutionMiddleware` (runs right after `UseAuthorization()`):
  - Only runs for authenticated requests targeting space-scoped routes (`/restapi/BillDtos*`, `/restapi/expenses*`, `/restapi/receipts*`, `/restapi/balances*`, `/restapi/settlements*`).
  - Reads `X-Space-Id` request header:
    - **Missing / empty:** looks up the caller's Personal space (`Spaces.SingleOrDefaultAsync(s => s.PersonalOwnerId == userId)`).
    - **Present, invalid integer:** answers `400 Bad Request` (`"Invalid X-Space-Id header."`).
    - **Present, valid `long`:** looks up the space joined with `SpaceMembers` for `(spaceId, userId)`. If not found (doesn't exist or caller isn't a member), short-circuits with **`404 Not Found`** before any endpoint runs.
  - Populates `ICurrentSpace` for the remainder of the request.
- **Swagger:** register an optional `X-Space-Id` header parameter or document it clearly.
- **CSV export & receipt photo proxies in Blazor (`BillsFrontEndBlazor/Program.cs`):**
  - Both `/reports/bills.csv` and `/receipt-photo/{id:long}` run outside the Blazor circuit.
  - Accept an optional `?spaceId={long}` query parameter on both proxy endpoints and forward it as `X-Space-Id` to the API (omitted → API defaults to Personal).
  - Blazor pages render links as `/reports/bills.csv?range=...&spaceId={ActiveSpaceId}` and `/receipt-photo/{id}?spaceId={ActiveSpaceId}`. This works cleanly even with two browser tabs open on different spaces!

#### Advisory locks
- **`RepeatingBills.CatchUpAsync`:** changes lock key from `hashtext(ownerId)` to `pg_advisory_xact_lock(hashtext('space:' || spaceId::text))` (or `pg_advisory_xact_lock(1, spaceId)` using the two-int overload `(classid=1, objid=spaceId)` for int/long hash — using `hashtext("space:" + spaceId)` matches the existing pattern and avoids int32 truncation!). This serialises catch-up per space across all members of that space.
- **`BankImporter.ImportAsync`:** keeps the per-user lock (`hashtext("import:" + ownerId)` or `hashtext(ownerId)`) so two imports by the same user never overlap; cross-space bill/expense edits rely on EF optimistic concurrency (`Version` → `409`).
- **Leave space (5b):** takes the per-space lock (`hashtext("space:" + spaceId)`) while checking zero balance and deleting the membership (or space).

#### Database migration (5a: `AddSpaces`)
1. Add `DisplayName` (`varchar(60)`, nullable initially) to `AspNetUsers`, backfill `split_part("Email", '@', 1)` (truncated to 60 chars, fallback `'User'`), then alter to `NOT NULL`.
2. Create `Spaces`, `SpaceMembers`, `SpaceInvites` tables and indexes (including unique filtered index on `Spaces("PersonalOwnerId") WHERE "PersonalOwnerId" IS NOT NULL`).
3. Insert one Personal `Space` (`Name = 'Personal'`, `IsPersonal = true`, `PersonalOwnerId = u."Id"`, `Version = 1`, `CreateTime = now()`) and matching `SpaceMembers` row for every existing user in `AspNetUsers`.
4. Add nullable `SpaceId` (`bigint`) to `Bills`, `BillSeries`, `Expenses`, `ReceiptPhotos`, and nullable `PaidByUserId` (`varchar(450)`) to `Bills`, `BillSeries`, `Expenses`.
5. Backfill `SpaceId` on all four tables by joining `OwnerId = Spaces."PersonalOwnerId"`.
6. Backfill `PaidByUserId`:
   - `Expenses`: `PaidByUserId = OwnerId`
   - `Bills`: `PaidByUserId = CASE WHEN "Paid" THEN "OwnerId" ELSE NULL END`
   - `BillSeries`: `PaidByUserId = CASE WHEN "PaysItself" THEN "OwnerId" ELSE NULL END`
7. Alter `SpaceId` to `NOT NULL` on all four tables and `Expenses.PaidByUserId` to `NOT NULL`.
8. Add FKs (`SpaceId` → `Spaces` Cascade; `PaidByUserId` → `AspNetUsers` Restrict), replace old `OwnerId` indexes with `SpaceId` indexes (`(SpaceId, Paid, DueDate)` on `Bills`, `(SpaceId, Stopped)` on `BillSeries`, `(SpaceId, Date)` on `Expenses`), and drop `OwnerId` columns/FKs from those four tables. (`BankAccounts` and `BankRows` keep `OwnerId` untouched!)
9. Update `PostgresApiFixture` test truncation list to include `Spaces`, `SpaceMembers`, `SpaceInvites` (and `Settlements`, `*Splits` in 5b).
10. Update `DbSeeder`: create Personal space for `demo@billsapp.dev` (if missing) and seed demo bills & purchases into that Personal space.

#### Logging & privacy
- Never log space names, invite tokens, display names, emails, payees, or amounts.
- Log only IDs and counts (e.g., `"Space created {SpaceId}"`, `"Invite accepted {SpaceId}"`, `"Space deleted {SpaceId} ({BillCount} bills, {ExpenseCount} expenses)"`).

---

### 6. UI & phone-first design

All new UI uses the existing colour tokens, modal/sheet markup (`.modal-backdrop`, `.modal`, `.tag`, `.add`), and Phosphor icons (`ph ph-*`). Designed at **390px** first, verified at **320px** and **1280px**.

#### Space switcher & management *(5a)*
- **Phone (`< 641px`):** sits in `.mobile-bar` right beside the menu button, replacing the static "Bills Manager" text with a thumb-sized button (`min-height: 40px`) showing `[ SpaceName ▾ ]` (with a small `ph-users` icon for shared spaces and `ph-user` for Personal).
- **Desktop (`>= 641px`):** sits directly under `.nav-brand` in the sidebar (shows full name when expanded; icon + tooltip when railed).
- **Switcher sheet/popover:** lists **Personal** first, then shared spaces alphabetically (with member count pill, e.g. `3`), followed by **+ New space** and — when viewing a shared space — **Manage space** (members, invites, rename, leave).
- **Persistence:** `SpaceState` (scoped per Blazor circuit) stores the active space and raises `OnSpaceChanged`. Persists the last selected `spaceId` in `localStorage` (`billsManager.spaceId`) via a tiny JS helper in `_Layout.cshtml` on first interactive render; falls back to Personal if missing or no longer a member.
- **Every page (`Index`, `Bills`, `Spending`, `Reports`)** subscribes to `SpaceState.OnSpaceChanged` and reloads its data when the space changes.

#### Manage space sheet *(5a)*
Opened from the switcher's **Manage space** action (shared spaces only, full-screen sheet on phones, centered modal on desktop):
- **Space name:** inline or input + Save button (`PUT /restapi/spaces/{id}`).
- **Members list:** each member's `DisplayName` (with `(you)` tag on yourself).
- **Invite link:**
  - **Create invite link** button → generates a link (`{BaseUri}join/{token}`), displays it in a read-only box with a **Copy link** button (using `navigator.clipboard.writeText` with fallback text selection) and note *"Works once · expires in 7 days"*.
  - List of active (unused) invites below showing `Created by {Name} · expires {MMM d}` and a **Cancel** button.
- **Leave space:** button at the bottom.
  - If other members remain: confirms *"Leave {Name}? Your past entries stay in the space."* (In 5b, disabled or explains *"Settle your balance first"* if balance != `$0`.)
  - If last member: warns *"You're the last member. Leaving will permanently delete {Name} ({N} bills, {M} expenses)."* with **Keep** / **Leave & delete**.

#### Display name edit *(5a)*
- `Register.cshtml` adds an optional **Display name** input (`placeholder="How others see you in shared spaces"`, max 60).
- In `NavMenu.razor`, `.nav-account-user` shows `DisplayName` (or email fallback) and opens a lightweight **Edit display name** modal/inline edit.

#### Shared forms & Balances UI *(5b)*
- **Shared ExpenseForm, New bill modal, and Bill options sheet (`RepeatSheet`):**
  - Only shown when `!SpaceState.IsPersonal`.
  - **Paid by** `<select>` (native select on phones) listing space members (defaulting to current user on Expense, on quick-pay for Bills, and on Repeat autopay). On existing bills, edited inside the Bill options sheet once paid (or alongside `Pays itself` for autopay).
  - **Split with** checkbox chips (44px tap targets) listing space members, all ticked by default, live helper text showing per-person share (e.g. `3 ways · $40.00 each`). Cannot untick the last remaining member. Lives on `ExpenseForm`, the **New bill** modal, and the per-row **Bill options sheet** (`RepeatSheet`).
  - **Bill rows** in shared spaces show `· {N} ways · {Share} each` and, when paid, `· paid by {Name}`. Existing quick-pay controls (status pill, bulk Mark Paid, Overview's Late-bill Mark Paid) commit immediately with `Paid by = you`.
  - When viewing a historical item locked because a participant left the space, financial inputs and Delete are disabled with a brief note (`"Locked because a member in this split left the space."`).
- **Overview Balances card (shared spaces only):**
  - Sits above the aging breakdown on `Index.razor`.
  - Compact member summary pills (`Sam is owed $120.00`, `You owe $40.00`, `Alex owes $80.00` — or `All settled up`).
  - Suggested payments list with one-tap **Settle** button opening the **Settle up** sheet (From, To, Amount with `inputmode="decimal"`, Date, optional Note).
  - Collapsible **Recent settlements** list with a delete button + confirmation.

---

### 7. API summary

| Method & Route | Stage | Purpose |
|---|---|---|
| `GET /auth/me` | 5a | Current user `{ id, email, displayName }` |
| `PUT /auth/me` | 5a | Update `displayName` |
| `POST /auth/register` | 5a | Accepts optional `displayName`; creates user + Personal space |
| `GET /restapi/spaces` | 5a | List caller's spaces (`Personal` first, then shared A–Z) with members |
| `POST /restapi/spaces` | 5a | Create shared space |
| `PUT /restapi/spaces/{id}` | 5a | Rename shared space (`Version` concurrency) |
| `POST /restapi/spaces/{id}/leave` | 5a / 5b | Leave space (`confirmDelete` for last member; `$0` guard added in 5b) |
| `GET /restapi/spaces/{id}/invites` | 5a | List active invites (no raw tokens) |
| `POST /restapi/spaces/{id}/invites` | 5a | Create single-use 7-day invite (returns raw token once) |
| `DELETE /restapi/spaces/{id}/invites/{inviteId}` | 5a | Cancel invite |
| `GET /restapi/invites/{token}` | 5a | Preview invite (`404` uniform message if invalid/expired/used/cancelled) |
| `POST /restapi/invites/{token}/join` | 5a | Accept invite and join space |
| `GET /restapi/balances` | 5b | Net balances, suggested settle-ups, and settlement history for active shared space |
| `POST /restapi/settlements` | 5b | Record a settle-up in active shared space |
| `DELETE /restapi/settlements/{id}` | 5b | Delete a settle-up in active shared space |

All existing `/restapi/BillDtos*`, `/restapi/expenses*`, `/restapi/receipts*` routes accept optional `X-Space-Id` (defaulting to Personal). `PUT /restapi/BillDtos/{id}` and `PUT /restapi/expenses/{id}` accept optional `TargetSpaceId` (5a) and `PaidByUserId` / `SplitUserIds` (5b).

---

### 8. Error messages & limits (verbatim in `BillsMinimalApi.Contracts`)

- `SpaceLimits`: `MaxNameLength = 60`, `MaxDisplayNameLength = 60`, `MaxActiveInvites = 20`, `InviteLifetimeDays = 7`, `MaxSettlementNoteLength = 140`.
- `SpaceMessages`:
  - `BadName` = `"Give the space a name of 1 to 60 characters."`
  - `BadDisplayName` = `"Give your display name 1 to 60 characters."`
  - `PersonalReadOnly` = `"Personal space can't be renamed, shared or left."`
  - `InvalidInvite` = `"This invite link is no longer valid."`
  - `TooManyInvites` = `"Too many open invite links. Cancel an old one first."`
  - `Changed` = `"Something changed while you were editing. Reload and try again."`
  - `NoCardPaymentInShared` = `"Credit card payment bills can only live in Personal."`
  - `CannotMoveRepeating` = `"Repeating bills can't move between spaces."`
  - `OnlyPayerCanMoveOut` = `"Only the person who paid can move this out of the space."`
  - `EmptySplit` = `"Pick at least one person to split with."` *(5b)*
  - `SettleBeforeLeaving` = `"Settle your balance before leaving this space."` *(5b)*
  - `BadSettlement` = `"Choose two different members and an amount greater than zero."` *(5b)*
  - `LockedByFormerMember` = `"This item involves someone who has left the space, so its amount and split are locked."` *(5b)*

---

### 9. Author's calls (check while reviewing)

These details weren't asked separately and are settled here so the builder doesn't have to guess:
1. **Display names:** Optional on registration, editable in account menu, fallback to email local part before `@`; disambiguate duplicate names in a space with `(email)`.
2. **Where Balances live (5b):** Card at the top of Overview in shared spaces (no extra nav tab).
3. **Rounding odd cents (5b):** Deterministic integer-cent division assigning leftover 1–2¢ to the first members sorted by `UserId`.
4. **Silent `PaidByUserId` in 5a:** Recorded automatically from the current user on expenses/paid bills/autopay series in 5a so "only payer can move out" and "cross-space bank import recognition" work cleanly from day one without waiting for 5b.
5. **Invite limits & security:** Tokens hashed with SHA-256 at rest, never returned after creation, max 20 open invites per space, rate-limited with `AuthPolicy`, uniform `404` on any invalid/expired/used/cancelled token.
6. **Blazor proxy endpoints:** `/reports/bills.csv` and `/receipt-photo/{id}` take `?spaceId=` rather than a shared cookie so multiple tabs on different spaces don't fight each other.
7. **Import button visibility:** Shown on Spending in Personal only (since new rows always land in Personal).
8. **Repeating bill splits (5b):** No separate `BillSeriesSplit` table — catch-up copies `BillSplit` from the series's latest bill, matching how `PayeeName`, `PaymentDue`, `Category`, and `ChargedToCard` already propagate. `BillSeries.PaidByUserId` is used for autopay only.
9. **Member leave cleanup (5b):** Leaving strips the leaver from unpaid `BillSplit` rows (reassigning empty splits to all remaining members) and turns off autopay on any series whose `PaidByUserId` was the leaver. The last member leaving bypasses the `$0` guard since deleting the space deletes everything in it.

### 10. Left to the builder

- Exact DTO property names, Blazor component breakdown, CSS class naming (within existing tokens/modal conventions), and internal helper class organization.
- Whether `SpaceResolutionMiddleware` is implemented as ASP.NET Core middleware or an endpoint filter (as long as it runs before `CatchUpFilter` and covers all space-scoped routes including receipt photo routes).
- Exact rate-limit policy wiring for `/restapi/invites/{token}` (reusing `RateLimitSetup.AuthPolicy` or a matching per-IP policy).
- Exact JS snippet in `_Layout.cshtml` for `localStorage` space persistence and clipboard copy.
