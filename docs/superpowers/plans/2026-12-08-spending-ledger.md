# Spending Ledger Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Record all spending — purchases entered by hand (with optional items) and every paid bill — in one ledger with fixed categories, a paid/pending status, and a phone-first Spending page.

**Architecture:** One new `Expense` table (with an owned `ExpenseItems` collection) in the existing ASP.NET Core Minimal API over PostgreSQL. Paying a bill writes a linked expense through one pure decision function called from the bill `POST`/`PUT` handlers, in the same `SaveChangesAsync`. Query and summary shapes live in `BillsMinimalApi.Contracts` so the Blazor Server client builds requests with the types the API parses. The Blazor app gains a Spending page built at 390px first.

**Tech Stack:** .NET 10, ASP.NET Core Minimal APIs with `AddValidation()`, EF Core 10.0.11 + Npgsql 10.0.3, Blazor Server, Bootstrap 5.3 (vendored, no JS bundle), Phosphor icons, xUnit 2.9, Testcontainers PostgreSQL, Bogus.

**Spec:** [docs/superpowers/specs/2026-12-08-spending-ledger-design.md](../specs/2026-12-08-spending-ledger-design.md)

## Global Constraints

- No new NuGet packages anywhere. `BillsMinimalApi.Contracts` stays dependency-free: plain types and arithmetic, no EF, no ASP.NET, no serializer attributes.
- No JavaScript of our own and no new JS interop. Modals are conditional rendering with Bootstrap classes, as the Bills page does.
- Keep the existing visual design: colours only through the tokens in `wwwroot/css/tokens.css` (`var(--surface)`, `var(--accent)` …), accents as outlines never flood fills, icons through `<Icon Name="…" />`. No restyle of existing pages beyond the category column on Bills rows.
- New screens are phone-first: base CSS is the 390px layout; wider layouts are added with `@container (min-width: …)`. Every tap target on the Spending page is at least 44px (2.75rem).
- Money is `decimal(18,2)`. Blazor formats with `ToString("C")` (en-US is pinned in `Program.cs`); Contracts formats with `CultureInfo.InvariantCulture`.
- Dates are UTC midnight. API input goes through `UtcDateTime.Normalize`. Month windows are UTC calendar months.
- Ownership is the EF global query filter. Another user's row is **404**, never 403.
- Enums cross the wire as numbers (no `JsonStringEnumConverter`, matching the rest of the API) and are stored in Postgres as their **name** (`HasConversion<string>()`).
- `SpendingCategory.Other` is value `0`, so a missing category means Other.
- Commit messages follow the repo's style: a plain sentence saying what changed and why, no `feat:` prefix.
- Commands: unit tests `dotnet test tests/BillsMinimalApi.UnitTests` (no Docker). Integration tests `dotnet test tests/BillsMinimalApi.Tests` (Docker daemon must be running). Whole solution `dotnet test BillsMinimalApi/BillsMinimalApi.sln`. Blazor build `dotnet build bills-frontend/BillsFrontEndBlazor`.
- The working tree has an unrelated staged deletion (`docs/mobile-layout-follow-up.md`) and an untracked `overview.png`. Never stage or commit either: always `git add` explicit paths, never `git add -A` or `git commit -a`.

## Deviations from the spec, decided while planning

1. `ExpenseDto` lives in `BillsMinimalApi/Dtos` with validation attributes and the Blazor app has its own `Models/Expense.cs`, the same split `BillDto` / `Models/Bill.cs` already uses. Contracts holds the query, list, summary, outcome and request shapes.
2. The Bills row's category is a native `<select>` component (`CategoryPicker`) rather than a new `InlineEdit` kind: on a phone it opens the system picker in one tap, where an `InlineEdit` would take two. In the narrow layout it sits on a third line under the date.
3. The Spending page shows **two** figures — Spent (with the purchase count as its note) and Pending · all months — so they sit two across on a phone with no orphan.
4. In search mode the month switcher, the figures and the category ranking are all hidden, since all three describe one month and search results span every month.
5. `BillService.MarkManyPaidAsync` copies the new bill fields into its payload. Without that the bulk "Mark paid" on the Bills page would reset every bill's category to Other.
6. The summary returns the month's per-category totals unordered. Ranking them and working out each share is `CategoryRanking.Build` in Contracts, which is unit tested and runs in the Blazor component, rather than being SQL in the API.
7. The Blazor component that draws the ranking is `CategoryBreakdown`, not `CategoryRanking`. With the same name, `CategoryRanking.Build` inside the component would bind to the component class itself and fail to compile.

## File map

**Contracts** (`BillsMinimalApi.Contracts/`)
- Create `SpendingCategory.cs` — the enum, display names, ordered list, parsing.
- Create `ExpenseQuery.cs` — month/search/category/pending, parsing and query-string writing.
- Create `CappedList.cs` — a list plus the true match count.
- Create `ExpenseSummary.cs` — month figures and per-category totals (wire shape).
- Create `CategoryRanking.cs` — per-category totals → ranked shares.
- Create `ExpensePaidOutcome.cs` — the mark-paid result and its sentence.
- Create `MarkPaidRequest.cs` — ids to mark paid.
- Create `ItemsHint.cs` — "items add up to …" sentence.
- Modify `BulkDeleteOutcome.cs` — nouns other than "bill".

**API** (`BillsMinimalApi/`)
- Modify `Models/bill.cs`, `Dtos/BillDto.cs`, `Mappers/BillMappers.cs` — category and card payment.
- Create `Models/IAuditedRecord.cs`, `Models/Expense.cs`, `Models/ExpenseItem.cs`.
- Modify `Data/AppDbContext.cs` — mappings, filter, audit stamping for both entities.
- Create `Data/ExpenseBackfill.cs` — the backfill SQL.
- Create migrations `AddBillCategory`, `AddExpenses` (generated, then edited as shown).
- Create `Spending/BillSpending.cs` — the bill → expense rule.
- Modify `Endpoints/BillEndPoints.cs` — call the rule from POST and PUT.
- Create `Dtos/ExpenseDto.cs`, `Mappers/ExpenseMappers.cs`, `Endpoints/ExpenseEndpoints.cs`.
- Create `Queries/LikePattern.cs`; modify `Queries/BillQueryable.cs` to use it.
- Create `Queries/ExpenseQueryable.cs`, `Queries/ExpenseSummaryBuilder.cs`.
- Create `Data/DemoPurchases.cs`; modify `Data/DbSeeder.cs`.
- Modify `Program.cs` — `app.MapExpenseEndpoints()`.

**Blazor** (`bills-frontend/BillsFrontEndBlazor/`)
- Modify `Models/Bill.cs`, `Services/BillService.cs`.
- Create `Models/Expense.cs`, `Services/ExpenseService.cs`; modify `Program.cs`.
- Modify `Shared/BulkActionBar.razor`.
- Create `Shared/CategoryPicker.razor(.css)`; modify `Shared/BillGroup.razor(.css)`, `Pages/Bills.razor`, `Pages/Bills.razor.cs`.
- Create `Shared/CategoryBreakdown.razor(.css)`, `Shared/ExpenseGroup.razor(.css)`, `Shared/ExpenseForm.razor(.css)`.
- Create `Pages/Spending.razor`, `Pages/Spending.razor.cs`, `Pages/Spending.razor.css`; modify `Shared/NavMenu.razor`.

**Tests**
- Unit (`tests/BillsMinimalApi.UnitTests/`): `SpendingCategoryTests.cs`, `BillSpendingTests.cs`, `ExpenseQueryTests.cs`, `CategoryRankingTests.cs`, `ExpensePaidOutcomeTests.cs`, `ItemsHintTests.cs`, `DemoPurchasesTests.cs`; modify `BulkDeleteOutcomeTests.cs`.
- Integration (`tests/BillsMinimalApi.Tests/`): modify `PostgresApiFixture.cs`; create `BillCategoryTests.cs`, `ExpenseBackfillTests.cs`, `BillSpendingRulesTests.cs`, `ExpenseCrudTests.cs`, `ExpenseValidationTests.cs`, `ExpenseOwnershipTests.cs`, `ExpenseListTests.cs`, `ExpenseSummaryTests.cs`, `ExpenseMarkPaidTests.cs`.

**Docs:** `README.md`, `BillsMinimalApi/README.md`, `bills-frontend/BillsFrontEndBlazor/README.md`, `docs/screenshots/spending-phone.png`, `docs/screenshots/spending.png`.

---

### Task 1: Spending categories

**Files:**
- Create: `BillsMinimalApi.Contracts/SpendingCategory.cs`
- Test: `tests/BillsMinimalApi.UnitTests/SpendingCategoryTests.cs`

**Interfaces:**
- Produces: `enum SpendingCategory { Other = 0, Groceries, Dining, GasTransport, Shopping, Household, Health, Entertainment, Travel, Housing, Utilities, Subscriptions, Insurance }`; `static class SpendingCategories` with `IReadOnlyList<SpendingCategory> All`, extension `string DisplayName(this SpendingCategory)`, `bool TryParse(string? value, out SpendingCategory category)`.

- [ ] **Step 1: Write the failing tests**

`tests/BillsMinimalApi.UnitTests/SpendingCategoryTests.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The fixed category list. Every expense and every bill carries one, the API
/// validates against it, and the pickers render it — so a member missing from
/// <see cref="SpendingCategories.All"/> is a category nobody can choose.
/// </summary>
public sealed class SpendingCategoryTests
{
    [Fact]
    public void The_default_value_is_Other()
    {
        // Anything that leaves the category out — an old client, a bill posted
        // without one — must land in Other, not in the first real category.
        Assert.Equal(SpendingCategory.Other, default(SpendingCategory));
    }

    [Fact]
    public void All_lists_every_member_exactly_once()
    {
        var defined = Enum.GetValues<SpendingCategory>().OrderBy(c => c).ToList();
        var listed = SpendingCategories.All.OrderBy(c => c).ToList();

        Assert.Equal(defined, listed);
    }

    [Fact]
    public void All_is_in_picker_order_with_Other_last()
    {
        Assert.Equal(SpendingCategory.Groceries, SpendingCategories.All[0]);
        Assert.Equal(SpendingCategory.Other, SpendingCategories.All[^1]);
    }

    [Fact]
    public void Every_member_has_a_display_name()
    {
        foreach (var category in Enum.GetValues<SpendingCategory>())
        {
            Assert.False(string.IsNullOrWhiteSpace(category.DisplayName()));
        }
    }

    [Fact]
    public void GasTransport_reads_as_two_words_and_an_ampersand()
    {
        Assert.Equal("Gas & Transport", SpendingCategory.GasTransport.DisplayName());
    }

    [Theory]
    [InlineData("groceries", SpendingCategory.Groceries)]
    [InlineData("GasTransport", SpendingCategory.GasTransport)]
    [InlineData("  Other  ", SpendingCategory.Other)]
    public void TryParse_reads_member_names_in_any_case(string raw, SpendingCategory expected)
    {
        Assert.True(SpendingCategories.TryParse(raw, out var parsed));
        Assert.Equal(expected, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("3")]
    [InlineData("99")]
    [InlineData("Gas & Transport")]
    [InlineData("Snacks")]
    public void TryParse_refuses_anything_that_is_not_a_member_name(string? raw)
    {
        Assert.False(SpendingCategories.TryParse(raw, out _));
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~SpendingCategoryTests"`
Expected: build error, `SpendingCategory` does not exist.

- [ ] **Step 3: Write the implementation**

`BillsMinimalApi.Contracts/SpendingCategory.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

/// <summary>
/// What a purchase or a bill was for. A fixed list on purpose: there is no
/// settings screen, and the receipt reader that comes later needs a known set to
/// choose from.
/// <para>
/// Stored in Postgres as the member <em>name</em>, so the numbers below can be
/// reordered or added to without re-filing a single row. They do cross the wire
/// as numbers, like every other enum in this API.
/// </para>
/// </summary>
public enum SpendingCategory
{
    // Zero, so anything that leaves the category out — an old client, a bill
    // posted without one, a default(Expense) — lands in Other rather than being
    // silently filed as the first real category.
    Other = 0,
    Groceries,
    Dining,
    GasTransport,
    Shopping,
    Household,
    Health,
    Entertainment,
    Travel,
    Housing,
    Utilities,
    Subscriptions,
    Insurance,
}

public static class SpendingCategories
{
    /// <summary>Picker order: the everyday categories first, the ones bills
    /// mostly land in after them, and Other last.</summary>
    public static IReadOnlyList<SpendingCategory> All { get; } = new[]
    {
        SpendingCategory.Groceries,
        SpendingCategory.Dining,
        SpendingCategory.GasTransport,
        SpendingCategory.Shopping,
        SpendingCategory.Household,
        SpendingCategory.Health,
        SpendingCategory.Entertainment,
        SpendingCategory.Travel,
        SpendingCategory.Housing,
        SpendingCategory.Utilities,
        SpendingCategory.Subscriptions,
        SpendingCategory.Insurance,
        SpendingCategory.Other,
    };

    public static string DisplayName(this SpendingCategory category) => category switch
    {
        SpendingCategory.Groceries => "Groceries",
        SpendingCategory.Dining => "Dining",
        SpendingCategory.GasTransport => "Gas & Transport",
        SpendingCategory.Shopping => "Shopping",
        SpendingCategory.Household => "Household",
        SpendingCategory.Health => "Health",
        SpendingCategory.Entertainment => "Entertainment",
        SpendingCategory.Travel => "Travel",
        SpendingCategory.Housing => "Housing",
        SpendingCategory.Utilities => "Utilities",
        SpendingCategory.Subscriptions => "Subscriptions",
        SpendingCategory.Insurance => "Insurance",
        SpendingCategory.Other => "Other",
        _ => category.ToString(),
    };

    /// <summary>
    /// Reads a member name from a query string or a form. Letters only, so "3"
    /// is refused rather than read as whichever member happens to be number 3 —
    /// <see cref="Enum.TryParse{TEnum}(string?, bool, out TEnum)"/> would accept it.
    /// </summary>
    public static bool TryParse(string? value, out SpendingCategory category)
    {
        category = SpendingCategory.Other;

        var trimmed = value?.Trim();

        if (string.IsNullOrEmpty(trimmed) || !trimmed.All(char.IsLetter))
        {
            return false;
        }

        if (Enum.TryParse(trimmed, ignoreCase: true, out SpendingCategory parsed)
            && Enum.IsDefined(parsed))
        {
            category = parsed;
            return true;
        }

        return false;
    }
}
```

- [ ] **Step 4: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~SpendingCategoryTests"`
Expected: PASS, 14 tests.

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi.Contracts/SpendingCategory.cs tests/BillsMinimalApi.UnitTests/SpendingCategoryTests.cs
git commit -m "Give spending a fixed list of categories, with Other as the default"
```

---

### Task 2: A category and a card-payment flag on every bill

**Files:**
- Modify: `BillsMinimalApi/Models/bill.cs`
- Modify: `BillsMinimalApi/Dtos/BillDto.cs`
- Modify: `BillsMinimalApi/Mappers/BillMappers.cs`
- Modify: `BillsMinimalApi/Data/AppDbContext.cs` (inside `OnModelCreating`, after `bill.Property(b => b.UpdateTime)…`)
- Create: migration `AddBillCategory` (generated)
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`
- Create: `tests/BillsMinimalApi.Tests/BillCategoryTests.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Models/Bill.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Services/BillService.cs` (`MarkManyPaidAsync` payload)

**Interfaces:**
- Consumes: `SpendingCategory` (Task 1).
- Produces: `Bill.Category` (`SpendingCategory`), `Bill.IsCardPayment` (`bool`) on the entity, `BillDto` and the Blazor `Bill` model. Fixture helper `Task<T> QueryScalarAsync<T>(string sql)` — the SQL must alias its one column `"Value"`.

- [ ] **Step 1: Add the scalar query helper to the fixture**

In `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`, add after `ReadEntityAsync`:

```csharp
    /// <summary>
    /// Runs a single-value query straight against the database, for asserting on
    /// what is stored rather than what the API returns. The column must be
    /// aliased <c>"Value"</c> — that is the name EF's scalar SqlQueryRaw reads.
    /// </summary>
    public async Task<T> QueryScalarAsync<T>(string sql)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Database.SqlQueryRaw<T>(sql).SingleAsync();
    }
```

- [ ] **Step 2: Write the failing integration tests**

`tests/BillsMinimalApi.Tests/BillCategoryTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Bills carry a spending category and a "this pays off a credit card" flag,
/// because paid bills now count as spending and card payments must not.
/// </summary>
public class BillCategoryTests : ApiTestBase
{
    public BillCategoryTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task Post_stores_the_category_and_the_card_flag_and_get_returns_them()
    {
        var response = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Visa",
            DueDate = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
            PaymentDue = 1240m,
            Category = SpendingCategory.Utilities,
            IsCardPayment = true,
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<BillDto>())!;

        var read = await Client.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{created.Id}");

        Assert.Equal(SpendingCategory.Utilities, read!.Category);
        Assert.True(read.IsCardPayment);
    }

    [Fact]
    public async Task A_bill_posted_without_a_category_is_Other()
    {
        // Raw JSON with no category field at all — what an older client sends.
        var response = await Client.PostAsJsonAsync(Routes.Bills, new
        {
            payeeName = "Acme Corp",
            dueDate = "2026-03-15",
            paymentDue = 42.50m,
        });

        response.EnsureSuccessStatusCode();
        var created = (await response.Content.ReadFromJsonAsync<BillDto>())!;

        Assert.Equal(SpendingCategory.Other, created.Category);
        Assert.False(created.IsCardPayment);
    }

    [Fact]
    public async Task Post_with_an_undefined_category_returns_400()
    {
        var response = await Client.PostAsJsonAsync(Routes.Bills, new
        {
            payeeName = "Acme Corp",
            dueDate = "2026-03-15",
            paymentDue = 42.50m,
            category = 99,
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(
            "Category",
            await response.Content.ReadAsStringAsync(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Put_changes_the_category()
    {
        var created = await Fixture.CreateBillAsync("PG&E", paymentDue: 88m);
        created.Category = SpendingCategory.Utilities;

        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{created.Id}", created);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = (await response.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(SpendingCategory.Utilities, updated.Category);
    }

    [Fact]
    public async Task The_category_is_stored_as_its_name_not_its_number()
    {
        var created = await Fixture.CreateBillAsync("Netflix", paymentDue: 15.49m);
        created.Category = SpendingCategory.Subscriptions;
        await Client.PutAsJsonAsync($"{Routes.Bills}/{created.Id}", created);

        var stored = await Fixture.QueryScalarAsync<string>(
            $"SELECT \"Category\" AS \"Value\" FROM \"Bills\" WHERE \"Id\" = {created.Id}");

        Assert.Equal("Subscriptions", stored);
    }
}
```

- [ ] **Step 3: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~BillCategoryTests"`
Expected: build error, `BillDto` has no `Category`.

- [ ] **Step 4: Add the fields to the entity, the DTO and the mapper**

In `BillsMinimalApi/Models/bill.cs`, add `using BillsMinimalApi.Contracts;` at the top and these two properties after `Paid`:

```csharp
        /// <summary>
        /// What this bill is spending on. Every paid bill is recorded as an
        /// expense in this category — see <c>BillSpending</c>.
        /// </summary>
        public SpendingCategory Category { get; set; }

        /// <summary>
        /// This bill pays off a credit card. Its charges are already expenses of
        /// their own, so paying it records no spending: counting it would count
        /// the same purchases twice.
        /// </summary>
        public bool IsCardPayment { get; set; }
```

In `BillsMinimalApi/Dtos/BillDto.cs`, add `using BillsMinimalApi.Contracts;` and after `Paid`:

```csharp
        [EnumDataType(typeof(SpendingCategory), ErrorMessage = "That is not one of the categories.")]
        public SpendingCategory Category { get; set; }

        public bool IsCardPayment { get; set; }
```

In `BillsMinimalApi/Mappers/BillMappers.cs`, add to `ToDto`'s initializer:

```csharp
        Category = entity.Category,
        IsCardPayment = entity.IsCardPayment,
```

and to the end of `ApplyEditableFields`:

```csharp
        entity.Category = dto.Category;
        entity.IsCardPayment = dto.IsCardPayment;
```

- [ ] **Step 5: Map the category as a string**

In `BillsMinimalApi/Data/AppDbContext.cs`, add `using BillsMinimalApi.Contracts;` and, after `bill.Property(b => b.UpdateTime).HasConversion(NullableUtcConverter);`:

```csharp
        // The name, not the number: reordering or extending SpendingCategory must
        // never re-file a stored row. 32 is comfortably past the longest name.
        bill.Property(b => b.Category)
            .HasConversion<string>()
            .HasMaxLength(32);
```

- [ ] **Step 6: Generate the migration and fix its default**

Run: `dotnet ef migrations add AddBillCategory --project BillsMinimalApi`
Expected: `Done.` and a new `BillsMinimalApi/Migrations/<timestamp>_AddBillCategory.cs`.

Open it. The generated `AddColumn<string>` for `Category` has `defaultValue: ""`. An empty string is not a member name, so every existing bill would fail to load. Change it to `"Other"`:

```csharp
            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "Bills",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                // Every bill that exists before this migration is Other — the
                // generated "" is not a member name and would fail to read back.
                defaultValue: "Other");
```

Leave the generated `IsCardPayment` column (`defaultValue: false`) as it is.

- [ ] **Step 7: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~BillCategoryTests"`
Expected: PASS, 5 tests.

- [ ] **Step 8: Carry the fields in the Blazor app**

In `bills-frontend/BillsFrontEndBlazor/Models/Bill.cs`, add `using BillsMinimalApi.Contracts;` and after `Paid`:

```csharp
        public SpendingCategory Category { get; set; }

        public bool IsCardPayment { get; set; }
```

In `bills-frontend/BillsFrontEndBlazor/Services/BillService.cs`, inside `MarkManyPaidAsync`, extend the `payload` initializer:

```csharp
                var payload = new Bill
                {
                    Id = bill.Id,
                    PayeeName = bill.PayeeName,
                    DueDate = bill.DueDate,
                    PaymentDue = bill.PaymentDue,
                    Paid = true,
                    Version = bill.Version,

                    // Every field the PUT writes has to be here. Leaving these
                    // two out would reset each bill to Other and "not a card
                    // payment" as a side effect of marking it paid.
                    Category = bill.Category,
                    IsCardPayment = bill.IsCardPayment,
                };
```

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: `Build succeeded.`

- [ ] **Step 9: Run the whole integration suite**

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: PASS, every test (the existing ones are unaffected by two new columns).

- [ ] **Step 10: Commit**

```bash
git add BillsMinimalApi/Models/bill.cs BillsMinimalApi/Dtos/BillDto.cs BillsMinimalApi/Mappers/BillMappers.cs BillsMinimalApi/Data/AppDbContext.cs BillsMinimalApi/Migrations tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/BillCategoryTests.cs bills-frontend/BillsFrontEndBlazor/Models/Bill.cs bills-frontend/BillsFrontEndBlazor/Services/BillService.cs
git commit -m "Give every bill a category and a flag for paying off a credit card"
```

---

### Task 3: The expense table, its items, and the backfill

**Files:**
- Create: `BillsMinimalApi/Models/IAuditedRecord.cs`
- Create: `BillsMinimalApi/Models/Expense.cs`
- Create: `BillsMinimalApi/Models/ExpenseItem.cs`
- Modify: `BillsMinimalApi/Models/bill.cs` (implement `IAuditedRecord`)
- Modify: `BillsMinimalApi/Data/AppDbContext.cs`
- Create: `BillsMinimalApi/Data/ExpenseBackfill.cs`
- Create: migration `AddExpenses` (generated, then edited)
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`
- Create: `tests/BillsMinimalApi.Tests/ExpenseBackfillTests.cs`

**Interfaces:**
- Consumes: `Bill.Category`, `Bill.IsCardPayment` (Task 2).
- Produces:
  - `class Expense { long Id; string OwnerId; string Merchant; DateTime Date; decimal Total; SpendingCategory Category; bool Paid; long? BillId; Bill? Bill; List<ExpenseItem> Items; int Version; DateTime CreateTime; DateTime? UpdateTime }`
  - `class ExpenseItem { long Id; int Position; string Name; decimal Amount }`
  - `AppDbContext.Expenses` (`DbSet<Expense>`)
  - `ExpenseBackfill.Sql` (`const string`)
  - Fixture: `ExecuteSqlAsync(string sql)`, `ReadExpenseForBillAsync(long billId)`, `ReadExpensesAsync()`, `SaveExpensesAsync(params Expense[])`, `Purchase(string merchant, DateTime date, decimal total = 10m, SpendingCategory category = SpendingCategory.Other, bool paid = true, string? ownerId = null, IEnumerable<string>? items = null)`.

- [ ] **Step 1: Write the failing tests**

First extend the fixture. In `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`:

In `ResetAsync`'s doc comment, replace the paragraph that begins "Bills only —" (it says nothing holds a foreign key into Bills, which stops being true here) with:

```csharp
    /// The bills and the ledger — the two registered accounts have to outlive
    /// this, or the tokens handed out in <see cref="InitializeAsync"/> would name
    /// users that no longer exist. All three tables are named explicitly; see the
    /// comment in the body for why CASCADE is not relied on.
