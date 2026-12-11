# Shared Spaces (Stage 5a: Spaces & Sharing) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build Stage 5a of Shared Spaces — migrating Personal into a space, adding display names, shared space management, single-use 7-day invite links, moving non-repeating bills/expenses between spaces, and cross-space bank CSV import recognition — so households and groups can pool bills and spending immediately while keeping Stage 5b (splits, balances, settle-ups) clean to layer on top.

**Architecture:** Personal becomes a `Space` (`IsPersonal = true`, `PersonalOwnerId = userId`) created on registration and backfilled in one migration. `Bill`, `BillSeries`, `Expense`, and `ReceiptPhoto` replace `OwnerId` with `SpaceId` and use a single fail-closed EF Core global query filter (`e => e.SpaceId == _currentSpace.Id`) populated by `SpaceResolutionMiddleware` from an optional `X-Space-Id` header (defaulting to Personal, returning `404` for non-member spaces). `BankAccount` and `BankRow` stay `OwnerId`-scoped; bank import matches across all spaces the user belongs to (only expenses the user paid) and adds new rows to Personal.

**Tech Stack:** .NET / ASP.NET Core Minimal API, EF Core + Npgsql (PostgreSQL 16), Blazor Server + Razor Pages, xUnit + Testcontainers, Playwright (live verification).

**Spec:** [docs/superpowers/specs/2026-12-11-shared-spaces-design.md](../specs/2026-12-11-shared-spaces-design.md)

## Global Constraints

- `BillsMinimalApi.Contracts` stays dependency-free (no EF, no ASP.NET, no serializer attributes), formats with `CultureInfo.InvariantCulture`, and uses UTC midnight (`DateTimeKind.Utc`) dates.
- New code reads "today" via `UtcDateTime.TodayFrom(TimeProvider)` and current UTC time via `TimeProvider.GetUtcNow().UtcDateTime`.
- Exact limits (`SpaceLimits`): `MaxNameLength = 60`, `MaxDisplayNameLength = 60`, `MaxActiveInvites = 20`, `InviteLifetimeDays = 7`, `MaxSettlementNoteLength = 140`.
- Exact verbatim messages (`SpaceMessages`):
  - `BadName` = `"Give the space a name of 1 to 60 characters."`
  - `BadDisplayName` = `"Give your display name 1 to 60 characters."`
  - `PersonalReadOnly` = `"Personal space can't be renamed, shared or left."`
  - `InvalidInvite` = `"This invite link is no longer valid."`
  - `TooManyInvites` = `"Too many open invite links. Cancel an old one first."`
  - `Changed` = `"Something changed while you were editing. Reload and try again."`
  - `NoCardPaymentInShared` = `"Credit card payment bills can only live in Personal."`
  - `CannotMoveRepeating` = `"Repeating bills can't move between spaces."`
  - `OnlyPayerCanMoveOut` = `"Only the person who paid can move this out of the space."`
