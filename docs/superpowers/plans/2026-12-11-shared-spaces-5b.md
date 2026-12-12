# Shared Spaces (Stage 5b: Splits, Payers, Balances & Settle-Ups) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Complete Stage 5b of Shared Spaces — even member splits and editable payers on shared bills, repeating bills, and expenses; net balances and fewest-payments settle-up suggestions on Overview; recording and deleting settle-ups; the `$0.00` balance guard and unpaid/autopay cleanup when leaving a space; and the historical financial lock for items involving departed members.

**Architecture:** Builds directly on Stage 5a's `Spaces` / `SpaceMembers` / `PaidByUserId` foundation (already merged on `main` at `8bdffde`). Pure integer-cent splitting, balance netting, and greedy fewest-payments settlement planning live in dependency-free `BillsMinimalApi.Contracts`. Two split join tables (`ExpenseSplits`, `BillSplits`) and `Settlements` (space-filtered via `_currentSpace.Id`) are added in one migration that backfills splits for any existing shared-space bills/expenses; no `BillSeriesSplit` table is added because repeating catch-up copies `BillSplit` from the latest bill of the series.

**Tech Stack:** .NET / ASP.NET Core Minimal API, EF Core + Npgsql (PostgreSQL 16), Blazor Server, xUnit + Testcontainers, Playwright (live verification).

**Spec:** [docs/superpowers/specs/2026-12-11-shared-spaces-design.md](../specs/2026-12-11-shared-spaces-design.md) (§1, §2, §3, §4, §6, §7, §8)

## Global Constraints

- `BillsMinimalApi.Contracts` stays dependency-free (no EF, no ASP.NET, no serializer attributes), formats with `CultureInfo.InvariantCulture`, and uses UTC midnight (`DateTimeKind.Utc`) dates.
- New code reads "today" via `UtcDateTime.TodayFrom(TimeProvider)` and current UTC time via `TimeProvider.GetUtcNow().UtcDateTime`.
- Exact limits (`SpaceLimits`, already in `Contracts`): `MaxSettlementNoteLength = 140`; settlement amount must be `> 0`, at most 2 decimal places, and `< 10_000_000_000m` (matching `BankImporter.AmountLimit`).
- Exact verbatim messages (`SpaceMessages`, already in `Contracts`):
  - `PersonalReadOnly` = `"Personal space can't be renamed, shared or left."`
  - `EmptySplit` = `"Pick at least one person to split with."`
  - `SettleBeforeLeaving` = `"Settle your balance before leaving this space."`
  - `BadSettlement` = `"Choose two different members and an amount greater than zero."`
  - `LockedByFormerMember` = `"This item involves someone who has left the space, so its amount and split are locked."`
- Personal spaces stay completely unchanged: 0 split rows, any non-empty `SplitUserIds` on Personal rejected with `400`, `/restapi/balances` and `/restapi/settlements` return `400 SpaceMessages.PersonalReadOnly` in Personal, and zero split/payer/balance UI renders in Personal.
- Rounding: deterministic integer-cent division (`SplitCalculator.Divide`), sorting deduplicated `participantIds` by `StringComparer.Ordinal`, assigning leftover `|remainder|` cents (`Math.Sign(remainder)`) to the first `|remainder|` sorted participants so `sum(shares) == amount` for both purchases and negative refunds and `sum(netBalances) == 0.00m` always.
- Privacy & logs: never log space names, display names, emails, payees, notes, or amounts — IDs and counts only. Never read/print `ANTHROPIC_API_KEY`.
- Visual & phone-first design: keep existing tokens (`tokens.css`), modal markup (`.modal fade show d-block`, `.modal-fullscreen-sm-down`), `.tag`, `.add`, and Phosphor icons; no restyle of existing pages; design new UI at 390px first, verify 320px and 1280px.
- Git discipline: branch `shared-spaces-splits`; plain single-sentence commit messages (no `feat:` prefix); explicit `git add <paths>` and `git commit -m "..." -- <paths>`; never touch `D docs/mobile-layout-follow-up.md` or `?? overview.png`.
- Verification commands (repo root):
  - `dotnet test tests/BillsMinimalApi.UnitTests`
  - `dotnet test tests/BillsMinimalApi.Tests` (Docker required)
  - `dotnet build bills-frontend/BillsFrontEndBlazor` (0 warnings)

## Review Focus

1. **Odd-cent splitting on positive purchases and negative refunds** (`$100.00 / 3`, `-$100.00 / 3`, `$0.01 / 3`, `-$0.01 / 3`) → shares always sum to the exact signed amount and group net balances always sum to `$0.00` — pinned in Task 1 (`Divide_handles_odd_cents_for_purchases_and_refunds_with_exact_sum`).
2. **Leaving a space when an unpaid bill's only split participant is the leaver** → stripping the leaver reassigns that unpaid bill's split to all remaining members (never leaving an empty split) — pinned in Task 4 (`Leave_strips_leaver_from_unpaid_bills_reassigns_empty_splits_and_disables_their_autopay`).
3. **Editing or deleting a historical paid item involving a departed member** → changing amount, paid status (unpaying), payer, split, moving (`TargetSpaceId`), or deleting returns `409 SpaceMessages.LockedByFormerMember`, while editing payee/merchant, category, date, items, or pending flag still succeeds — pinned in Task 3 (`Historical_paid_bill_and_expense_with_departed_member_lock_financial_edits_only`).
4. **Bank CSV import paying a shared bill** → `BillSpending.ReconcileAsync` copies the bill's `BillSplit` rows into the synced `ExpenseSplit` rows so balances immediately include the bank-paid bill — pinned in Task 3 (`Bank_import_paying_shared_bill_copies_bill_splits_into_synced_expense`).
5. **Concurrent settlement / leave race under per-space advisory lock** → `POST /restapi/settlements`, `DELETE /restapi/settlements/{id}`, and `POST /restapi/spaces/{id}/leave` share the per-space advisory lock (`FormattableString.Invariant($"space:{spaceId}")`) so a member cannot leave at `$0` simultaneously with a settlement or leave race — pinned in Task 4 (`Leave_refuses_non_zero_balance_and_succeeds_after_settling_to_zero`).