```

Then replace the method body:

```csharp
    public async Task ResetAsync()
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // All three named rather than left to CASCADE: Expenses points at Bills,
        // so CASCADE would empty it anyway, but a reset that only works because
        // of a foreign key is one refactor away from leaving rows behind.
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE \"Bills\", \"Expenses\", \"ExpenseItems\" RESTART IDENTITY CASCADE");
    }
```

Add these members after `QueryScalarAsync`:

```csharp
    public async Task ExecuteSqlAsync(string sql)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlRawAsync(sql);
    }

    /// <summary>
    /// The expense a bill recorded, read past the ownership filter for the same
    /// reason <see cref="ReadEntityAsync"/> is: there is no request here, so the
    /// filter would match nothing.
    /// </summary>
    public async Task<Expense?> ReadExpenseForBillAsync(long billId)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Expenses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(e => e.BillId == billId);
    }

    public async Task<List<Expense>> ReadExpensesAsync()
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Expenses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .OrderBy(e => e.Id)
            .ToListAsync();
    }

    /// <summary>
    /// Inserts expenses straight through the DbContext — for arranging more rows
    /// than it is sensible to POST one by one. There is no current user here, so
    /// each expense keeps the <see cref="Expense.OwnerId"/> it was built with.
    /// </summary>
    public async Task SaveExpensesAsync(params Expense[] expenses)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Expenses.AddRange(expenses);
        await db.SaveChangesAsync();
    }

    /// <summary>A purchase owned by the primary test user unless told
    /// otherwise, ready for <see cref="SaveExpensesAsync"/>.</summary>
    public Expense Purchase(
        string merchant,
        DateTime date,
        decimal total = 10m,
        SpendingCategory category = SpendingCategory.Other,
        bool paid = true,
        string? ownerId = null,
        IEnumerable<string>? items = null) => new()
    {
        OwnerId = ownerId ?? OwnerId,
        Merchant = merchant,
        Date = date,
        Total = total,
        Category = category,
        Paid = paid,
        Items = (items ?? Enumerable.Empty<string>())
            .Select((name, index) => new ExpenseItem { Position = index, Name = name, Amount = 1m })
            .ToList(),
    };
```

`tests/BillsMinimalApi.Tests/ExpenseBackfillTests.cs`:

```csharp
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// The migration that adds the ledger records every bill already paid at that
/// moment. The migration itself ran on an empty database when the host booted,
/// so these run the same SQL again against bills arranged for the purpose.
/// <para>
/// Each test empties Expenses after arranging its bills: once paying a bill
/// records an expense on its own, the bills arrive with expenses already, and
/// the backfill's job is precisely the bills that have none.
/// </para>
/// </summary>
public class ExpenseBackfillTests : ApiTestBase
{
    public ExpenseBackfillTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private Task ForgetExpensesAsync() => Fixture.ExecuteSqlAsync("DELETE FROM \"Expenses\"");

    [Fact]
    public async Task A_paid_bill_with_no_expense_gets_one_dated_its_due_date()
    {
        var due = new DateTime(2026, 9, 14, 0, 0, 0, DateTimeKind.Utc);
        var bill = await Fixture.CreateBillAsync("City Water", paymentDue: 61.20m, paid: true, dueDate: due);
        await ForgetExpensesAsync();

        await Fixture.ExecuteSqlAsync(ExpenseBackfill.Sql);

        var expense = await Fixture.ReadExpenseForBillAsync(bill.Id);

        Assert.NotNull(expense);
        Assert.Equal("City Water", expense!.Merchant);
        Assert.Equal(61.20m, expense.Total);
        Assert.Equal(due, expense.Date);
        Assert.Equal(SpendingCategory.Other, expense.Category);
        Assert.True(expense.Paid);
        Assert.Equal(Fixture.OwnerId, expense.OwnerId);
        Assert.Equal(1, expense.Version);
    }

    [Fact]
    public async Task Unpaid_bills_get_nothing()
    {
        var bill = await Fixture.CreateBillAsync("City Water", paid: false);
        await ForgetExpensesAsync();

        await Fixture.ExecuteSqlAsync(ExpenseBackfill.Sql);

        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Card_payment_bills_get_nothing()
    {
        var response = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Visa",
            DueDate = new DateTime(2026, 9, 14, 0, 0, 0, DateTimeKind.Utc),
            PaymentDue = 900m,
            Paid = true,
            IsCardPayment = true,
        });
        response.EnsureSuccessStatusCode();
        var bill = (await response.Content.ReadFromJsonAsync<BillDto>())!;
        await ForgetExpensesAsync();

        await Fixture.ExecuteSqlAsync(ExpenseBackfill.Sql);

        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Running_it_twice_records_each_bill_once()
    {
        await Fixture.CreateBillAsync("City Water", paid: true);
        await ForgetExpensesAsync();

        await Fixture.ExecuteSqlAsync(ExpenseBackfill.Sql);
        await Fixture.ExecuteSqlAsync(ExpenseBackfill.Sql);

        Assert.Single(await Fixture.ReadExpensesAsync());
    }

    [Fact]
    public async Task An_expense_with_items_round_trips_in_receipt_order()
    {
        var purchase = Fixture.Purchase(
            "Corner Grocery",
            new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc),
            total: 12.40m,
            category: SpendingCategory.Groceries,
            items: new[] { "Bananas", "Milk", "Bread" });

        await Fixture.SaveExpensesAsync(purchase);

        var stored = Assert.Single(await Fixture.ReadExpensesAsync());

        Assert.Equal(new[] { "Bananas", "Milk", "Bread" },
            stored.Items.OrderBy(i => i.Position).Select(i => i.Name));
        Assert.Equal(SpendingCategory.Groceries, stored.Category);
        Assert.Null(stored.BillId);
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ExpenseBackfillTests"`
Expected: build error, `Expense` and `ExpenseBackfill` do not exist.

- [ ] **Step 3: Write the entities**

`BillsMinimalApi/Models/IAuditedRecord.cs`:

```csharp
namespace BillsMinimalApi.Models;

/// <summary>
/// The server-owned columns every user-owned row carries. One interface so that
/// <c>AppDbContext.StampAuditFields</c> stamps bills and expenses with one loop —
/// two copies of the ownership rule is one more place for them to drift apart.
/// </summary>
public interface IAuditedRecord
{
    string OwnerId { get; set; }

    int Version { get; set; }

    DateTime CreateTime { get; set; }

    DateTime? UpdateTime { get; set; }
}
```

In `BillsMinimalApi/Models/bill.cs`, change the declaration to `public class Bill : IAuditedRecord`.

`BillsMinimalApi/Models/Expense.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Models;

/// <summary>
/// One real charge: something bought, or a bill paid. The ledger every spending
/// view reads, and the one table later imports match against.
/// </summary>
public class Expense : IAuditedRecord
{
    public long Id { get; set; }

    /// <summary>Stamped from the token, exactly as <see cref="Bill.OwnerId"/>
    /// is, and never changed after the insert.</summary>
    public string OwnerId { get; set; } = string.Empty;

    /// <summary>Shown as "Store". For an expense recorded by paying a bill, the
    /// payee.</summary>
    public string Merchant { get; set; } = string.Empty;

    /// <summary>The day it was spent, at midnight UTC.</summary>
    public DateTime Date { get; set; }

    /// <summary>What was paid. Never derived from <see cref="Items"/>: tax,
    /// discounts and tips mean the lines rarely add up to it.</summary>
    public decimal Total { get; set; }

    public SpendingCategory Category { get; set; }

    /// <summary>False while it sits on a credit card that has not been paid
    /// off. Pending still counts as spending.</summary>
    public bool Paid { get; set; }

    /// <summary>
    /// Set only when paying a bill recorded this expense. Such an expense is
    /// edited through its bill, never directly — see <c>BillSpending</c>.
    /// </summary>
    public long? BillId { get; set; }

    /// <summary>
    /// The bill behind <see cref="BillId"/>. A navigation rather than the id
    /// alone because a bill created already paid has no id until it is saved,
    /// and this lets the bill and its expense go in with one SaveChanges.
    /// </summary>
    public Bill? Bill { get; set; }

    public List<ExpenseItem> Items { get; set; } = new();

    public int Version { get; set; }

    public DateTime CreateTime { get; set; }

    public DateTime? UpdateTime { get; set; }
}
```

`BillsMinimalApi/Models/ExpenseItem.cs`:

```csharp
namespace BillsMinimalApi.Models;

/// <summary>
/// One line of a receipt. Owned by its <see cref="Expense"/>: loaded with it,
/// replaced with it, deleted with it, and covered by its ownership filter.
/// </summary>
public class ExpenseItem
{
    /// <summary>A surrogate key, so replacing the whole list on an edit inserts
    /// fresh rows instead of colliding with the ones being removed.</summary>
    public long Id { get; set; }

    /// <summary>Receipt order.</summary>
    public int Position { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The line's price, quantity folded in. Negative for a coupon or
    /// a discount line.</summary>
    public decimal Amount { get; set; }
}
```

- [ ] **Step 4: Map them and stamp them**

In `BillsMinimalApi/Data/AppDbContext.cs`:

Add the set after `Bills`:

```csharp
    public DbSet<Expense> Expenses => Set<Expense>();
```

At the end of `OnModelCreating`, after the bill category mapping from Task 2:

```csharp
        var expense = modelBuilder.Entity<Expense>();

        expense.Property(e => e.Merchant)
            .IsRequired()
            .HasMaxLength(255);

        expense.Property(e => e.Total)
            .HasColumnType("decimal(18,2)");

        expense.Property(e => e.Category)
            .HasConversion<string>()
            .HasMaxLength(32);

        expense.Property(e => e.Version)
            .IsConcurrencyToken();

        expense.Property(e => e.CreateTime)
            .IsRequired();

        expense.Property(e => e.OwnerId)
            .IsRequired()
            .HasMaxLength(450);

        // Same constraint-and-cascade relationship Bill has, for the same reason:
        // the constraint, not a navigation anybody loads.
        expense.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(e => e.OwnerId)
            .OnDelete(DeleteBehavior.Cascade);

        // Deleting a bill deletes the spending it recorded — at the database, so
        // it holds however the bill is deleted.
        expense.HasOne(e => e.Bill)
            .WithMany()
            .HasForeignKey(e => e.BillId)
            .OnDelete(DeleteBehavior.Cascade);

        // At most one expense per bill. NULLs are distinct in a Postgres unique
        // index, so every purchase (BillId null) is unaffected.
        expense.HasIndex(e => e.BillId)
            .IsUnique();

        // Every list and summary query is "this user, this month".
        expense.HasIndex(e => new { e.OwnerId, e.Date });

        // The same fail-closed ownership rule as Bills — see the comment there.
        expense.HasQueryFilter(e => e.OwnerId == _currentUser.Id);

        expense.Property(e => e.Date).HasConversion(UtcConverter);
        expense.Property(e => e.CreateTime).HasConversion(UtcConverter);
        expense.Property(e => e.UpdateTime).HasConversion(NullableUtcConverter);

        expense.OwnsMany(e => e.Items, item =>
        {
            item.ToTable("ExpenseItems");
            item.WithOwner().HasForeignKey("ExpenseId");
            item.HasKey(i => i.Id);

            item.Property(i => i.Name)
                .IsRequired()
                .HasMaxLength(255);

            item.Property(i => i.Amount)
                .HasColumnType("decimal(18,2)");
        });
```

Replace `StampAuditFields` with a version that covers both entity types through the interface:

```csharp
    private void StampAuditFields()
    {
        var now = DateTime.UtcNow;

        // IAuditedRecord rather than Bill: expenses carry the same server-owned
        // columns and need exactly the same rules, and one loop is one rule.
        foreach (var entry in ChangeTracker.Entries<IAuditedRecord>())
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreateTime = now;
                // Version is server-owned: a new row always starts at 1,
                // whatever the client sent.
                entry.Entity.Version = 1;

                // Ownership comes from the token, not the request body. The
                // seeder runs with no current user and assigns OwnerId itself,
                // which is why this assigns rather than overwrites
                // unconditionally — but a row with neither is a bug worth
                // failing on rather than a row the query filter would then hide
                // from everybody, including whoever created it.
                if (_currentUser.Id is { } ownerId)
                {
                    entry.Entity.OwnerId = ownerId;
                }

                if (string.IsNullOrEmpty(entry.Entity.OwnerId))
                {
                    throw new InvalidOperationException(
                        $"Cannot insert a {entry.Entity.GetType().Name} with no OwnerId: there is no "
                        + "authenticated user on this request and none was assigned explicitly.");
                }
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdateTime = now;

                // Ownership is immutable. Named by string because the entry is
                // typed as the interface, and EF resolves the property on the
                // real entity type either way.
                entry.Property(nameof(IAuditedRecord.OwnerId)).IsModified = false;
            }
        }
    }
```

- [ ] **Step 5: Write the backfill SQL**

`BillsMinimalApi/Data/ExpenseBackfill.cs`:

```csharp
namespace BillsMinimalApi.Data;

/// <summary>
/// Records an expense for every paid bill that has none. The AddExpenses
/// migration runs it once, so bills paid before the ledger existed count as
/// spending too.
/// <para>
/// Dated the bill's due date, because nothing recorded when it was actually
/// paid. Safe to run again — the NOT EXISTS skips bills already recorded, which
/// is also what lets the tests run it against arranged data.
/// </para>
/// <para>
/// Referenced by a migration. A migration is a snapshot, so this must not change
/// after it ships: a later fix belongs in a new migration with its own SQL.
/// </para>
/// </summary>
public static class ExpenseBackfill
{
    public const string Sql = """
        INSERT INTO "Expenses" ("OwnerId", "Merchant", "Date", "Total", "Category", "Paid", "BillId", "Version", "CreateTime")
        SELECT b."OwnerId", b."PayeeName", b."DueDate", b."PaymentDue", b."Category", TRUE, b."Id", 1, now()
        FROM "Bills" AS b
        WHERE b."Paid"
          AND NOT b."IsCardPayment"
          AND NOT EXISTS (SELECT 1 FROM "Expenses" AS e WHERE e."BillId" = b."Id");
        """;
}
```

- [ ] **Step 6: Generate the migration and add the backfill**

Run: `dotnet ef migrations add AddExpenses --project BillsMinimalApi`
Expected: `Done.` and `BillsMinimalApi/Migrations/<timestamp>_AddExpenses.cs` creating `Expenses` and `ExpenseItems` with their indexes.

At the very end of its `Up` method, after the last `CreateIndex`, add:

```csharp
            // Bills already paid when the ledger arrives are spending too.
            migrationBuilder.Sql(BillsMinimalApi.Data.ExpenseBackfill.Sql);
```

- [ ] **Step 7: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ExpenseBackfillTests"`
Expected: PASS, 5 tests.

- [ ] **Step 8: Run the whole integration suite**

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: PASS. (The stamping refactor touches every bill write; the existing create/update tests cover it.)

- [ ] **Step 9: Commit**

```bash
git add BillsMinimalApi/Models BillsMinimalApi/Data/AppDbContext.cs BillsMinimalApi/Data/ExpenseBackfill.cs BillsMinimalApi/Migrations tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/ExpenseBackfillTests.cs
git commit -m "Add the expense ledger, and record the bills already paid when it arrives"
```

---

### Task 4: Paying a bill records spending

**Files:**
- Create: `BillsMinimalApi/Spending/BillSpending.cs`
- Modify: `BillsMinimalApi/Endpoints/BillEndPoints.cs` (POST and PUT handlers)
- Test: `tests/BillsMinimalApi.UnitTests/BillSpendingTests.cs`
- Test: `tests/BillsMinimalApi.Tests/BillSpendingRulesTests.cs`

**Interfaces:**
- Consumes: `Expense`, `AppDbContext.Expenses` (Task 3).
- Produces: `enum SpendingChange { None, Add, Update, Remove }`; `static class BillSpending` with `bool ShouldHaveExpense(Bill)`, `SpendingChange Decide(Bill, bool hasExpense)`, `Expense NewExpense(Bill, DateTime date)`, `void Mirror(Bill, Expense)`, `Task ReconcileAsync(AppDbContext, Bill, DateTime today, CancellationToken = default)`.

- [ ] **Step 1: Write the failing unit tests**

`tests/BillsMinimalApi.UnitTests/BillSpendingTests.cs`:

```csharp
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;
using BillsMinimalApi.Spending;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The rule that turns paid bills into spending: a bill has an expense exactly
/// when it is paid and is not a credit card payment.
/// </summary>
public sealed class BillSpendingTests
{
    private static Bill NewBill(bool paid, bool card = false) => new()
    {
        Id = 7,
        OwnerId = "owner-1",
        PayeeName = "PG&E",
        PaymentDue = 88.10m,
        DueDate = new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc),
        Category = SpendingCategory.Utilities,
        Paid = paid,
        IsCardPayment = card,
    };

    [Theory]
    [InlineData(true, false, false, SpendingChange.Add)]     // marked paid
    [InlineData(true, false, true, SpendingChange.Update)]   // edited while paid
    [InlineData(false, false, true, SpendingChange.Remove)]  // marked unpaid
    [InlineData(false, false, false, SpendingChange.None)]   // edited while unpaid
    [InlineData(true, true, false, SpendingChange.None)]     // card payment, paid
    [InlineData(true, true, true, SpendingChange.Remove)]    // card tick added to a paid bill
    [InlineData(false, true, true, SpendingChange.Remove)]
    [InlineData(false, true, false, SpendingChange.None)]
    public void Decide_follows_the_reconcile_table(bool paid, bool card, bool hasExpense, SpendingChange expected)
    {
        Assert.Equal(expected, BillSpending.Decide(NewBill(paid, card), hasExpense));
    }

    [Fact]
    public void A_new_expense_copies_the_bill_and_is_paid_on_the_given_date()
    {
        var bill = NewBill(paid: true);
        var date = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);

        var expense = BillSpending.NewExpense(bill, date);

        Assert.Equal("PG&E", expense.Merchant);
        Assert.Equal(88.10m, expense.Total);
        Assert.Equal(SpendingCategory.Utilities, expense.Category);
        Assert.True(expense.Paid);
        Assert.Equal(date, expense.Date);
        Assert.Equal("owner-1", expense.OwnerId);
        Assert.Same(bill, expense.Bill);
        Assert.Empty(expense.Items);
    }

    [Fact]
    public void Mirror_copies_payee_amount_and_category_and_leaves_the_date()
    {
        var bill = NewBill(paid: true);
        var originalDate = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var expense = new Expense { Merchant = "Old", Total = 1m, Date = originalDate };

        BillSpending.Mirror(bill, expense);

        Assert.Equal("PG&E", expense.Merchant);
        Assert.Equal(88.10m, expense.Total);
        Assert.Equal(SpendingCategory.Utilities, expense.Category);
        Assert.Equal(originalDate, expense.Date);
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~BillSpendingTests"`
Expected: build error, namespace `BillsMinimalApi.Spending` does not exist.

- [ ] **Step 3: Write the rule**

`BillsMinimalApi/Spending/BillSpending.cs`:

```csharp
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Spending;

public enum SpendingChange
{
    None,
    Add,
    Update,
    Remove,
}

/// <summary>
/// How a bill becomes spending.
/// <para>
/// A bill should have an expense exactly when it is paid and is not a credit
/// card payment. Every write to a bill reconciles against that one sentence:
/// the decision is <see cref="Decide"/>, pure so it is unit tested, and
/// <see cref="ReconcileAsync"/> applies it to the DbContext so the bill and its
/// expense commit in the caller's single SaveChanges.
/// </para>
/// </summary>
public static class BillSpending
{
    public static bool ShouldHaveExpense(Bill bill) => bill.Paid && !bill.IsCardPayment;

    public static SpendingChange Decide(Bill bill, bool hasExpense) =>
        (ShouldHaveExpense(bill), hasExpense) switch
        {
            (true, false) => SpendingChange.Add,
            (true, true) => SpendingChange.Update,
            (false, true) => SpendingChange.Remove,
            _ => SpendingChange.None,
        };

    /// <param name="date">
    /// The day it counts as spent: today for a bill being paid now, the due date
    /// for a bill the seeder creates already paid.
    /// </param>
    public static Expense NewExpense(Bill bill, DateTime date)
    {
        var expense = new Expense
        {
            // The navigation, not BillId: a bill created already paid has no id
            // yet, and EF fills the key in when both are saved.
            Bill = bill,
            OwnerId = bill.OwnerId,
            Date = date,
        };

        Mirror(bill, expense);
        return expense;
    }

    /// <summary>
    /// Copies what the expense shows from the bill. Not the date: an edit to a
    /// paid bill's amount does not move when it was paid.
    /// </summary>
    public static void Mirror(Bill bill, Expense expense)
    {
        expense.Merchant = bill.PayeeName;
        expense.Total = bill.PaymentDue;
        expense.Category = bill.Category;
        expense.Paid = true;
    }

    /// <summary>
    /// Brings the bill's expense in line with the bill. Stages the change on the
    /// DbContext and saves nothing — the caller's SaveChanges writes the bill and
    /// its expense together, so a refused bill write changes no spending either.
    /// </summary>
    public static async Task ReconcileAsync(
        AppDbContext db,
        Bill bill,
        DateTime today,
        CancellationToken cancellationToken = default)
    {
        // A bill that has never been saved cannot have an expense yet.
        var existing = bill.Id == 0
            ? null
            : await db.Expenses.SingleOrDefaultAsync(e => e.BillId == bill.Id, cancellationToken);

        switch (Decide(bill, existing is not null))
        {
            case SpendingChange.Add:
                db.Expenses.Add(NewExpense(bill, today));
                break;

            case SpendingChange.Update:
                Mirror(bill, existing!);
                break;

            case SpendingChange.Remove:
                db.Expenses.Remove(existing!);
                break;
        }
    }
}
```

- [ ] **Step 4: Run the unit tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~BillSpendingTests"`
Expected: PASS, 10 tests.

- [ ] **Step 5: Write the failing integration tests**

`tests/BillsMinimalApi.Tests/BillSpendingRulesTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Every rule that ties bills to spending, through the real endpoints.
/// </summary>
public class BillSpendingRulesTests : ApiTestBase
{
    public BillSpendingRulesTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private async Task<BillDto> PutAsync(BillDto bill)
    {
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BillDto>())!;
    }

    [Fact]
    public async Task Marking_a_bill_paid_records_an_expense_dated_today()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paymentDue: 88.10m);
        bill.Category = SpendingCategory.Utilities;
        bill.Paid = true;

        await PutAsync(bill);

        var expense = await Fixture.ReadExpenseForBillAsync(bill.Id);
        Assert.NotNull(expense);
        Assert.Equal("PG&E", expense!.Merchant);
        Assert.Equal(88.10m, expense.Total);
        Assert.Equal(SpendingCategory.Utilities, expense.Category);
        Assert.True(expense.Paid);
        Assert.Equal(DateTime.UtcNow.Date, expense.Date);
    }

    [Fact]
    public async Task Creating_a_bill_already_paid_records_an_expense()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paid: true);

        Assert.NotNull(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Editing_a_paid_bill_updates_its_expense_and_keeps_the_date()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paymentDue: 88.10m, paid: true);
        await Fixture.ExecuteSqlAsync(
            $"UPDATE \"Expenses\" SET \"Date\" = '2026-10-01T00:00:00Z' WHERE \"BillId\" = {bill.Id}");

        bill.PayeeName = "Pacific Gas & Electric";
        bill.PaymentDue = 91.00m;
        bill.Category = SpendingCategory.Utilities;
        await PutAsync(bill);

        var expense = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.Equal("Pacific Gas & Electric", expense.Merchant);
        Assert.Equal(91.00m, expense.Total);
        Assert.Equal(SpendingCategory.Utilities, expense.Category);
        Assert.Equal(new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc), expense.Date);
    }

    [Fact]
    public async Task Marking_a_bill_unpaid_removes_its_expense()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paid: true);
        bill.Paid = false;

        await PutAsync(bill);

        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Deleting_a_paid_bill_removes_its_expense()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paid: true);

        var response = await Client.DeleteAsync($"{Routes.Bills}/{bill.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await Fixture.ReadExpensesAsync());
    }

    [Fact]
    public async Task A_card_payment_never_records_an_expense()
    {
        var bill = await Fixture.CreateBillAsync("Visa", paymentDue: 1240m);
        bill.IsCardPayment = true;
        bill.Paid = true;

        await PutAsync(bill);

        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Ticking_card_payment_on_a_paid_bill_removes_the_expense_and_unticking_adds_it_back()
    {
        var bill = await Fixture.CreateBillAsync("Visa", paid: true);

        bill.IsCardPayment = true;
        bill = await PutAsync(bill);
        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));

        bill.IsCardPayment = false;
        await PutAsync(bill);
        Assert.NotNull(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task A_refused_bill_write_changes_no_spending()
    {
        var bill = await Fixture.CreateBillAsync("PG&E");
        var stale = bill.Version;

        bill.PayeeName = "First writer";
        await PutAsync(bill);

        // Still holding version 1, now marking it paid: the PUT is refused, and
        // the expense it would have recorded must not land either.
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", new BillDto
        {
            Id = bill.Id,
            PayeeName = "Second writer",
            DueDate = bill.DueDate,
            PaymentDue = bill.PaymentDue,
            Paid = true,
            Version = stale,
        });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }
}
```

- [ ] **Step 6: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~BillSpendingRulesTests"`
Expected: FAIL — `Marking_a_bill_paid…`, `Creating_a_bill_already_paid…` and the others assert an expense that nothing records yet. `Deleting_a_paid_bill…` and `A_refused…` may already pass.

- [ ] **Step 7: Call the rule from the bill handlers**

In `BillsMinimalApi/Endpoints/BillEndPoints.cs`, add `using BillsMinimalApi.Spending;`.

Replace the POST handler body:

```csharp
            group.MapPost("/", async (BillDto dto, AppDbContext db) =>
            {
                // ToNewEntity, not ToEntity: a client-supplied Id must never
                // reach the identity column. See BillMapper for why.
                var entity = BillMapper.ToNewEntity(dto);
                db.Bills.Add(entity);

                // A bill can be created already paid, and then it is spending
                // from the start. Same SaveChanges, so both rows or neither.
                await BillSpending.ReconcileAsync(db, entity, UtcDateTime.Today);

                await db.SaveChangesAsync();

                return Results.Created($"/restapi/BillDtos/{entity.Id}", BillMapper.ToDto(entity));
            });
```

In the PUT handler, insert directly before the `try { await db.SaveChangesAsync(); }` block:

```csharp
                // Every paid-status change reaches the server through this route
                // or POST — the Bills page's bulk "mark paid" is a series of
                // these — so this is the one place spending is kept in step.
                await BillSpending.ReconcileAsync(db, existing, UtcDateTime.Today);
```

- [ ] **Step 8: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~BillSpendingRulesTests|FullyQualifiedName~ExpenseBackfillTests"`
Expected: PASS, 13 tests.

- [ ] **Step 9: Run the whole integration suite**

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: PASS.

- [ ] **Step 10: Commit**

```bash
git add BillsMinimalApi/Spending BillsMinimalApi/Endpoints/BillEndPoints.cs tests/BillsMinimalApi.UnitTests/BillSpendingTests.cs tests/BillsMinimalApi.Tests/BillSpendingRulesTests.cs
git commit -m "Record a paid bill as spending, unless it is paying off a card"
```

---

### Task 5: Create, read, edit and delete an expense

**Files:**
- Create: `BillsMinimalApi/Dtos/ExpenseDto.cs`
- Create: `BillsMinimalApi/Mappers/ExpenseMappers.cs`
- Create: `BillsMinimalApi/Endpoints/ExpenseEndpoints.cs`
- Modify: `BillsMinimalApi/Program.cs` (`app.MapExpenseEndpoints();` after `app.MapBillEndpoints();`)
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs` (routes, `CreateExpenseAsync`)
- Test: `tests/BillsMinimalApi.Tests/ExpenseCrudTests.cs`
- Test: `tests/BillsMinimalApi.Tests/ExpenseValidationTests.cs`
- Test: `tests/BillsMinimalApi.Tests/ExpenseOwnershipTests.cs`

**Interfaces:**
- Consumes: `Expense`, `ExpenseItem` (Task 3).
- Produces: `ExpenseDto { long Id; string Merchant; DateTime? Date; decimal Total; SpendingCategory Category; bool Paid; long? BillId; List<ExpenseItemDto> Items; int Version }`, `ExpenseItemDto { string Name; decimal Amount }`; `ExpenseMapper.ToDto(Expense)`, `ExpenseMapper.ToNewEntity(ExpenseDto)`, `ExpenseMapper.ApplyEditableFields(ExpenseDto, Expense)`; `ExpenseEndpoints.MapExpenseEndpoints(this IEndpointRouteBuilder)`, `ExpenseEndpoints.Route` (`"/restapi/expenses"`), `ExpenseEndpoints.FromBillMessage`. Routes: `GET/PUT/DELETE /restapi/expenses/{id}`, `POST /restapi/expenses`.
- Fixture: `Routes.Expenses`, `Routes.ExpenseSummary`, `Routes.ExpensesPaid`; `CreateExpenseAsync(...)`.

- [ ] **Step 1: Extend the fixture**

In `PostgresApiFixture.cs`, add to `Routes`:

```csharp
    public const string Expenses = "/restapi/expenses";