- Header name: `X-Space-Id` (omitted → caller's Personal space; invalid integer → `400`; non-member or nonexistent → `404`).
- Privacy & logs: never log space names, invite tokens, display names, emails, payees, or amounts — IDs and counts only. Never read/print `ANTHROPIC_API_KEY`.
- Visual & phone-first design: keep existing tokens, modal markup (`.modal-backdrop`, `.modal`, `.tag`, `.add`), and Phosphor icons; no restyle of existing pages; design new UI at 390px first, verify 320px and 1280px.
- Git discipline: branch `shared-spaces`; plain single-sentence commit messages (no `feat:` prefix); explicit `git add <paths>` and `git commit -m "..." -- <paths>`; never touch `D docs/mobile-layout-follow-up.md` or `?? overview.png`.
- Verification commands (repo root):
  - `dotnet test tests/BillsMinimalApi.UnitTests`
  - `dotnet test tests/BillsMinimalApi.Tests` (Docker required)
  - `dotnet build bills-frontend/BillsFrontEndBlazor` (0 warnings)

## Review Focus

1. **Two users accepting the same single-use invite link simultaneously** → atomic conditional UPDATE guarantees one `200` winner and one `404` (`SpaceMessages.InvalidInvite`) — pinned in Task 4 (`Concurrent_join_only_lets_one_user_consume_the_invite`).
2. **Two members opening a shared space simultaneously when a repeating bill is due** → per-space advisory lock guarantees exactly one bill and one expense are created — pinned in Task 5 (`Concurrent_catch_up_by_two_members_creates_one_bill`).
3. **Moving a paid bill (with synced expense) or standalone expense (with receipt photos) to another space** → child expense / receipt photos move atomically; old space gets `404` on photo/expense, target space sees them — pinned in Task 5 (`Moving_expense_moves_its_receipt_photos_with_it`, `Moving_paid_bill_moves_its_synced_expense_with_it`).
4. **Importing a bank CSV after leaving a shared space that held a matched bill/expense** → `POST /restapi/imports` refuses with `409` (`ImportMessages.Changed`) and commits nothing — pinned in Task 6 (`Import_refuses_join_or_pay_bill_after_user_leaves_shared_space`).
5. **Stale `localStorage` space ID after leaving or deleting a space** → `SpaceState` falls back to Personal instead of stranding the UI on a `404` — pinned in Task 7/8 (`SpaceState` initialization + Task 8 live verification).

## File Structure

- **Create:**
  - `BillsMinimalApi.Contracts/SpaceLimits.cs` — limits, header name (`SpaceHeaders.HeaderName`), and `DisplayNames.FromEmail` / trimming helpers
  - `BillsMinimalApi.Contracts/SpaceMessages.cs` — verbatim Stage 5a/5b error messages
  - `BillsMinimalApi.Contracts/SpaceDtos.cs` — space, member, invite, join, leave-conflict, and `/auth/me` contracts
  - `BillsMinimalApi/Auth/ICurrentSpace.cs` — `ICurrentSpace`, `MutableCurrentSpace`, `NoCurrentSpace`
  - `BillsMinimalApi/Auth/SpaceResolutionMiddleware.cs` — resolves `X-Space-Id` or Personal space once per request
  - `BillsMinimalApi/Models/ISpaceRecord.cs` — `ISpaceRecord` & `ISpaceAuditedRecord` for space-owned tables
  - `BillsMinimalApi/Models/Space.cs`, `SpaceMember.cs`, `SpaceInvite.cs` — space entities
  - `BillsMinimalApi/Spaces/InviteTokens.cs` — 32-byte URL-safe token generator + SHA-256 hex hasher
  - `BillsMinimalApi/Endpoints/SpaceEndpoints.cs` — `/restapi/spaces` CRUD + leave
  - `BillsMinimalApi/Endpoints/InviteEndpoints.cs` — `/restapi/spaces/{id}/invites` + `/restapi/invites/{token}`
  - `BillsMinimalApi/Migrations/<timestamp>_AddSpaces.cs` (+ `.Designer.cs`) — data backfill + schema migration
  - `bills-frontend/BillsFrontEndBlazor/wwwroot/js/spaces.js` — `localStorage` space ID + clipboard copy helper
  - `bills-frontend/BillsFrontEndBlazor/Services/SpaceState.cs` — per-circuit active space state + `OnSpaceChanged`
  - `bills-frontend/BillsFrontEndBlazor/Services/SpaceService.cs` — HTTP client for spaces, invites, `/auth/me`
  - `bills-frontend/BillsFrontEndBlazor/Shared/SpaceSwitcher.razor` (+ `.css`) — top bar & sidebar switcher + New Space modal
  - `bills-frontend/BillsFrontEndBlazor/Shared/ManageSpaceSheet.razor` (+ `.css`) — rename, members, invites, leave sheet
  - `bills-frontend/BillsFrontEndBlazor/Pages/Join.razor` — `/join/{Token}` invite preview & acceptance page
  - Tests: `SpaceContractsTests.cs`, `InviteTokensTests.cs` (unit); `SpaceMigrationAndScopingTests.cs`, `SpaceEndpointsTests.cs`, `InviteEndpointsTests.cs`, `SharedSpaceBillsAndMoveTests.cs`, `ImportSpacesTests.cs` (integration)
- **Modify:**
  - `BillsMinimalApi.Contracts/ImportDtos.cs` — add `SpaceName` to `ImportRowDto`
  - `BillsMinimalApi/Models/AppUser.cs`, `bill.cs`, `BillSeries.cs`, `Expense.cs`, `ReceiptPhoto.cs`
  - `BillsMinimalApi/Data/AppDbContext.cs`, `DbSeeder.cs`, `DemoPurchases.cs`
  - `BillsMinimalApi/Spending/BillSpending.cs`
  - `BillsMinimalApi/Repeating/RepeatingBills.cs`, `CatchUpFilter.cs`
  - `BillsMinimalApi/Dtos/AuthDtos.cs`, `BillDto.cs`, `ExpenseDto.cs`
  - `BillsMinimalApi/Mappers/BillMapper.cs`, `ExpenseMapper.cs`
  - `BillsMinimalApi/Endpoints/AuthEndpoints.cs`, `BillEndPoints.cs`, `ExpenseEndpoints.cs`, `ImportEndpoints.cs`
  - `BillsMinimalApi/Importing/ImportSorting.cs`, `ImportReads.cs`, `BankImporter.cs`
  - `BillsMinimalApi/Program.cs`
  - `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs` (and any existing test reading `.OwnerId` directly on `Bill`/`Expense`/`BillSeries`/`ReceiptPhoto`)
  - `bills-frontend/BillsFrontEndBlazor/Program.cs`, `Pages/_Layout.cshtml`, `Pages/Account/Register.cshtml` & `.cs`, `Services/ApiAuthClient.cs`, `BillService.cs`, `ExpenseService.cs`, `ImportService.cs`, `Shared/MainLayout.razor` & `.css`, `Shared/NavMenu.razor` & `.css`, `Shared/ExpenseForm.razor`, `Shared/RepeatSheet.razor`, `Pages/Index.razor.cs`, `Pages/Bills.razor` & `.cs`, `Pages/Spending.razor` & `.cs`, `Pages/Reports.razor` & `.cs`
  - Docs: `README.md`, `BillsMinimalApi/README.md`, `bills-frontend/BillsFrontEndBlazor/README.md`

---

### Task 1: Shared Space Contracts & Display-Name Helpers

**Files:**
- Create: `BillsMinimalApi.Contracts/SpaceLimits.cs`
- Create: `BillsMinimalApi.Contracts/SpaceMessages.cs`
- Create: `BillsMinimalApi.Contracts/SpaceDtos.cs`
- Modify: `BillsMinimalApi.Contracts/ImportDtos.cs`
- Test: `tests/BillsMinimalApi.UnitTests/SpaceContractsTests.cs`

**Interfaces:**
- Consumes: existing `BillsMinimalApi.Contracts/ImportDtos.cs`
- Produces:
  - `SpaceHeaders.HeaderName = "X-Space-Id"`
  - `SpaceLimits` (`MaxNameLength`, `MaxDisplayNameLength`, `MaxActiveInvites`, `InviteLifetimeDays`, `MaxSettlementNoteLength`)
  - `DisplayNames.FromEmail(string? email) -> string` (local part before `@`, trimmed, max 60, fallback `"User"`)
  - `DisplayNames.Normalize(string? displayName, string? fallbackEmail) -> string` (trimmed if non-empty, else `FromEmail`)
  - `SpaceMessages` (all 12 verbatim strings from spec §8)
  - DTOs: `MeDto(string Id, string Email, string DisplayName)`, `UpdateMeRequest(string DisplayName)`, `SpaceMemberDto(string UserId, string DisplayName, string Email, DateTime JoinedAt)`, `SpaceDto(long Id, string Name, bool IsPersonal, int Version, List<SpaceMemberDto> Members)`, `CreateSpaceRequest(string Name)`, `RenameSpaceRequest(string Name, int Version)`, `LeaveSpaceRequest(bool ConfirmDelete)`, `LeaveSpaceConflict(int BillCount, int ExpenseCount, string Message)`, `SpaceInviteDto(long Id, string CreatedByName, DateTime CreateTime, DateTime ExpiresAt)`, `CreatedInviteDto(long Id, string Token, string CreatedByName, DateTime ExpiresAt)`, `InvitePreviewDto(long SpaceId, string SpaceName, int MemberCount, bool AlreadyMember)`, `JoinSpaceResult(long SpaceId, string SpaceName, bool AlreadyMember)`
  - `ImportRowDto.SpaceName` (`string?`, null for Personal)

- [ ] **Step 1: Write failing unit tests in `tests/BillsMinimalApi.UnitTests/SpaceContractsTests.cs`**

```csharp
[Theory]
[InlineData("sam@example.com", "sam")]
[InlineData("  alex.chen@domain.ca  ", "alex.chen")]
[InlineData("@nope.com", "User")]
[InlineData("", "User")]
[InlineData(null, "User")]
public void FromEmail_extracts_local_part_or_falls_back_to_User(string? email, string expected)
{
    Assert.Equal(expected, DisplayNames.FromEmail(email));
}

[Fact]
public void FromEmail_truncates_local_part_to_MaxDisplayNameLength()
{
    var longLocal = new string('a', 80);
    var result = DisplayNames.FromEmail($"{longLocal}@example.com");
    Assert.Equal(SpaceLimits.MaxDisplayNameLength, result.Length);
}

[Fact]
public void Normalize_prefers_trimmed_display_name_and_falls_back_to_email()
{
    Assert.Equal("Sam", DisplayNames.Normalize("  Sam  ", "other@example.com"));
    Assert.Equal("other", DisplayNames.Normalize("   ", "other@example.com"));
}
```

- [ ] **Step 2: Run unit test to verify it fails**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter FullyQualifiedName~SpaceContractsTests`
Expected: FAIL (types do not exist yet).

- [ ] **Step 3: Implement `SpaceLimits.cs`, `SpaceMessages.cs`, `SpaceDtos.cs`, and add `SpaceName` to `ImportRowDto` in `ImportDtos.cs`**

Keep all types in `namespace BillsMinimalApi.Contracts;` with zero external dependencies and plain mutable or record shapes matching existing contracts (`ImportDtos.cs`, `ImportMessages.cs`).

- [ ] **Step 4: Run unit tests to verify pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: PASS (all existing 788 + new `SpaceContractsTests`).

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi.Contracts/SpaceLimits.cs BillsMinimalApi.Contracts/SpaceMessages.cs BillsMinimalApi.Contracts/SpaceDtos.cs BillsMinimalApi.Contracts/ImportDtos.cs tests/BillsMinimalApi.UnitTests/SpaceContractsTests.cs
git commit -m "Add shared space contracts, limits, messages, display-name helpers, and import space label" -- BillsMinimalApi.Contracts/SpaceLimits.cs BillsMinimalApi.Contracts/SpaceMessages.cs BillsMinimalApi.Contracts/SpaceDtos.cs BillsMinimalApi.Contracts/ImportDtos.cs tests/BillsMinimalApi.UnitTests/SpaceContractsTests.cs
```

---

### Task 2: Personal-as-a-Space Data Model, Migration, `ICurrentSpace`, Middleware, and Display Names

**Files:**
- Create: `BillsMinimalApi/Auth/ICurrentSpace.cs`
- Create: `BillsMinimalApi/Auth/SpaceResolutionMiddleware.cs`
- Create: `BillsMinimalApi/Models/ISpaceRecord.cs`
- Create: `BillsMinimalApi/Models/Space.cs`
- Create: `BillsMinimalApi/Models/SpaceMember.cs`
- Create: `BillsMinimalApi/Models/SpaceInvite.cs`
- Create: `BillsMinimalApi/Migrations/<timestamp>_AddSpaces.cs` (+ `.Designer.cs`, generated after `20261210195719_AddBankImport`)
- Modify: `BillsMinimalApi/Models/AppUser.cs`, `bill.cs`, `BillSeries.cs`, `Expense.cs`, `ReceiptPhoto.cs`
- Modify: `BillsMinimalApi/Data/AppDbContext.cs`, `DbSeeder.cs`, `DemoPurchases.cs`
- Modify: `BillsMinimalApi/Spending/BillSpending.cs`
- Modify: `BillsMinimalApi/Repeating/RepeatingBills.cs`, `CatchUpFilter.cs`
- Modify: `BillsMinimalApi/Dtos/AuthDtos.cs`
- Modify: `BillsMinimalApi/Endpoints/AuthEndpoints.cs`, `Program.cs`
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs` (and any existing integration tests that inspect `.OwnerId` on `Bill`/`Expense`/`BillSeries`/`ReceiptPhoto` directly)
- Test: `tests/BillsMinimalApi.Tests/SpaceMigrationAndScopingTests.cs`

**Interfaces:**
- Consumes: Task 1 (`SpaceHeaders`, `SpaceLimits`, `SpaceMessages`, `DisplayNames`, `MeDto`, `UpdateMeRequest`)
- Produces:
  - `ICurrentSpace` (`long Id`, `bool IsPersonal`, `string? Name`) + `MutableCurrentSpace` (scoped) + `NoCurrentSpace` (`Id = 0`, `IsPersonal = true`)
  - `ISpaceRecord` (`long SpaceId`, `DateTime CreateTime`) and `ISpaceAuditedRecord : ISpaceRecord` (`int Version`, `DateTime? UpdateTime`)
  - `AppDbContext`: `DbSet<Space> Spaces`, `DbSet<SpaceMember> SpaceMembers`, `DbSet<SpaceInvite> SpaceInvites`; `Bills`, `BillSeries`, `Expenses`, `ReceiptPhotos` filtered by `SpaceId == _currentSpace.Id`; `BankAccounts`, `BankRows` still filtered by `OwnerId == _currentUser.Id`
  - `RepeatingBills.CatchUpAsync(AppDbContext db, long spaceId, DateTime today, CancellationToken ct)` locking on `pg_advisory_xact_lock(hashtext('space:' || spaceId))`
  - `POST /auth/register` (accepts optional `DisplayName`, creates user + Personal `Space` + `SpaceMember` before issuing token), `GET /auth/me` (returns `MeDto`), `PUT /auth/me` (updates `DisplayName`, `400 SpaceMessages.BadDisplayName` on blank/>60 chars)
  - `PostgresApiFixture.PersonalSpaceId` & `OtherPersonalSpaceId` (and `WithSpace(HttpClient, long spaceId)` helper for downstream tests)

- [ ] **Step 1: Write failing integration tests in `tests/BillsMinimalApi.Tests/SpaceMigrationAndScopingTests.cs`**

Cover:
- `Register_creates_Personal_space_and_defaults_DisplayName_from_email` — registers `alice@tests.local` without `DisplayName`, checks `GET /auth/me` returns `DisplayName == "alice"`, checks `Spaces` row exists with `IsPersonal == true` and `PersonalOwnerId == id`.
- `Register_with_DisplayName_stores_trimmed_name_and_PutMe_updates_it` — registers with `"  Bob  "`, checks `"Bob"`, calls `PUT /auth/me` with `"Bobby"`, verifies `"Bobby"`; blank or 61-char name returns `400` with `SpaceMessages.BadDisplayName`.
- `X_Space_Id_omitted_defaults_to_Personal_and_invalid_or_foreign_header_is_rejected` — omitted header returns user's Personal bills; `X-Space-Id: abc` returns `400`; `X-Space-Id: {OtherPersonalSpaceId}` returns `404`; nonexistent ID returns `404`.
- `Seeded_demo_user_has_Personal_space_and_bills_in_it` — checks `demo@billsapp.dev` has `IsPersonal == true`, `DisplayName == "Demo"`, and its seeded bills/expenses carry that `SpaceId` and `PaidByUserId`.

- [ ] **Step 2: Implement entities, `ICurrentSpace`, `SpaceResolutionMiddleware`, `AppDbContext`, `BillSpending`, `RepeatingBills`, `CatchUpFilter`, `DbSeeder`, and `AuthEndpoints`**

Key details from spec §1, §2, §5:
- `Space` has `Id`, `Name` (max 60), `IsPersonal`, `PersonalOwnerId` (nullable max 450, FK → `AppUser` Cascade, unique filtered index `WHERE "PersonalOwnerId" IS NOT NULL`), `Version` (concurrency token), `CreateTime`, `UpdateTime`.
- `SpaceMember` has composite PK `(SpaceId, UserId)`, `JoinedAt` (UTC).
- `SpaceInvite` has `Id`, `SpaceId` (Cascade), `TokenHash` (fixed 64, unique index), `CreatedByUserId` (Cascade), `CreateTime`, `ExpiresAt`, `UsedAt`, `UsedByUserId` (SetNull), `CancelledAt`.
- `Bill`, `BillSeries`, `Expense`, `ReceiptPhoto` implement `ISpaceAuditedRecord` / `ISpaceRecord` (replacing `OwnerId` with `SpaceId` FK → `Spaces` Cascade). `Expense.PaidByUserId` is required (max 450, FK → `AppUser` Restrict); `Bill.PaidByUserId` and `BillSeries.PaidByUserId` are nullable (max 450, FK → `AppUser` Restrict).
- `AppDbContext.StampAuditFields()` stamps `ISpaceRecord` (`SpaceId` from `_currentSpace.Id` if `SpaceId == 0`, fail if `<= 0`; `SpaceId` mutable ONLY when explicitly moved — do NOT force `IsModified = false` on `SpaceId` so Task 5 can move items between spaces, while keeping `IOwnedRecord.OwnerId` immutable!).
- `SpaceResolutionMiddleware` runs right after `UseAuthorization()` on `/restapi/BillDtos`, `/restapi/expenses`, `/restapi/receipts`, `/restapi/receipt-photos` (and future `/restapi/balances`, `/restapi/settlements`) for authenticated requests: missing header → lookup `PersonalOwnerId == userId`; non-long → `400`; valid long → lookup joined with `SpaceMembers` for `(spaceId, userId)` → if missing, short-circuit `404`.
- `BillSpending.NewExpense` sets `SpaceId = bill.SpaceId` and `PaidByUserId = bill.PaidByUserId ?? throw ...` (callers — `BillEndPoints`, `RepeatingBills`, `BankImporter`, and `DbSeeder` — stamp `bill.PaidByUserId` whenever `bill.Paid` is true); `Mirror` keeps `PaidByUserId` in sync.
- `AuthEndpoints`: `POST /auth/register` creates `AppUser` (with `DisplayNames.Normalize(request.DisplayName, request.Email)`) and inserts its Personal `Space` + `SpaceMember` (if space insert fails, delete user and fail cleanly). `GET /auth/me` reads `DisplayName` from DB (`Users.AsNoTracking().Where(u => u.Id == id)`). `PUT /auth/me` validates trimmed length 1..60, updates `DisplayName`, returns `MeDto`.
- `RepeatingBills.CatchUpAsync(db, spaceId, today, ct)` locks on `pg_advisory_xact_lock(hashtext('space:' || spaceId))`, stamps `SpaceId = series.SpaceId` on new bills, and if `series.PaysItself`, stamps `PaidByUserId = series.PaidByUserId` on new paid bills + expenses.

- [ ] **Step 3: Create EF migration `AddSpaces` with complete SQL backfill**

Generate with `dotnet ef migrations add AddSpaces --project BillsMinimalApi` (timestamp strictly after `20261210195719_AddBankImport`), then inspect and verify the migration follows spec §5 steps 1–8 verbatim:
1. Add `DisplayName` nullable → SQL backfill `COALESCE(NULLIF(LEFT(split_part("Email", '@', 1), 60), ''), 'User')` → alter `NOT NULL`.
2. Create `Spaces`, `SpaceMembers`, `SpaceInvites` + unique filtered index on `Spaces("PersonalOwnerId")`.
3. Insert Personal `Space` + `SpaceMembers` for every existing `AspNetUsers` row.
4. Add nullable `SpaceId` to `Bills`, `BillSeries`, `Expenses`, `ReceiptPhotos` and nullable `PaidByUserId` to `Bills`, `BillSeries`, `Expenses`.
5. Backfill `SpaceId` by joining `OwnerId = Spaces."PersonalOwnerId"`, and backfill `PaidByUserId` (`Expenses` = `OwnerId`, `Bills` = `OwnerId` if `Paid` else `NULL`, `BillSeries` = `OwnerId` if `PaysItself` else `NULL`).
6. Alter `SpaceId` `NOT NULL` on all four tables and `Expenses.PaidByUserId` `NOT NULL`.
7. Add FKs & replacement `SpaceId` indexes, drop old `OwnerId` FKs/indexes/columns on those four tables (leaving `BankAccounts` and `BankRows` untouched).

- [ ] **Step 4: Update `PostgresApiFixture.cs` and any existing tests asserting `OwnerId` directly on `Bill`/`Expense`/`BillSeries`/`ReceiptPhoto`**

In `PostgresApiFixture.ResetAsync()`:
- Truncate `"BankRows", "BankAccounts", "Bills", "BillSeries", "Expenses", "ExpenseItems", "ReceiptPhotos", "SpaceInvites" RESTART IDENTITY CASCADE`.
- Run `DELETE FROM "Spaces" WHERE NOT "IsPersonal"` (preserves `user-a` and `user-b`'s Personal spaces!).
- Expose `PersonalSpaceId`, `OtherPersonalSpaceId`, and `CreateSpaceClient(HttpClient baseClient, long spaceId)` helper.
- Update `BillOwnershipTests` / `ExpenseOwnershipTests` / `CatchUpTests` only where they directly read `entity.OwnerId` on `Bill`/`Expense` (to read `entity.SpaceId == fixture.PersonalSpaceId`). Keep all HTTP-level assertions completely untouched!

- [ ] **Step 5: Run full test suites and Blazor build**

Run:
- `dotnet test tests/BillsMinimalApi.UnitTests`
- `dotnet test tests/BillsMinimalApi.Tests`
- `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: ALL unit tests + ALL 408 existing integration tests + new `SpaceMigrationAndScopingTests` PASS; Blazor 0 warnings.

- [ ] **Step 6: Commit**

```bash
git add <explicit Task 2 paths>
git commit -m "Move bills, series, expenses and photos into per-user Personal spaces with X-Space-Id scoping and user display names" -- <explicit Task 2 paths>
```

---

### Task 3: Spaces & Members API (`/restapi/spaces`)

**Files:**
- Create: `BillsMinimalApi/Endpoints/SpaceEndpoints.cs`
- Modify: `BillsMinimalApi/Program.cs` (call `app.MapSpaceEndpoints()`)
- Test: `tests/BillsMinimalApi.Tests/SpaceEndpointsTests.cs`

**Interfaces:**
- Consumes: Task 1 (`SpaceDto`, `SpaceMemberDto`, `CreateSpaceRequest`, `RenameSpaceRequest`, `LeaveSpaceRequest`, `LeaveSpaceConflict`, `SpaceLimits`, `SpaceMessages`), Task 2 (`AppDbContext`, `ICurrentUser`, `Space`, `SpaceMember`)
- Produces:
  - `GET /restapi/spaces` → `List<SpaceDto>` (Personal first, then shared sorted by `Name` OrdinalIgnoreCase, `Id`; members sorted by `DisplayName`, `UserId`)
  - `POST /restapi/spaces` → `201 Created` `SpaceDto` (400 `SpaceMessages.BadName` if trimmed name empty or >60)
  - `PUT /restapi/spaces/{id:long}` → `200 OK` `SpaceDto` (`404` non-member, `400 SpaceMessages.PersonalReadOnly` on Personal, `400 SpaceMessages.BadName`, `409 SpaceMessages.Changed` on stale `Version`)
  - `POST /restapi/spaces/{id:long}/leave` → `204 No Content` (`404` non-member, `400 SpaceMessages.PersonalReadOnly` on Personal; if last member and `!ConfirmDelete`, `409` with `LeaveSpaceConflict(billCount, expenseCount, message)`; if last member and `ConfirmDelete`, deletes `Space` + logs ID & counts only; if other members exist, deletes caller's `SpaceMember` row only)

- [ ] **Step 1: Write failing integration tests in `tests/BillsMinimalApi.Tests/SpaceEndpointsTests.cs`**

Cover:
- `GetSpaces_returns_Personal_first_then_shared_alphabetically_with_members`
- `CreateSpace_trims_name_adds_creator_as_member_and_rejects_bad_names`
- `RenameSpace_updates_name_enforces_version_409_and_refuses_Personal_or_non_member`
- `LeaveSpace_when_not_last_member_removes_only_caller_and_preserves_space_data`
- `LeaveSpace_when_last_member_returns_409_counts_until_confirmed_then_deletes_space_and_preserves_bank_rows`
- `LeaveSpace_refuses_Personal_with_400_and_non_member_with_404`
- `Space_logs_contain_no_space_name_or_user_email` (via `fixture.Logs`)

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter FullyQualifiedName~SpaceEndpointsTests`
Expected: FAIL (404 on `/restapi/spaces`).

- [ ] **Step 3: Implement `BillsMinimalApi/Endpoints/SpaceEndpoints.cs` and wire into `Program.cs`**

Lock `POST /restapi/spaces/{id}/leave` inside a transaction with `pg_advisory_xact_lock(hashtext('space:' || id))` so two members leaving simultaneously cannot race the last-member check. Log only IDs and counts.

- [ ] **Step 4: Run integration tests**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter FullyQualifiedName~SpaceEndpointsTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi/Endpoints/SpaceEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/SpaceEndpointsTests.cs
git commit -m "Add endpoints to list, create, rename and leave shared spaces with last-member deletion guard" -- BillsMinimalApi/Endpoints/SpaceEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/SpaceEndpointsTests.cs
```

---

### Task 4: Single-Use 7-Day Invite Links API

**Files:**
- Create: `BillsMinimalApi/Spaces/InviteTokens.cs`
- Create: `BillsMinimalApi/Endpoints/InviteEndpoints.cs`
- Modify: `BillsMinimalApi/Program.cs` (call `app.MapInviteEndpoints()`)
- Test: `tests/BillsMinimalApi.UnitTests/InviteTokensTests.cs`
- Test: `tests/BillsMinimalApi.Tests/InviteEndpointsTests.cs`

**Interfaces:**
- Consumes: Task 1 (`SpaceInviteDto`, `CreatedInviteDto`, `InvitePreviewDto`, `JoinSpaceResult`, `SpaceLimits`, `SpaceMessages`), Task 2 (`AppDbContext`, `SpaceInvite`, `SpaceMember`, `TimeProvider`), `RateLimitSetup.AuthPolicy`
- Produces:
  - `InviteTokens.Generate() -> (string RawToken, string TokenHash)` (32 random bytes, URL-safe base64 without padding, lowercase 64-char SHA-256 hex)
  - `InviteTokens.Hash(string rawToken) -> string`
  - `POST /restapi/spaces/{id:long}/invites` → `201 Created` `CreatedInviteDto` (400 Personal, 404 non-member, 400 `TooManyInvites` at >= 20 active)
  - `GET /restapi/spaces/{id:long}/invites` → `200 OK` `List<SpaceInviteDto>` (active only, never raw tokens)
  - `DELETE /restapi/spaces/{id:long}/invites/{inviteId:long}` → `204 No Content` (404 non-member or wrong space; idempotent cancel)
  - `GET /restapi/invites/{token}` → `200 OK` `InvitePreviewDto` or `404` `SpaceMessages.InvalidInvite` (rate-limited `AuthPolicy`)
  - `POST /restapi/invites/{token}/join` → `200 OK` `JoinSpaceResult` or `404` `SpaceMessages.InvalidInvite` (rate-limited `AuthPolicy`; already-member does not consume invite; concurrent joins use atomic conditional `ExecuteUpdateAsync` so only one wins)

- [ ] **Step 1: Write failing unit + integration tests**

In `InviteTokensTests.cs`:
- `Generate_produces_url_safe_token_and_matching_64_char_lowercase_sha256_hash`
- `Two_generated_tokens_differ`

In `InviteEndpointsTests.cs`:
- `Create_list_and_cancel_invites_never_expose_raw_token_after_creation_and_cap_at_20`
- `Create_invite_refuses_Personal_with_400_and_non_member_with_404`
- `Preview_and_join_succeed_and_mark_invite_used_then_second_use_returns_404`
- `Expired_cancelled_and_unknown_tokens_all_return_identical_404_InvalidInvite` (using `fixture.Clock` +7 days)
- `Already_member_preview_and_join_return_alreadyMember_true_without_consuming_invite`
- `Concurrent_join_only_lets_one_user_consume_the_invite` *(Review Focus #1 — two fresh users call `/join` in parallel via `Task.WhenAll`; assert one `200` and one `404`, and only one `SpaceMember` added)*
- `Invite_logs_never_contain_raw_token_or_space_name`

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter FullyQualifiedName~InviteTokensTests` and `dotnet test tests/BillsMinimalApi.Tests --filter FullyQualifiedName~InviteEndpointsTests`
Expected: FAIL.

- [ ] **Step 3: Implement `InviteTokens.cs`, `InviteEndpoints.cs`, and wire into `Program.cs`**

In `POST /restapi/invites/{token}/join`: inside a transaction, check `alreadyMember` first; if not already a member, run `db.SpaceInvites.Where(i => i.Id == invite.Id && i.UsedAt == null && i.CancelledAt == null && i.ExpiresAt > now).ExecuteUpdateAsync(s => s.SetProperty(i => i.UsedAt, now).SetProperty(i => i.UsedByUserId, userId))`; if affected rows == 0, rollback and return `404 SpaceMessages.InvalidInvite`; otherwise insert `SpaceMember` and commit.

- [ ] **Step 4: Run unit & integration tests**

Run: `dotnet test tests/BillsMinimalApi.UnitTests` and `dotnet test tests/BillsMinimalApi.Tests --filter FullyQualifiedName~InviteEndpointsTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi/Spaces/InviteTokens.cs BillsMinimalApi/Endpoints/InviteEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.UnitTests/InviteTokensTests.cs tests/BillsMinimalApi.Tests/InviteEndpointsTests.cs
git commit -m "Add single-use 7-day space invite links with hashed tokens and atomic join" -- BillsMinimalApi/Spaces/InviteTokens.cs BillsMinimalApi/Endpoints/InviteEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.UnitTests/InviteTokensTests.cs tests/BillsMinimalApi.Tests/InviteEndpointsTests.cs
```

---

### Task 5: Shared-Space Bill/Expense Rules, `PaidByUserId` Stamping, and Moving Between Spaces

**Files:**
- Modify: `BillsMinimalApi/Dtos/BillDto.cs`, `ExpenseDto.cs`
- Modify: `BillsMinimalApi/Mappers/BillMapper.cs`, `ExpenseMapper.cs`
- Modify: `BillsMinimalApi/Endpoints/BillEndPoints.cs`, `ExpenseEndpoints.cs`
- Test: `tests/BillsMinimalApi.Tests/SharedSpaceBillsAndMoveTests.cs`

**Interfaces:**
- Consumes: Task 1 (`SpaceMessages`), Task 2 (`ICurrentSpace`, `ICurrentUser`, `Bill`, `Expense`, `ReceiptPhoto`, `BillSpending`, `RepeatingBills`), Task 3 & 4 (shared spaces with 2 members)
- Produces:
  - `BillDto`: read-only `string? PaidByUserId`, `string? PaidByName` (filled on reads for paid bills in shared spaces); optional `long? TargetSpaceId` (honoured on `PUT /restapi/BillDtos/{id}`)
  - `ExpenseDto`: read-only `string? PaidByUserId`, `string? PaidByName`; optional `long? TargetSpaceId` (honoured on `PUT /restapi/expenses/{id}`)
  - Shared-space card payment refusal (`400 SpaceMessages.NoCardPaymentInShared`) on bill POST, PUT, repeat, and move-into-shared
  - Moving standalone expenses (+ their `ReceiptPhotos`) and non-repeating bills (+ their synced paid `Expense`) between spaces with payer check (`403 SpaceMessages.OnlyPayerCanMoveOut`), repeating refusal (`400 SpaceMessages.CannotMoveRepeating`), bill-expense refusal (`409 ExpenseEndpoints.FromBillMessage`), non-member target (`404`), and concurrency check (`409`)

- [ ] **Step 1: Write failing integration tests in `tests/BillsMinimalApi.Tests/SharedSpaceBillsAndMoveTests.cs`**

Cover:
- `Two_members_of_shared_space_see_and_edit_same_bills_expenses_summary_and_photos_while_Personal_stays_isolated`
- `Shared_space_refuses_IsCardPayment_on_create_edit_and_move_with_400`
- `PaidByUserId_is_stamped_on_expense_create_bill_mark_paid_and_autopay_and_cleared_on_bill_unpay`
- `Moving_expense_Personal_to_shared_and_back_by_payer_succeeds_and_moves_receipt_photos_with_it` *(Review Focus #3 — verify old space gets 404 on `/restapi/receipt-photos/{photoId}` and target space gets 200)*
- `Moving_expense_out_of_shared_space_by_non_payer_returns_403_OnlyPayerCanMoveOut`
- `Moving_paid_bill_moves_its_synced_expense_with_it` *(Review Focus #3)*
- `Moving_unpaid_bill_out_of_shared_space_is_allowed_by_any_member_and_paid_bill_only_by_payer`
- `Moving_repeating_bill_returns_400_CannotMoveRepeating_and_moving_bill_expense_returns_409_FromBillMessage`
- `Moving_to_non_member_space_returns_404`
- `Concurrent_catch_up_by_two_members_creates_one_bill` *(Review Focus #2 — two members issue parallel `GET /restapi/BillDtos` with `X-Space-Id` when a shared repeating series is due; assert both return 200 and exactly 1 new bill + 1 expense exist)*

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter FullyQualifiedName~SharedSpaceBillsAndMoveTests`
Expected: FAIL.

- [ ] **Step 3: Implement DTO fields, mappers, payer stamping, card-payment guard, and transactional move logic**

Key details:
- Populate `PaidByName` cleanly by loading space member display names (a single small query per list/get when needed, or batch lookup by distinct `PaidByUserId`s in the page — no N+1 queries!).
- On `POST /restapi/BillDtos`: if `Paid == true`, stamp `bill.PaidByUserId = currentUser.Id`; if `Repeat is { PaysItself: true }`, stamp `series.PaidByUserId = currentUser.Id`. On `POST /restapi/expenses`: stamp `expense.PaidByUserId = currentUser.Id`.
- On `PUT /restapi/BillDtos/{id}`: when `Paid` flips `false → true`, set `bill.PaidByUserId = currentUser.Id`; when `true → false`, set `bill.PaidByUserId = null`; when staying paid, preserve `bill.PaidByUserId`. When `TargetSpaceId` is specified and `!= currentSpace.Id`: verify `bill.SeriesId == null` (`400`), verify target membership (`404`), verify `!targetSpace.IsPersonal || ...` (`!targetIsShared || !bill.IsCardPayment` → `400`), verify if `!currentSpace.IsPersonal && bill.Paid && bill.PaidByUserId != currentUser.Id` → `403`, then update `bill.SpaceId = targetSpaceId` (and if moving into a shared space while paid, `bill.PaidByUserId = currentUser.Id`) and move its synced `Expense` (`expense.SpaceId = targetSpaceId`) in the same `SaveChangesAsync`.
- On `PUT /restapi/expenses/{id}`: when `TargetSpaceId` is specified and `!= currentSpace.Id`: `BillId != null` is already refused with `409 FromBillMessage`; verify target membership (`404`); if `!currentSpace.IsPersonal && expense.PaidByUserId != currentUser.Id` → `403`; update `expense.SpaceId = targetSpaceId` (if moving into shared, `expense.PaidByUserId = currentUser.Id`) and update all `ReceiptPhotos` for `expense.Id` to `SpaceId = targetSpaceId` inside one transaction!
- On `PUT /restapi/BillDtos/{id}/repeat`: when `PaysItself` is turned on (or created with `PaysItself`), set `series.PaidByUserId = currentUser.Id`; when turned off, set `null`.

- [ ] **Step 4: Run integration tests**

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: PASS (all existing + new `SharedSpaceBillsAndMoveTests`).

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi/Dtos/BillDto.cs BillsMinimalApi/Dtos/ExpenseDto.cs BillsMinimalApi/Mappers/BillMapper.cs BillsMinimalApi/Mappers/ExpenseMapper.cs BillsMinimalApi/Endpoints/BillEndPoints.cs BillsMinimalApi/Endpoints/ExpenseEndpoints.cs tests/BillsMinimalApi.Tests/SharedSpaceBillsAndMoveTests.cs
git commit -m "Enforce shared-space rules, stamp payer on writes, and support moving non-repeating bills and expenses between spaces" -- BillsMinimalApi/Dtos/BillDto.cs BillsMinimalApi/Dtos/ExpenseDto.cs BillsMinimalApi/Mappers/BillMapper.cs BillsMinimalApi/Mappers/ExpenseMapper.cs BillsMinimalApi/Endpoints/BillEndPoints.cs BillsMinimalApi/Endpoints/ExpenseEndpoints.cs tests/BillsMinimalApi.Tests/SharedSpaceBillsAndMoveTests.cs
```

---

### Task 6: Cross-Space Bank CSV Import Recognition

**Files:**
- Modify: `BillsMinimalApi/Importing/ImportSorting.cs`
- Modify: `BillsMinimalApi/Importing/ImportReads.cs`
- Modify: `BillsMinimalApi/Importing/BankImporter.cs`
- Modify: `BillsMinimalApi/Endpoints/ImportEndpoints.cs`
- Test: `tests/BillsMinimalApi.UnitTests/ImportSortingTests.cs`
- Test: `tests/BillsMinimalApi.Tests/ImportSpacesTests.cs`

**Interfaces:**
- Consumes: Task 1 (`ImportRowDto.SpaceName`), Task 2 (`Space`, `SpaceMember`, `PaidByUserId`, `RepeatingBills.CatchUpAsync`), Task 3/4/5 (shared spaces)
- Produces:
  - `BillCandidate` & `ExpenseCandidate` carry optional `string? SpaceName = null` (null for Personal)
  - Shared-space preview reasons append ` · {SpaceName}`:
    - Join: `joined to {Merchant} · {SpaceName}` (+ existing ` · becomes pending` / ` · bill becomes charged to a card`)
    - PayBill: `pays {Payee} · {SpaceName} (due {MMM d})` (+ existing ` · charged to a card`)
  - `ImportReads.ReadAsync` & `BankImporter.ImportAsync` take caller's `userId` and always ignore `X-Space-Id`:
    - Catch up repeating bills across all caller's spaces before reading
    - Match unpaid bills across all caller's spaces, and unjoined expenses where `PaidByUserId == userId` across all caller's spaces
    - Learn store/category from caller's Personal expenses + shared expenses with `PaidByUserId == userId` + caller's `BankRows`
    - `Add` always inserts into caller's Personal space (`SpaceId = personalSpaceId`, `PaidByUserId = userId`)
    - `Join` / `PayBill` verify caller is still a member of the target's space (and for `Join`, `PaidByUserId == userId`), else `409 ImportMessages.Changed`

- [ ] **Step 1: Write failing unit & integration tests**

In `ImportSortingTests.cs`:
- `Shared_space_join_and_pay_bill_reasons_include_space_name_while_Personal_omits_it`

In `ImportSpacesTests.cs`:
- `Import_read_recognises_expense_paid_by_caller_in_shared_space_and_ignores_expense_paid_by_other_member`
- `Import_read_recognises_unpaid_bill_in_shared_space_after_catching_up_shared_repeating_series`
- `Import_apply_adds_new_rows_to_Personal_joins_shared_expense_and_pays_shared_bill_with_caller_as_payer`
- `Import_ignores_X_Space_Id_header_and_still_adds_new_rows_to_Personal`
- `Import_refuses_join_or_pay_bill_after_user_leaves_shared_space` *(Review Focus #4 — read file while in space, leave space, submit `POST /restapi/imports`, assert `409 ImportMessages.Changed` and zero rows saved)*

- [ ] **Step 2: Run tests to verify failure**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter FullyQualifiedName~ImportSortingTests` and `dotnet test tests/BillsMinimalApi.Tests --filter FullyQualifiedName~ImportSpacesTests`
Expected: FAIL.

- [ ] **Step 3: Implement cross-space recognition in `ImportSorting.cs`, `ImportReads.cs`, `BankImporter.cs`, and `ImportEndpoints.cs`**

Use `IgnoreQueryFilters()` explicitly inside `ImportReads` and `BankImporter` scoped to `memberSpaceIds` loaded from `db.SpaceMembers.Where(m => m.UserId == userId)`. Ensure `BankImporter.PayBillAsync` sets `bill.PaidByUserId = userId` before `BillSpending.ReconcileAsync` so the synced expense in the shared space gets `SpaceId = bill.SpaceId` and `PaidByUserId = userId`.

- [ ] **Step 4: Run all unit & integration tests**

Run: `dotnet test tests/BillsMinimalApi.UnitTests` and `dotnet test tests/BillsMinimalApi.Tests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi/Importing/ImportSorting.cs BillsMinimalApi/Importing/ImportReads.cs BillsMinimalApi/Importing/BankImporter.cs BillsMinimalApi/Endpoints/ImportEndpoints.cs tests/BillsMinimalApi.UnitTests/ImportSortingTests.cs tests/BillsMinimalApi.Tests/ImportSpacesTests.cs
git commit -m "Recognise bills and expenses paid by the caller across all shared spaces during bank CSV import while adding new rows to Personal" -- BillsMinimalApi/Importing/ImportSorting.cs BillsMinimalApi/Importing/ImportReads.cs BillsMinimalApi/Importing/BankImporter.cs BillsMinimalApi/Endpoints/ImportEndpoints.cs tests/BillsMinimalApi.UnitTests/ImportSortingTests.cs tests/BillsMinimalApi.Tests/ImportSpacesTests.cs
```

---

### Task 7: Blazor Space State, Space Switcher, Manage Space Sheet, `/join/{token}`, and Display Names

**Files:**
- Create: `bills-frontend/BillsFrontEndBlazor/wwwroot/js/spaces.js`
- Create: `bills-frontend/BillsFrontEndBlazor/Services/SpaceState.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Services/SpaceService.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/SpaceSwitcher.razor` (+ `.css`)
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/ManageSpaceSheet.razor` (+ `.css`)
- Create: `bills-frontend/BillsFrontEndBlazor/Pages/Join.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/_Layout.cshtml`
- Modify: `bills-frontend/BillsFrontEndBlazor/Program.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Services/ApiAuthClient.cs`, `BillService.cs`, `ExpenseService.cs`, `ImportService.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/MainLayout.razor` (+ `.css`), `NavMenu.razor` (+ `.css`)
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Account/Register.cshtml` & `Register.cshtml.cs`

**Interfaces:**
- Consumes: Task 1 (`SpaceHeaders`, `SpaceDto`, `SpaceInviteDto`, `CreatedInviteDto`, `InvitePreviewDto`, `JoinSpaceResult`, `LeaveSpaceConflict`, `MeDto`, `SpaceMessages`, `SpaceLimits`), Task 2–4 endpoints
- Produces:
  - `SpaceState` (scoped): `IReadOnlyList<SpaceDto> Spaces`, `SpaceDto? Active`, `long? ActiveSpaceId`, `bool IsPersonal`, `MeDto? Me`, `bool Loaded`, `event Func<Task>? OnSpaceChanged`, `Task EnsureLoadedAsync(IJSRuntime? js = null)`, `Task SelectAsync(long spaceId, IJSRuntime? js = null)`, `Task RefreshAsync(IJSRuntime? js = null)`
  - `SpaceService` (typed `HttpClient`): `GetMeAsync`, `UpdateDisplayNameAsync`, `GetSpacesAsync`, `CreateSpaceAsync`, `RenameSpaceAsync`, `LeaveSpaceAsync`, `GetInvitesAsync`, `CreateInviteAsync`, `CancelInviteAsync`, `PreviewInviteAsync`, `JoinInviteAsync`
  - `BillService` & `ExpenseService` attach `X-Space-Id` header from `SpaceState.ActiveSpaceId` (or explicit `long? spaceId` overload for Blazor's out-of-circuit `/reports/bills.csv` and `/receipt-photo/{id}` proxy endpoints!)
  - `wwwroot/js/spaces.js`: `window.billsSpaces = { read(), write(id), copy(text) }`

- [ ] **Step 1: Add `wwwroot/js/spaces.js` and include it in `Pages/_Layout.cshtml` with `asp-append-version="true"`**

Keep `read()` / `write(id)` wrapped in `try/catch` (private browsing safe) and `copy(text)` returning `bool` via `navigator.clipboard.writeText` with fallback `false`.

- [ ] **Step 2: Implement `SpaceState.cs`, `SpaceService.cs`, and wire `X-Space-Id` across `BillService.cs`, `ExpenseService.cs`, and `Program.cs`**

Key details:
- In `SpaceState.EnsureLoadedAsync(js)`: loads `GetMeAsync()` + `GetSpacesAsync()` once per circuit, reads remembered `billsManager.spaceId` from `js`, selects it ONLY if it is present in `Spaces`, otherwise falls back cleanly to Personal *(Review Focus #5)*.
- In `Program.cs`: register `AddScoped<SpaceState>()` and `AddHttpClient<SpaceService>(...)`. Update `/reports/bills.csv` and `/receipt-photo/{id:long}` to accept optional `long? spaceId` query param and pass it through to `BillService.GetAllInRangeAsync(..., spaceId, ct)` and `ExpenseService.OpenPhotoAsync(id, spaceId, ct)` (setting `X-Space-Id` on the outgoing `HttpRequestMessage` when `spaceId.HasValue`).
- In `ApiAuthClient.RegisterAsync`: accept optional `string? displayName` and pass it in the JSON body; add optional `DisplayName` input (`maxlength="60"`) to `Pages/Account/Register.cshtml` & `Register.cshtml.cs`.

- [ ] **Step 3: Build `SpaceSwitcher.razor`, `ManageSpaceSheet.razor`, `Pages/Join.razor`, and integrate into `MainLayout.razor` & `NavMenu.razor`**

Design phone-first (390px, then 320px, then desktop) inside existing tokens and `.modal` / `.modal-fullscreen-sm-down` markup:
- `MainLayout.razor`: initializes `SpaceState` on first interactive render (`OnAfterRenderAsync(firstRender)`), places `<SpaceSwitcher Compact="true" />` in `.mobile-bar` beside the menu toggle, and renders `<ManageSpaceSheet />` when opened.
- `NavMenu.razor`: places `<SpaceSwitcher />` directly under `.nav-brand` (shows icon + tooltip when `Railed`), displays `SpaceState.Me?.DisplayName` in `.nav-account-user` with a button to open a small **Edit display name** modal (`PUT /auth/me`).
- `ManageSpaceSheet.razor`: rename form (with `409` conflict message), members list (disambiguating duplicate `DisplayName`s with `(email)` and tagging `(you)`), **Create invite link** → copyable `{Nav.BaseUri}join/{token}` box + *"Works once · expires in 7 days"*, active invites list with **Cancel**, and **Leave space** with regular confirmation or last-member delete warning showing `{BillCount} bills, {ExpenseCount} expenses`.
- `Pages/Join.razor` (`@page "/join/{Token}"`): calls `PreviewInviteAsync(Token)` and renders the three states from spec §1 (Join confirmation, already a member, or `SpaceMessages.InvalidInvite`).

- [ ] **Step 4: Build Blazor frontend to verify 0 warnings**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: Build succeeded, **0 warnings**, **0 errors**.

- [ ] **Step 5: Commit**

```bash
git add <explicit Task 7 paths>
git commit -m "Add Blazor space switcher, manage space sheet, invite join page, display name editing, and X-Space-Id forwarding" -- <explicit Task 7 paths>
```

---

### Task 8: Blazor Page Integration, Moving Bills/Expenses UI, Live Verification, and Docs

**Files:**
- Modify: `bills-frontend/BillsFrontEndBlazor/Models/Bill.cs`, `Models/Expense.cs` (add `PaidByUserId`, `PaidByName`, `TargetSpaceId`)
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Index.razor.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor` & `Bills.razor.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor` & `Spending.razor.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Reports.razor` & `Reports.razor.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/RepeatSheet.razor`
- Modify: `README.md`, `BillsMinimalApi/README.md`, `bills-frontend/BillsFrontEndBlazor/README.md`

**Interfaces:**
- Consumes: Task 5 (`TargetSpaceId`, `PaidByUserId`, `PaidByName`), Task 7 (`SpaceState`, `SpaceService`, `?spaceId=` proxies)
- Produces: Complete end-to-end Stage 5a UI + live Playwright verification at 390px, 320px, and 1280px + updated docs

- [ ] **Step 1: Subscribe all four pages (`Index`, `Bills`, `Spending`, `Reports`) to `SpaceState.OnSpaceChanged` (and unsubscribe in `Dispose`)**

Key details:
- Every page reloads cleanly when the active space switches (cancelling any in-flight load / clearing stale modal or selection state).
- `Reports.razor`: Export CSV link becomes `reports/bills.csv?range={_range.Slug()}{(SpaceState.ActiveSpaceId is { } sid ? $"&spaceId={sid}" : "")}`.
- `Spending.razor`: **Import** button is rendered ONLY when `SpaceState.IsPersonal`. Receipt photo links in `ExpenseForm.razor` append `?spaceId={SpaceState.ActiveSpaceId}` when present.
- `Bills.razor`: hide the `IsCardPayment` checkbox in the New bill modal when `!SpaceState.IsPersonal`.

- [ ] **Step 2: Add Space `<select>` to `ExpenseForm.razor` and broaden `RepeatSheet.razor` into the Bill options sheet**

- In `ExpenseForm.razor` (when `!IsNew && !FromBill && SpaceState.Spaces.Count > 1`): show a **Space** `<select>` listing `SpaceState.Spaces`. If `!SpaceState.IsPersonal && Model.PaidByUserId != SpaceState.Me?.Id`, disable the select and show `"Only {Model.PaidByName} can move this."`. When saved with a different space, pass `TargetSpaceId` on `PUT /restapi/expenses/{id}`, show toast `"Moved to {TargetName}"`, and reload the current space list.
- In `RepeatSheet.razor` (when `Bill.Repeat is null && !Bill.IsCardPayment && SpaceState.Spaces.Count > 1`): show the same **Space** `<select>` (disabled with `"Only {Bill.PaidByName} can move this."` when `!SpaceState.IsPersonal && Bill.Paid && Bill.PaidByUserId != SpaceState.Me?.Id`). Saving a space change calls `PUT /restapi/BillDtos/{id}` with `TargetSpaceId`, shows toast `"Moved to {TargetName}"`, and reloads. Also hide `ChargedToCard`? No — `ChargedToCard` IS allowed in shared spaces (spec §2: pending card spending still counts); only `IsCardPayment` is Personal-only!

- [ ] **Step 3: Build and run full automated test suite**

Run:
- `dotnet test tests/BillsMinimalApi.UnitTests`
- `dotnet test tests/BillsMinimalApi.Tests`
- `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: ALL tests PASS, **0 warnings**.

- [ ] **Step 4: Live end-to-end verification in Docker + Playwright (390px, 320px, 1280px)**

Boot with `docker compose up -d --build` and verify live with Playwright (two browser contexts for User A and User B):
1. Register User A (`displayName: "Sam"`) and User B (`displayName: "Alex"`).
2. User A creates shared space `"Home"`, creates an invite link, opens `/join/{token}` in User B's browser (testing logged-out redirect → sign in → Join!).
3. Verify space switcher at **390px**, **320px**, and **1280px** (zero horizontal overflow, thumb-sized tap targets, switcher persists across reload, stale `localStorage` space ID falls back to Personal after leaving).
4. User A adds a bill + an expense with a made-up receipt photo in `"Home"`; User B sees both (photo loads via `/receipt-photo/{id}?spaceId=...`), edits the bill, exports CSV from Reports (`/reports/bills.csv?range=...&spaceId=...`), verifies Personal stays completely separate.
5. Verify moving: User A moves an expense Personal → `"Home"` → Personal; User B tries moving User A's expense out (disabled in UI; API returns `403`).
6. Verify cross-space bank CSV import: User A imports a made-up CSV in Personal Spending and sees `"Home"` expense/bill recognised with ` · Home` in the preview while a new row adds to Personal.
7. Verify leaving: User B leaves `"Home"`, then User A (last member) sees delete count warning and confirms delete.
8. Inspect Docker API logs: verify zero space names, invite tokens, emails, payees, or amounts appear in log lines.
9. Save a clean phone screenshot (390px) of the space switcher / shared space view to `docs/screenshots/shared-spaces-phone.png`.

- [ ] **Step 5: Update READMEs (`README.md`, `BillsMinimalApi/README.md`, `bills-frontend/BillsFrontEndBlazor/README.md`)**

Document shared spaces (Stage 5a), `X-Space-Id`, invite links, moving bills/expenses, cross-space bank import recognition, display names, and updated test counts.

- [ ] **Step 6: Re-run full verification and commit**

Run:
- `dotnet test tests/BillsMinimalApi.UnitTests`
- `dotnet test tests/BillsMinimalApi.Tests`
- `dotnet build bills-frontend/BillsFrontEndBlazor`
- `git status --short` (verify only intentional `D docs/mobile-layout-follow-up.md` and `?? overview.png` remain after commit)

```bash
git add <explicit Task 8 paths>
git commit -m "Wire Blazor pages for shared spaces, moving bills and expenses, and document Stage 5a with live verification" -- <explicit Task 8 paths>
```