## File Structure

- **Create:**
  - `BillsMinimalApi.Contracts/SplitCalculator.cs` — deterministic integer-cent `Divide`, `BalanceCalculator.Compute`, and `SettlementPlanner.Suggest`
  - `BillsMinimalApi.Contracts/BalanceDtos.cs` — `MemberBalanceDto`, `SuggestedSettlementDto`, `SettlementDto`, `BalancesResponse`, `CreateSettlementRequest`
  - `BillsMinimalApi/Models/ExpenseSplit.cs`, `BillSplit.cs`, `Settlement.cs`
  - `BillsMinimalApi/Migrations/<timestamp>_AddSplitsAndSettlements.cs` (+ `.Designer.cs`)
  - `BillsMinimalApi/Spaces/SpaceBalances.cs` — shared DB query & calculation helper for balances + departed-member lock checks
  - `BillsMinimalApi/Endpoints/BalanceEndpoints.cs` — `GET /restapi/balances`, `POST /restapi/settlements`, `DELETE /restapi/settlements/{id}`
  - `bills-frontend/BillsFrontEndBlazor/Services/BalanceService.cs` — typed HTTP client for `/restapi/balances` and `/restapi/settlements`
  - `bills-frontend/BillsFrontEndBlazor/Shared/BalancesCard.razor` (+ `.css`) — Overview balances summary, suggestions, and recent settlements
  - `bills-frontend/BillsFrontEndBlazor/Shared/SettleUpSheet.razor` (+ `.css`) — Settle-up form modal/sheet
  - `bills-frontend/BillsFrontEndBlazor/Shared/SplitPicker.razor` (+ `.css`) — 44px member checkbox chips + live per-person share hint
  - `docs/screenshots/shared-balances-phone.png` — 390px phone screenshot of Overview Balances card
  - Tests: `SplitAndBalanceTests.cs` (unit); `SplitsMigrationTests.cs`, `SplitsAndPayerTests.cs`, `BalanceAndSettlementTests.cs` (integration)
- **Modify:**
  - `BillsMinimalApi.Contracts/BillRepeat.cs` — add `PaidByUserId` (writable) and `PaidByName` (read-only) for autopay payer
  - `BillsMinimalApi/Data/AppDbContext.cs` — `ExpenseSplits`, `BillSplits`, `Settlements` configuration + `Settlement` global filter
  - `BillsMinimalApi/Dtos/BillDto.cs`, `ExpenseDto.cs` — `SplitUserIds`, `IsLockedByFormerMember`, writable `PaidByUserId`
  - `BillsMinimalApi/Mappers/BillMappers.cs`, `ExpenseMappers.cs`
  - `BillsMinimalApi/Spending/BillSpending.cs` — mirror `BillSplit` into `ExpenseSplit` on add/update
  - `BillsMinimalApi/Repeating/RepeatingBills.cs` — copy latest bill's `BillSplit` onto newly generated bills
  - `BillsMinimalApi/Endpoints/BillEndPoints.cs`, `ExpenseEndpoints.cs`, `SpaceEndpoints.cs`
  - `BillsMinimalApi/Program.cs` — map `BalanceEndpoints`
  - `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs` — add `ExpenseSplits`, `BillSplits`, `Settlements` to `ResetAsync` TRUNCATE
  - `bills-frontend/BillsFrontEndBlazor/Program.cs` — register `BalanceService`
  - `bills-frontend/BillsFrontEndBlazor/Models/Bill.cs`, `Expense.cs`, `RepeatChoice.cs`
  - `bills-frontend/BillsFrontEndBlazor/Services/BillService.cs`, `ExpenseService.cs`, `SpaceService.cs`
  - `bills-frontend/BillsFrontEndBlazor/Pages/Index.razor` & `.cs`, `Pages/Bills.razor` & `.cs`, `Pages/Spending.razor` & `.cs`
  - `bills-frontend/BillsFrontEndBlazor/Shared/ManageSpaceSheet.razor`, `ExpenseForm.razor`, `RepeatSheet.razor`, `BillGroup.razor` & `.css`, `ExpenseGroup.razor` & `.css`
  - Docs: `README.md`, `BillsMinimalApi/README.md`, `bills-frontend/BillsFrontEndBlazor/README.md`

---

### Task 1: Split & Balance Domain Math + Contracts (`BillsMinimalApi.Contracts`)

**Files:**
- Create: `BillsMinimalApi.Contracts/SplitCalculator.cs`
- Create: `BillsMinimalApi.Contracts/BalanceDtos.cs`
- Modify: `BillsMinimalApi.Contracts/BillRepeat.cs`
- Test: `tests/BillsMinimalApi.UnitTests/SplitAndBalanceTests.cs`