    public const string ExpenseSummary = Expenses + "/summary";

    public const string ExpensesPaid = Expenses + "/paid";
```

Add to `PostgresApiFixture` after `CreateBillAsync`:

```csharp
    /// <summary>Arranges one expense through the API, so it takes the same
    /// mapping and stamping path the tests assert against.</summary>
    public async Task<ExpenseDto> CreateExpenseAsync(
        string merchant = "Corner Grocery",
        decimal total = 25.00m,
        DateTime? date = null,
        SpendingCategory category = SpendingCategory.Groceries,
        bool paid = true,
        List<ExpenseItemDto>? items = null,
        HttpClient? client = null)
    {
        var response = await (client ?? Client).PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = merchant,
            Date = date ?? new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc),
            Total = total,
            Category = category,
            Paid = paid,
            Items = items ?? new List<ExpenseItemDto>(),
        });

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;
    }
```

- [ ] **Step 2: Write the failing tests**

`tests/BillsMinimalApi.Tests/ExpenseCrudTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Endpoints;

namespace BillsMinimalApi.Tests;

public class ExpenseCrudTests : ApiTestBase
{
    public ExpenseCrudTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private static List<ExpenseItemDto> Items(params (string Name, decimal Amount)[] items) =>
        items.Select(i => new ExpenseItemDto { Name = i.Name, Amount = i.Amount }).ToList();

    [Fact]
    public async Task Post_returns_201_with_a_location_and_the_items_in_order()
    {
        var response = await Client.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Corner Grocery",
            Date = new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc),
            Total = 12.40m,
            Category = SpendingCategory.Groceries,
            Paid = true,
            Items = Items(("Bananas", 1.20m), ("Milk", 4.50m), ("Coupon", -1.00m)),
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;

        Assert.True(created.Id > 0);
        Assert.Equal($"{Routes.Expenses}/{created.Id}", response.Headers.Location?.ToString());
        Assert.Equal(new[] { "Bananas", "Milk", "Coupon" }, created.Items.Select(i => i.Name));
        Assert.Equal(-1.00m, created.Items[2].Amount);
        Assert.Equal(1, created.Version);
        Assert.Null(created.BillId);
    }

    [Fact]
    public async Task Get_returns_the_expense_with_its_items()
    {
        var created = await Fixture.CreateExpenseAsync(items: Items(("Eggs", 5.99m)));

        var read = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{created.Id}");

        Assert.Equal("Corner Grocery", read!.Merchant);
        Assert.Equal("Eggs", Assert.Single(read.Items).Name);
    }

    [Fact]
    public async Task The_date_is_stored_as_midnight_utc()
    {
        var created = await Fixture.CreateExpenseAsync(
            date: new DateTime(2026, 11, 3, 15, 30, 0, DateTimeKind.Unspecified));

        Assert.Equal(new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc), created.Date);
        Assert.Equal(DateTimeKind.Utc, created.Date!.Value.Kind);
    }

    [Fact]
    public async Task Put_replaces_the_whole_item_list_and_bumps_the_version()
    {
        var created = await Fixture.CreateExpenseAsync(items: Items(("Eggs", 5.99m), ("Milk", 4.50m)));

        created.Merchant = "Green Market";
        created.Paid = false;
        created.Items = Items(("Bread", 3.25m));

        var response = await Client.PutAsJsonAsync($"{Routes.Expenses}/{created.Id}", created);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;

        Assert.Equal("Green Market", updated.Merchant);
        Assert.False(updated.Paid);
        Assert.Equal("Bread", Assert.Single(updated.Items).Name);
        Assert.Equal(2, updated.Version);

        var itemRows = await Fixture.QueryScalarAsync<int>(
            "SELECT COUNT(*)::int AS \"Value\" FROM \"ExpenseItems\"");
        Assert.Equal(1, itemRows);
    }

    [Fact]
    public async Task Put_with_a_stale_version_returns_409_and_does_not_land()
    {
        var created = await Fixture.CreateExpenseAsync();

        var winner = await Client.PutAsJsonAsync($"{Routes.Expenses}/{created.Id}", new ExpenseDto
        {
            Id = created.Id,
            Merchant = "First writer",
            Date = created.Date,
            Total = created.Total,
            Category = created.Category,
            Paid = true,
            Version = created.Version,
        });
        Assert.Equal(HttpStatusCode.OK, winner.StatusCode);

        created.Merchant = "Second writer";
        var loser = await Client.PutAsJsonAsync($"{Routes.Expenses}/{created.Id}", created);

        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        var stored = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{created.Id}");
        Assert.Equal("First writer", stored!.Merchant);
    }

    [Fact]
    public async Task Put_returns_400_when_the_route_id_and_the_body_id_disagree()
    {
        var created = await Fixture.CreateExpenseAsync();

        var response = await Client.PutAsJsonAsync($"{Routes.Expenses}/{created.Id + 1}", created);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Delete_removes_the_expense_and_its_items()
    {
        var created = await Fixture.CreateExpenseAsync(items: Items(("Eggs", 5.99m)));

        var response = await Client.DeleteAsync($"{Routes.Expenses}/{created.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await Client.GetAsync($"{Routes.Expenses}/{created.Id}")).StatusCode);
        Assert.Equal(0, await Fixture.QueryScalarAsync<int>(
            "SELECT COUNT(*)::int AS \"Value\" FROM \"ExpenseItems\""));
    }

    [Fact]
    public async Task An_expense_recorded_by_a_bill_cannot_be_edited_or_deleted_directly()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paid: true);
        var recorded = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        var dto = (await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{recorded.Id}"))!;

        Assert.Equal(bill.Id, dto.BillId);

        dto.Merchant = "Something else";
        var put = await Client.PutAsJsonAsync($"{Routes.Expenses}/{dto.Id}", dto);
        var delete = await Client.DeleteAsync($"{Routes.Expenses}/{dto.Id}");

        Assert.Equal(HttpStatusCode.Conflict, put.StatusCode);
        Assert.Contains("change the bill instead", await put.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.NotNull(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Post_ignores_a_bill_id_from_the_client()
    {
        var bill = await Fixture.CreateBillAsync("PG&E");

        var response = await Client.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Sneaky",
            Date = new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc),
            Total = 5m,
            BillId = bill.Id,
        });

        response.EnsureSuccessStatusCode();
        var created = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Null(created.BillId);
    }
}
```

`tests/BillsMinimalApi.Tests/ExpenseValidationTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

public class ExpenseValidationTests : ApiTestBase
{
    public ExpenseValidationTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private async Task AssertRejectedAsync(object payload, string field)
    {
        var response = await Client.PostAsJsonAsync(Routes.Expenses, payload);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(field, await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await Fixture.ReadExpensesAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public Task A_blank_store_is_refused(string merchant) =>
        AssertRejectedAsync(new { merchant, date = "2026-11-03", total = 5m }, "Merchant");

    [Fact]
    public Task A_missing_date_is_refused() =>
        AssertRejectedAsync(new { merchant = "Corner Grocery", total = 5m }, "Date");

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public Task A_total_that_is_not_positive_is_refused(decimal total) =>
        AssertRejectedAsync(new { merchant = "Corner Grocery", date = "2026-11-03", total }, "Total");

    [Fact]
    public Task An_undefined_category_is_refused() =>
        AssertRejectedAsync(
            new { merchant = "Corner Grocery", date = "2026-11-03", total = 5m, category = 99 },
            "Category");

    [Fact]
    public Task An_item_with_no_name_is_refused() =>
        AssertRejectedAsync(
            new
            {
                merchant = "Corner Grocery",
                date = "2026-11-03",
                total = 5m,
                items = new[] { new { name = "", amount = 1m } },
            },
            "Name");

    [Fact]
    public Task More_than_200_items_are_refused() =>
        AssertRejectedAsync(
            new
            {
                merchant = "Corner Grocery",
                date = "2026-11-03",
                total = 5m,
                items = Enumerable.Range(1, 201).Select(i => new { name = $"Item {i}", amount = 0.01m }),
            },
            "Items");
}
```

`tests/BillsMinimalApi.Tests/ExpenseOwnershipTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>One user's expenses are another user's 404 — the same rule, and
/// the same reasoning, as <see cref="BillOwnershipTests"/>.</summary>
public class ExpenseOwnershipTests : ApiTestBase
{
    public ExpenseOwnershipTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    public static TheoryData<string, string> AnonymousRequests() => new()
    {
        { "GET", Routes.Expenses },
        { "GET", Routes.ExpenseSummary },
        { "GET", $"{Routes.Expenses}/1" },
        { "POST", Routes.Expenses },
        { "POST", Routes.ExpensesPaid },
        { "PUT", $"{Routes.Expenses}/1" },
        { "DELETE", $"{Routes.Expenses}/1" },
    };

    [Theory]
    [MemberData(nameof(AnonymousRequests))]
    public async Task Every_expense_route_rejects_a_request_with_no_token(string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);

        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(new { merchant = "Trespasser", date = "2026-11-03", total = 1m });
        }

        var response = await Fixture.AnonymousClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Another_users_expense_is_404_for_get_put_and_delete()
    {
        var theirs = await Fixture.CreateExpenseAsync("Their Store", client: Fixture.OtherClient);

        var get = await Client.GetAsync($"{Routes.Expenses}/{theirs.Id}");
        theirs.Merchant = "Mine now";
        var put = await Client.PutAsJsonAsync($"{Routes.Expenses}/{theirs.Id}", theirs);
        var delete = await Client.DeleteAsync($"{Routes.Expenses}/{theirs.Id}");

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);

        var stillTheirs = await Fixture.OtherClient.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{theirs.Id}");
        Assert.Equal("Their Store", stillTheirs!.Merchant);
    }
}
```

The anonymous theory names the list, summary and paid routes that Tasks 6–8 add. They answer 401 already: the fallback policy refuses an anonymous request before routing decides whether the path exists.

- [ ] **Step 3: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ExpenseCrudTests|FullyQualifiedName~ExpenseValidationTests|FullyQualifiedName~ExpenseOwnershipTests"`
Expected: build error, `ExpenseDto` does not exist.

- [ ] **Step 4: Write the DTOs**

`BillsMinimalApi/Dtos/ExpenseDto.cs`:

```csharp
using System.ComponentModel.DataAnnotations;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Dtos;

public class ExpenseDto
{
    public long Id { get; set; }

    [Required(ErrorMessage = "Please enter the store.")]
    [MaxLength(255)]
    public string Merchant { get; set; } = string.Empty;

    /// <summary>Nullable so a missing date is a 400 rather than 1 January of
    /// the year 1: [Required] cannot fail on a non-nullable DateTime.</summary>
    [Required(ErrorMessage = "Please enter the date.")]
    public DateTime? Date { get; set; }

    [Range(0.01, double.MaxValue, ErrorMessage = "The total must be positive.")]
    public decimal Total { get; set; }

    [EnumDataType(typeof(SpendingCategory), ErrorMessage = "That is not one of the categories.")]
    public SpendingCategory Category { get; set; }

    public bool Paid { get; set; }

    /// <summary>Set by the server for an expense recorded by paying a bill.
    /// Ignored on the way in — a client cannot claim a bill's spending.</summary>
    public long? BillId { get; set; }

    [MaxLength(200, ErrorMessage = "An expense can have at most 200 items.")]
    public List<ExpenseItemDto> Items { get; set; } = new();

    public int Version { get; set; }
}

public class ExpenseItemDto
{
    [Required(ErrorMessage = "Every item needs a name.")]
    [MaxLength(255)]
    public string Name { get; set; } = string.Empty;

    /// <summary>May be negative: coupons and discount lines.</summary>
    public decimal Amount { get; set; }
}
```

- [ ] **Step 5: Write the mapper**

`BillsMinimalApi/Mappers/ExpenseMappers.cs`:

```csharp
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Models;

namespace BillsMinimalApi.Mappers;

public static class ExpenseMapper
{
    public static ExpenseDto ToDto(Expense entity) => new()
    {
        Id = entity.Id,
        Merchant = entity.Merchant,
        Date = entity.Date,
        Total = entity.Total,
        Category = entity.Category,
        Paid = entity.Paid,
        BillId = entity.BillId,
        Version = entity.Version,
        Items = entity.Items
            .OrderBy(i => i.Position)
            .Select(i => new ExpenseItemDto { Name = i.Name, Amount = i.Amount })
            .ToList(),
    };

    /// <summary>
    /// A new entity from a DTO. Id, Version, OwnerId and BillId are all
    /// server-owned and none of them is copied — see BillMapper.ToNewEntity for
    /// what a client-supplied Id does to a Postgres identity column.
    /// </summary>
    public static Expense ToNewEntity(ExpenseDto dto)
    {
        var entity = new Expense();
        ApplyEditableFields(dto, entity);
        return entity;
    }

    /// <summary>
    /// Copies what a client may change, and replaces the item list wholesale: an
    /// edit sends the receipt as it should now read, not a diff of it.
    /// </summary>
    public static void ApplyEditableFields(ExpenseDto dto, Expense entity)
    {
        entity.Merchant = dto.Merchant.Trim();

        // Validation guarantees a value. Normalised, then cut to the date: an
        // expense happened on a day, and a time of day would push it across a
        // month boundary for anyone filtering by month.
        entity.Date = UtcDateTime.Normalize(dto.Date!.Value).Date;

        entity.Total = dto.Total;
        entity.Category = dto.Category;
        entity.Paid = dto.Paid;

        entity.Items.Clear();
        entity.Items.AddRange((dto.Items ?? new List<ExpenseItemDto>()).Select((item, index) => new ExpenseItem
        {
            Position = index,
            Name = item.Name.Trim(),
            Amount = item.Amount,
        }));
    }
}
```

- [ ] **Step 6: Write the endpoints**

`BillsMinimalApi/Endpoints/ExpenseEndpoints.cs`:

```csharp
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Mappers;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Endpoints;

public static class ExpenseEndpoints
{
    public const string Route = "/restapi/expenses";

    /// <summary>The 409 for a direct write to an expense a bill recorded. The
    /// Spending page never offers one; this is the safety net.</summary>
    public const string FromBillMessage =
        "This was recorded by paying a bill — change the bill instead.";

    public static void MapExpenseEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Route)
                       .WithTags("Expenses");

        // GET BY ID
        group.MapGet("/{id:long}", async (long id, AppDbContext db, CancellationToken cancellationToken) =>
        {
            var expense = await db.Expenses
                .AsNoTracking()
                .SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

            return expense is null ? Results.NotFound() : Results.Ok(ExpenseMapper.ToDto(expense));
        });

        // POST
        group.MapPost("/", async (ExpenseDto dto, AppDbContext db) =>
        {
            var entity = ExpenseMapper.ToNewEntity(dto);
            db.Expenses.Add(entity);
            await db.SaveChangesAsync();

            return Results.Created($"{Route}/{entity.Id}", ExpenseMapper.ToDto(entity));
        });

        // PUT
        group.MapPut("/{id:long}", async (long id, ExpenseDto dto, AppDbContext db) =>
        {
            if (id != dto.Id)
                return Results.BadRequest("ID mismatch");

            var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id);
            if (existing is null)
                return Results.NotFound();

            if (existing.BillId is not null)
                return Results.Conflict(FromBillMessage);

            ExpenseMapper.ApplyEditableFields(dto, existing);

            // Optimistic concurrency, exactly as the bill PUT does it: the
            // UPDATE's WHERE clause is built from the original value, so it has
            // to be the version the client read, not the one just loaded.
            db.Entry(existing).Property(e => e.Version).OriginalValue = dto.Version;
            existing.Version = dto.Version + 1;

            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict("The data has changed since your last read.");
            }

            return Results.Ok(ExpenseMapper.ToDto(existing));
        });

        // DELETE
        group.MapDelete("/{id:long}", async (long id, AppDbContext db) =>
        {
            var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id);
            if (existing is null)
                return Results.NotFound();

            if (existing.BillId is not null)
                return Results.Conflict(FromBillMessage);

            db.Expenses.Remove(existing);
            await db.SaveChangesAsync();

            return Results.NoContent();
        });
    }
}
```

In `BillsMinimalApi/Program.cs`, after `app.MapBillEndpoints();`:

```csharp
app.MapExpenseEndpoints();
```

- [ ] **Step 7: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ExpenseCrudTests|FullyQualifiedName~ExpenseValidationTests|FullyQualifiedName~ExpenseOwnershipTests"`
Expected: PASS.

If `An_item_with_no_name_is_refused` fails (the item reaches the database), validation is not recursing into `Items`. Add `[Microsoft.Extensions.Validation.ValidatableType]` to `ExpenseDto`, with `#pragma warning disable ASP0029` / `restore` around it since the attribute is experimental in .NET 10, and run again.

- [ ] **Step 8: Run the whole integration suite**

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: PASS.

- [ ] **Step 9: Commit**

```bash
git add BillsMinimalApi/Dtos/ExpenseDto.cs BillsMinimalApi/Mappers/ExpenseMappers.cs BillsMinimalApi/Endpoints/ExpenseEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/ExpenseCrudTests.cs tests/BillsMinimalApi.Tests/ExpenseValidationTests.cs tests/BillsMinimalApi.Tests/ExpenseOwnershipTests.cs
git commit -m "Let an expense be created, read, edited and deleted, but not one a bill recorded"
```

---

### Task 6: List a month, or search every month

**Files:**
- Create: `BillsMinimalApi.Contracts/ExpenseQuery.cs`
- Create: `BillsMinimalApi.Contracts/CappedList.cs`
- Create: `BillsMinimalApi/Queries/LikePattern.cs`
- Modify: `BillsMinimalApi/Queries/BillQueryable.cs` (use `LikePattern`)
- Create: `BillsMinimalApi/Queries/ExpenseQueryable.cs`
- Modify: `BillsMinimalApi/Endpoints/ExpenseEndpoints.cs` (GET `/`)
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs` (`GetExpensesAsync`)
- Test: `tests/BillsMinimalApi.UnitTests/ExpenseQueryTests.cs`
- Test: `tests/BillsMinimalApi.Tests/ExpenseListTests.cs`

**Interfaces:**
- Consumes: `SpendingCategories.TryParse` (Task 1), `ExpenseMapper.ToDto` (Task 5).
- Produces: `sealed record ExpenseQuery(DateTime Month, string? Search, SpendingCategory? Category, bool PendingOnly)` with `const int SearchCap = 200`, `bool IsSearch`, `static DateTime MonthOf(DateTime)`, `static ExpenseQuery Parse(string? month, string? search, string? category, string? pending, DateTime today)`, `static DateTime ParseMonth(string?, DateTime today)`, `string ToQueryString()`; `sealed class CappedList<T> { List<T> Items; int TotalCount; bool IsCapped }`; `ExpenseQueryable.ApplyFilters`, `InMonth`, `ApplySearch`, `Newest`; `LikePattern.Escape(string)`, `LikePattern.EscapeCharacter`. Route `GET /restapi/expenses?month=&search=&category=&pending=` → `CappedList<ExpenseDto>`.

- [ ] **Step 1: Write the failing unit tests**

`tests/BillsMinimalApi.UnitTests/ExpenseQueryTests.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

public sealed class ExpenseQueryTests
{
    private static readonly DateTime Today = new(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_month_reads_as_the_first_of_that_month_in_utc()
    {
        var month = ExpenseQuery.ParseMonth("2026-11", Today);

        Assert.Equal(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), month);
        Assert.Equal(DateTimeKind.Utc, month.Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("November")]
    [InlineData("2026-13")]
    [InlineData("2026-11-03")]
    public void Anything_else_falls_back_to_the_current_month(string? raw)
    {
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), ExpenseQuery.ParseMonth(raw, Today));
    }

    [Fact]
    public void MonthOf_drops_the_day_and_the_time()
    {
        Assert.Equal(
            new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
            ExpenseQuery.MonthOf(new DateTime(2026, 2, 28, 23, 59, 0, DateTimeKind.Utc)));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("yes", false)]
    [InlineData(null, false)]
    public void Pending_is_on_only_for_true(string? raw, bool expected)
    {
        Assert.Equal(expected, ExpenseQuery.Parse(null, null, null, raw, Today).PendingOnly);
    }

    [Fact]
    public void An_unknown_category_means_no_category_filter()
    {
        Assert.Null(ExpenseQuery.Parse(null, null, "Snacks", null, Today).Category);
        Assert.Equal(SpendingCategory.Dining, ExpenseQuery.Parse(null, null, "dining", null, Today).Category);
    }

    [Fact]
    public void A_blank_search_is_no_search()
    {
        var query = ExpenseQuery.Parse(null, "   ", null, null, Today);

        Assert.Null(query.Search);
        Assert.False(query.IsSearch);
    }

    public static TheoryData<ExpenseQuery> Queries() => new()
    {
        ExpenseQuery.Parse(null, null, null, null, Today),
        ExpenseQuery.Parse("2026-03", null, "GasTransport", "true", Today),
        ExpenseQuery.Parse("2025-12", "printer ink", null, null, Today),
        ExpenseQuery.Parse(null, "a&b=c+d 50%", "Other", "true", Today),
    };

    [Theory]
    [MemberData(nameof(Queries))]
    public void A_query_survives_being_written_out_and_read_back(ExpenseQuery original)
    {
        var parts = original.ToQueryString()
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

        string? Get(string key) => parts.TryGetValue(key, out var value) ? value : null;

        var round = ExpenseQuery.Parse(Get("month"), Get("search"), Get("category"), Get("pending"), Today);

        Assert.Equal(original, round);
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~ExpenseQueryTests"`
Expected: build error, `ExpenseQuery` does not exist.

- [ ] **Step 3: Write the query shapes**

`BillsMinimalApi.Contracts/ExpenseQuery.cs`:

```csharp
using System.Globalization;

namespace BillsMinimalApi.Contracts;

/// <summary>
/// Everything <c>GET /restapi/expenses</c> accepts. Two modes: a month, or —
/// when <see cref="Search"/> has text — every month, newest first, capped at
/// <see cref="SearchCap"/>. Category and pending filter in both.
/// <para>
/// Every parser falls back instead of throwing, as <see cref="BillQuery"/>'s do:
/// these values come straight off a URL.
/// </para>
/// </summary>
public sealed record ExpenseQuery(
    DateTime Month,
    string? Search,
    SpendingCategory? Category,
    bool PendingOnly)
{
    /// <summary>The most rows a search returns. A month is not capped — it is
    /// bounded by being a month.</summary>
    public const int SearchCap = 200;

    public bool IsSearch => !string.IsNullOrWhiteSpace(Search);

    /// <summary>The first of <paramref name="date"/>'s month, midnight UTC.</summary>
    public static DateTime MonthOf(DateTime date) =>
        new(date.Year, date.Month, 1, 0, 0, 0, DateTimeKind.Utc);

    public static ExpenseQuery Parse(
        string? month,
        string? search,
        string? category,
        string? pending,
        DateTime today) =>
        new(
            Month: ParseMonth(month, today),
            Search: string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            Category: SpendingCategories.TryParse(category, out var parsed) ? parsed : null,
            PendingOnly: string.Equals(pending, "true", StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads <c>yyyy-MM</c>; anything else is the current month.</summary>
    public static DateTime ParseMonth(string? value, DateTime today) =>
        DateTime.TryParseExact(
            value,
            "yyyy-MM",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var parsed)
            ? MonthOf(parsed)
            : MonthOf(today);

    /// <summary>Written next to the parser so the two cannot drift.</summary>
    public string ToQueryString()
    {
        var parts = new List<string>
        {
            $"month={Month.ToString("yyyy-MM", CultureInfo.InvariantCulture)}",
        };

        if (!string.IsNullOrWhiteSpace(Search))
        {
            parts.Add($"search={Uri.EscapeDataString(Search)}");
        }

        if (Category is { } category)
        {
            parts.Add($"category={category}");
        }

        if (PendingOnly)
        {
            parts.Add("pending=true");
        }

        return string.Join("&", parts);
    }
}
```

`BillsMinimalApi.Contracts/CappedList.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

/// <summary>
/// A list that may have been cut short, with how long it really was — so a page
/// can say "showing the newest 200 of 534" instead of presenting 200 as all.
/// </summary>
public sealed class CappedList<T>
{
    public List<T> Items { get; set; } = new();

    public int TotalCount { get; set; }

    public bool IsCapped => Items.Count < TotalCount;
}
```

- [ ] **Step 4: Run the unit tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~ExpenseQueryTests"`
Expected: PASS, 18 tests.

- [ ] **Step 5: Share the LIKE escaping**

`BillsMinimalApi/Queries/LikePattern.cs`:

```csharp
namespace BillsMinimalApi.Queries;

/// <summary>
/// Turns typed search text into a literal LIKE/ILIKE pattern. Shared by the
/// bill and expense searches, which both have to treat "50%" as three
/// characters rather than as "anything starting with 50".
/// </summary>
internal static class LikePattern
{
    /// <summary>A single backslash. Pass it to the three-argument
    /// <c>EF.Functions.ILike</c>: the two-argument form emits <c>ESCAPE ''</c>
    /// and the escapes below would then match as literal backslashes.</summary>
    public const string EscapeCharacter = "\\";

    /// <summary>Backslashes are doubled first, or they would escape the
    /// escapes added after them.</summary>
    public static string Escape(string value) => value
        .Replace("\\", "\\\\")
        .Replace("%", "\\%")
        .Replace("_", "\\_");

    /// <summary>"Contains <paramref name="search"/>", escaped.</summary>
    public static string Contains(string search) => $"%{Escape(search.Trim())}%";
}
```

In `BillsMinimalApi/Queries/BillQueryable.cs`: delete the private `LikeEscape` constant and the private `EscapeLike` method, and change `ApplySearch` to:

```csharp
        var pattern = LikePattern.Contains(search);

        // The three-argument overloads matter: the two-argument ones emit
        // `ESCAPE ''`, which tells Postgres there is no escape character at all.
        return bills.Where(b =>
            EF.Functions.ILike(b.PayeeName, pattern, LikePattern.EscapeCharacter)
            || EF.Functions.Like(b.Id.ToString(), pattern, LikePattern.EscapeCharacter));
```

- [ ] **Step 6: Write the expense filters**

`BillsMinimalApi/Queries/ExpenseQueryable.cs`:

```csharp
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Queries;

/// <summary>
/// The filtering behind <c>GET /restapi/expenses</c>, as composable
/// <see cref="IQueryable{T}"/> steps that EF turns into one statement.
/// </summary>
public static class ExpenseQueryable
{
    public static IQueryable<Expense> ApplyFilters(this IQueryable<Expense> expenses, ExpenseQuery query)
    {
        // Search spans every month; otherwise the month is the window.
        expenses = query.IsSearch
            ? expenses.ApplySearch(query.Search!)
            : expenses.InMonth(query.Month);

        if (query.Category is { } category)
        {
            expenses = expenses.Where(e => e.Category == category);
        }

        if (query.PendingOnly)
        {
            expenses = expenses.Where(e => !e.Paid);
        }

        return expenses;
    }

    /// <summary>
    /// The calendar month containing <paramref name="month"/>, as a half-open
    /// range on the bare column so the (OwnerId, Date) index serves it.
    /// </summary>
    public static IQueryable<Expense> InMonth(this IQueryable<Expense> expenses, DateTime month)
    {
        var start = ExpenseQuery.MonthOf(month);
        var end = start.AddMonths(1);

        return expenses.Where(e => e.Date >= start && e.Date < end);
    }

    /// <summary>
    /// The store or any item, case-insensitively — so "printer ink" finds the
    /// receipt it was on even when the store was a supermarket.
    /// </summary>
    public static IQueryable<Expense> ApplySearch(this IQueryable<Expense> expenses, string search)
    {
        var pattern = LikePattern.Contains(search);

        return expenses.Where(e =>
            EF.Functions.ILike(e.Merchant, pattern, LikePattern.EscapeCharacter)
            || e.Items.Any(i => EF.Functions.ILike(i.Name, pattern, LikePattern.EscapeCharacter)));
    }

    /// <summary>Newest first, with the id as a tiebreak so two purchases on one
    /// day always come back in the same order.</summary>
    public static IOrderedQueryable<Expense> Newest(this IQueryable<Expense> expenses) =>
        expenses.OrderByDescending(e => e.Date).ThenByDescending(e => e.Id);
}
```

- [ ] **Step 7: Write the failing integration tests**

In `PostgresApiFixture.cs`, add after `GetSummaryAsync`:

```csharp
    public async Task<CappedList<ExpenseDto>> GetExpensesAsync(string? query = null, HttpClient? client = null)
    {
        var url = string.IsNullOrEmpty(query) ? Routes.Expenses : $"{Routes.Expenses}?{query}";
        return (await (client ?? Client).GetFromJsonAsync<CappedList<ExpenseDto>>(url))!;
    }
```

`tests/BillsMinimalApi.Tests/ExpenseListTests.cs`:

```csharp
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;

namespace BillsMinimalApi.Tests;

public class ExpenseListTests : ApiTestBase
{
    public ExpenseListTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private static DateTime Day(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_month_holds_only_its_own_days_newest_first()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("October 31", Day(2026, 10, 31)),
            Fixture.Purchase("November 1", Day(2026, 11, 1)),
            Fixture.Purchase("November 30", Day(2026, 11, 30)),
            Fixture.Purchase("December 1", Day(2026, 12, 1)));

        var list = await Fixture.GetExpensesAsync("month=2026-11");

        Assert.Equal(new[] { "November 30", "November 1" }, list.Items.Select(e => e.Merchant));
        Assert.Equal(2, list.TotalCount);
    }

    [Fact]
    public async Task No_month_means_the_current_month()
    {
        var today = DateTime.UtcNow.Date;
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("This month", DateTime.SpecifyKind(today, DateTimeKind.Utc)),
            Fixture.Purchase("Last year", DateTime.SpecifyKind(today.AddYears(-1), DateTimeKind.Utc)));

        var list = await Fixture.GetExpensesAsync();

        Assert.Equal("This month", Assert.Single(list.Items).Merchant);
    }

    [Fact]
    public async Task Search_matches_store_names_case_insensitively_across_months()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Corner Grocery", Day(2026, 3, 2)),
            Fixture.Purchase("CORNER GROCERY", Day(2026, 11, 2)),
            Fixture.Purchase("Fuel Stop", Day(2026, 11, 3)));

        var list = await Fixture.GetExpensesAsync("month=2026-11&search=corner");

        Assert.Equal(2, list.TotalCount);
        Assert.All(list.Items, e => Assert.Contains("corner", e.Merchant, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Search_matches_item_names()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("MegaMart", Day(2026, 6, 2), items: new[] { "Bananas", "Printer ink" }),
            Fixture.Purchase("Corner Grocery", Day(2026, 6, 3), items: new[] { "Bananas" }));

        var list = await Fixture.GetExpensesAsync("search=printer%20ink");

        Assert.Equal("MegaMart", Assert.Single(list.Items).Merchant);
    }

    [Fact]
    public async Task Search_reads_a_percent_sign_as_itself()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("50% Off Outlet", Day(2026, 6, 2)),
            Fixture.Purchase("500 Club", Day(2026, 6, 3)));

        var list = await Fixture.GetExpensesAsync("search=50%25");

        Assert.Equal("50% Off Outlet", Assert.Single(list.Items).Merchant);
    }

    [Fact]
    public async Task Category_and_pending_filter_the_month()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Taqueria", Day(2026, 11, 2), category: SpendingCategory.Dining, paid: false),
            Fixture.Purchase("Cafe", Day(2026, 11, 3), category: SpendingCategory.Dining, paid: true),
            Fixture.Purchase("Fuel Stop", Day(2026, 11, 4), category: SpendingCategory.GasTransport, paid: false));

        var dining = await Fixture.GetExpensesAsync("month=2026-11&category=Dining");
        var pending = await Fixture.GetExpensesAsync("month=2026-11&pending=true");
        var both = await Fixture.GetExpensesAsync("month=2026-11&category=Dining&pending=true");

        Assert.Equal(2, dining.TotalCount);
        Assert.Equal(2, pending.TotalCount);
        Assert.Equal("Taqueria", Assert.Single(both.Items).Merchant);
    }

    [Fact]
    public async Task A_search_is_capped_at_the_newest_200_with_the_true_count()
    {
        var start = Day(2026, 1, 1);
        await Fixture.SaveExpensesAsync(Enumerable.Range(0, 205)
            .Select(i => Fixture.Purchase($"Cafe {i}", start.AddDays(i)))
            .ToArray());

        var list = await Fixture.GetExpensesAsync("search=cafe");

        Assert.Equal(ExpenseQuery.SearchCap, list.Items.Count);
        Assert.Equal(205, list.TotalCount);
        Assert.True(list.IsCapped);
        Assert.Equal("Cafe 204", list.Items[0].Merchant);
    }

    [Fact]
    public async Task Another_users_expenses_never_appear()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Theirs", Day(2026, 11, 2), ownerId: Fixture.OtherOwnerId),
            Fixture.Purchase("Mine", Day(2026, 11, 3)));

        var month = await Fixture.GetExpensesAsync("month=2026-11");
        var search = await Fixture.GetExpensesAsync("search=theirs");

        Assert.Equal("Mine", Assert.Single(month.Items).Merchant);
        Assert.Empty(search.Items);
    }
}
```

- [ ] **Step 8: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ExpenseListTests"`
Expected: FAIL — `GET /restapi/expenses` is 404 (deserialising the error fails).

- [ ] **Step 9: Add the list route**

In `ExpenseEndpoints.cs`, add `using BillsMinimalApi.Contracts;` and `using BillsMinimalApi.Queries;`, and before the GET-by-id route:

```csharp
        // GET A MONTH, OR SEARCH EVERY MONTH
        //
        // Query values arrive as strings and are parsed by ExpenseQuery, which
        // falls back rather than refusing — the same contract the bill list keeps.
        group.MapGet("/", async (
            AppDbContext db,
            CancellationToken cancellationToken,
            string? month = null,
            string? search = null,
            string? category = null,
            string? pending = null) =>
        {
            var query = ExpenseQuery.Parse(month, search, category, pending, UtcDateTime.Today);

            var filtered = db.Expenses
                .AsNoTracking()
                .ApplyFilters(query);

            var totalCount = await filtered.CountAsync(cancellationToken);

            var ordered = filtered.Newest();

            var rows = query.IsSearch
                ? await ordered.Take(ExpenseQuery.SearchCap).ToListAsync(cancellationToken)
                : await ordered.ToListAsync(cancellationToken);

            return Results.Ok(new CappedList<ExpenseDto>
            {
                Items = rows.Select(ExpenseMapper.ToDto).ToList(),
                TotalCount = totalCount,
            });
        });
```

- [ ] **Step 10: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ExpenseListTests|FullyQualifiedName~BillFilterTests"`
Expected: PASS (the bill filter tests cover the `LikePattern` move).

- [ ] **Step 11: Commit**

```bash
git add BillsMinimalApi.Contracts/ExpenseQuery.cs BillsMinimalApi.Contracts/CappedList.cs BillsMinimalApi/Queries BillsMinimalApi/Endpoints/ExpenseEndpoints.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.UnitTests/ExpenseQueryTests.cs tests/BillsMinimalApi.Tests/ExpenseListTests.cs
git commit -m "List a month of spending, or search every month by store or item"
```

---

### Task 7: The month's figures and where the money went

**Files:**
- Create: `BillsMinimalApi.Contracts/ExpenseSummary.cs`
- Create: `BillsMinimalApi.Contracts/CategoryRanking.cs`
- Create: `BillsMinimalApi/Queries/ExpenseSummaryBuilder.cs`
- Modify: `BillsMinimalApi/Endpoints/ExpenseEndpoints.cs` (GET `/summary`)
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs` (`GetExpenseSummaryAsync`)
- Test: `tests/BillsMinimalApi.UnitTests/CategoryRankingTests.cs`
- Test: `tests/BillsMinimalApi.Tests/ExpenseSummaryTests.cs`

**Interfaces:**
- Consumes: `ExpenseQuery.ParseMonth`, `ExpenseQueryable.InMonth` (Task 6).
- Produces: `sealed class ExpenseSummary { DateTime Month; decimal Spent; int Count; decimal PendingTotal; int PendingCount; List<CategoryTotal> Categories }`; `sealed class CategoryTotal { SpendingCategory Category; decimal Total; int Count }`; `sealed record CategoryShare(SpendingCategory Category, decimal Total, int Count, double SharePercent)` with `string Name`; `CategoryRanking.Build(IEnumerable<CategoryTotal>?) → List<CategoryShare>`. Route `GET /restapi/expenses/summary?month=`.

- [ ] **Step 1: Write the failing unit tests**

`tests/BillsMinimalApi.UnitTests/CategoryRankingTests.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

public sealed class CategoryRankingTests
{
    private static CategoryTotal Total(SpendingCategory category, decimal total, int count = 1) =>
        new() { Category = category, Total = total, Count = count };

    [Fact]
    public void Nothing_spent_is_an_empty_ranking()
    {
        Assert.Empty(CategoryRanking.Build(null));
        Assert.Empty(CategoryRanking.Build(new List<CategoryTotal>()));
        Assert.Empty(CategoryRanking.Build(new[] { Total(SpendingCategory.Dining, 0m) }));
    }

    [Fact]
    public void Categories_rank_by_what_they_cost()
    {
        var rows = CategoryRanking.Build(new[]
        {
            Total(SpendingCategory.Dining, 40m),
            Total(SpendingCategory.Groceries, 160m),
            Total(SpendingCategory.GasTransport, 100m),
        });

        Assert.Equal(
            new[] { SpendingCategory.Groceries, SpendingCategory.GasTransport, SpendingCategory.Dining },
            rows.Select(r => r.Category));
    }

    [Fact]
    public void Each_share_is_of_the_months_total()
    {
        var rows = CategoryRanking.Build(new[]
        {
            Total(SpendingCategory.Groceries, 150m),
            Total(SpendingCategory.Dining, 50m),
        });

        Assert.Equal(75d, rows[0].SharePercent, precision: 6);
        Assert.Equal(25d, rows[1].SharePercent, precision: 6);
    }

    [Fact]
    public void A_tie_keeps_the_picker_order()
    {
        var rows = CategoryRanking.Build(new[]
        {
            Total(SpendingCategory.Other, 10m),
            Total(SpendingCategory.Dining, 10m),
            Total(SpendingCategory.Groceries, 10m),
        });

        Assert.Equal(
            new[] { SpendingCategory.Groceries, SpendingCategory.Dining, SpendingCategory.Other },
            rows.Select(r => r.Category));
    }

    [Fact]
    public void One_category_is_the_whole_month()
    {
        var row = Assert.Single(CategoryRanking.Build(new[] { Total(SpendingCategory.Travel, 412.50m, 2) }));

        Assert.Equal(100d, row.SharePercent, precision: 6);
        Assert.Equal("Travel", row.Name);
        Assert.Equal(2, row.Count);
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~CategoryRankingTests"`
Expected: build error.

- [ ] **Step 3: Write the shapes and the ranking**

`BillsMinimalApi.Contracts/ExpenseSummary.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

/// <summary>
/// The Spending page's figures for one month, plus what is still pending on
/// credit across every month.
/// <para>
/// Pending ignores the month on purpose: "how much is pending" is read as "what
/// do I still owe on my cards", and that does not reset on the first.
/// </para>
/// </summary>
public sealed class ExpenseSummary
{
    /// <summary>The first of the month these figures cover, midnight UTC.</summary>
    public DateTime Month { get; set; }

    public decimal Spent { get; set; }

    /// <summary>Purchases in the month, bill payments included.</summary>
    public int Count { get; set; }

    public decimal PendingTotal { get; set; }

    public int PendingCount { get; set; }

    /// <summary>One row per category the month touched. Unordered — rank with
    /// <see cref="CategoryRanking.Build"/>.</summary>
    public List<CategoryTotal> Categories { get; set; } = new();
}

public sealed class CategoryTotal
{
    public SpendingCategory Category { get; set; }

    public decimal Total { get; set; }

    public int Count { get; set; }
}
```

`BillsMinimalApi.Contracts/CategoryRanking.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

/// <param name="SharePercent">This category's part of the month, 0–100.</param>
public sealed record CategoryShare(
    SpendingCategory Category,
    decimal Total,
    int Count,
    double SharePercent)
{
    public string Name => Category.DisplayName();
}

/// <summary>
/// Per-category totals → a ranking, most expensive first. Here rather than in
/// the component because empty months, ties and zero totals are worth testing
/// without a renderer in the way.
/// </summary>
public static class CategoryRanking
{
    public static List<CategoryShare> Build(IEnumerable<CategoryTotal>? totals)
    {
        var spent = (totals ?? Enumerable.Empty<CategoryTotal>())
            .Where(t => t.Total > 0m)
            .ToList();

        // The denominator is the rows themselves, so the shares sum to 100
        // whatever rounding the server's own total went through.
        var sum = spent.Sum(t => t.Total);

        if (sum <= 0m)
        {
            return new List<CategoryShare>();
        }

        return spent
            .OrderByDescending(t => t.Total)
            .ThenBy(t => PickerOrder(t.Category))
            .Select(t => new CategoryShare(
                t.Category,
                t.Total,
                t.Count,
                (double)(t.Total / sum) * 100d))
            .ToList();
    }

    private static int PickerOrder(SpendingCategory category)
    {
        for (var i = 0; i < SpendingCategories.All.Count; i++)
        {
            if (SpendingCategories.All[i] == category)
            {
                return i;
            }
        }

        return int.MaxValue;
    }
}
```

- [ ] **Step 4: Run the unit tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~CategoryRankingTests"`
Expected: PASS, 5 tests.

- [ ] **Step 5: Write the failing integration tests**

In `PostgresApiFixture.cs`, add:

```csharp
    public async Task<ExpenseSummary> GetExpenseSummaryAsync(string? query = null, HttpClient? client = null)
    {
        var url = string.IsNullOrEmpty(query) ? Routes.ExpenseSummary : $"{Routes.ExpenseSummary}?{query}";
        return (await (client ?? Client).GetFromJsonAsync<ExpenseSummary>(url))!;
    }
```

`tests/BillsMinimalApi.Tests/ExpenseSummaryTests.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Tests;

public class ExpenseSummaryTests : ApiTestBase
{
    public ExpenseSummaryTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private static DateTime Day(int month, int day) => new(2026, month, day, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Spent_and_count_cover_only_the_month()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Oct", Day(10, 31), total: 99m),
            Fixture.Purchase("Nov A", Day(11, 1), total: 20m),
            Fixture.Purchase("Nov B", Day(11, 30), total: 5.50m));

        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-11");

        Assert.Equal(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), summary.Month);
        Assert.Equal(25.50m, summary.Spent);
        Assert.Equal(2, summary.Count);
    }

    [Fact]
    public async Task Categories_total_per_category()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("A", Day(11, 2), total: 30m, category: SpendingCategory.Groceries),
            Fixture.Purchase("B", Day(11, 3), total: 12m, category: SpendingCategory.Groceries),
            Fixture.Purchase("C", Day(11, 4), total: 8m, category: SpendingCategory.Dining));

        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-11");

        var groceries = Assert.Single(summary.Categories, c => c.Category == SpendingCategory.Groceries);
        var dining = Assert.Single(summary.Categories, c => c.Category == SpendingCategory.Dining);
        Assert.Equal(42m, groceries.Total);
        Assert.Equal(2, groceries.Count);
        Assert.Equal(8m, dining.Total);
        Assert.Equal(2, summary.Categories.Count);
    }

    [Fact]
    public async Task Pending_counts_every_month_not_just_this_one()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Oct card", Day(10, 12), total: 40m, paid: false),
            Fixture.Purchase("Nov card", Day(11, 12), total: 15m, paid: false),
            Fixture.Purchase("Nov cash", Day(11, 13), total: 9m, paid: true));

        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-11");

        Assert.Equal(55m, summary.PendingTotal);
        Assert.Equal(2, summary.PendingCount);
        Assert.Equal(24m, summary.Spent);
    }

    [Fact]
    public async Task An_empty_month_is_all_zeros()
    {
        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-11");

        Assert.Equal(0m, summary.Spent);
        Assert.Equal(0, summary.Count);
        Assert.Equal(0m, summary.PendingTotal);
        Assert.Empty(summary.Categories);
    }

    [Fact]
    public async Task Another_users_spending_is_not_counted()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Theirs", Day(11, 2), total: 500m, paid: false, ownerId: Fixture.OtherOwnerId));

        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-11");

        Assert.Equal(0m, summary.Spent);
        Assert.Equal(0m, summary.PendingTotal);
    }
}
```

- [ ] **Step 6: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ExpenseSummaryTests"`
Expected: FAIL — `/summary` does not route.

- [ ] **Step 7: Build the summary and route it**

`BillsMinimalApi/Queries/ExpenseSummaryBuilder.cs`:

```csharp
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Queries;

/// <summary>
/// The Spending page's figures, computed in Postgres: one GROUP BY for the
/// month's categories, from which the month's total and count are summed, and
/// one pass over everything still pending.
/// </summary>
public static class ExpenseSummaryBuilder
{
    public static async Task<ExpenseSummary> BuildAsync(
        AppDbContext db,
        DateTime month,
        CancellationToken cancellationToken)
    {
        var categories = await db.Expenses
            .AsNoTracking()
            .InMonth(month)
            .GroupBy(e => e.Category)
            .Select(g => new CategoryTotal
            {
                Category = g.Key,
                Total = g.Sum(e => e.Total),
                Count = g.Count(),
            })
            .ToListAsync(cancellationToken);

        var pending = db.Expenses.AsNoTracking().Where(e => !e.Paid);

        return new ExpenseSummary
        {
            Month = ExpenseQuery.MonthOf(month),

            // Derived from the category rows rather than queried again, so the
            // headline can never disagree with the breakdown beneath it.
            Spent = categories.Sum(c => c.Total),
            Count = categories.Sum(c => c.Count),

            PendingTotal = await pending.SumAsync(e => e.Total, cancellationToken),
            PendingCount = await pending.CountAsync(cancellationToken),
            Categories = categories,
        };
    }
}
```

In `ExpenseEndpoints.cs`, after the list route and before GET-by-id:

```csharp
        // GET THE MONTH'S FIGURES
        group.MapGet("/summary", async (
            AppDbContext db,
            CancellationToken cancellationToken,
            string? month = null) =>
        {
            var start = ExpenseQuery.ParseMonth(month, UtcDateTime.Today);
            return Results.Ok(await ExpenseSummaryBuilder.BuildAsync(db, start, cancellationToken));
        });
```

- [ ] **Step 8: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ExpenseSummaryTests"`
Expected: PASS, 5 tests.

- [ ] **Step 9: Commit**

```bash
git add BillsMinimalApi.Contracts/ExpenseSummary.cs BillsMinimalApi.Contracts/CategoryRanking.cs BillsMinimalApi/Queries/ExpenseSummaryBuilder.cs BillsMinimalApi/Endpoints/ExpenseEndpoints.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.UnitTests/CategoryRankingTests.cs tests/BillsMinimalApi.Tests/ExpenseSummaryTests.cs
git commit -m "Sum a month's spending by category, and what is still pending on credit"
```

---

### Task 8: Mark a set of expenses paid in one call

**Files:**
- Create: `BillsMinimalApi.Contracts/ExpensePaidOutcome.cs`
- Create: `BillsMinimalApi.Contracts/MarkPaidRequest.cs`
- Modify: `BillsMinimalApi/Endpoints/ExpenseEndpoints.cs` (POST `/paid`)
- Test: `tests/BillsMinimalApi.UnitTests/ExpensePaidOutcomeTests.cs`
- Test: `tests/BillsMinimalApi.Tests/ExpenseMarkPaidTests.cs`

**Interfaces:**
- Produces: `readonly record struct ExpensePaidOutcome(int Marked, int Skipped)` with `string Describe()`; `sealed class MarkPaidRequest { List<long> Ids; const int MaxIds = 1000 }`. Route `POST /restapi/expenses/paid` → `ExpensePaidOutcome`.

- [ ] **Step 1: Write the failing unit tests**

`tests/BillsMinimalApi.UnitTests/ExpensePaidOutcomeTests.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

public sealed class ExpensePaidOutcomeTests
{
    [Theory]
    [InlineData(0, 0, "Nothing to mark as paid")]
    [InlineData(1, 0, "Marked 1 expense as paid")]
    [InlineData(4, 0, "Marked 4 expenses as paid")]
    [InlineData(0, 1, "That one was already paid")]
    [InlineData(0, 3, "All 3 were already paid")]
    [InlineData(2, 1, "Marked 2 expenses as paid — 1 was already paid")]
    [InlineData(1, 2, "Marked 1 expense as paid — 2 were already paid")]
    public void Describes_what_happened(int marked, int skipped, string expected)
    {
        Assert.Equal(expected, new ExpensePaidOutcome(marked, skipped).Describe());
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~ExpensePaidOutcomeTests"`
Expected: build error.

- [ ] **Step 3: Write the shapes**

`BillsMinimalApi.Contracts/ExpensePaidOutcome.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

/// <summary>
/// What <c>POST /restapi/expenses/paid</c> did. Skipped covers ids that were
/// already paid and ids that are not yours, without saying which — a count of
/// "not found" would confirm that someone else's ids exist. From the Spending
/// page every id is yours, so the sentence can call them "already paid".
/// </summary>
public readonly record struct ExpensePaidOutcome(int Marked, int Skipped)
{
    public string Describe() => (Marked, Skipped) switch
    {
        (0, 0) => "Nothing to mark as paid",
        (_, 0) => $"Marked {Marked} {Noun(Marked)} as paid",
        (0, 1) => "That one was already paid",
        (0, _) => $"All {Skipped} were already paid",
        _ => $"Marked {Marked} {Noun(Marked)} as paid — {Skipped} {(Skipped == 1 ? "was" : "were")} already paid",
    };

    private static string Noun(int count) => count == 1 ? "expense" : "expenses";
}
```

`BillsMinimalApi.Contracts/MarkPaidRequest.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

public sealed class MarkPaidRequest
{
    /// <summary>A bound on one request's work. A whole bank import is a few
    /// hundred rows; a thousand is room to spare, not an invitation.</summary>
    public const int MaxIds = 1000;

    public List<long> Ids { get; set; } = new();
}
```

- [ ] **Step 4: Run the unit tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~ExpensePaidOutcomeTests"`
Expected: PASS, 7 tests.

- [ ] **Step 5: Write the failing integration tests**

`tests/BillsMinimalApi.Tests/ExpenseMarkPaidTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

public class ExpenseMarkPaidTests : ApiTestBase
{
    public ExpenseMarkPaidTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private async Task<ExpensePaidOutcome> MarkAsync(params long[] ids)
    {
        var response = await Client.PostAsJsonAsync(Routes.ExpensesPaid, new MarkPaidRequest { Ids = ids.ToList() });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<ExpensePaidOutcome>();
    }

    [Fact]
    public async Task Marks_the_pending_ones_and_skips_the_rest()
    {
        var a = await Fixture.CreateExpenseAsync("A", paid: false);
        var b = await Fixture.CreateExpenseAsync("B", paid: false);
        var c = await Fixture.CreateExpenseAsync("C", paid: true);

        var outcome = await MarkAsync(a.Id, b.Id, c.Id, 999_999);

        Assert.Equal(new ExpensePaidOutcome(2, 2), outcome);
        Assert.All(await Fixture.ReadExpensesAsync(), e => Assert.True(e.Paid));
    }

    [Fact]
    public async Task A_repeated_id_is_counted_once()
    {
        var a = await Fixture.CreateExpenseAsync("A", paid: false);

        Assert.Equal(new ExpensePaidOutcome(1, 0), await MarkAsync(a.Id, a.Id));
    }

    [Fact]
    public async Task Marking_bumps_the_version_so_an_open_form_cannot_overwrite_it()
    {
        var a = await Fixture.CreateExpenseAsync("A", paid: false);

        await MarkAsync(a.Id);

        a.Merchant = "Edited in a stale form";
        var response = await Client.PutAsJsonAsync($"{Routes.Expenses}/{a.Id}", a);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Another_users_ids_are_skipped_and_left_alone()
    {
        var theirs = await Fixture.CreateExpenseAsync("Theirs", paid: false, client: Fixture.OtherClient);

        Assert.Equal(new ExpensePaidOutcome(0, 1), await MarkAsync(theirs.Id));

        var stored = await Fixture.OtherClient.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{theirs.Id}");
        Assert.False(stored!.Paid);
    }

    [Fact]
    public async Task More_than_the_limit_is_400()
    {
        var ids = Enumerable.Range(1, MarkPaidRequest.MaxIds + 1).Select(i => (long)i).ToList();

        var response = await Client.PostAsJsonAsync(Routes.ExpensesPaid, new MarkPaidRequest { Ids = ids });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task An_empty_list_does_nothing()
    {
        Assert.Equal(new ExpensePaidOutcome(0, 0), await MarkAsync());
    }
}
```

- [ ] **Step 6: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ExpenseMarkPaidTests"`
Expected: FAIL — `/paid` does not route (POST to it is 404 or 405).

- [ ] **Step 7: Add the route**

In `ExpenseEndpoints.cs`, after the POST route:

```csharp
        // MARK PAID
        //
        // One call for a set, not a PUT per row: a PUT has to carry every item,
        // and "mark the whole import paid" can be hundreds of rows. Only rows
        // that are still pending are touched, and each gets its version bumped
        // so a form left open on one 409s instead of writing the old status back.
        group.MapPost("/paid", async (MarkPaidRequest request, AppDbContext db, CancellationToken cancellationToken) =>
        {
            var ids = (request.Ids ?? new List<long>()).Distinct().ToList();

            if (ids.Count > MarkPaidRequest.MaxIds)
                return Results.BadRequest($"At most {MarkPaidRequest.MaxIds} expenses at a time.");

            // The ownership filter applies here as everywhere: someone else's id
            // simply is not found, and lands in Skipped.
            var pending = await db.Expenses
                .Where(e => ids.Contains(e.Id) && !e.Paid)
                .ToListAsync(cancellationToken);

            foreach (var expense in pending)
            {
                expense.Paid = true;
                expense.Version++;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict("The data has changed since your last read.");
            }

            return Results.Ok(new ExpensePaidOutcome(pending.Count, ids.Count - pending.Count));
        });
```

- [ ] **Step 8: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ExpenseMarkPaidTests|FullyQualifiedName~ExpenseOwnershipTests"`
Expected: PASS.

- [ ] **Step 9: Commit**

```bash
git add BillsMinimalApi.Contracts/ExpensePaidOutcome.cs BillsMinimalApi.Contracts/MarkPaidRequest.cs BillsMinimalApi/Endpoints/ExpenseEndpoints.cs tests/BillsMinimalApi.UnitTests/ExpensePaidOutcomeTests.cs tests/BillsMinimalApi.Tests/ExpenseMarkPaidTests.cs
git commit -m "Mark a set of pending expenses paid in one request"
```

---

### Task 9: Give the demo account some spending

**Files:**
- Create: `BillsMinimalApi/Data/DemoPurchases.cs`
- Modify: `BillsMinimalApi/Data/DbSeeder.cs`
- Test: `tests/BillsMinimalApi.UnitTests/DemoPurchasesTests.cs`

**Interfaces:**
- Consumes: `BillSpending.ShouldHaveExpense`, `BillSpending.NewExpense` (Task 4).
- Produces: `DemoPurchases.Count` (`30`), `DemoPurchases.Generate(string ownerId, DateTime today, int seed = 20261208) → List<Expense>`.

- [ ] **Step 1: Write the failing unit tests**

`tests/BillsMinimalApi.UnitTests/DemoPurchasesTests.cs`:

```csharp
using BillsMinimalApi.Data;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The demo account's generated purchases. Fake data, but it is the first thing
/// a visitor sees on the Spending page, so it has to exercise every state the
/// page draws: items, no items, paid, pending, several categories.
/// </summary>
public sealed class DemoPurchasesTests
{
    private static readonly DateTime Today = new(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);

    private static List<Models.Expense> Generate() => DemoPurchases.Generate("demo-id", Today);

    [Fact]
    public void Makes_thirty_purchases_for_the_owner_with_no_bill()
    {
        var purchases = Generate();

        Assert.Equal(DemoPurchases.Count, purchases.Count);
        Assert.All(purchases, p =>
        {
            Assert.Equal("demo-id", p.OwnerId);
            Assert.Null(p.BillId);
            Assert.True(p.Total > 0m);
            Assert.False(string.IsNullOrWhiteSpace(p.Merchant));
            Assert.True(Enum.IsDefined(p.Category));
        });
    }

    [Fact]
    public void Every_date_is_a_utc_midnight_in_the_last_three_months()
    {
        Assert.All(Generate(), p =>
        {
            Assert.Equal(DateTimeKind.Utc, p.Date.Kind);
            Assert.Equal(TimeSpan.Zero, p.Date.TimeOfDay);
            Assert.InRange(p.Date, Today.AddDays(-89), Today);
        });
    }

    [Fact]
    public void Some_are_pending_and_some_have_items()
    {
        var purchases = Generate();

        Assert.Contains(purchases, p => !p.Paid);
        Assert.Contains(purchases, p => p.Paid);
        Assert.Contains(purchases, p => p.Items.Count > 0);
        Assert.Contains(purchases, p => p.Items.Count == 0);
        Assert.True(purchases.Select(p => p.Category).Distinct().Count() >= 5);
    }

    [Fact]
    public void Itemised_totals_include_tax_on_top_of_the_items()
    {
        Assert.All(Generate().Where(p => p.Items.Count > 0), p =>
            Assert.True(p.Total >= p.Items.Sum(i => i.Amount)));
    }

    [Fact]
    public void The_same_seed_makes_the_same_purchases()
    {
        var first = Generate().Select(p => (p.Merchant, p.Date, p.Total));
        var second = Generate().Select(p => (p.Merchant, p.Date, p.Total));

        Assert.Equal(first, second);
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~DemoPurchasesTests"`
Expected: build error.

- [ ] **Step 3: Write the generator**

`BillsMinimalApi/Data/DemoPurchases.cs`:

```csharp
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;
using Bogus;

namespace BillsMinimalApi.Data;

/// <summary>
/// Thirty made-up purchases over the last three months, for the demo account
/// only. The store names are invented on purpose — this is a demo, and nothing
/// in it should read as a real business's receipt.
/// </summary>
public static class DemoPurchases
{
    public const int Count = 30;

    private sealed record Store(string Name, SpendingCategory Category, string[] Items);

    private static readonly Store[] Stores =
    {
        new("Corner Grocery", SpendingCategory.Groceries,
            new[] { "Bananas", "Whole milk", "Sourdough", "Eggs, dozen", "Chicken thighs", "Spinach", "Cheddar", "Coffee beans" }),
        new("Green Market", SpendingCategory.Groceries,
            new[] { "Apples", "Oat milk", "Tortillas", "Black beans", "Tomatoes", "Rice" }),
        new("Taqueria Sol", SpendingCategory.Dining, new[] { "Burrito", "Chips & salsa", "Horchata" }),
        new("Bean & Leaf Cafe", SpendingCategory.Dining, new[] { "Latte", "Croissant" }),
        new("Fuel Stop", SpendingCategory.GasTransport, Array.Empty<string>()),
        new("City Rideshare", SpendingCategory.GasTransport, Array.Empty<string>()),
        new("MegaMart", SpendingCategory.Shopping, new[] { "Phone charger", "Socks", "Notebook", "Printer ink" }),
        new("Hardware Barn", SpendingCategory.Household, new[] { "Light bulbs", "Air filter", "Paint roller" }),
        new("Main St Pharmacy", SpendingCategory.Health, new[] { "Ibuprofen", "Vitamin D", "Bandages" }),
        new("Starlight Cinema", SpendingCategory.Entertainment, new[] { "Ticket", "Popcorn" }),
        new("Skyway Airlines", SpendingCategory.Travel, Array.Empty<string>()),
    };

    /// <summary>Sales tax on itemised receipts, so their totals sit above the
    /// sum of their lines the way real ones do.</summary>
    private const decimal TaxRate = 1.0825m;

    public static List<Expense> Generate(string ownerId, DateTime today, int seed = 20261208)
    {
        var random = new Randomizer(seed);
        var end = UtcDateTime.Normalize(today).Date;
        var purchases = new List<Expense>(Count);

        for (var i = 0; i < Count; i++)
        {
            var store = random.ArrayElement(Stores);

            var items = new List<ExpenseItem>();

            if (store.Items.Length > 0 && random.Bool(0.7f))
            {
                var names = random.Shuffle(store.Items)
                    .Take(random.Int(1, Math.Min(6, store.Items.Length)))
                    .ToList();

                for (var position = 0; position < names.Count; position++)
                {
                    items.Add(new ExpenseItem
                    {
                        Position = position,
                        Name = names[position],
                        Amount = Math.Round(random.Decimal(1.5m, 24m), 2),
                    });
                }
            }

            var total = items.Count > 0
                ? Math.Round(items.Sum(item => item.Amount) * TaxRate, 2)
                : Math.Round(random.Decimal(8m, 120m), 2);

            purchases.Add(new Expense
            {
                OwnerId = ownerId,
                Merchant = store.Name,
                Date = end.AddDays(-random.Int(0, 89)),
                Total = total,
                Category = store.Category,

                // Every sixth one is still on a card, so the Pending figure and
                // the Pending chip have something to show.
                Paid = i % 6 != 0,
                Items = items,
            });
        }

        return purchases;
    }
}
```

- [ ] **Step 4: Run the unit tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~DemoPurchasesTests"`
Expected: PASS, 5 tests.

- [ ] **Step 5: Seed bill expenses and purchases**

In `BillsMinimalApi/Data/DbSeeder.cs`, add `using BillsMinimalApi.Spending;`. Replace everything from the `if (await db.Bills.IgnoreQueryFilters().AnyAsync(...)) { return; }` block to the end of `SeedAsync` with:

```csharp
        // IgnoreQueryFilters, and scoped to the demo user by hand.
        //
        // Two things are going on. The ownership filter reads ICurrentUser,
        // which is null here because startup is not a request — so without
        // IgnoreQueryFilters these queries match nothing and would reseed on
        // every single boot. And once the filter is off, "are there any rows" is
        // the wrong question: one registered user's data would leave the demo
        // account empty.
        //
        // Bills and purchases are checked separately, so a database seeded before
        // the ledger existed still gets its demo purchases on the next boot.
        if (!await db.Bills.IgnoreQueryFilters().AnyAsync(b => b.OwnerId == demo.Id))
        {
            // CreateTime and Version are stamped by AppDbContext.StampAuditFields,
            // so they are deliberately absent here. Due dates are spread across
            // the last five months and the next one so the dashboard's monthly
            // chart and the table's pager both have real data to work with.
            //
            // OwnerId is not stamped: StampAuditFields takes it from the current
            // user, and there is not one. This is the call site that assignment
            // is written to leave alone.
            var bills = new Faker<Bill>()
                .RuleFor(b => b.OwnerId, _ => demo.Id)
                .RuleFor(b => b.PayeeName, f => f.Company.CompanyName())
                .RuleFor(b => b.DueDate, f => f.Date.Between(
                    DateTime.UtcNow.AddMonths(-5),
                    DateTime.UtcNow.AddMonths(1)))
                .RuleFor(b => b.PaymentDue, f => Math.Round(f.Random.Decimal(10, 500), 2))
                .RuleFor(b => b.Paid, f => f.Random.Bool());

            var fakeBills = bills.Generate(25);

            db.Bills.AddRange(fakeBills);

            // Paid bills are spending. The same rule the bill endpoints apply,
            // applied by hand because nothing here goes through an endpoint —
            // and dated the due date, as the backfill dates bills it finds
            // already paid.
            db.Expenses.AddRange(fakeBills
                .Where(BillSpending.ShouldHaveExpense)
                .Select(b => BillSpending.NewExpense(b, UtcDateTime.Normalize(b.DueDate).Date)));

            await db.SaveChangesAsync();
        }

        if (!await db.Expenses.IgnoreQueryFilters().AnyAsync(e => e.OwnerId == demo.Id && e.BillId == null))
        {
            db.Expenses.AddRange(DemoPurchases.Generate(demo.Id, UtcDateTime.Today));
            await db.SaveChangesAsync();
        }
    }
}
```

- [ ] **Step 6: Run every test**

Run: `dotnet test BillsMinimalApi/BillsMinimalApi.sln`
Expected: PASS. The integration host runs the seeder on boot, so a seeder error fails every integration test.

- [ ] **Step 7: Commit**

```bash
git add BillsMinimalApi/Data/DemoPurchases.cs BillsMinimalApi/Data/DbSeeder.cs tests/BillsMinimalApi.UnitTests/DemoPurchasesTests.cs
git commit -m "Seed the demo account with purchases, and its paid bills as spending"
```

---

### Task 10: The Blazor side of the ledger

**Files:**
- Create: `bills-frontend/BillsFrontEndBlazor/Models/Expense.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Services/ExpenseService.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Program.cs`
- Modify: `BillsMinimalApi.Contracts/BulkDeleteOutcome.cs`
- Modify: `tests/BillsMinimalApi.UnitTests/BulkDeleteOutcomeTests.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/BulkActionBar.razor`

**Interfaces:**
- Consumes: `ExpenseQuery`, `CappedList<T>`, `ExpenseSummary`, `ExpensePaidOutcome`, `MarkPaidRequest`.
- Produces:
  - Blazor `Expense { long Id; string Merchant; DateTime? Date; decimal Total; SpendingCategory Category; bool Paid = true; long? BillId; List<ExpenseItem> Items; int Version; bool IsFromBill; Expense Copy() }`, `ExpenseItem { string Name; decimal Amount }`.
  - `ExpenseService`: `GetExpensesAsync(ExpenseQuery, ct) → CappedList<Expense>`, `GetSummaryAsync(DateTime month, ct) → ExpenseSummary`, `GetExpenseAsync(long, ct) → Expense?`, `CreateAsync(Expense, ct)`, `UpdateAsync(Expense, ct)`, `DeleteAsync(long, ct)` → `ExpenseWriteResult`, `MarkPaidAsync(IReadOnlyCollection<long>, ct) → ExpensePaidResult`, `DeleteManyAsync(IReadOnlyList<long>, ct) → ExpenseBulkDeleteResult`.
  - `BulkDeleteOutcome.Describe(string? reason = null, string one = "bill", string many = "bills")`.
  - `BulkActionBar` parameters `Noun` (default `"bill"`), `NounPlural` (default `"bills"`).

- [ ] **Step 1: Write the failing unit tests for the nouns**

Append to `tests/BillsMinimalApi.UnitTests/BulkDeleteOutcomeTests.cs`, inside the class:

```csharp
    [Fact]
    public void Expenses_are_named_as_expenses()
    {
        Assert.Equal("Deleted 1 expense", new BulkDeleteOutcome(1, 0).Describe(null, "expense", "expenses"));
        Assert.Equal("Deleted 3 expenses", new BulkDeleteOutcome(3, 0).Describe(null, "expense", "expenses"));
        Assert.Equal("Could not delete that expense", new BulkDeleteOutcome(0, 1).Describe(null, "expense", "expenses"));
        Assert.Equal(
            "Could not delete any of those 2 expenses",
            new BulkDeleteOutcome(0, 2).Describe(null, "expense", "expenses"));
    }
```

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~BulkDeleteOutcomeTests"`
Expected: build error, no overload takes three arguments.

- [ ] **Step 2: Let the sentence name what was deleted**

In `BillsMinimalApi.Contracts/BulkDeleteOutcome.cs`, replace `Describe`:

```csharp
    /// <param name="reason">
    /// Why the batch was not clean — a whole sentence, appended after the
    /// headline. Null or empty appends nothing.
    /// </param>
    /// <param name="one">What one deleted row is called. The sentence is the
    /// same for bills and expenses; only the noun differs.</param>
    /// <param name="many">The plural of <paramref name="one"/>.</param>
    public string Describe(string? reason = null, string one = "bill", string many = "bills")
    {
        var headline = (Succeeded, Failed) switch
        {
            (0, 0) => "Nothing to delete",
            (_, 0) => $"Deleted {Succeeded} {(Succeeded == 1 ? one : many)}",
            (0, 1) => $"Could not delete that {one}",
            (0, _) => $"Could not delete any of those {Failed} {many}",

            // Both numbers, always — and more pointedly here than for a paid
            // batch. The deletes that landed are gone for good, so a message
            // that reported only the failure would leave you believing the
            // whole selection survived.
            _ => $"Deleted {Succeeded} of {Total} — {Failed} could not be deleted",
        };

        return string.IsNullOrEmpty(reason) ? headline : $"{headline}. {reason}";
    }
```

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~BulkDeleteOutcomeTests"`
Expected: PASS.

- [ ] **Step 3: Write the Blazor model**

`bills-frontend/BillsFrontEndBlazor/Models/Expense.cs`:

```csharp
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Models
{
    /// <summary>
    /// One expense as the Spending page holds it, and the add/edit form's model.
    /// The validation attributes are the form's; the API checks again.
    /// </summary>
    public class Expense
    {
        public long Id { get; set; }

        [Required(ErrorMessage = "Store is required.")]
        public string Merchant { get; set; } = string.Empty;

        // Nullable so [Required] can fail — see Bill.DueDate.
        [Required(ErrorMessage = "Date is required.")]
        public DateTime? Date { get; set; }

        [Range(0.01, double.MaxValue, ErrorMessage = "Total must be greater than zero.")]
        public decimal Total { get; set; }

        public SpendingCategory Category { get; set; }

        /// <summary>Paid by default: a receipt in hand is money already gone.
        /// Untick it for a charge still on a card.</summary>
        public bool Paid { get; set; } = true;

        public long? BillId { get; set; }

        public List<ExpenseItem> Items { get; set; } = new();

        public int Version { get; set; }

        /// <summary>Recorded by paying a bill, so edited through the bill.</summary>
        [JsonIgnore]
        public bool IsFromBill => BillId is not null;

        /// <summary>
        /// A deep copy for the edit form, so Cancel leaves the row on the page
        /// exactly as it was — the form binds straight to its model.
        /// </summary>
        public Expense Copy() => new()
        {
            Id = Id,
            Merchant = Merchant,
            Date = Date,
            Total = Total,
            Category = Category,
            Paid = Paid,
            BillId = BillId,
            Version = Version,
            Items = Items.Select(i => new ExpenseItem { Name = i.Name, Amount = i.Amount }).ToList(),
        };
    }

    public class ExpenseItem
    {
        public string Name { get; set; } = string.Empty;

        public decimal Amount { get; set; }
    }
}
```

- [ ] **Step 4: Write the service**

`bills-frontend/BillsFrontEndBlazor/Services/ExpenseService.cs`:

```csharp
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using BillsFrontEndBlazor.Models;
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Services
{
    /// <summary>Outcome of one expense write — see <see cref="BillWriteResult"/>
    /// for why a bool is not enough.</summary>
    public sealed record ExpenseWriteResult(bool Success, HttpStatusCode? Status)
    {
        public bool IsConflict => Status == HttpStatusCode.Conflict;

        public bool IsNotFound => Status == HttpStatusCode.NotFound;

        public string ToMessage(string action) => Status switch
        {
            HttpStatusCode.Conflict =>
                "This expense changed since you opened it — it has been reloaded.",
            HttpStatusCode.NotFound =>
                "That expense no longer exists. Reload to see the current list.",
            HttpStatusCode.BadRequest =>
                $"Could not {action} the expense: the server rejected the details.",
            HttpStatusCode.Unauthorized =>
                "Your session has expired. Reload the page to sign in again.",
            _ => $"Could not {action} the expense. Is the API running?",
        };
    }

    /// <summary>Outcome of <c>POST /paid</c>: the server's counts, or the status
    /// it failed with.</summary>
    public sealed record ExpensePaidResult(ExpensePaidOutcome? Outcome, HttpStatusCode? Status)
    {
        public bool Success => Outcome is not null;

        public string ToMessage() => Outcome?.Describe() ?? Status switch
        {
            HttpStatusCode.Unauthorized => "Your session has expired. Reload the page to sign in again.",
            HttpStatusCode.Conflict => "Another change landed first — the list has been refreshed.",
            _ => "Could not mark those as paid. Is the API running?",
        };
    }

    /// <summary>Outcome of a batch of expense deletes.</summary>
    public sealed record ExpenseBulkDeleteResult(BulkDeleteOutcome Outcome, HttpStatusCode? FirstFailure)
    {
        public bool Success => Outcome.AllSucceeded;

        public string ToMessage() => Outcome.Describe(Reason, "expense", "expenses");

        private string? Reason => Outcome.AllSucceeded
            ? null
            : FirstFailure switch
            {
                HttpStatusCode.NotFound => "They were already gone — the list has been refreshed.",
                HttpStatusCode.Conflict => "Some were recorded by bills — change those bills instead.",
                HttpStatusCode.Unauthorized => "Your session has expired. Reload the page to sign in again.",
                _ => "Is the API running?",
            };
    }

    /// <summary>
    /// The Spending page's calls to <c>/restapi/expenses</c>. Shaped like
    /// <see cref="BillService"/>: the token is attached once per instance, and
    /// write failures come back as results rather than exceptions, because an
    /// unhandled exception tears down a Blazor Server circuit.
    /// </summary>
    public class ExpenseService
    {
        private const string Route = "restapi/expenses";

        private readonly HttpClient _http;
        private readonly ApiTokenAccessor _tokens;
        private bool _tokenAttached;

        public ExpenseService(HttpClient http, ApiTokenAccessor tokens)
        {
            _http = http;
            _tokens = tokens;
        }

        private async Task AuthorizeAsync()
        {
            if (_tokenAttached)
            {
                return;
            }

            if (await _tokens.GetTokenAsync() is { Length: > 0 } token)
            {
                _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            _tokenAttached = true;
        }

        /// <summary>A month, or a search across months. Throws on a failed read,
        /// like <see cref="BillService.GetBillsAsync"/> — the page catches it and
        /// shows its "could not reach the API" state.</summary>
        public async Task<CappedList<Expense>> GetExpensesAsync(ExpenseQuery query, CancellationToken ct = default)
        {
            await AuthorizeAsync();

            return await _http.GetFromJsonAsync<CappedList<Expense>>($"{Route}?{query.ToQueryString()}", ct)
                   ?? new CappedList<Expense>();
        }

        public async Task<ExpenseSummary> GetSummaryAsync(DateTime month, CancellationToken ct = default)
        {
            await AuthorizeAsync();

            var key = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            return await _http.GetFromJsonAsync<ExpenseSummary>($"{Route}/summary?month={key}", ct)
                   ?? new ExpenseSummary();
        }

        /// <summary>One expense, or null if it is gone or the API is
        /// unreachable — used to refill a form after a 409.</summary>
        public async Task<Expense?> GetExpenseAsync(long id, CancellationToken ct = default)
        {
            await AuthorizeAsync();

            try
            {
                return await _http.GetFromJsonAsync<Expense>($"{Route}/{id}", ct);
            }
            catch (HttpRequestException)
            {
                return null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return null;
            }
        }

        public Task<ExpenseWriteResult> CreateAsync(Expense expense, CancellationToken ct = default)
            => SendAsync(() => _http.PostAsJsonAsync(Route, expense, ct), ct);

        public Task<ExpenseWriteResult> UpdateAsync(Expense expense, CancellationToken ct = default)
            => SendAsync(() => _http.PutAsJsonAsync($"{Route}/{expense.Id}", expense, ct), ct);

        public Task<ExpenseWriteResult> DeleteAsync(long id, CancellationToken ct = default)
            => SendAsync(() => _http.DeleteAsync($"{Route}/{id}", ct), ct);

        public async Task<ExpensePaidResult> MarkPaidAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        {
            await AuthorizeAsync();

            try
            {
                using var response = await _http.PostAsJsonAsync(
                    $"{Route}/paid", new MarkPaidRequest { Ids = ids.ToList() }, ct);

                if (!response.IsSuccessStatusCode)
                {
                    return new ExpensePaidResult(null, response.StatusCode);
                }

                var outcome = await response.Content.ReadFromJsonAsync<ExpensePaidOutcome>(ct);
                return new ExpensePaidResult(outcome, response.StatusCode);
            }
            catch (HttpRequestException)
            {
                return new ExpensePaidResult(null, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new ExpensePaidResult(null, null);
            }
        }

        /// <summary>One DELETE per id, sequentially — the same reasoning as
        /// <see cref="BillService.DeleteManyAsync"/>.</summary>
        public async Task<ExpenseBulkDeleteResult> DeleteManyAsync(IReadOnlyList<long> ids, CancellationToken ct = default)
        {
            var succeeded = 0;
            var failed = 0;
            HttpStatusCode? firstFailure = null;

            foreach (var id in ids)
            {
                var result = await DeleteAsync(id, ct);

                if (result.Success)
                {
                    succeeded++;
                    continue;
                }

                failed++;
                firstFailure ??= result.Status;
            }

            return new ExpenseBulkDeleteResult(new BulkDeleteOutcome(succeeded, failed), firstFailure);
        }

        private async Task<ExpenseWriteResult> SendAsync(Func<Task<HttpResponseMessage>> send, CancellationToken ct)
        {
            await AuthorizeAsync();

            try
            {
                using var response = await send();
                return new ExpenseWriteResult(response.IsSuccessStatusCode, response.StatusCode);
            }
            catch (HttpRequestException)
            {
                return new ExpenseWriteResult(false, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new ExpenseWriteResult(false, null);
            }
        }
    }
}
```

In `bills-frontend/BillsFrontEndBlazor/Program.cs`, after the `AddHttpClient<BillService>` registration:

```csharp
// The Spending page's client. Same base address and the same reason for
// AddHttpClient<T> rather than AddScoped — see the BillService registration.
builder.Services.AddHttpClient<ExpenseService>(client =>
{
    client.BaseAddress = new Uri(apiBaseUrl);
});
```

- [ ] **Step 5: Let the selection bar name expenses**

In `bills-frontend/BillsFrontEndBlazor/Shared/BulkActionBar.razor`, change the label and the Mark paid title:

```razor
    <span class="label">@Count @(Count == 1 ? Noun : NounPlural) selected</span>
```

```razor
                title="@(PayableCount == 0 ? $"Every selected {Noun} is already paid" : null)"
```

and add to `@code`:

```csharp
    /// <summary>What one selected row is called. The bar is shared by the Bills
    /// and Spending pages, and "3 bills selected" over a list of purchases
    /// would be wrong.</summary>
    [Parameter]
    public string Noun { get; set; } = "bill";

    [Parameter]
    public string NounPlural { get; set; } = "bills";
```

- [ ] **Step 6: Build**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: `Build succeeded.` with no new warnings.

- [ ] **Step 7: Commit**

```bash
git add bills-frontend/BillsFrontEndBlazor/Models/Expense.cs bills-frontend/BillsFrontEndBlazor/Services/ExpenseService.cs bills-frontend/BillsFrontEndBlazor/Program.cs bills-frontend/BillsFrontEndBlazor/Shared/BulkActionBar.razor BillsMinimalApi.Contracts/BulkDeleteOutcome.cs tests/BillsMinimalApi.UnitTests/BulkDeleteOutcomeTests.cs
git commit -m "Give the Blazor app a client for the expense routes"
```

---

### Task 11: Category and card payment on the Bills page

**Files:**
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/CategoryPicker.razor`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/CategoryPicker.razor.css`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor.css`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor` (create modal)
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor.cs` (`SaveEditAsync`)

**Interfaces:**
- Consumes: Blazor `Bill.Category`, `Bill.IsCardPayment` (Task 2); `BillEdit` (existing).
- Produces: `CategoryPicker` with parameters `SpendingCategory Value`, `string Label`, `bool Disabled`, `EventCallback<SpendingCategory> Changed`.

- [ ] **Step 1: Write the picker**

`bills-frontend/BillsFrontEndBlazor/Shared/CategoryPicker.razor`:

```razor
@* A category you change where it sits. A native <select> rather than an
   InlineEdit kind: on a phone it opens the system picker in one tap, where a
   read-then-edit cell would take two and then fight the picker for focus.

   One-way value plus @onchange, like the Bills row's checkbox: the page owns
   the write and puts the old value back if the server refuses it. *@
<select class="picker"
        aria-label="@Label"
        title="@Label"
        disabled="@Disabled"
        value="@Value"
        @onchange="OnChangeAsync">
    @foreach (var category in SpendingCategories.All)
    {
        <option value="@category">@category.DisplayName()</option>
    }
</select>

@code {
    [Parameter, EditorRequired]
    public SpendingCategory Value { get; set; }

    /// <summary>"category for Verizon", not "category".</summary>
    [Parameter, EditorRequired]
    public string Label { get; set; } = string.Empty;

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public EventCallback<SpendingCategory> Changed { get; set; }

    private Task OnChangeAsync(ChangeEventArgs e) =>
        SpendingCategories.TryParse(e.Value?.ToString(), out var category) && category != Value
            ? Changed.InvokeAsync(category)
            : Task.CompletedTask;
}
```

`bills-frontend/BillsFrontEndBlazor/Shared/CategoryPicker.razor.css`:

```css
/* Reads as text until you reach for it — the row is a line of values, not a
   form — and shows its border on hover and focus like the editable cells
   beside it. */
.picker {
    background: none;
    border: var(--border-width) solid transparent;
    border-radius: var(--radius);
    color: var(--muted);
    cursor: pointer;
    font: inherit;
    font-size: .85rem;
    max-width: 100%;
    padding: .15rem .3rem;
}

.picker:hover:not(:disabled),
.picker:focus-visible {
    border-color: var(--border);
    color: var(--text);
    outline: none;
}

.picker:disabled {
    cursor: default;
    opacity: .5;
}

/* The options render in the system's own popup; keep them legible in dark
   mode, where an inherited transparent background would be. */
.picker option {
    background: var(--surface);
    color: var(--text);
}
```

- [ ] **Step 2: Put the category on each bill row**

In `bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor`, insert between the closing `</span>` of `.payee` and the opening `<span class="due">`:

```razor
                @* A card payment has no category worth showing: paying it is
                   not spending, so the tag says why instead. *@
                <span class="category">
                    @if (bill.IsCardPayment)
                    {
                        <span class="tag">card payment</span>
                    }
                    else
                    {
                        <CategoryPicker Value="@bill.Category"
                                        Label="@($"category for {bill.PayeeName}")"
                                        Disabled="@BusyIds.Contains(bill.Id)"
                                        Changed="@(value => OnFieldEdited.InvokeAsync(
                                            new BillEdit(bill, b => b.Category = value)))" />
                    }
                </span>
```

In `bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor.css`:

Change the wide row's columns to make room (pick, payee, category, due, amount, status, actions):

```css
.rows li {
    align-items: center;
    border-top: var(--border-width) solid var(--border);
    display: grid;
    gap: 1rem;
    grid-template-columns: 1.1rem 1fr 9rem 11rem 7rem 5.5rem auto;
    padding: .5rem 0;
}
```

Add after the `.relative` rules:

```css
.category {
    min-width: 0;
}

.tag {
    border: var(--border-width) dashed var(--border);
    border-radius: 999px;
    color: var(--muted);
    font-size: .72rem;
    padding: .1rem .55rem;
    white-space: nowrap;
}
```

Inside the existing `@container (max-width: 40rem)` block, replace the `grid-template-areas` with three lines and place the cell:

```css
        grid-template-areas:
            "pick payee    payee    amount"
            "pick due      status   actions"
            "pick category category category";
```

```css
    .category {
        grid-area: category;
        margin-left: -.3rem;
    }
```

- [ ] **Step 3: Keep the category when an edit is refused**

In `bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor.cs`, in `SaveEditAsync`, add `var category = bill.Category;` beside the other three saved values, and `bill.Category = category;` beside the other three restores in the failure branch. Update the comment from "The three editable fields" to "The editable fields".

- [ ] **Step 4: Add the fields to the create modal**

In `bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor`, inside the create modal's `modal-body`, insert before the `Already paid` `form-check`:

```razor
                        <div class="mb-3">
                            <label class="form-label" for="form-category">Category</label>
                            <InputSelect id="form-category" class="form-select"
                                         @bind-Value="_formBill.Category"
                                         disabled="@_formBill.IsCardPayment">
                                @foreach (var category in SpendingCategories.All)
                                {
                                    <option value="@category">@category.DisplayName()</option>
                                }
                            </InputSelect>
                        </div>

                        @* Paying a card off is not new spending — its charges are
                           already recorded one by one. *@
                        <div class="form-check mb-2">
                            <input class="form-check-input" type="checkbox" id="form-card"
                                   @bind="_formBill.IsCardPayment" />
                            <label class="form-check-label" for="form-card">
                                Credit card payment
                                <span class="text-body-secondary small">— its charges count, this doesn't</span>
                            </label>
                        </div>
```

- [ ] **Step 5: Build**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: `Build succeeded.`

- [ ] **Step 6: Look at it on a phone and on a desktop**

Start the stack: `docker compose up --build -d` (wait until `docker compose ps` shows `api` healthy).

With the Playwright MCP tools: `browser_resize` to 390×844, `browser_navigate` to `http://localhost:5254/Account/Login`, sign in as `demo@billsapp.dev` / `Demo12345`, navigate to `/bills`, `browser_take_screenshot`. Repeat at 320×700 and 1280×800, then once more at 390×844 after switching to light mode with the Light/Dark switch (the spec asks for both themes).

Check:
- At 390 and 320 each row reads payee + amount, then due + pill + trash, then the category on its own line. Nothing overflows the card.
- At 1280 the category column sits between payee and due date and every row's numbers still line up.
- Changing a category from the picker shows "Bill updated" and survives Refresh.
- The create form's category is disabled while "Credit card payment" is ticked, and a card-payment bill shows the dashed "card payment" tag.

- [ ] **Step 7: Commit**

```bash
git add bills-frontend/BillsFrontEndBlazor/Shared/CategoryPicker.razor bills-frontend/BillsFrontEndBlazor/Shared/CategoryPicker.razor.css bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor.css bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor.cs
git commit -m "Show and change a bill's category where it sits, and mark card payments"
```

---

### Task 12: The ranking and the expense rows

**Files:**
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/CategoryBreakdown.razor`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/CategoryBreakdown.razor.css`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor.css`

**Interfaces:**
- Consumes: `CategoryRanking.Build`, `CategoryTotal` (Task 7); Blazor `Expense` (Task 10).
- Produces:
  - `CategoryBreakdown` parameters: `List<CategoryTotal> Categories`, `string MonthName`.
  - `ExpenseGroup` parameters: `string Title`, `List<Expense> Expenses`, `decimal Total`, `IReadOnlySet<long> SelectedIds`, `IReadOnlySet<long> ExpandedIds`, `IReadOnlySet<long> BusyIds`, `long? ArmedId`, `EventCallback<Expense> OnToggleSelected`, `EventCallback<Expense> OnToggleExpanded`, `EventCallback<Expense> OnPendingPill`, `EventCallback OnDisarm`, `EventCallback<Expense> OnOpen`.

These are presentational. They are seen working in Task 14, when the page that uses them exists.

- [ ] **Step 1: Write the ranking**

`bills-frontend/BillsFrontEndBlazor/Shared/CategoryBreakdown.razor`:

```razor
@using System.Globalization

@* Where a month's money went: categories by what they cost, each with its own
   share. One bar per row and no running total — unlike the payee ranking on
   Reports, nobody asks how few categories make up 80% of their groceries.

   Named CategoryBreakdown, not CategoryRanking: inside a component of that
   name, CategoryRanking.Build below would bind to the component itself rather
   than to the Contracts class that does the arithmetic. *@
<section class="ranking">

    <h2 class="title">Where it went</h2>

    @if (_rows.Count == 0)
    {
        <p class="empty">Nothing spent in @MonthName yet.</p>
    }
    else
    {
        <ol class="rows">
            @foreach (var row in _rows)
            {
                <li>
                    <span class="name">@row.Name</span>
                    <span class="total">@row.Total.ToString("C")</span>
                    <span class="bar" role="img" aria-label="@($"{row.SharePercent:0}% of the month")">
                        <span class="own" style="width: @Grow(row.SharePercent)%"></span>
                    </span>
                    <span class="share">@row.SharePercent.ToString("0")%</span>
                </li>
            }
        </ol>
    }

</section>

@code {
    [Parameter, EditorRequired]
    public List<CategoryTotal> Categories { get; set; } = new();

    /// <summary>"November 2026", for the empty sentence.</summary>
    [Parameter, EditorRequired]
    public string MonthName { get; set; } = string.Empty;

    private List<CategoryShare> _rows = new();

    protected override void OnParametersSet() => _rows = CategoryRanking.Build(Categories);

    // Invariant: this lands in a style attribute, and "12,5%" is CSS the
    // browser drops without a word.
    private static string Grow(double percent) =>
        percent.ToString("0.####", CultureInfo.InvariantCulture);
}
```

`bills-frontend/BillsFrontEndBlazor/Shared/CategoryBreakdown.razor.css`:

```css
/* Phone first: name and amount on one line, the bar and its percentage under
   them. A container so the rows can go to one line when the card is wide. */
.ranking {
    background: var(--surface);
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius-lg);
    container-type: inline-size;
    padding: 1rem 1.1rem;
}