**Interfaces:**
- Consumes: existing `BillsMinimalApi.Contracts` (`SpaceLimits`, `SpaceMessages`, `BillRepeat`, `RepeatRequest`)
- Produces:
  - `SplitCalculator.Divide(decimal amount, IReadOnlyList<string> participantIds) -> IReadOnlyDictionary<string, decimal>` (throws `ArgumentException` if `participantIds` is empty after deduplication; sorts by `StringComparer.Ordinal`; integer-cent exact sum)
  - `SplitExpenseEntry(string PaidByUserId, decimal Total, IReadOnlyList<string> SplitUserIds)` and `SettlementEntry(string FromUserId, string ToUserId, decimal Amount)`
  - `BalanceCalculator.Compute(IEnumerable<string> memberIds, IEnumerable<SplitExpenseEntry> expenses, IEnumerable<SettlementEntry> settlements) -> IReadOnlyDictionary<string, decimal>` (includes every `memberId` initialized to `0.00m` plus any user referenced by expenses/settlements; guarantees `sum == 0.00m`)
  - `SuggestedTransfer(string FromUserId, string ToUserId, decimal Amount)`
  - `SettlementPlanner.Suggest(IReadOnlyDictionary<string, decimal> netBalances) -> IReadOnlyList<SuggestedTransfer>` (greedy largest-debtor to largest-creditor matching; deterministic `StringComparer.Ordinal` tie-break; at most `k - 1` transfers)
  - `BalanceDtos.cs`: `MemberBalanceDto`, `SuggestedSettlementDto`, `SettlementDto`, `BalancesResponse`, `CreateSettlementRequest`
  - `BillRepeat.PaidByUserId` (`string?`), `BillRepeat.PaidByName` (`string?`), `RepeatRequest.PaidByUserId` (`string?`)

- [ ] **Step 1: Write failing unit tests in `tests/BillsMinimalApi.UnitTests/SplitAndBalanceTests.cs`**