.title {
    color: var(--text);
    font-size: .95rem;
    font-weight: 600;
    margin: 0;
}

.empty {
    color: var(--muted);
    font-size: .85rem;
    margin: .5rem 0 0;
}

.rows {
    display: flex;
    flex-direction: column;
    gap: .7rem;
    list-style: none;
    margin: .8rem 0 0;
    padding: 0;
}

.rows li {
    align-items: center;
    column-gap: .75rem;
    display: grid;
    grid-template-areas:
        "name total"
        "bar  share";
    grid-template-columns: minmax(0, 1fr) auto;
    row-gap: .3rem;
}

.name {
    color: var(--text);
    font-size: .9rem;
    grid-area: name;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
}

.total {
    color: var(--text);
    font-variant-numeric: tabular-nums;
    grid-area: total;
    text-align: right;
}

.bar {
    background: var(--sunken);
    border-radius: 4px;
    display: block;
    grid-area: bar;
    height: 8px;
    overflow: hidden;
    position: relative;
}

/* The accent as a solid bar, as on the Reports ranking: a bar is a mark, not a
   flood fill of a surface. */
.own {
    background: var(--accent);
    bottom: 0;
    left: 0;
    position: absolute;
    top: 0;
}

.share {
    color: var(--muted);
    font-size: .78rem;
    font-variant-numeric: tabular-nums;
    grid-area: share;
    min-width: 2.6rem;
    text-align: right;
}

/* Room for one line per category: name, bar, amount, share. */
@container (min-width: 30rem) {
    .rows li {
        grid-template-areas: "name bar total share";
        grid-template-columns: 8.5rem minmax(0, 1fr) 6.5rem 2.6rem;
    }
}
```

- [ ] **Step 2: Write the expense rows**

`bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor`:

```razor
@using BillsFrontEndBlazor.Models

@* One month of expenses. Phone first: the store and the total on the first
   line, the date, category and status under them, the items below that when
   opened.

   The store is the row's button. Its ::after stretches over the whole row, so
   tapping anywhere on a purchase opens it — and the checkbox, the items toggle
   and the pill sit above that layer, so tapping one of them does only that. *@
<section class="group">

    <header>
        <h2 class="title">@Title</h2>
        <span class="count">@Expenses.Count @(Expenses.Count == 1 ? "purchase" : "purchases")</span>
        <span class="sum">@Total.ToString("C")</span>
    </header>

    <ul class="rows">
        @foreach (var expense in Expenses)
        {
            var expanded = ExpandedIds.Contains(expense.Id);
            var busy = BusyIds.Contains(expense.Id);

            <li @key="expense.Id" class="@(SelectedIds.Contains(expense.Id) ? "selected" : null)">

                @* A label, so the whole 44px column toggles the box rather than
                   the 20px square inside it. Bill-made rows have nothing to
                   select: they are paid, and edited through their bill. *@
                @if (expense.IsFromBill)
                {
                    <span class="pick" aria-hidden="true"></span>
                }
                else
                {
                    <label class="pick">
                        <input type="checkbox"
                               aria-label="Select @expense.Merchant"
                               checked="@SelectedIds.Contains(expense.Id)"
                               @onchange="@(() => OnToggleSelected.InvokeAsync(expense))" />
                    </label>
                }

                @if (expense.IsFromBill)
                {
                    <span class="merchant">@expense.Merchant</span>
                }
                else
                {
                    <button type="button"
                            class="merchant open"
                            title="Edit @expense.Merchant"
                            @onclick="@(() => OnOpen.InvokeAsync(expense))">
                        @expense.Merchant
                    </button>
                }

                <span class="total">@expense.Total.ToString("C")</span>

                <span class="meta">
                    <span>@DateText(expense)</span>
                    <span aria-hidden="true">·</span>
                    <span>@expense.Category.DisplayName()</span>

                    @if (expense.IsFromBill)
                    {
                        <span class="tag">from bill</span>
                    }

                    @if (expense.Items.Count > 0)
                    {
                        <button type="button"
                                class="items-toggle"
                                aria-expanded="@(expanded ? "true" : "false")"
                                @onclick="@(() => OnToggleExpanded.InvokeAsync(expense))">
                            @expense.Items.Count @(expense.Items.Count == 1 ? "item" : "items")
                            <Icon Name="@(expanded ? "caret-up" : "caret-down")" Size="12" />
                        </button>
                    }
                </span>

                @* Paid is a label: moving an expense back to pending is rare and
                   belongs in its form. Pending is a button that asks first —
                   the same two-step as the bill pill, for the same reason. *@
                @if (expense.Paid)
                {
                    <span class="status is-paid">Paid</span>
                }
                else
                {
                    <button type="button"
                            class="status is-pending @(ArmedId == expense.Id ? "is-armed" : null)"
                            title="@(ArmedId == expense.Id ? "Tap again to mark as paid" : "Mark as paid")"
                            disabled="@busy"
                            @onclick="@(() => OnPendingPill.InvokeAsync(expense))"
                            @onblur="@(() => OnDisarm.InvokeAsync())">
                        @if (busy)
                        {
                            <span class="spinner-border spinner-border-sm" role="status"></span>
                        }
                        else if (ArmedId == expense.Id)
                        {
                            <span>Paid?</span>
                        }
                        else
                        {
                            <span>Pending</span>
                        }
                    </button>
                }

                @if (expanded)
                {
                    <ul class="items">
                        @foreach (var item in expense.Items)
                        {
                            <li>
                                <span class="item-name">@item.Name</span>
                                <span class="item-amount">@item.Amount.ToString("C")</span>
                            </li>
                        }
                    </ul>
                }

            </li>
        }
    </ul>