Cover:
- `Divide_handles_odd_cents_for_purchases_and_refunds_with_exact_sum` *(Review Focus #1 — `$100.00` across `["u2", "u1", "u3"]` → `u1: 33.34, u2: 33.33, u3: 33.33`; `-$100.00` → `u1: -33.34, u2: -33.33, u3: -33.33`; `$0.01` across 3 → `u1: 0.01, u2: 0, u3: 0`; `-$0.01` across 3 → `u1: -0.01, u2: 0, u3: 0`; deduplicates repeated user IDs)*
- `BalanceCalculator_computes_net_balances_across_expenses_refunds_and_settlements_summing_to_zero`
- `BalanceCalculator_handles_payer_not_in_split` (e.g. Sam pays `$60` split only with Alex → Sam `+60`, Alex `-60`)
- `SettlementPlanner_suggests_fewest_payments_and_returns_empty_when_settled` (3-person and 4-person cases, asserting every transfer `> 0`, applying all transfers zeroes every net balance, count `<= nonZero - 1`, deterministic ordering on ties)

- [ ] **Step 2: Run unit tests to verify RED**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter FullyQualifiedName~SplitAndBalanceTests`
Expected: FAIL (types do not exist).

- [ ] **Step 3: Implement `SplitCalculator.cs`, `BalanceDtos.cs`, and extend `BillRepeat.cs`**

Keep `BillsMinimalApi.Contracts` 100% dependency-free. Ensure `SplitCalculator.Divide` rounds `amount * 100m` with `MidpointRounding.AwayFromZero` into `long` cents, computes `baseCents = totalCents / n` and `remainder = totalCents - baseCents * n`, and distributes `Math.Sign(remainder)` to the first `Math.Abs(remainder)` sorted participants.

- [ ] **Step 4: Run unit tests and Blazor build**

Run: `dotnet test tests/BillsMinimalApi.UnitTests` and `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: PASS (0 warnings).

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi.Contracts/SplitCalculator.cs BillsMinimalApi.Contracts/BalanceDtos.cs BillsMinimalApi.Contracts/BillRepeat.cs tests/BillsMinimalApi.UnitTests/SplitAndBalanceTests.cs
git commit -m "Add integer-cent split calculator, net balance calculator, fewest-payments planner, and Stage 5b balance contracts" -- BillsMinimalApi.Contracts/SplitCalculator.cs BillsMinimalApi.Contracts/BalanceDtos.cs BillsMinimalApi.Contracts/BillRepeat.cs tests/BillsMinimalApi.UnitTests/SplitAndBalanceTests.cs
```

---

### Task 2: Split & Settlement Entities, `AddSplitsAndSettlements` Migration, and Test Fixture

**Files:**
- Create: `BillsMinimalApi/Models/ExpenseSplit.cs`
- Create: `BillsMinimalApi/Models/BillSplit.cs`
- Create: `BillsMinimalApi/Models/Settlement.cs`
- Create: `BillsMinimalApi/Migrations/<timestamp>_AddSplitsAndSettlements.cs` (+ `.Designer.cs`, timestamp strictly after `20261211184225_AddSpaces`)
- Modify: `BillsMinimalApi/Data/AppDbContext.cs`
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`
- Test: `tests/BillsMinimalApi.Tests/SplitsMigrationTests.cs`

**Interfaces:**
- Consumes: Task 1 (`SpaceLimits.MaxSettlementNoteLength`), Stage 5a `Space`, `SpaceMember`, `Bill`, `Expense`, `ISpaceRecord`, `AppDbContext`
- Produces:
  - `ExpenseSplit` (`long ExpenseId`, `string UserId`) — composite PK `(ExpenseId, UserId)`, FK `ExpenseId` Cascade, FK `UserId` Restrict, index on `UserId`
  - `BillSplit` (`long BillId`, `string UserId`) — composite PK `(BillId, UserId)`, FK `BillId` Cascade, FK `UserId` Restrict, index on `UserId`
  - `Settlement : ISpaceRecord` (`long Id`, `long SpaceId`, `string FromUserId`, `string ToUserId`, `decimal Amount`, `DateTime Date`, `string? Note`, `DateTime CreateTime`) — global query filter `s => s.SpaceId == _currentSpace.Id`, check constraints `"Amount" > 0` and `"FromUserId" <> "ToUserId"`, index on `(SpaceId, Date)`
  - `AppDbContext.ExpenseSplits`, `AppDbContext.BillSplits`, `AppDbContext.Settlements`
  - `PostgresApiFixture.ResetAsync()` truncating `"ExpenseSplits"`, `"BillSplits"`, `"Settlements"` alongside the existing 8 tables

- [ ] **Step 1: Write failing integration test `tests/BillsMinimalApi.Tests/SplitsMigrationTests.cs`**

`AddSplitsAndSettlements_migration_backfills_shared_space_bills_and_expenses_and_leaves_Personal_empty`:
- Creates a throwaway database on the fixture's Postgres container, migrates to `20261211184225_AddSpaces`, seeds a user with a Personal space (1 bill + 1 expense) and a 2-member shared space (1 bill + 1 expense), upgrades to `AddSplitsAndSettlements`, and asserts:
  - Shared bill has 2 `BillSplits` (one per member), shared expense has 2 `ExpenseSplits` (one per member).
  - Personal bill has 0 `BillSplits`, Personal expense has 0 `ExpenseSplits`.
  - `Settlements` table exists and enforces `"Amount" > 0` and `"FromUserId" <> "ToUserId"`.

- [ ] **Step 2: Implement entities, `AppDbContext` configuration, and EF migration `AddSplitsAndSettlements`**

Generate migration via `dotnet ef migrations add AddSplitsAndSettlements --project BillsMinimalApi` (timestamp after `20261211184225_AddSpaces`), then add the SQL backfill statements right after creating `BillSplits` and `ExpenseSplits`:
```sql
INSERT INTO "BillSplits" ("BillId", "UserId")
SELECT b."Id", m."UserId"
FROM "Bills" b
INNER JOIN "Spaces" s ON s."Id" = b."SpaceId"
INNER JOIN "SpaceMembers" m ON m."SpaceId" = b."SpaceId"
WHERE NOT s."IsPersonal";

INSERT INTO "ExpenseSplits" ("ExpenseId", "UserId")
SELECT e."Id", m."UserId"
FROM "Expenses" e
INNER JOIN "Spaces" s ON s."Id" = e."SpaceId"
INNER JOIN "SpaceMembers" m ON m."SpaceId" = e."SpaceId"
WHERE NOT s."IsPersonal";
```
Update `PostgresApiFixture.ResetAsync()` to include `"ExpenseSplits", "BillSplits", "Settlements"`.

- [ ] **Step 3: Run full test suites & Blazor build**

Run: `dotnet test tests/BillsMinimalApi.UnitTests`, `dotnet test tests/BillsMinimalApi.Tests`, `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: ALL tests pass (including new `SplitsMigrationTests`), 0 warnings, 0 pending EF model changes.

- [ ] **Step 4: Commit**

```bash
git add <explicit Task 2 paths>
git commit -m "Add ExpenseSplit, BillSplit and Settlement tables with migration backfilling existing shared spaces" -- <explicit Task 2 paths>
```

---

### Task 3: Shared Splits, Editable Payers, Repeating Split Copy, Move Splits, Bank Import Splits, and Departed-Member Lock

**Files:**
- Create: `BillsMinimalApi/Spaces/SplitRules.cs` (focused helper for validating/normalizing `SplitUserIds` & `PaidByUserId`, checking departed-member lock, loading/syncing split maps without N+1 queries)
- Modify: `BillsMinimalApi/Dtos/BillDto.cs`, `ExpenseDto.cs`
- Modify: `BillsMinimalApi/Mappers/BillMappers.cs`, `ExpenseMappers.cs`
- Modify: `BillsMinimalApi/Spending/BillSpending.cs`
- Modify: `BillsMinimalApi/Repeating/RepeatingBills.cs`
- Modify: `BillsMinimalApi/Endpoints/BillEndPoints.cs`, `ExpenseEndpoints.cs`
- Modify: `BillsMinimalApi/Importing/BankImporter.cs` (verify `PayBillAsync` goes through `BillSpending.ReconcileAsync` and copies `BillSplit` → `ExpenseSplit`)
- Test: `tests/BillsMinimalApi.Tests/SplitsAndPayerTests.cs`

**Interfaces:**
- Consumes: Task 1 (`SpaceMessages`, `BillRepeat.PaidByUserId`), Task 2 (`ExpenseSplit`, `BillSplit`, `AppDbContext`)
- Produces:
  - `BillDto`: `List<string>? SplitUserIds`, `bool IsLockedByFormerMember`, writable `PaidByUserId` on shared-space paid bills
  - `ExpenseDto`: `List<string>? SplitUserIds`, `bool IsLockedByFormerMember`, writable `PaidByUserId` on shared-space expenses
  - `BillRepeat`: populated `PaidByUserId` / `PaidByName` on reads; `RepeatRequest.PaidByUserId` honoured on `PUT /restapi/BillDtos/{id}/repeat` and `POST /restapi/BillDtos` when `PaysItself == true` in shared spaces
  - `SplitRules`:
    - `ResolveCreateSplitsAsync(db, spaceId, isPersonal, requestedSplitIds, ct)` → validates empty/non-member (`400 EmptySplit` / `400`), rejects non-empty on Personal (`400`), defaults omitted/null on shared to all current members
    - `ResolvePayerAsync(db, spaceId, isPersonal, requestedPayerId, fallbackUserId, ct)` → validates current member on shared (`400`), rejects foreign payer on Personal (`400`)
    - `IsLockedByFormerMember(currentMemberIds, paidByUserId, splitUserIds) -> bool`
    - Batched split-map loaders (`LoadBillSplitsAsync`, `LoadExpenseSplitsAsync`, `LoadMemberIdsAsync`) with zero N+1 queries

- [ ] **Step 1: Write failing integration tests in `tests/BillsMinimalApi.Tests/SplitsAndPayerTests.cs`**

Cover:
- `Personal_space_rejects_non_empty_SplitUserIds_and_stores_zero_split_rows`
- `Shared_expense_defaults_to_all_members_and_caller_payer_and_allows_custom_subset_and_payer`
- `Shared_expense_and_bill_reject_empty_split_with_EmptySplit_and_non_member_split_or_payer_with_400`
- `Shared_bill_mirrors_its_splits_and_payer_into_synced_expense_on_pay_edit_and_unpay`
- `Repeating_bill_catch_up_copies_latest_bills_splits_and_series_autopay_payer_and_ignores_later_joiners`
- `Moving_items_updates_splits_Personal_to_shared_shared_to_Personal_and_shared_to_shared`
- `Bank_import_paying_shared_bill_copies_bill_splits_into_synced_expense` *(Review Focus #4)*
- `Historical_paid_bill_and_expense_with_departed_member_lock_financial_edits_only` *(Review Focus #3 — User B leaves via DB or API after being in a paid bill/expense; verify `IsLockedByFormerMember == true`, changing amount / unpaying / payer / split / moving / deleting returns `409 SpaceMessages.LockedByFormerMember`, while changing payee/merchant, category, date, items, or pending flag returns `200`!)*

- [ ] **Step 2: Run tests to verify RED**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter FullyQualifiedName~SplitsAndPayerTests`
Expected: FAIL.

- [ ] **Step 3: Implement `SplitRules.cs`, DTO/mapper updates, `BillSpending` split mirroring, `RepeatingBills` split copy, and endpoint validation + departed-member lock**

Key details from spec §2 & §3:
- `BillSpending.ReconcileAsync` (accepting optional/loaded `billSplitUserIds` or querying `db.BillSplits.Where(s => s.BillId == bill.Id)`): when adding a synced `Expense`, adds matching `ExpenseSplit` rows (`Expense = expense`, `UserId = uid`); when updating an existing synced `Expense`, syncs its `ExpenseSplit` rows to match `bill`'s `BillSplit` rows (and removes all when Personal). Works inside `BillEndPoints`, `RepeatingBills.CatchUpAsync`, AND `BankImporter.PayBillAsync`!
- `RepeatingBills.CatchUpSeriesAsync`: loads the latest bill's `BillSplit` user IDs once per series, and attaches matching `BillSplit` rows to each newly generated `Bill` (passing them to `BillSpending` when auto-paid).
- `BillEndPoints` & `ExpenseEndpoints`:
  - Check `IsLockedByFormerMember` BEFORE applying changes on `PUT` and `DELETE` for paid bills and expenses in shared spaces:
    - Financial change on `Expense`: `dto.Total != expense.Total`, `payerChanged`, `splitsChanged`, `isMoving`, or `DELETE` → `409 SpaceMessages.LockedByFormerMember`.
    - Financial change on paid `Bill`: `dto.PaymentDue != bill.PaymentDue`, `!dto.Paid` (unpaying), `payerChanged`, `splitsChanged`, `isMoving`, or `DELETE` → `409 SpaceMessages.LockedByFormerMember`.
    - Non-financial changes (merchant/payee, category, items, date, pending/card flag, receipt photos) remain allowed! (And when locked, ignore/require `SplitUserIds` and `PaidByUserId` unchanged so saving a category edit doesn't fail the current-member check on the departed member!)
  - Batch-load splits + current member IDs on all list endpoints (zero N+1 queries!).

- [ ] **Step 4: Run full test suites & Blazor build**

Run: `dotnet test tests/BillsMinimalApi.UnitTests`, `dotnet test tests/BillsMinimalApi.Tests`, `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: ALL tests PASS, 0 warnings.

- [ ] **Step 5: Commit**

```bash
git add <explicit Task 3 paths>
git commit -m "Add shared-space splits, editable payers, repeating split inheritance, and departed-member financial locks" -- <explicit Task 3 paths>
```

---

### Task 4: Balances & Settlements API + Leave-Space `$0` Guard & Departure Cleanup

**Files:**
- Create: `BillsMinimalApi/Spaces/SpaceBalances.cs`
- Create: `BillsMinimalApi/Endpoints/BalanceEndpoints.cs`
- Modify: `BillsMinimalApi/Endpoints/SpaceEndpoints.cs`
- Modify: `BillsMinimalApi/Program.cs` (call `app.MapBalanceEndpoints()`)
- Test: `tests/BillsMinimalApi.Tests/BalanceAndSettlementTests.cs`

**Interfaces:**
- Consumes: Task 1 (`SplitCalculator`, `BalanceCalculator`, `SettlementPlanner`, `BalanceDtos`, `SpaceMessages`, `SpaceLimits`), Task 2 (`ExpenseSplit`, `BillSplit`, `Settlement`), Task 3 (shared bills/expenses with splits)
- Produces:
  - `SpaceBalances.ComputeNetAsync(AppDbContext db, long spaceId, CancellationToken ct) -> Dictionary<string, decimal>` (uses `IgnoreQueryFilters()` scoped explicitly to `spaceId`, safe both inside `BalanceEndpoints` and inside `SpaceEndpoints.Leave`!)
  - `SpaceBalances.BuildResponseAsync(AppDbContext db, long spaceId, CancellationToken ct) -> BalancesResponse`
  - `GET /restapi/balances` → `200 OK` `BalancesResponse` (`400 SpaceMessages.PersonalReadOnly` in Personal; catches up repeating bills in the active space first via `CatchUpFilter` so autopay bills due today are reflected in balances!)
  - `POST /restapi/settlements` → `201 Created` `SettlementDto` (`400 PersonalReadOnly` in Personal; `400 BadSettlement` if `FromUserId == ToUserId`, non-member, `Amount <= 0`, >2 decimal places, `>= 10_000_000_000m`, or `Note?.Trim().Length > 140`; locks per-space advisory lock; logs `SpaceId` and `SettlementId` only)
  - `DELETE /restapi/settlements/{id:long}` → `204 No Content` (`400 PersonalReadOnly` in Personal; `404` if not in active space; `409 SpaceMessages.LockedByFormerMember` if `FromUserId` or `ToUserId` is no longer a current member; locks per-space advisory lock; logs `SpaceId` and `SettlementId` only)
  - `POST /restapi/spaces/{id:long}/leave` upgraded inside existing per-space advisory-locked transaction:
    - Last member (`memberCount <= 1`): bypasses `$0` balance check (still requires `ConfirmDelete: true` else `409 LeaveSpaceConflict`).
    - Non-last member: computes caller's net balance via `SpaceBalances.ComputeNetAsync`; if `!= 0.00m`, returns `409` `Results.Problem(SpaceMessages.SettleBeforeLeaving, statusCode: 409)`. If `== 0.00m`:
      1. Finds all unpaid bills (`!b.Paid`) in `spaceId` that have a `BillSplit` for `userId`, deletes `userId`'s `BillSplit` rows on unpaid bills, and for any unpaid bill whose remaining `BillSplit` count becomes `0`, inserts `BillSplit` rows for all remaining `SpaceMembers` of `spaceId`.
      2. For any active (`!s.Stopped`) `BillSeries` in `spaceId` with `s.PaidByUserId == userId`, sets `PaysItself = false` and `PaidByUserId = null`.
      3. Deletes caller's `SpaceMember` row and commits!

- [ ] **Step 1: Write failing integration tests in `tests/BillsMinimalApi.Tests/BalanceAndSettlementTests.cs`**

Cover:
- `Balances_and_settlements_refuse_Personal_space_with_400_PersonalReadOnly`
- `Balances_count_expenses_paid_bills_pending_card_expenses_and_refunds_and_ignore_unpaid_bills`
- `Balances_include_repeating_autopay_bills_due_today_via_catch_up`
- `Settlement_create_updates_balances_and_suggestions_and_delete_reverses_it`
- `Settlement_validation_rejects_same_user_non_member_zero_negative_overlong_note_and_3_decimals`
- `Leave_refuses_non_zero_balance_and_succeeds_after_settling_to_zero` *(Review Focus #5)*
- `Leave_strips_leaver_from_unpaid_bills_reassigns_empty_splits_and_disables_their_autopay` *(Review Focus #2)*
- `Settlement_involving_departed_member_cannot_be_deleted_409_and_reports_IsLocked_true`
- `Last_member_leaving_bypasses_balance_check_and_deletes_space_including_settlements`
- `Balance_and_settlement_logs_never_contain_names_notes_or_amounts`

- [ ] **Step 2: Run tests to verify RED**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter FullyQualifiedName~BalanceAndSettlementTests`
Expected: FAIL.

- [ ] **Step 3: Implement `SpaceBalances.cs`, `BalanceEndpoints.cs`, update `SpaceEndpoints.cs` leave logic, and map in `Program.cs`**

Note: In `BalanceEndpoints`, attach `.AddEndpointFilter<CatchUpFilter>()` to the `/restapi/balances` GET route so autopay repeating bills due today are caught up before reading balances! In `SpaceBalances.BuildResponseAsync`, return `Members` sorted by `DisplayName` (`OrdinalIgnoreCase`), `UserId`, only including **current** `SpaceMembers` (departed members are always at `$0.00` thanks to the leave guard + historical lock!), and return `Settlements` ordered newest `Date` descending then `Id` descending with `IsLocked = !currentMembers.Contains(s.FromUserId) || !currentMembers.Contains(s.ToUserId)`.

- [ ] **Step 4: Run full test suites & Blazor build**

Run: `dotnet test tests/BillsMinimalApi.UnitTests`, `dotnet test tests/BillsMinimalApi.Tests`, `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: ALL tests PASS, 0 warnings.

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi/Spaces/SpaceBalances.cs BillsMinimalApi/Endpoints/BalanceEndpoints.cs BillsMinimalApi/Endpoints/SpaceEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/BalanceAndSettlementTests.cs
git commit -m "Add balances and settlements endpoints, leave-at-zero guard, and unpaid bill and autopay cleanup on member departure" -- BillsMinimalApi/Spaces/SpaceBalances.cs BillsMinimalApi/Endpoints/BalanceEndpoints.cs BillsMinimalApi/Endpoints/SpaceEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/BalanceAndSettlementTests.cs
```

---

### Task 5: Blazor Balances Card & Settle-Up Sheet on Overview + Leave-Space Balance UX

**Files:**
- Create: `bills-frontend/BillsFrontEndBlazor/Services/BalanceService.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/BalancesCard.razor` (+ `.css`)
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/SettleUpSheet.razor` (+ `.css`)
- Modify: `bills-frontend/BillsFrontEndBlazor/Program.cs` (register `BalanceService`)
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Index.razor` & `Index.razor.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ManageSpaceSheet.razor` & `Services/SpaceService.cs`

**Interfaces:**
- Consumes: Task 1 (`BalanceDtos`, `SpaceMessages`, `SpaceLimits`, `SpaceHeaders`), Task 4 endpoints (`/restapi/balances`, `/restapi/settlements`, `POST /restapi/spaces/{id}/leave` `409 SettleBeforeLeaving`), Stage 5a `SpaceState`, `Money.Format`, `ToastService`
- Produces:
  - `BalanceService`: `GetBalancesAsync(CancellationToken ct)`, `CreateSettlementAsync(CreateSettlementRequest req, CancellationToken ct)`, `DeleteSettlementAsync(long id, CancellationToken ct)` — per-request `HttpRequestMessage` with `Authorization` + `X-Space-Id` (never mutating `DefaultRequestHeaders`!)
  - `<BalancesCard>` rendered at the top of `Index.razor` ONLY when `!SpaceState.IsPersonal`
  - `<SettleUpSheet>` pre-filled from any suggested payment (or manual Record settle-up), editable amount (`inputmode="decimal"`), date, optional note
  - `ManageSpaceSheet.razor` cleanly displaying `SpaceMessages.SettleBeforeLeaving` when `LeaveSpaceAsync` returns a non-`LeaveSpaceConflict` `409`

- [ ] **Step 1: Implement `BalanceService.cs` and register via `AddHttpClient<BalanceService>` in `Program.cs`**

Attach `Authorization` and `X-Space-Id` per `HttpRequestMessage` (matching `SpaceService`/`BillService`). Parse `ProblemDetails.detail` on `400`/`409`.

- [ ] **Step 2: Build `BalancesCard.razor` (+ `.css`) and `SettleUpSheet.razor` (+ `.css`), wire into `Index.razor` & `Index.razor.cs`, and handle `SettleBeforeLeaving` in `ManageSpaceSheet.razor`**

Phone-first (390px, then 320px, then desktop) inside existing Nocturne/Bootstrap tokens:
- `BalancesCard`:
  - Member net summary pills: for current user read `"You are owed $X"` / `"You owe $X"` / `"You're settled up"`; for others `"{Name} is owed $X"` / `"{Name} owes $X"` (disambiguating duplicate `DisplayName`s with `(email)`). If all net amounts are `0`, show a single clean `"All settled up"` state.
  - Suggested settle-ups: `"{From} → {To}  $40.00"` + thumb-sized **Settle** button (opens `SettleUpSheet` pre-filled). Plus a subtle `"Record settle-up"` button when members >= 2.
  - Collapsible `"Recent settlements ({count})"` list showing `"{From} → {To} · $X · {MMM d}"` (+ note if present) and a two-step **Delete** confirmation (hidden/disabled with lock tooltip when `settlement.IsLocked`).
- `Index.razor.cs`: when `!SpaceState.IsPersonal`, load balances alongside summary (and reload balances whenever a late bill is marked paid on Overview or a settlement is added/deleted!). When `SpaceState.IsPersonal`, skip calling `/restapi/balances` entirely.
- `SpaceService.LeaveSpaceAsync` & `ManageSpaceSheet.razor`: ensure a `409` with `ProblemDetails.detail == SpaceMessages.SettleBeforeLeaving` (no `BillCount`/`ExpenseCount` conflict object) is surfaced as an error message (`result.Message`) instead of being misread as `LeaveSpaceConflict`!

- [ ] **Step 3: Build Blazor frontend & run unit tests**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor --no-incremental` and `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: Build succeeded, **0 warnings**, **0 errors**; unit tests PASS.

- [ ] **Step 4: Commit**

```bash
git add <explicit Task 5 paths>
git commit -m "Add Overview balances card, settle-up sheet, and leave-space balance refusal handling in Blazor" -- <explicit Task 5 paths>
```

---

### Task 6: Blazor Shared-Space Split & Payer Controls (SplitPicker, ExpenseForm, Bills, RepeatSheet, Row Labels)

**Files:**
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/SplitPicker.razor` (+ `.css`)
- Modify: `bills-frontend/BillsFrontEndBlazor/Models/Bill.cs`, `Expense.cs`, `RepeatChoice.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Services/BillService.cs`, `ExpenseService.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/RepeatSheet.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor` & `.css`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor` & `.css`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor` & `Bills.razor.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor` & `Spending.razor.cs`

**Interfaces:**
- Consumes: Task 1 (`SplitCalculator`, `BillRepeat.PaidByUserId`, `RepeatRequest.PaidByUserId`, `SpaceMessages.LockedByFormerMember`), Task 3 API fields (`SplitUserIds`, `PaidByUserId`, `PaidByName`, `IsLockedByFormerMember`), Stage 5a `SpaceState`
- Produces:
  - `<SplitPicker Members="..." SelectedIds="..." Amount="..." Disabled="..." SelectedIdsChanged="..." />` — 44px checkbox chips, live share preview (`"{N} ways · {Share} each"`), cannot untick last remaining member
  - Shared-space **Paid by** `<select>` and `<SplitPicker>` on `ExpenseForm`, New bill modal (`Bills.razor`), and Bill options sheet (`RepeatSheet.razor`)
  - Shared-space row labels on `BillGroup.razor` (`· {N} ways · {Share} each`, and when paid `· paid by {Name}`) and `ExpenseGroup.razor` (`· {N} ways`, `· paid by {Name}`)
  - Departed-member lock UX (`"Locked because a member in this split left the space."`): disables Amount, Paid by, Split with, Space, unpay, and Delete while keeping Merchant/Payee, Category, Date, Items, Pending toggle, and Photos editable

- [ ] **Step 1: Update Blazor models & services (`Bill.cs`, `Expense.cs`, `RepeatChoice.cs`, `BillService.cs`, `ExpenseService.cs`)**

- Add `List<string>? SplitUserIds` and `bool IsLockedByFormerMember` to `Bill` & `Expense` (preserving both in `Expense.Copy()`!).
- Add `string? PaidByUserId` to `RepeatChoice`.
- In `BillService.ToDto` & `ExpenseService.ToDto`: send `SplitUserIds` and `PaidByUserId` when in a shared space (omit / send null on Personal); pass `PaidByUserId` on `SetRepeatAsync`. Surface `409` `SpaceMessages.LockedByFormerMember` cleanly in `BillWriteResult.ToMessage` and `ExpenseWriteResult.ToMessage`!

- [ ] **Step 2: Build `SplitPicker.razor` (+ `.css`) and integrate into `ExpenseForm`, `Bills.razor`, `RepeatSheet.razor`, `BillGroup.razor`, and `ExpenseGroup.razor`**

Key UX details (spec §2, §3, §6):
- **Personal space:** zero new fields, zero new labels.
- **`ExpenseForm.razor`:** when `!SpaceState.IsPersonal && !FromBill`, show **Paid by** `<select>` (default current user on new expense) and `<SplitPicker>` (default all current members on new expense). If `Model.IsLockedByFormerMember`: show subtle lock banner `"Locked because a member in this split left the space."` and disable Amount, Refund tick, Paid by, Split with, Space, and Delete (keep Merchant, Category, Date, Paid-card toggle, Items, and Photos editable!).
- **`Bills.razor` (New bill modal):** when `!SpaceState.IsPersonal`, show `<SplitPicker>` (default all current members), **Paid by** `<select>` when `Already paid` or `Pays itself` is ticked.
- **`RepeatSheet.razor` (Bill options sheet):** when `!SpaceState.IsPersonal`, show `<SplitPicker>` for the bill's split, **Paid by** `<select>` when `Bill.Paid`, and **Autopay paid by** `<select>` when `_schedule is not null && _paysItself`. If `Bill.IsLockedByFormerMember`: show lock note and disable Split with, Paid by, and Space. Saving changes updates the bill (`PUT /restapi/BillDtos/{id}`) and/or repeat (`PUT /restapi/BillDtos/{id}/repeat`) cleanly.
- **`BillGroup.razor` & `ExpenseGroup.razor`:** in shared spaces (`!IsPersonal`), show compact metadata `· {N} ways · {Share} each` (computing `Share = Money.Format(Math.Abs(amount) / N)` or using `SplitCalculator` for exact display) and `· paid by {Name}` (only when paid on bills). On locked bills (`bill.IsLockedByFormerMember`), disable inline amount edit, unpay toggle pill, bulk-select checkbox, and row delete button (keeping inline Payee, Category, and Due date editable!).

- [ ] **Step 3: Build Blazor frontend & run full automated tests**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor --no-incremental`, `dotnet test tests/BillsMinimalApi.UnitTests`, `dotnet test tests/BillsMinimalApi.Tests`
Expected: Build succeeded **0 warnings, 0 errors**; ALL unit + integration tests PASS.

- [ ] **Step 4: Commit**

```bash
git add <explicit Task 6 paths>
git commit -m "Add shared-space SplitPicker, payer pickers, row split labels, and departed-member lock UX in Blazor" -- <explicit Task 6 paths>
```

---

### Task 7: Live End-to-End Verification (390px/320px/1280px), Phone Screenshot, and Docs

**Files:**
- Create: `docs/screenshots/shared-balances-phone.png`
- Modify: `README.md`, `BillsMinimalApi/README.md`, `bills-frontend/BillsFrontEndBlazor/README.md`

**Interfaces:**
- Consumes: Complete Stage 5b backend + Blazor UI from Tasks 1–6
- Produces: Live Playwright verification at 390px, 320px, and 1280px; 390px phone screenshot of Overview Balances card; updated READMEs with Stage 5b documentation and exact final test counts

- [ ] **Step 1: Live multi-user Playwright verification at 390px, 320px, and 1280px**

Start local Postgres (`docker compose up -d db --wait`) + API (`http://localhost:5131`) + Blazor (`http://localhost:5254`), and verify with Playwright (3 users: Sam, Alex, Jordan in `"Banff trip"`):
1. Add `$100.00` shared expense paid by Sam split 3 ways (`3 ways · $33.33 each` preview, exact cent shares in net balances), add `$60.00` expense paid by Alex with Jordan unticked (2 ways), add a `$90.00` shared bill + quick-pay (`paid by Sam`), add a `-$30.00` refund reversing balances.
2. Verify **Overview Balances card** at **390px**, **320px**, and **1280px** (`scrollWidth == innerWidth`, net balances sum to `$0.00`, suggested settle-ups minimal, capture clean 390px phone screenshot `docs/screenshots/shared-balances-phone.png`).
3. Tap **Settle** on a suggestion → record partial payment → verify balances update → record remaining settle-up → verify user reaches `$0.00`; test deleting a mistaken settlement.
4. Attempt to leave `"Banff trip"` while balance `!= $0` → verify `"Settle your balance before leaving this space."` refusal; settle to `$0` → leave cleanly.
5. Verify departed member's historical paid item displays the lock note (financial controls & Delete disabled, Category edit still saves cleanly).
6. Verify Personal space shows ZERO split, payer, or balance UI.
7. Verify API logs contain ZERO space names, display names, emails, notes, payees, or amounts.

- [ ] **Step 2: Update the three READMEs (`README.md`, `BillsMinimalApi/README.md`, `bills-frontend/BillsFrontEndBlazor/README.md`)**

Document Stage 5b (splits, editable payers, repeating split inheritance, integer-cent rounding, net balances + fewest-payments settle-ups, leave-at-`$0` guard, departed-member financial lock, Overview Balances card with `docs/screenshots/shared-balances-phone.png`, new routes `/restapi/balances`, `/restapi/settlements`, and exact final test counts).

- [ ] **Step 3: Re-run full verification and commit**

Run:
- `dotnet test tests/BillsMinimalApi.UnitTests`
- `dotnet test tests/BillsMinimalApi.Tests`
- `dotnet build bills-frontend/BillsFrontEndBlazor` (0 warnings)
- `git status --short`

```bash
git add README.md BillsMinimalApi/README.md bills-frontend/BillsFrontEndBlazor/README.md docs/screenshots/shared-balances-phone.png
git commit -m "Document Stage 5b splits, balances, settle-ups, and updated test counts across the READMEs" -- README.md BillsMinimalApi/README.md bills-frontend/BillsFrontEndBlazor/README.md docs/screenshots/shared-balances-phone.png
```