</section>

@code {
    [Parameter, EditorRequired]
    public string Title { get; set; } = string.Empty;

    [Parameter, EditorRequired]
    public List<Expense> Expenses { get; set; } = new();

    [Parameter, EditorRequired]
    public decimal Total { get; set; }

    [Parameter]
    public IReadOnlySet<long> SelectedIds { get; set; } = new HashSet<long>();

    [Parameter]
    public IReadOnlySet<long> ExpandedIds { get; set; } = new HashSet<long>();

    [Parameter]
    public IReadOnlySet<long> BusyIds { get; set; } = new HashSet<long>();

    /// <summary>The one pending pill asking "Paid?", page-wide.</summary>
    [Parameter]
    public long? ArmedId { get; set; }

    [Parameter]
    public EventCallback<Expense> OnToggleSelected { get; set; }

    [Parameter]
    public EventCallback<Expense> OnToggleExpanded { get; set; }

    /// <summary>Every tap on a Pending pill. The page decides whether it arms
    /// the pill or commits.</summary>
    [Parameter]
    public EventCallback<Expense> OnPendingPill { get; set; }

    [Parameter]
    public EventCallback OnDisarm { get; set; }

    [Parameter]
    public EventCallback<Expense> OnOpen { get; set; }

    /// <summary>"Nov 3": the group already says which month and year.</summary>
    private static string DateText(Expense expense) =>
        expense.Date?.ToString("MMM d") ?? "—";
}
```

`bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor.css`:

```css
/* Phone first. The card is the container, so the wide layout below answers to
   the card's width rather than the window's — see BillGroup for why. */
.group {
    background: var(--surface);
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius-lg);
    container-type: inline-size;
    padding: .9rem .9rem .4rem;
}

header {
    align-items: baseline;
    display: flex;
    gap: .6rem;
}

.title {
    color: var(--text);
    font-size: .95rem;
    font-weight: 600;
    margin: 0;
}

.count {
    color: var(--muted);
    font-size: .82rem;
}

.sum {
    color: var(--text);
    font-variant-numeric: tabular-nums;
    margin-left: auto;
}

.rows {
    list-style: none;
    margin: .5rem 0 0;
    padding: 0;
}

/* Child combinators throughout: an expanded row holds a list of its own, and
   none of these rules are meant for it. */
.rows > li {
    align-items: center;
    border-top: var(--border-width) solid var(--border);
    column-gap: .5rem;
    display: grid;
    grid-template-areas:
        "pick merchant total"
        "pick meta     status";
    grid-template-columns: 2.75rem minmax(0, 1fr) auto;
    padding: .55rem 0;
    position: relative;
    row-gap: .25rem;
}

.rows > li:first-child {
    border-top: 0;
}

.rows > li.selected {
    background: var(--sunken);
    box-shadow: -.9rem 0 0 var(--sunken), .9rem 0 0 var(--sunken);
}

/* 44px wide and the full height of the row: the tap target is the column, not
   the box. Above the row's stretched button. */
.pick {
    align-items: flex-start;
    align-self: stretch;
    cursor: pointer;
    display: flex;
    grid-area: pick;
    justify-content: center;
    padding-top: .2rem;
    position: relative;
    z-index: 1;
}

.pick input {
    accent-color: var(--accent);
    cursor: pointer;
    height: 1.2rem;
    margin: 0;
    width: 1.2rem;
}

.merchant {
    color: var(--text);
    font-weight: 500;
    grid-area: merchant;
    min-width: 0;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
}

/* The store as a button that reads as text. */
.open {
    background: none;
    border: 0;
    cursor: pointer;
    font: inherit;
    font-weight: 500;
    padding: 0;
    text-align: left;
}

/* The stretched layer: the whole row opens the expense. */
.open::after {
    content: "";
    inset: 0;
    position: absolute;
}

.open:focus-visible {
    outline: none;
}

.open:focus-visible::after {
    border-radius: var(--radius);
    outline: 2px solid var(--accent);
}

.total {
    color: var(--text);
    font-variant-numeric: tabular-nums;
    grid-area: total;
    text-align: right;
}

.meta {
    align-items: center;
    color: var(--muted);
    display: flex;
    flex-wrap: wrap;
    font-size: .8rem;
    gap: .35rem;
    grid-area: meta;
    min-width: 0;
}

.tag {
    border: var(--border-width) dashed var(--border);
    border-radius: 999px;
    font-size: .72rem;
    padding: 0 .5rem;
}

/* Small to look at, 44px to hit: the ::before pads the target out without
   moving anything. Above the stretched button. */
.items-toggle,
.status {
    position: relative;
    z-index: 1;
}

.items-toggle::before,
button.status::before {
    content: "";
    inset: -.7rem -.35rem;
    position: absolute;
}

.items-toggle {
    align-items: center;
    background: none;
    border: 0;
    color: var(--accent-text);
    cursor: pointer;
    display: inline-flex;
    font: inherit;
    gap: .2rem;
    padding: 0;
}

.status {
    background: none;
    border: var(--border-width) solid var(--border);
    border-radius: 999px;
    font-size: .75rem;
    grid-area: status;
    justify-self: end;
    padding: .15rem .65rem;
    white-space: nowrap;
}

/* Outline only, never a flood fill — the palette's accent rule. */
.status.is-paid { border-color: var(--ok); color: var(--ok); }
.status.is-pending { border-color: var(--late); color: var(--late); cursor: pointer; }

.status.is-armed {
    background: var(--sunken);
    border-color: var(--accent);
    color: var(--accent-text);
    font-weight: 500;
}

.status:disabled {
    cursor: default;
    opacity: .5;
}

/* The receipt, under the row, in the store and total's columns. */
.items {
    border-left: var(--border-width) solid var(--border);
    display: flex;
    flex-direction: column;
    gap: .2rem;
    grid-column: 2 / -1;
    list-style: none;
    margin: .35rem 0 .2rem;
    padding: 0 0 0 .7rem;
}

.items li {
    color: var(--muted);
    display: flex;
    font-size: .82rem;
    gap: .75rem;
    justify-content: space-between;
}

.item-amount {
    font-variant-numeric: tabular-nums;
}

/* Wide enough for one line: pick, store, date and category, status, total. */
@container (min-width: 40rem) {
    .group {
        padding: 1rem 1.25rem .5rem;
    }

    .rows > li {
        column-gap: 1rem;
        grid-template-areas: "pick merchant meta status total";
        grid-template-columns: 2.75rem minmax(0, 1fr) minmax(0, 16rem) 5.5rem 7rem;
    }

    .rows > li.selected {
        box-shadow: -1.25rem 0 0 var(--sunken), 1.25rem 0 0 var(--sunken);
    }

    .pick {
        align-items: center;
        padding-top: 0;
    }

    .status {
        justify-self: stretch;
        text-align: center;
    }
}
```

- [ ] **Step 3: Build**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: `Build succeeded.`

- [ ] **Step 4: Commit**

```bash
git add bills-frontend/BillsFrontEndBlazor/Shared/CategoryBreakdown.razor bills-frontend/BillsFrontEndBlazor/Shared/CategoryBreakdown.razor.css bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor.css
git commit -m "Draw a month of expenses and where its money went, phone first"
```

---

### Task 13: The add and edit form

**Files:**
- Create: `BillsMinimalApi.Contracts/ItemsHint.cs`
- Test: `tests/BillsMinimalApi.UnitTests/ItemsHintTests.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor.css`

**Interfaces:**
- Consumes: Blazor `Expense`, `ExpenseItem` (Task 10).
- Produces: `ItemsHint.Describe(decimal total, IEnumerable<decimal>? itemAmounts) → string?`; `ExpenseForm` parameters `Expense Model`, `bool IsNew`, `bool Saving`, `EventCallback OnSave`, `EventCallback OnCancel`, `EventCallback OnDelete`.

- [ ] **Step 1: Write the failing unit tests**

`tests/BillsMinimalApi.UnitTests/ItemsHintTests.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The line under a receipt's items when they do not add up to its total. A
/// hint, never an error: tax and discounts make a gap normal.
/// </summary>
public sealed class ItemsHintTests
{
    [Fact]
    public void No_items_means_no_hint()
    {
        Assert.Null(ItemsHint.Describe(12m, null));
        Assert.Null(ItemsHint.Describe(12m, Array.Empty<decimal>()));
    }

    [Fact]
    public void Items_that_add_up_need_no_hint()
    {
        Assert.Null(ItemsHint.Describe(10m, new[] { 4m, 6m }));
    }

    [Fact]
    public void Items_under_the_total_say_how_far_short()
    {
        Assert.Equal(
            "Items add up to $41.20 — $1.97 short of the total",
            ItemsHint.Describe(43.17m, new[] { 40m, 1.20m }));
    }

    [Fact]
    public void Items_over_the_total_say_how_far_over()
    {
        Assert.Equal(
            "Items add up to $12.00 — $2.00 over the total",
            ItemsHint.Describe(10m, new[] { 12m }));
    }

    [Fact]
    public void A_coupon_line_counts_against_the_sum()
    {
        Assert.Null(ItemsHint.Describe(9m, new[] { 10m, -1m }));
    }

    [Fact]
    public void Large_sums_are_grouped()
    {
        Assert.Equal(
            "Items add up to $1,200.00 — $34.50 short of the total",
            ItemsHint.Describe(1234.50m, new[] { 1200m }));
    }
}
```

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~ItemsHintTests"`
Expected: build error.

- [ ] **Step 2: Write the hint**

`BillsMinimalApi.Contracts/ItemsHint.cs`:

```csharp
using System.Globalization;

namespace BillsMinimalApi.Contracts;

/// <summary>
/// What the form says when a receipt's items do not add up to its total.
/// </summary>
public static class ItemsHint
{
    /// <returns>Null when there are no items or they add up exactly.</returns>
    public static string? Describe(decimal total, IEnumerable<decimal>? itemAmounts)
    {
        var amounts = itemAmounts?.ToList() ?? new List<decimal>();

        if (amounts.Count == 0)
        {
            return null;
        }

        var sum = amounts.Sum();
        var gap = total - sum;

        if (gap == 0m)
        {
            return null;
        }

        // Invariant with a literal "$": this project has no culture of its own,
        // and "¤" is what the invariant culture's currency format would print.
        return string.Format(
            CultureInfo.InvariantCulture,
            "Items add up to ${0:N2} — ${1:N2} {2} the total",
            sum,
            Math.Abs(gap),
            gap > 0m ? "short of" : "over");
    }
}
```

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~ItemsHintTests"`
Expected: PASS, 6 tests.

- [ ] **Step 3: Write the form**

`bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor`:

```razor
@using BillsFrontEndBlazor.Models

@* Add or edit one expense. Full screen on a phone (modal-fullscreen-sm-down),
   the usual centred dialog when there is room. modal-dialog-scrollable makes
   the body the part that scrolls, so Save stays pinned at the bottom however
   long the receipt is.

   Conditional rendering with Bootstrap's classes, no bootstrap.bundle.js — the
   same pattern as every other dialog in this app. *@
<div class="modal fade show d-block" tabindex="-1" role="dialog" style="background-color: var(--scrim);">
    <div class="modal-dialog modal-dialog-centered modal-dialog-scrollable modal-fullscreen-sm-down">
        <div class="modal-content">

            <EditForm Model="Model" OnValidSubmit="SubmitAsync">
                <DataAnnotationsValidator />

                <div class="modal-header">
                    <h5 class="modal-title">@(IsNew ? "New expense" : "Edit expense")</h5>
                    <button type="button" class="btn-close" aria-label="Close" @onclick="OnCancel"></button>
                </div>

                <div class="modal-body">

                    <div class="mb-3">
                        <label class="form-label" for="expense-merchant">Store</label>
                        <InputText id="expense-merchant" class="form-control" autocomplete="off"
                                   @bind-Value="Model.Merchant" />
                        <ValidationMessage For="@(() => Model.Merchant)" class="text-danger small" />
                    </div>

                    <div class="row g-2 mb-3">
                        <div class="col-6">
                            <label class="form-label" for="expense-date">Date</label>
                            <InputDate id="expense-date" class="form-control" @bind-Value="Model.Date" />
                            <ValidationMessage For="@(() => Model.Date)" class="text-danger small" />
                        </div>

                        <div class="col-6">
                            <label class="form-label" for="expense-total">Total</label>
                            <div class="input-group">
                                <span class="input-group-text">$</span>
                                @* inputmode brings up the number pad with a decimal
                                   point on a phone; type=number alone gives some
                                   keyboards no point at all. *@
                                <input id="expense-total" class="form-control" type="number"
                                       inputmode="decimal" step="0.01" min="0.01"
                                       @bind="Model.Total" />
                            </div>
                            <ValidationMessage For="@(() => Model.Total)" class="text-danger small" />
                        </div>
                    </div>

                    <div class="mb-3">
                        <label class="form-label" for="expense-category">Category</label>
                        <InputSelect id="expense-category" class="form-select" @bind-Value="Model.Category">
                            @foreach (var category in SpendingCategories.All)
                            {
                                <option value="@category">@category.DisplayName()</option>
                            }
                        </InputSelect>
                    </div>

                    <div class="form-check mb-3">
                        <InputCheckbox id="expense-paid" class="form-check-input" @bind-Value="Model.Paid" />
                        <label class="form-check-label" for="expense-paid">
                            Paid
                            <span class="text-body-secondary small">— untick if it is still on a credit card</span>
                        </label>
                    </div>

                    <fieldset class="items">
                        <legend>Items <span class="optional">optional</span></legend>

                        @for (var i = 0; i < Model.Items.Count; i++)
                        {
                            var item = Model.Items[i];
                            var number = i + 1;

                            <div class="item" @key="item">
                                <input class="form-control name" placeholder="Item"
                                       aria-label="Item @number name" @bind="item.Name" />
                                <input class="form-control amount" type="number" inputmode="decimal"
                                       step="0.01" placeholder="0.00"
                                       aria-label="Item @number price" @bind="item.Amount" />
                                <button type="button" class="remove" aria-label="Remove item @number"
                                        @onclick="@(() => RemoveItem(item))">
                                    <Icon Name="x" Size="16" />
                                </button>
                            </div>
                        }

                        <button type="button" class="add-item" @onclick="AddItem">
                            <Icon Name="plus" Size="14" Class="me-1" /> Add item
                        </button>

                        @if (ItemsHint.Describe(Model.Total, Model.Items.Select(i => i.Amount)) is { } hint)
                        {
                            <p class="hint">@hint</p>
                        }

                        @if (_itemsError is not null)
                        {
                            <p class="text-danger small mb-0">@_itemsError</p>
                        }
                    </fieldset>

                </div>

                <div class="modal-footer">
                    @if (_confirmingDelete)
                    {
                        <span class="confirm">Delete this expense?</span>
                        <button type="button" class="btn btn-secondary" @onclick="() => _confirmingDelete = false">
                            Keep it
                        </button>
                        <button type="button" class="btn btn-danger" disabled="@Saving" @onclick="OnDelete">
                            Delete
                        </button>
                    }
                    else
                    {
                        @if (!IsNew)
                        {
                            <button type="button" class="btn btn-outline-danger me-auto" disabled="@Saving"
                                    @onclick="() => _confirmingDelete = true">
                                Delete
                            </button>
                        }

                        <button type="button" class="btn btn-secondary" disabled="@Saving" @onclick="OnCancel">
                            Cancel
                        </button>
                        <button type="submit" class="btn btn-primary" disabled="@Saving">
                            @if (Saving)
                            {
                                <span class="spinner-border spinner-border-sm me-1" role="status"></span>
                            }
                            Save
                        </button>
                    }
                </div>

            </EditForm>

        </div>
    </div>
</div>

@code {
    /// <summary>The expense being edited — a copy, so Cancel changes
    /// nothing.</summary>
    [Parameter, EditorRequired]
    public Expense Model { get; set; } = new();

    [Parameter]
    public bool IsNew { get; set; }

    [Parameter]
    public bool Saving { get; set; }

    [Parameter]
    public EventCallback OnSave { get; set; }

    [Parameter]
    public EventCallback OnCancel { get; set; }

    [Parameter]
    public EventCallback OnDelete { get; set; }

    private bool _confirmingDelete;

    private string? _itemsError;

    private void AddItem() => Model.Items.Add(new ExpenseItem());

    // A void method rather than an inline Items.Remove: Remove returns bool, and
    // a bool-returning lambda leaves @onclick's delegate overloads ambiguous.
    private void RemoveItem(ExpenseItem item) => Model.Items.Remove(item);

    /// <summary>
    /// DataAnnotationsValidator checks the top-level fields only, so the items
    /// are checked here. A row left empty after "Add item" is dropped; a row
    /// with a price and no name is a mistake worth stopping for.
    /// </summary>
    private Task SubmitAsync()
    {
        Model.Items.RemoveAll(i => string.IsNullOrWhiteSpace(i.Name) && i.Amount == 0m);

        if (Model.Items.Any(i => string.IsNullOrWhiteSpace(i.Name)))
        {
            _itemsError = "Every item with a price needs a name.";
            return Task.CompletedTask;
        }

        _itemsError = null;
        return OnSave.InvokeAsync();
    }
}
```

`bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor.css`:

```css
/* EditForm renders the <form> itself, between .modal-content and the header,
   body and footer — which breaks the flex column modal-dialog-scrollable relies
   on to make the body the part that scrolls. The form takes that role instead.
   ::deep because the <form> element is EditForm's markup, not this file's. */
.modal-content ::deep form {
    display: flex;
    flex: 1 1 auto;
    flex-direction: column;
    min-height: 0;
    overflow: hidden;
}

.items {
    border: 0;
    margin: 0;
    padding: 0;
}

.items legend {
    color: var(--text);
    font-size: 1rem;
    margin-bottom: .5rem;
}

.optional {
    color: var(--faint);
    font-size: .8rem;
}

/* Name takes the slack; the price is narrow and right-aligned; the remove
   button is a 44px square. */
.item {
    align-items: center;
    display: grid;
    gap: .4rem;
    grid-template-columns: minmax(0, 1fr) 6.5rem 2.75rem;
    margin-bottom: .4rem;
}

.amount {
    text-align: right;
}

.remove {
    align-items: center;
    background: none;
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius);
    color: var(--muted);
    cursor: pointer;
    display: inline-flex;
    height: 2.75rem;
    justify-content: center;
    width: 2.75rem;
}

.remove:hover {
    border-color: var(--late);
    color: var(--late);
}

.add-item {
    align-items: center;
    background: none;
    border: var(--border-width) dashed var(--border);
    border-radius: var(--radius);
    color: var(--accent-text);
    cursor: pointer;
    display: inline-flex;
    justify-content: center;
    min-height: 2.75rem;
    width: 100%;
}

.hint {
    color: var(--muted);
    font-size: .82rem;
    margin: .6rem 0 0;
}

.confirm {
    color: var(--text);
    margin-right: auto;
}

/* Footer buttons at thumb size on a phone. */
.modal-footer .btn {
    min-height: 2.75rem;
}
```

- [ ] **Step 4: Build**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: `Build succeeded.`

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi.Contracts/ItemsHint.cs tests/BillsMinimalApi.UnitTests/ItemsHintTests.cs bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor.css
git commit -m "Add and edit an expense in a form that fills a phone screen"
```

---

### Task 14: The Spending page

**Files:**
- Create: `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor`
- Create: `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/NavMenu.razor`

**Interfaces:**
- Consumes: `ExpenseService` (Task 10), `CategoryBreakdown`, `ExpenseGroup` (Task 12), `ExpenseForm` (Task 13), `BulkActionBar` with `Noun`/`NounPlural` (Task 10), `ExpenseQuery` (Task 6).
- Produces: route `/spending`.

- [ ] **Step 1: Add the sidebar entry**

In `bills-frontend/BillsFrontEndBlazor/Shared/NavMenu.razor`, between the Bills and Reports links:

```razor
        <NavLink class="nav-link" href="spending" title="Spending" @onclick="HandleNavigate">
            <i class="ph ph-shopping-cart"></i>
            <span class="nav-label">Spending</span>
        </NavLink>
```

- [ ] **Step 2: Write the page's code**

`bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs`:

```csharp
using System.Globalization;
using BillsFrontEndBlazor.Models;
using BillsFrontEndBlazor.Services;
using BillsMinimalApi.Contracts;
using Microsoft.AspNetCore.Components;

namespace BillsFrontEndBlazor.Pages
{
    /// <summary>
    /// Everything spent, a month at a time — or, while the search box has text,
    /// every month at once. Built for a phone first.
    /// </summary>
    public partial class Spending : IDisposable
    {
        /// <summary>The same pause the Bills page's search waits for.</summary>
        private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(300);

        [Inject]
        public ExpenseService Expenses { get; set; } = default!;

        [Inject]
        public ToastService Toasts { get; set; } = default!;

        /// <summary>UTC, as the API reckons it — see Bills.razor.cs's _today.</summary>
        private DateTime _today = DateTime.UtcNow.Date;

        /// <summary>The first of the month on screen, midnight UTC.</summary>
        private DateTime _month = ExpenseQuery.MonthOf(DateTime.UtcNow);

        private string _searchText = string.Empty;
        private bool _pendingOnly;
        private SpendingCategory? _category;

        private CappedList<Expense> _list = new();
        private ExpenseSummary _summary = new();
        private bool _isLoading = true;
        private bool _loadFailed;

        /// <summary>Which load is current — see Bills.razor.cs.</summary>
        private int _loadGeneration;

        private CancellationTokenSource? _searchCts;

        private readonly HashSet<long> _selectedIds = new();
        private readonly HashSet<long> _expandedIds = new();
        private readonly HashSet<long> _busyIds = new();
        private long? _armedPaidId;
        private bool _isBulkWriting;
        private bool _isConfirmingBulkDelete;

        /// <summary>The expense in the form, or null when the form is shut.</summary>
        private Expense? _form;
        private bool _formIsNew;
        private bool _isSaving;

        private sealed record ExpenseSection(DateTime Month, string Title, List<Expense> Expenses, decimal Total);

        private bool IsSearching => !string.IsNullOrWhiteSpace(_searchText);

        private bool IsCurrentMonth => _month >= ExpenseQuery.MonthOf(_today);

        private string MonthTitle => _month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

        private bool HasRows => _list.Items.Count > 0;

        /// <summary>One section in month mode; one per month in search mode.</summary>
        private IEnumerable<ExpenseSection> Sections => _list.Items
            .GroupBy(e => ExpenseQuery.MonthOf(e.Date ?? _today))
            .OrderByDescending(g => g.Key)
            .Select(g => new ExpenseSection(
                g.Key,
                g.Key.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
                g.ToList(),
                g.Sum(e => e.Total)));

        private IEnumerable<Expense> SelectedExpenses => _list.Items.Where(e => _selectedIds.Contains(e.Id));

        private int SelectedCount => _selectedIds.Count;

        private decimal SelectedTotal => SelectedExpenses.Sum(e => e.Total);

        private int PayableCount => SelectedExpenses.Count(e => !e.Paid);

        private string EmptyText =>
            IsSearching ? $"Nothing matches “{_searchText.Trim()}”."
            : _pendingOnly || _category is not null ? $"Nothing in {MonthTitle} matches the filter."
            : $"Nothing recorded for {MonthTitle} yet. Add an expense to get started.";

        protected override Task OnInitializedAsync() => LoadAsync();

        public void Dispose()
        {
            _searchCts?.Cancel();
            _searchCts?.Dispose();
        }

        private ExpenseQuery BuildQuery() =>
            new(_month, IsSearching ? _searchText.Trim() : null, _category, _pendingOnly);

        private async Task LoadAsync()
        {
            var generation = ++_loadGeneration;

            _isLoading = true;
            _loadFailed = false;
            _today = DateTime.UtcNow.Date;

            // The rows under an armed pill are about to be replaced.
            _armedPaidId = null;

            StateHasChanged();

            try
            {
                var list = Expenses.GetExpensesAsync(BuildQuery());
                var summary = Expenses.GetSummaryAsync(_month);

                await Task.WhenAll(list, summary);

                if (generation != _loadGeneration)
                {
                    return;
                }

                _list = list.Result;
                _summary = summary.Result;

                // The bar's count and total would be lies if the set held rows
                // the page is no longer showing.
                _selectedIds.IntersectWith(_list.Items.Where(e => !e.IsFromBill).Select(e => e.Id));
                _expandedIds.IntersectWith(_list.Items.Select(e => e.Id));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (generation != _loadGeneration)
                {
                    return;
                }

                _list = new CappedList<Expense>();
                _summary = new ExpenseSummary();
                _selectedIds.Clear();
                _loadFailed = true;
                Toasts.ShowError("Could not load spending. Is the API running?");
            }
            finally
            {
                if (generation == _loadGeneration)
                {
                    _isLoading = false;
                    StateHasChanged();
                }
            }
        }

        // -- Month, search and filters -------------------------------------------

        private Task ShowPreviousMonthAsync()
        {
            _month = _month.AddMonths(-1);
            return LoadAsync();
        }

        private Task ShowNextMonthAsync()
        {
            if (IsCurrentMonth)
            {
                return Task.CompletedTask;
            }

            _month = _month.AddMonths(1);
            return LoadAsync();
        }

        private Task SetPendingOnlyAsync(bool pendingOnly)
        {
            if (_pendingOnly == pendingOnly)
            {
                return Task.CompletedTask;
            }

            _pendingOnly = pendingOnly;
            return LoadAsync();
        }

        private Task OnCategoryChangedAsync(ChangeEventArgs e)
        {
            _category = SpendingCategories.TryParse(e.Value?.ToString(), out var category) ? category : null;
            return LoadAsync();
        }

        private async Task OnSearchInputAsync(ChangeEventArgs e)
        {
            _searchText = e.Value?.ToString() ?? string.Empty;

            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;

            try
            {
                await Task.Delay(SearchDebounce, token);
            }
            catch (TaskCanceledException)
            {
                return;
            }

            await LoadAsync();
        }

        private Task ClearSearchAsync()
        {
            _searchCts?.Cancel();
            _searchText = string.Empty;
            return LoadAsync();
        }

        // -- Rows -------------------------------------------------------------------

        private void ToggleExpanded(Expense expense)
        {
            if (!_expandedIds.Remove(expense.Id))
            {
                _expandedIds.Add(expense.Id);
            }
        }

        private void ToggleSelected(Expense expense)
        {
            if (expense.IsFromBill)
            {
                return;
            }

            if (!_selectedIds.Remove(expense.Id))
            {
                _selectedIds.Add(expense.Id);
            }
        }

        private void ClearSelection() => _selectedIds.Clear();

        /// <summary>The first tap arms the pill ("Paid?"), the second commits —
        /// the bill pill's two-step.</summary>
        private Task OnPendingPillAsync(Expense expense)
        {
            if (_armedPaidId != expense.Id)
            {
                _armedPaidId = expense.Id;
                return Task.CompletedTask;
            }

            _armedPaidId = null;
            return MarkOnePaidAsync(expense);
        }

        private void DisarmPaid() => _armedPaidId = null;

        private async Task MarkOnePaidAsync(Expense expense)
        {
            if (!_busyIds.Add(expense.Id))
            {
                return;
            }

            try
            {
                var result = await Expenses.MarkPaidAsync(new[] { expense.Id });

                if (result.Success)
                {
                    Toasts.ShowSuccess("Marked as paid");
                }
                else
                {
                    Toasts.ShowError(result.ToMessage());
                }
            }
            finally
            {
                _busyIds.Remove(expense.Id);
            }

            await LoadAsync();
        }

        private async Task MarkSelectedPaidAsync()
        {
            if (_isBulkWriting)
            {
                return;
            }

            var ids = SelectedExpenses.Where(e => !e.Paid).Select(e => e.Id).ToList();

            if (ids.Count == 0)
            {
                return;
            }

            _isBulkWriting = true;

            try
            {
                var result = await Expenses.MarkPaidAsync(ids);

                if (result.Success)
                {
                    Toasts.ShowSuccess(result.ToMessage());
                    _selectedIds.Clear();
                }
                else
                {
                    Toasts.ShowError(result.ToMessage());
                }
            }
            finally
            {
                _isBulkWriting = false;
            }

            await LoadAsync();
        }

        private void OpenBulkDelete() => _isConfirmingBulkDelete = true;

        private void CloseBulkDelete() => _isConfirmingBulkDelete = false;

        private async Task DeleteSelectedAsync()
        {
            if (_isBulkWriting)
            {
                return;
            }

            var ids = _selectedIds.ToList();
            _isBulkWriting = true;

            try
            {
                var result = await Expenses.DeleteManyAsync(ids);

                if (result.Success)
                {
                    Toasts.ShowSuccess(result.ToMessage());
                }
                else
                {
                    Toasts.ShowError(result.ToMessage());
                }

                _selectedIds.Clear();
                _isConfirmingBulkDelete = false;
            }
            finally
            {
                _isBulkWriting = false;
            }

            await LoadAsync();
        }

        // -- Form ---------------------------------------------------------------------

        private void OpenNew()
        {
            // _today is midnight UTC, which the API's Normalize hands straight
            // back — DateTime.Today would be local midnight and could land on
            // yesterday. See Bills.razor.cs's OpenCreateModal.
            _form = new Expense { Date = _today, Paid = true };
            _formIsNew = true;
        }

        private void OpenEdit(Expense expense)
        {
            if (expense.IsFromBill)
            {
                return;
            }

            _form = expense.Copy();
            _formIsNew = false;
        }

        private void CloseForm()
        {
            _form = null;
            _isSaving = false;
        }

        private async Task SaveFormAsync()
        {
            if (_form is not { } form || _isSaving)
            {
                return;
            }

            _isSaving = true;

            try
            {
                var result = _formIsNew
                    ? await Expenses.CreateAsync(form)
                    : await Expenses.UpdateAsync(form);

                if (result.Success)
                {
                    Toasts.ShowSuccess(_formIsNew ? $"Added {form.Merchant}" : "Expense updated");
                    CloseForm();
                    await LoadAsync();
                    return;
                }

                Toasts.ShowError(result.ToMessage(_formIsNew ? "add" : "save"));

                // Someone else changed it: show what it is now, so the next save
                // is made against the current version rather than failing again.
                if (result.IsConflict && !_formIsNew && await Expenses.GetExpenseAsync(form.Id) is { } fresh)
                {
                    _form = fresh;
                }

                if (result.IsNotFound)
                {
                    CloseForm();
                    await LoadAsync();
                }
            }
            finally
            {
                _isSaving = false;
            }
        }

        private async Task DeleteFormExpenseAsync()
        {
            if (_form is not { } form || _isSaving)
            {
                return;
            }

            _isSaving = true;

            try
            {
                var result = await Expenses.DeleteAsync(form.Id);

                // Already gone is the state the click asked for.
                if (result.Success || result.IsNotFound)
                {
                    Toasts.ShowSuccess($"Deleted {form.Merchant}");
                    CloseForm();
                    await LoadAsync();
                    return;
                }

                Toasts.ShowError(result.ToMessage("delete"));
            }
            finally
            {
                _isSaving = false;
            }
        }
    }
}
```

- [ ] **Step 3: Write the page's markup**

`bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor`:

```razor
@page "/spending"
@attribute [Authorize]

<PageTitle>Spending</PageTitle>

<div class="spending">

    <header class="page-head">
        <div>
            <h1>Spending</h1>
            <p class="lede">Everything you have spent, a month at a time.</p>
        </div>

        <div class="head-actions">
            <button type="button" class="ghost" @onclick="LoadAsync" disabled="@_isLoading">
                <Icon Name="arrows-clockwise" Size="16" Class="me-1" />
                Refresh
            </button>

            <ThemeSwitcher />
        </div>
    </header>

    @if (_loadFailed)
    {
        <div class="alert alert-danger d-flex align-items-center gap-3" role="alert">
            <Icon Name="warning-octagon" Size="22" />
            <div class="flex-grow-1">Could not reach the API.</div>
            <button class="btn btn-sm btn-outline-danger" @onclick="LoadAsync">
                <Icon Name="arrows-clockwise" Size="16" Class="me-1" /> Retry
            </button>
        </div>
    }

    <button type="button" class="add" @onclick="OpenNew">
        <Icon Name="plus" Size="16" Class="me-1" />
        Add expense
    </button>

    <div class="search">
        <Icon Name="magnifying-glass" Size="16" Class="search-icon" />
        @* One-way plus @oninput, debounced — see the Bills page's search. *@
        <input type="search"
               placeholder="Search stores and items…"
               aria-label="Search stores and items"
               value="@_searchText"
               @oninput="OnSearchInputAsync" />
        <button type="button" class="ghost" @onclick="ClearSearchAsync" disabled="@(!IsSearching)">
            Clear
        </button>
    </div>

    @* Month, figures and ranking all describe one month, and search results span
       every month — so while searching, all three step aside. *@
    @if (!IsSearching)
    {
        <nav class="month" aria-label="Month">
            <button type="button" class="step" aria-label="Previous month" @onclick="ShowPreviousMonthAsync">
                <Icon Name="caret-left" Size="18" />
            </button>
            <span class="month-name">@MonthTitle</span>
            <button type="button" class="step" aria-label="Next month"
                    disabled="@IsCurrentMonth" @onclick="ShowNextMonthAsync">
                <Icon Name="caret-right" Size="18" />
            </button>
        </nav>

        <div class="overview">
            <div class="figures">
                <article class="figure">
                    <span class="label">Spent</span>
                    <span class="value">@_summary.Spent.ToString("C")</span>
                    <span class="note">@_summary.Count @(_summary.Count == 1 ? "purchase" : "purchases")</span>
                </article>

                @* Every month, on purpose — what is still owed on cards does not
                   reset on the first. The label says so. *@
                <article class="figure">
                    <span class="label">Pending · all months</span>
                    <span class="value @(_summary.PendingTotal > 0 ? "late" : null)">
                        @_summary.PendingTotal.ToString("C")
                    </span>
                    <span class="note">@_summary.PendingCount on credit</span>
                </article>
            </div>

            <CategoryBreakdown Categories="@_summary.Categories" MonthName="@MonthTitle" />
        </div>
    }

    <div class="controls">
        <div class="chips" role="group" aria-label="Filter by status">
            <button type="button" class="chip @(!_pendingOnly ? "active" : null)"
                    @onclick="() => SetPendingOnlyAsync(false)">
                All
            </button>
            <button type="button" class="chip @(_pendingOnly ? "active" : null)"
                    @onclick="() => SetPendingOnlyAsync(true)">
                Pending
                @if (_summary.PendingCount > 0)
                {
                    <span class="chip-badge">@_summary.PendingCount</span>
                }
            </button>
        </div>

        <select class="category-filter" aria-label="Filter by category"
                value="@(_category?.ToString() ?? string.Empty)"
                @onchange="OnCategoryChangedAsync">
            <option value="">All categories</option>
            @foreach (var category in SpendingCategories.All)
            {
                <option value="@category">@category.DisplayName()</option>
            }
        </select>
    </div>

    @if (SelectedCount > 0)
    {
        <BulkActionBar Count="@SelectedCount"
                       Total="@SelectedTotal"
                       PayableCount="@PayableCount"
                       Busy="@_isBulkWriting"
                       Noun="expense"
                       NounPlural="expenses"
                       OnMarkPaid="@MarkSelectedPaidAsync"
                       OnDelete="@OpenBulkDelete"
                       OnClear="@ClearSelection" />
    }

    @if (_isLoading && !HasRows)
    {
        <p class="state">Loading spending…</p>
    }
    else if (!HasRows)
    {
        <p class="state">@EmptyText</p>
    }
    else
    {
        <div class="groups @(_isLoading ? "is-refreshing" : null)">
            @* Not `section`: `@section` is a reserved Razor directive — see the
               same loop on the Bills page. *@
            @foreach (var group in Sections)
            {
                <ExpenseGroup @key="group.Month"
                              Title="@group.Title"
                              Expenses="@group.Expenses"
                              Total="@group.Total"
                              SelectedIds="@_selectedIds"
                              ExpandedIds="@_expandedIds"
                              BusyIds="@_busyIds"
                              ArmedId="@_armedPaidId"
                              OnToggleSelected="@ToggleSelected"
                              OnToggleExpanded="@ToggleExpanded"
                              OnPendingPill="@OnPendingPillAsync"
                              OnDisarm="@DisarmPaid"
                              OnOpen="@OpenEdit" />
            }
        </div>

        @if (_list.IsCapped)
        {
            <p class="capped">Showing the newest @_list.Items.Count of @_list.TotalCount.</p>
        }
    }

</div>

@if (_form is { } form)
{
    <ExpenseForm Model="@form"
                 IsNew="@_formIsNew"
                 Saving="@_isSaving"
                 OnSave="@SaveFormAsync"
                 OnCancel="@CloseForm"
                 OnDelete="@DeleteFormExpenseAsync" />
}

@* The Bills page's bulk-delete dialog, about expenses. Guarded on the count as
   well, for the reason given there. *@
@if (_isConfirmingBulkDelete && SelectedCount > 0)
{
    <div class="modal fade show d-block" tabindex="-1" role="dialog" style="background-color: var(--scrim);">
        <div class="modal-dialog modal-dialog-centered">
            <div class="modal-content">

                <div class="modal-header bg-danger text-white">
                    <h5 class="modal-title">
                        <i class="ph ph-warning me-2"></i>
                        Delete @SelectedCount @(SelectedCount == 1 ? "expense" : "expenses")
                    </h5>
                    <button type="button" class="btn-close" aria-label="Close" @onclick="CloseBulkDelete"></button>
                </div>

                <div class="modal-body">
                    <p>
                        Are you sure you want to delete
                        <strong>@SelectedCount @(SelectedCount == 1 ? "expense" : "expenses")</strong>
                        totalling <strong>@SelectedTotal.ToString("C")</strong>?
                    </p>
                    <p class="text-danger fw-bold">This action cannot be undone.</p>
                </div>

                <div class="modal-footer">
                    <button class="btn btn-secondary" @onclick="CloseBulkDelete" disabled="@_isBulkWriting">
                        Cancel
                    </button>
                    <button class="btn btn-danger" @onclick="DeleteSelectedAsync" disabled="@_isBulkWriting">
                        @if (_isBulkWriting)
                        {
                            <span class="spinner-border spinner-border-sm me-1" role="status"></span>
                        }
                        Delete @SelectedCount @(SelectedCount == 1 ? "expense" : "expenses")
                    </button>
                </div>

            </div>
        </div>
    </div>
}
```

- [ ] **Step 4: Write the page's styles, phone first**

`bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css`:

```css
/* Phone first: everything below is the 390px layout. The container query at
   the end adds the wide one. The modals are outside this element, so
   containing it does not pin them to this column — see Bills.razor.css. */
.spending {
    container-type: inline-size;
    display: flex;
    flex-direction: column;
    gap: .9rem;
    margin: 0 auto;
    max-width: 1200px;
    padding: 1rem;
}

/* A container cannot query itself, so the page gutter answers to the window. */
@media (min-width: 641px) {
    .spending {
        padding: 1.5rem;
    }
}

.page-head {
    display: flex;
    flex-direction: column;
    gap: .75rem;
}

.page-head h1 {
    color: var(--text);
    font-size: 1.4rem;
    font-weight: 600;
    margin: 0;
}

.lede {
    color: var(--faint);
    font-size: .82rem;
    margin: .1rem 0 0;
}

.head-actions {
    align-items: center;
    display: flex;
    flex-wrap: wrap;
    gap: .5rem;
}

.ghost {
    align-items: center;
    background: none;
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius);
    color: var(--muted);
    cursor: pointer;
    display: inline-flex;
    min-height: 2.75rem;
    padding: .4rem .8rem;
}

.ghost:hover:not(:disabled) { color: var(--text); }

.ghost:disabled {
    cursor: default;
    opacity: .5;
}

/* The page's main verb, full width under the thumb. Outline, not a flood fill. */
.add {
    align-items: center;
    background: none;
    border: var(--border-width) solid var(--accent);
    border-radius: var(--radius);
    color: var(--accent-text);
    cursor: pointer;
    display: inline-flex;
    font-weight: 500;
    justify-content: center;
    min-height: 2.75rem;
    padding: .5rem 1rem;
    width: 100%;
}

.search {
    align-items: center;
    display: flex;
    gap: .5rem;
    position: relative;
}

.search input {
    background: var(--sunken);
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius);
    color: var(--text);
    flex: 1;
    font: inherit;
    min-height: 2.75rem;
    min-width: 0;
    padding: .4rem .7rem .4rem 2rem;
}

.search input:focus-visible {
    border-color: var(--accent);
    outline: none;
}

::deep .search-icon {
    color: var(--faint);
    left: .6rem;
    pointer-events: none;
    position: absolute;
}

.month {
    align-items: center;
    display: flex;
    justify-content: space-between;
}

.step {
    align-items: center;
    background: none;
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius);
    color: var(--muted);
    cursor: pointer;
    display: inline-flex;
    height: 2.75rem;
    justify-content: center;
    width: 2.75rem;
}

.step:hover:not(:disabled) { color: var(--text); }

.step:disabled {
    cursor: default;
    opacity: .35;
}

.month-name {
    color: var(--text);
    font-size: 1.05rem;
    font-weight: 600;
}

.overview {
    display: flex;
    flex-direction: column;
    gap: .9rem;
}

/* Two figures, two across — the reason there are two. */
.figures {
    display: grid;
    gap: .75rem;
    grid-template-columns: repeat(2, minmax(0, 1fr));
}

.figure {
    background: var(--surface);
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius-lg);
    display: flex;
    flex-direction: column;
    gap: .2rem;
    min-width: 0;
    padding: .9rem 1rem;
}

.figure .label {
    color: var(--muted);
    font-size: .68rem;
    letter-spacing: .07em;
    text-transform: uppercase;
}

.figure .value {
    color: var(--text);
    font-size: 1.3rem;
    font-variant-numeric: tabular-nums;
    font-weight: 600;
    overflow-wrap: anywhere;
}

.figure .value.late { color: var(--late); }

.figure .note {
    color: var(--faint);
    font-size: .78rem;
}

.controls {
    align-items: center;
    display: flex;
    flex-wrap: wrap;
    gap: .5rem;
}

.chips {
    display: flex;
    gap: .35rem;
}

.chip {
    background: none;
    border: var(--border-width) solid var(--border);
    border-radius: 999px;
    color: var(--muted);
    cursor: pointer;
    font-size: .85rem;
    min-height: 2.75rem;
    padding: .25rem 1rem;
}

.chip.active {
    border-color: var(--accent);
    color: var(--accent-text);
}

.chip-badge {
    color: var(--late);
    margin-left: .3rem;
}

.category-filter {
    background: var(--sunken);
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius);
    color: var(--text);
    flex: 1;
    font: inherit;
    min-height: 2.75rem;
    min-width: 9rem;
    padding: .4rem .7rem;
}

.state,
.capped {
    color: var(--muted);
    margin: 0;
    padding: 1rem 0;
}

.groups {
    display: flex;
    flex-direction: column;
    gap: .9rem;
    transition: opacity .15s ease;
}

.groups.is-refreshing {
    opacity: .55;
}

/* The wide layout. */
@container (min-width: 48rem) {
    .page-head {
        align-items: flex-start;
        flex-direction: row;
        justify-content: space-between;
    }

    .add {
        align-self: flex-start;
        width: auto;
    }

    .search input {
        flex: 0 1 24rem;
    }

    .month {
        gap: 1rem;
        justify-content: flex-start;
    }

    /* Figures stacked on the left, the ranking beside them. */
    .overview {
        align-items: start;
        display: grid;
        grid-template-columns: minmax(0, 1fr) minmax(0, 1.5fr);
    }

    .figures {
        grid-template-columns: 1fr;
    }

    .figure .value {
        font-size: 1.6rem;
    }

    .category-filter {
        flex: 0 1 14rem;
    }
}
```

- [ ] **Step 5: Build**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: `Build succeeded.`

- [ ] **Step 6: See it on a phone first, then wider**

`docker compose up --build -d`, wait for `api` to be healthy. With the Playwright MCP tools, `browser_resize` to **390×844**, sign in as `demo@billsapp.dev` / `Demo12345`, open the menu and tap **Spending**. Take a screenshot at each check.

At 390px, check:
1. The order down the page: the head, Add expense (full width), search, month switcher, then two figures side by side, then Where it went, then chips with the category select, then the month's rows.
2. Rows have two lines: store and total, then date · category · items toggle and the pill. Nothing truncates the total or the pill.
3. Tapping "N items" expands the lines under the row and does **not** open the form. Tapping the store or the empty part of the row opens the form.
4. A Pending pill shows "Paid?" on the first tap. The second tap marks it paid with a toast, and the Pending figure drops.
5. Ticking two rows raises the bar reading "2 expenses selected". **Mark paid** works. **Delete** asks first, then deletes.
6. **Add expense** opens a full-screen form. The Total and item price fields bring up the number pad (check `inputmode="decimal"` is on them in the DOM). Add two items that do not match the total and see the hint. Save stays visible at the bottom while the items list scrolls. Save shows "Added …" and the row appears.
7. Edit a row, change its store, Save: "Expense updated". Edit again, Delete, confirm: the row goes.
8. Rows from paid bills show "from bill", have no checkbox, and do nothing when tapped.
9. Type "ink" in search: the month switcher, figures and ranking disappear and results group by month. Clear brings them back.
10. ‹ goes back a month. › is disabled on the current month.

Then at **320×700**, repeat checks 1, 2 and 6: nothing overflows horizontally (`document.documentElement.scrollWidth <= 320` through `browser_evaluate`). Then at **1280×800**: each row is one line, the figures stack on the left with the ranking beside them, and the form is a centred dialog. Then switch to light mode with the Light/Dark switch and repeat checks 1, 2 and 6 at 390px (the spec asks for both themes), with the form open in one of the screenshots.

Save the 390px screenshot of the month view as `docs/screenshots/spending-phone.png` and the 1280px one as `docs/screenshots/spending.png`.

- [ ] **Step 7: Commit**

```bash
git add bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css bills-frontend/BillsFrontEndBlazor/Shared/NavMenu.razor docs/screenshots/spending-phone.png docs/screenshots/spending.png
git commit -m "Add the Spending page: a month of purchases, where it went, and what is still on credit"
```

---

### Task 15: Docs and the last full check

**Files:**
- Modify: `README.md`
- Modify: `BillsMinimalApi/README.md`
- Modify: `bills-frontend/BillsFrontEndBlazor/README.md`

- [ ] **Step 1: Run every test and count them**

Run: `dotnet test BillsMinimalApi/BillsMinimalApi.sln`
Expected: PASS. Note the totals per project from the output — the README quotes them.

- [ ] **Step 2: Update the root README**

In `README.md`:
- In the opening paragraph, mention the spending ledger: purchases with optional items, fixed categories, paid bills counted as spending, credit card charges as pending.
- In "The UI", change "three pages" to "four pages" and add a row to the page table between Bills and Reports:

  `| Spending | /spending | Everything spent, a month at a time: what it came to, what is still pending on credit, where it went by category, and every purchase with its items — searchable by store or item across every month |`

- Add a `### Spending` section after `### Bills`, with `<img src="docs/screenshots/spending-phone.png" width="300" alt="The Spending page on a phone: the month's total and what is pending, categories ranked by cost, and the month's purchases">` and a short description covering: phone-first; a paid bill records an expense and a card-payment bill does not; pending means still on a card and still counts; the Pending figure covers every month; search reaches item names. Follow it with `![The Spending page on a desktop](docs/screenshots/spending.png)`.
- In "Tests", replace the counts with the ones from Step 1, and add to the integration list: the expense routes, the bill-to-spending rules and the backfill. Add to the unit list: categories, the bill-to-spending decision, month windows, category ranking, and the demo purchases.
- Mention the demo account's purchases where the README describes the seeded data.

- [ ] **Step 3: Update the API README**

In `BillsMinimalApi/README.md`, add an "Expenses" section beside the bills endpoints that lists the routes in the spec's API table, each with a one-line description: `GET /restapi/expenses`, `GET /restapi/expenses/summary`, `GET/PUT/DELETE /restapi/expenses/{id}`, `POST /restapi/expenses`, `POST /restapi/expenses/paid`. Then document:
- the bill → expense rule and the 409 on bill-made expenses;
- the two migrations, and that `AddBillCategory` sets existing bills to `Other` while `AddExpenses` backfills paid bills dated at their due date;
- that categories are stored by name.

- [ ] **Step 4: Update the frontend README**

In `bills-frontend/BillsFrontEndBlazor/README.md`, add the Spending page to its page list. Add a short "Phone first" note: the Spending page's base CSS is the 390px layout and widens with `min-width` container queries, the opposite of the older pages. Add `CategoryPicker`, `CategoryBreakdown`, `ExpenseGroup` and `ExpenseForm` to any component list it keeps.

- [ ] **Step 5: Commit**

```bash
git add README.md BillsMinimalApi/README.md bills-frontend/BillsFrontEndBlazor/README.md
git commit -m "Describe the spending ledger in the READMEs"
```

- [ ] **Step 6: Hand back**

Use superpowers:finishing-a-development-branch to decide with the user how `spending-ledger` gets merged.
