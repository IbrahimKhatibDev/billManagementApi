# Bank CSV Import Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bring a month of spending in from a Canadian bank's CSV export. You pick an account and a
file, check a preview, and tap Import. New purchases are added. A charge you already recorded is
joined to its bank row, not added twice. A row that pays an unpaid bill marks the bill paid. Pay,
transfers and card payments are left out.

**Architecture:**
- **Shared vocabulary.** `BillsMinimalApi.Contracts` holds the import's enums, the layout, the DTOs,
  the messages and the preview's tick rules, because the API and the Blazor app both use them.
- **Pure reading and sorting.** `BillsMinimalApi/Importing/` reads the file, recognises its columns
  and sorts its rows. It is plain code with no database, unit tested from
  `tests/BillsMinimalApi.UnitTests`.
- **Data.** Two new tables, `BankAccounts` and `BankRows`. A refund is an expense with a negative
  total.
- **Routes.**
  - `/restapi/bank-accounts` manages the accounts.
  - `POST /restapi/imports/read` reads a file and stores nothing.
  - `POST /restapi/imports` saves one import in a single transaction, under the per-user advisory
    lock that catch-up takes.
- **Blazor.**
  - An **Import** button on the Spending page opens an `ImportSheet` with three steps: From and
    File, "Is this right?", then Preview.
  - Refunds show as −$ with a *refund* tag.

**Tech Stack:**
- .NET 10 Minimal API, EF Core 10 with Npgsql, PostgreSQL 16;
- Blazor Server;
- xUnit, with Testcontainers for the integration tests.

**Spec:** `docs/superpowers/specs/2026-12-10-bank-csv-import-design.md`. Read it for the *why*; this
plan is the *how*. Where the two differ, this plan wins; each difference is listed under "Notes on
the spec" at the end.

## Global Constraints

**Code rules**
- `BillsMinimalApi.Contracts` stays dependency-free:
  - only plain types and arithmetic: no EF, no ASP.NET, no serializer attributes;
  - it formats with `CultureInfo.InvariantCulture`;
  - dates are UTC midnight (`DateTimeKind.Utc`).
- Inside the import, **money out is positive and money in is negative**, the way an expense total is
  signed. A purchase of $84.12 is `84.12`; a refund or deposit of $42.99 is `-42.99`.
- Limits (`ImportLimits`, Task 2):
  - a file of at most 1,048,576 bytes holding at most 5,000 table rows;
  - an account name of 1–60 characters after trimming;
  - a description cut at 500 characters;
  - a store name of 1–255 characters.
- Enums are stored as their names (`HasConversion<string>()`), as categories and repeat units are.
  On the wire they are numbers, as every enum in this app is.
- Fingerprint: SHA-256, as lowercase hex, of
  `{date:yyyy-MM-dd}|{amount:0.00}|{description upper-cased, whitespace runs as one space}|{occurrence}`,
  formatted with the invariant culture. `occurrence` is 1 for the first row in the file with that
  date, amount and description, 2 for the second, and so on.
- Windows: a bill matches a row whose date is within **7 days** of the bill's due date either way,
  inclusive. An expense matches a row when the expense is dated from **4 days before** the row's
  date to **1 day after** it, inclusive.
- A refusal whose cause is a stale version reuses `BillMessages.Changed` for accounts, and
  `ImportMessages.Changed` for imports.
- New code reads "today" with `UtcDateTime.TodayFrom(TimeProvider)`.

**Wording**
- `ImportMessages` (Task 2) are used verbatim:
  - `TooLarge` = "That file is too large. Export a shorter date range."
  - `NoTable` = "Couldn't find dates and amounts in this file. Is it your bank's CSV export?"
  - `Changed` = "Something changed while you were checking. Read the file again."
  - `NameTaken` = "You already have an account with that name."
  - `BadName` = "Give the account a name of 1 to 60 characters."
  - `BadKind` = "Choose Chequing or Credit card."
  - `BadRows` = "Some rows can't be imported as sent. Read the file again."
- The expense total's message is "The total can't be zero."
- The preview's reasons, verbatim:
  - `refund`;
  - `joined to {Merchant}`, `joined to {Merchant} · becomes pending`, and
    `joined to {Merchant} · bill becomes charged to a card`;
  - `pays {Payee} (due {MMM d})`, plus ` · charged to a card` from a card file unless the bill is a
    credit card payment;
  - `card payment`, `money in`, `transfer` and `cash withdrawal`.
- The toast after Import is "Imported {added} · joined {joined} · {n} bill(s) paid". A part that is
  0 is left out. One bill reads "1 bill paid". When every part is 0 it reads
  "Nothing new to import".
- The delete question is "Delete {Name}? The expenses it imported stay." with the buttons **Keep**
  and **Delete**.

**Look and privacy**
- Keep the existing visual design: the existing modal markup, colour tokens, `.tag`, `.add` and
  Phosphor icons. A restyle is out of scope.
- Design at 390px first, then check 320px and desktop.
- **Logs:** counts and durations only. No log line holds a description, store name, payee, amount or
  file name.
- **Bank files:** sample files are made up. Real bank files are never committed, pasted into chat
  or screenshotted.
- **The model:** no test calls it. Never read, print, set or export `ANTHROPIC_API_KEY`.

**Commits**
- Messages are one plain sentence saying what changed and why, with no `feat:` prefix.
- Name the paths twice: `git add <paths>`, then `git commit -m "<message>" -- <the same paths>`.
- Never `git add -A`, never `git commit -a`, never a bare `git commit -m`.
- Never stage `docs/mobile-layout-follow-up.md` (the owner's staged deletion) or `overview.png`
  (untracked). After every commit, `git status --short` shows exactly these two lines:
  - `D  docs/mobile-layout-follow-up.md`
  - `?? overview.png`
- Branch: `bank-csv-import`.

**Commands and baseline**
- Run from the repo root:
  - `dotnet test tests/BillsMinimalApi.UnitTests`
  - `dotnet test tests/BillsMinimalApi.Tests` (Docker must be running)
  - `dotnet build bills-frontend/BillsFrontEndBlazor` (0 warnings)
- Counts at the start: 567 unit tests and 340 integration tests, all passing.

## File map

| File | Task | Responsibility |
|---|---|---|
| `BillsMinimalApi/Dtos/NonZeroAttribute.cs` (new), `Dtos/ExpenseDto.cs` | 1 | A total may be negative, never zero |
| `bills-frontend/BillsFrontEndBlazor/Models/Expense.cs`, `Models/Money.cs` (new) | 1 | `Amount` and `IsRefund` for the form; "−$" formatting |
| `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor`, `Shared/ExpenseGroup.razor` | 1 | The Refund tick; the −$ total and *refund* tag |
| `BillsMinimalApi.Contracts/BankImport.cs` (new) | 2 | Enums, display names, reasons |
| `BillsMinimalApi.Contracts/ImportMessages.cs` (new) | 2 | Messages and limits |
| `BillsMinimalApi.Contracts/ImportLayout.cs` (new) | 2 | The layout an account learns; roles |
| `BillsMinimalApi.Contracts/ImportDtos.cs` (new) | 2 | Account, reading, request and outcome types |
| `BillsMinimalApi.Contracts/ImportPreviewRow.cs` (new) | 2 | The preview's tick rules |
| `BillsMinimalApi/Importing/CsvTable.cs` (new) | 3 | Bytes to a table: encoding, separator, quoting, lines above |
| `BillsMinimalApi/Importing/ImportValues.cs` (new) | 3 | Money and dates |
| `BillsMinimalApi/Importing/ImportText.cs` (new) | 3 | Words, store names, keys, fingerprints |
| `BillsMinimalApi/Importing/LayoutGuess.cs` (new) | 4 | Recognising the columns |
| `BillsMinimalApi/Importing/BankRowReader.cs` (new) | 4 | A table and a layout to rows |
| `BillsMinimalApi/Importing/ImportSorting.cs` (new) | 5 | The sorting rules and learning |
| `BillsMinimalApi/Models/BankAccount.cs`, `Models/BankRow.cs` (new) | 6 | Entities |
| `BillsMinimalApi/Data/AppDbContext.cs`, `Migrations/*AddBankImport*` | 6 | Model and migration |
| `BillsMinimalApi/Endpoints/BankAccountEndpoints.cs` (new), `Program.cs` | 6, 7 | Account routes; mapping |
| `BillsMinimalApi/Repeating/CatchUpFilter.cs` | 7 | Catch-up callable from a POST |
| `BillsMinimalApi/Importing/ImportReads.cs` (new) | 7 | Loading what to sort against |
| `BillsMinimalApi/Endpoints/ImportEndpoints.cs` (new) | 7, 8 | The read route (7), the import route (8) |
| `BillsMinimalApi/Importing/BankImporter.cs` (new) | 8 | The import transaction |
| `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`, `BankFiles.cs` (new), `CapturedLogs.cs` | 6, 7, 8 | Reset, helpers, log capture |
| `bills-frontend/BillsFrontEndBlazor/Services/ImportService.cs` (new), `Services/BillService.cs`, `Program.cs` | 9 | API calls |
| `bills-frontend/BillsFrontEndBlazor/Shared/ImportSheet.razor` (+ `.css`) (new) | 9 | The sheet |
| `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor` (+ `.cs`, `.css`) | 9 | The Import button |
| READMEs, spec addendum, screenshot | 10 | Docs and the live check |

---

### Task 1: Refunds — an expense total may be negative

**Files:**
- Create: `BillsMinimalApi/Dtos/NonZeroAttribute.cs`
- Modify: `BillsMinimalApi/Dtos/ExpenseDto.cs`
- Modify: `tests/BillsMinimalApi.Tests/ExpenseValidationTests.cs`
- Create: `tests/BillsMinimalApi.Tests/RefundTests.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Models/Money.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Models/Expense.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor`

**Interfaces:**
- Consumes: nothing new.
- Produces:
  - `NonZeroAttribute` (API, namespace `BillsMinimalApi.Dtos`), with `const string Message = "The total can't be zero."`.
  - Blazor `Expense.Amount` (the total without its sign) and `Expense.IsRefund`, both `[JsonIgnore]`.
  - Blazor `static class Money` (namespace `BillsFrontEndBlazor.Models`): `string Format(decimal amount)`, which gives
    "$42.99", or "−$42.99" with U+2212 for a negative amount. Task 9 uses it.

- [ ] **Step 1: Write the failing tests**

In `tests/BillsMinimalApi.Tests/ExpenseValidationTests.cs`, replace the theory
`A_total_that_is_not_positive_is_refused` (the one with `[InlineData(0)]` and `[InlineData(-5)]`)
with:

```csharp
    [Fact]
    public async Task A_zero_total_is_refused_with_its_sentence()
    {
        var response = await Client.PostAsJsonAsync(
            Routes.Expenses, new { merchant = "Corner Grocery", date = "2026-11-03", total = 0m });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>();
        var messages = problem!.Errors.Single(e => e.Key.Equals("Total", StringComparison.OrdinalIgnoreCase)).Value;

        Assert.Equal(new[] { "The total can't be zero." }, messages);
        Assert.Empty(await Fixture.ReadExpensesAsync());
    }
```

Add `using Microsoft.AspNetCore.Http;` to that file's usings if `HttpValidationProblemDetails` does
not resolve.

Create `tests/BillsMinimalApi.Tests/RefundTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// A refund is an expense with a negative total. It is stored as sent and
/// lowers its category's spending, and the month's.
/// </summary>
public sealed class RefundTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_refund_is_stored_with_its_negative_total()
    {
        var created = await Fixture.CreateExpenseAsync("Bookshop", total: -42.99m, date: D(2026, 11, 5));

        Assert.Equal(-42.99m, created.Total);
        Assert.Equal(-42.99m, Assert.Single(await Fixture.ReadExpensesAsync()).Total);
    }

    [Fact]
    public async Task An_expense_can_be_changed_into_a_refund()
    {
        var created = await Fixture.CreateExpenseAsync("Bookshop", total: 42.99m, date: D(2026, 11, 5));
        created.Total = -42.99m;

        var response = await Client.PutAsJsonAsync($"{Routes.Expenses}/{created.Id}", created);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(-42.99m, (await response.Content.ReadFromJsonAsync<ExpenseDto>())!.Total);
    }

    [Fact]
    public async Task A_refund_lowers_its_category_and_the_month()
    {
        await Fixture.CreateExpenseAsync("Bookshop", total: 100m, date: D(2026, 11, 3), category: SpendingCategory.Shopping);
        await Fixture.CreateExpenseAsync("Bookshop", total: -40m, date: D(2026, 11, 9), category: SpendingCategory.Shopping);

        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-11");

        Assert.Equal(60m, summary.Spent);
        Assert.Equal(60m, summary.Categories.Single(c => c.Category == SpendingCategory.Shopping).Total);
    }
}
```

- [ ] **Step 2: Run the tests to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~RefundTests|FullyQualifiedName~ExpenseValidationTests"`
Expected: FAIL. The refund tests get 400 ("The total must be positive."), and the zero test finds that
message instead of the new one.

- [ ] **Step 3: Allow negative totals in the API**

Create `BillsMinimalApi/Dtos/NonZeroAttribute.cs`:

```csharp
using System.ComponentModel.DataAnnotations;

namespace BillsMinimalApi.Dtos;

/// <summary>
/// A total that is not zero. Negative is allowed: a refund is money back, and
/// lowers its category's spending.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class NonZeroAttribute : ValidationAttribute
{
    public const string Message = "The total can't be zero.";

    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext) =>
        value is decimal amount && amount == 0m
            ? new ValidationResult(
                Message,
                validationContext.MemberName is { } member ? new[] { member } : null)
            : ValidationResult.Success;
}
```

In `BillsMinimalApi/Dtos/ExpenseDto.cs`, replace

```csharp
    [Range(0.01, double.MaxValue, ErrorMessage = "The total must be positive.")]
    public decimal Total { get; set; }
```

with

```csharp
    /// <summary>Negative for a refund.</summary>
    [NonZero]
    public decimal Total { get; set; }
```

- [ ] **Step 4: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~RefundTests|FullyQualifiedName~ExpenseValidationTests"`
Expected: PASS.

- [ ] **Step 5: Add the money format and the form's refund fields in Blazor**

Create `bills-frontend/BillsFrontEndBlazor/Models/Money.cs`:

```csharp
namespace BillsFrontEndBlazor.Models
{
    /// <summary>How the app writes an amount that may be a refund.</summary>
    public static class Money
    {
        /// <summary>
        /// "$42.99", or "−$42.99" for a negative amount: a true minus sign
        /// (U+2212) before the symbol. "C" alone would write "-$42.99" with a
        /// hyphen, which reads as a dash in a list of prices.
        /// </summary>
        public static string Format(decimal amount) =>
            amount < 0 ? "−" + (-amount).ToString("C") : amount.ToString("C");
    }
}
```

In `bills-frontend/BillsFrontEndBlazor/Models/Expense.cs`:

1. Replace

```csharp
        [Range(0.01, double.MaxValue, ErrorMessage = "Total must be greater than zero.")]
        public decimal Total { get; set; }
```

with

```csharp
        /// <summary>Negative for a refund. The form edits it through
        /// <see cref="Amount"/> and <see cref="IsRefund"/>.</summary>
        public decimal Total { get; set; }

        private bool _refund;

        /// <summary>
        /// The form's amount: the total without its sign. A phone's decimal
        /// keypad has no minus key, so the sign is a tick instead
        /// (<see cref="IsRefund"/>).
        /// </summary>
        [JsonIgnore]
        [Range(0.01, double.MaxValue, ErrorMessage = "Total must be greater than zero.")]
        public decimal Amount
        {
            get => Math.Abs(Total);
            set => Total = IsRefund ? -Math.Abs(value) : Math.Abs(value);
        }

        /// <summary>Money back. Stored as a negative total. Remembered apart
        /// from the total so it can be ticked before an amount is typed.</summary>
        [JsonIgnore]
        public bool IsRefund
        {
            get => _refund || Total < 0;
            set
            {
                _refund = value;
                Total = value ? -Math.Abs(Total) : Math.Abs(Total);
            }
        }
```

2. In `Copy()`, add `IsRefund = IsRefund,` on the line after `Total = Total,`.

- [ ] **Step 6: Give the form a Refund tick**

In `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor`, in the editable branch (not the
`FromBill` branch), replace

```razor
                                    <input id="expense-total" class="form-control" type="number"
                                           inputmode="decimal" step="0.01" min="0.01"
                                           @bind="Model.Total" />
                                </div>
                                <ValidationMessage For="@(() => Model.Total)" class="text-danger small" />
```

with

```razor
                                    <input id="expense-total" class="form-control" type="number"
                                           inputmode="decimal" step="0.01" min="0.01"
                                           @bind="Model.Amount" />
                                </div>
                                <ValidationMessage For="@(() => Model.Amount)" class="text-danger small" />
```

Then insert this block directly above `<div class="form-check mb-3">` that holds `expense-paid`:

```razor
                        <div class="form-check mb-3">
                            <InputCheckbox id="expense-refund" class="form-check-input" @bind-Value="Model.IsRefund" />
                            <label class="form-check-label" for="expense-refund">
                                Refund
                                <span class="text-body-secondary small">— money back, which lowers this category's spending</span>
                            </label>
                        </div>
```

- [ ] **Step 7: Show refunds in the list**

In `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor`:

1. Replace `<span class="sum">@Total.ToString("C")</span>` with
   `<span class="sum">@Money.Format(Total)</span>`.
2. Replace `<span class="total">@expense.Total.ToString("C")</span>` with
   `<span class="total">@Money.Format(expense.Total)</span>`.
3. Directly above `@if (expense.IsFromBill)` inside `<span class="meta">`, insert:

```razor
                    @if (expense.Total < 0)
                    {
                        <span class="tag">refund</span>
                    }
```

If `Money` does not resolve in either razor file, add `@using BillsFrontEndBlazor.Models` at the top.

- [ ] **Step 8: Build and run the unit tests**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: Build succeeded, 0 warnings.

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: PASS, 567 tests.

- [ ] **Step 9: Commit**

```bash
git add BillsMinimalApi/Dtos/NonZeroAttribute.cs BillsMinimalApi/Dtos/ExpenseDto.cs tests/BillsMinimalApi.Tests/ExpenseValidationTests.cs tests/BillsMinimalApi.Tests/RefundTests.cs bills-frontend/BillsFrontEndBlazor/Models/Money.cs bills-frontend/BillsFrontEndBlazor/Models/Expense.cs bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor
git commit -m "Let an expense total be negative so a refund can be recorded, with a Refund tick in the form and a minus-sign total and refund tag in the list" -- BillsMinimalApi/Dtos/NonZeroAttribute.cs BillsMinimalApi/Dtos/ExpenseDto.cs tests/BillsMinimalApi.Tests/ExpenseValidationTests.cs tests/BillsMinimalApi.Tests/RefundTests.cs bills-frontend/BillsFrontEndBlazor/Models/Money.cs bills-frontend/BillsFrontEndBlazor/Models/Expense.cs bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor
git status --short
```

Expected `git status --short`: exactly `D  docs/mobile-layout-follow-up.md` and `?? overview.png`.

---

### Task 2: The import's shared types in Contracts

**Files:**
- Create: `BillsMinimalApi.Contracts/BankImport.cs`
- Create: `BillsMinimalApi.Contracts/ImportMessages.cs`
- Create: `BillsMinimalApi.Contracts/ImportLayout.cs`
- Create: `BillsMinimalApi.Contracts/ImportDtos.cs`
- Create: `BillsMinimalApi.Contracts/ImportPreviewRow.cs`
- Test: `tests/BillsMinimalApi.UnitTests/ImportLayoutTests.cs`
- Test: `tests/BillsMinimalApi.UnitTests/ImportPreviewRowTests.cs`

**Interfaces:**
- Consumes: `SpendingCategory`.
- Produces (namespace `BillsMinimalApi.Contracts`):
  - enums `AccountKind { Chequing = 0, CreditCard = 1 }`,
    `BankRowOutcome { Added = 0, Joined = 1, PaidBill = 2, Skipped = 3 }`,
    `ImportGroup { New = 0, Recorded = 1, LeftOut = 2 }`,
    `ImportDecision { Add = 0, Join = 1, PayBill = 2, Skip = 3 }`,
    `DateOrder { MonthDayYear = 0, DayMonthYear = 1, YearMonthDay = 2 }`,
    `ColumnRole { Ignore = 0, Date = 1, Description = 2, Amount = 3, MoneyOut = 4, MoneyIn = 5 }`;
  - `static class ImportNames`: `Roles`, `Orders`, and `DisplayName(this AccountKind | ColumnRole | DateOrder)`;
  - `static class ImportReasons`: `Refund`, `CardPayment`, `MoneyIn`, `Transfer`, `CashWithdrawal`;
  - `static class ImportMessages` (the seven constants in Global Constraints);
  - `static class ImportLimits`: `MaxBytes`, `MaxRows`, `MaxNameLength`, `MaxDescriptionLength`, `MaxStoreNameLength`;
  - `sealed class ImportLayout`: `HasHeader`, `ColumnCount`, `DateColumn`, `DescriptionColumns`,
    `AmountColumn`, `MoneyOutColumn`, `MoneyInColumn`, `DateOrder`, `MoneyOutIsNegative`,
    `Signature`; `ColumnRole RoleOf(int)`, `IReadOnlyList<ColumnRole> Roles()`, `bool Fits(int)`,
    `ImportLayout? WithRoles(IReadOnlyList<ColumnRole>, DateOrder, bool)`;
  - `BankAccountDto`, `ImportColumn`, `ImportSampleRow`, `ImportRowDto`, `ImportReading`,
    `ImportRowDecision`, `ImportRequest`, and `sealed record ImportOutcome(int Added, int Joined, int BillsPaid, int Skipped, int AlreadyImported)` with `string Describe()`;
  - `sealed class ImportPreviewRow`: `Row`, `Shown`, `Ticked`, `StoreName`, `Category`, `Toggle()`,
    `Decision`, `Counts`, `Reason`, `ToDecision()`.

- [ ] **Step 1: Write the failing tests**

`tests/BillsMinimalApi.UnitTests/ImportLayoutTests.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The layout an account learns: which column is which. The confirm step
/// builds one from a role per column, and both ends check that it fits the file.
/// </summary>
public sealed class ImportLayoutTests
{
    private static ImportLayout Single() => new()
    {
        HasHeader = true,
        ColumnCount = 3,
        DateColumn = 0,
        DescriptionColumns = new List<int> { 1 },
        AmountColumn = 2,
        Signature = "Date,Description,Amount",
    };

    [Fact]
    public void A_date_a_description_and_one_amount_fit() => Assert.True(Single().Fits(3));

    [Fact]
    public void A_layout_for_another_width_does_not_fit() => Assert.False(Single().Fits(4));

    [Fact]
    public void A_pair_fits_in_place_of_one_amount()
    {
        var layout = Single();
        layout.ColumnCount = 4;
        layout.AmountColumn = null;
        layout.MoneyOutColumn = 2;
        layout.MoneyInColumn = 3;

        Assert.True(layout.Fits(4));
    }

    [Fact]
    public void An_amount_and_a_pair_together_do_not_fit()
    {
        var layout = Single();
        layout.ColumnCount = 4;
        layout.MoneyOutColumn = 3;

        Assert.False(layout.Fits(4));
    }

    [Fact]
    public void One_column_in_two_roles_does_not_fit()
    {
        var layout = Single();
        layout.DescriptionColumns = new List<int> { 1, 2 };

        Assert.False(layout.Fits(3));
    }

    [Fact]
    public void A_layout_with_no_description_does_not_fit()
    {
        var layout = Single();
        layout.DescriptionColumns = new List<int>();

        Assert.False(layout.Fits(3));
    }

    [Fact]
    public void Each_column_has_its_role()
    {
        var layout = Single();
        layout.ColumnCount = 4;

        Assert.Equal(
            new[] { ColumnRole.Date, ColumnRole.Description, ColumnRole.Amount, ColumnRole.Ignore },
            layout.Roles());
    }

    [Fact]
    public void Roles_make_a_layout_that_keeps_the_header_and_signature()
    {
        var made = Single().WithRoles(
            new[] { ColumnRole.Description, ColumnRole.Date, ColumnRole.MoneyOut, ColumnRole.MoneyIn },
            DateOrder.DayMonthYear,
            moneyOutIsNegative: false);

        Assert.NotNull(made);
        Assert.Equal(1, made!.DateColumn);
        Assert.Equal(new[] { 0 }, made.DescriptionColumns);
        Assert.Null(made.AmountColumn);
        Assert.Equal(2, made.MoneyOutColumn);
        Assert.Equal(3, made.MoneyInColumn);
        Assert.Equal(4, made.ColumnCount);
        Assert.Equal(DateOrder.DayMonthYear, made.DateOrder);
        Assert.False(made.MoneyOutIsNegative);
        Assert.True(made.HasHeader);
        Assert.Equal("Date,Description,Amount", made.Signature);
    }

    [Theory]
    [InlineData(new[] { ColumnRole.Description, ColumnRole.Description, ColumnRole.Amount })]
    [InlineData(new[] { ColumnRole.Date, ColumnRole.Date, ColumnRole.Amount })]
    [InlineData(new[] { ColumnRole.Date, ColumnRole.Description, ColumnRole.MoneyOut })]
    [InlineData(new[] { ColumnRole.Date, ColumnRole.Amount, ColumnRole.Amount })]
    [InlineData(new[] { ColumnRole.Date, ColumnRole.Ignore, ColumnRole.Amount })]
    public void Roles_that_do_not_make_a_layout_give_none(ColumnRole[] roles) =>
        Assert.Null(Single().WithRoles(roles, DateOrder.MonthDayYear, moneyOutIsNegative: true));

    [Theory]
    [InlineData(3, 2, 1, 0, 0, "Imported 3 · joined 2 · 1 bill paid")]
    [InlineData(0, 2, 2, 0, 0, "Joined 2 · 2 bills paid")]
    [InlineData(4, 0, 0, 5, 9, "Imported 4")]
    [InlineData(0, 0, 0, 3, 2, "Nothing new to import")]
    public void The_outcome_leaves_out_the_parts_that_are_zero(
        int added, int joined, int billsPaid, int skipped, int alreadyImported, string expected) =>
        Assert.Equal(expected, new ImportOutcome(added, joined, billsPaid, skipped, alreadyImported).Describe());
}
```

`tests/BillsMinimalApi.UnitTests/ImportPreviewRowTests.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The preview's ticks, as the spec has them: unticking a new row skips it,
/// unticking a recorded row moves it to New, and ticking a left-out row moves
/// it to New.
/// </summary>
public sealed class ImportPreviewRowTests
{
    private static ImportRowDto Row(ImportGroup group, ImportDecision decision, decimal amount = 12.5m, string reason = "") => new()
    {
        Line = 4,
        Date = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc),
        Amount = amount,
        Description = "TIM HORTONS #1234 TORONTO ON",
        Occurrence = 1,
        Group = group,
        Decision = decision,
        Reason = reason,
        StoreName = "Tim Hortons Toronto",
        Category = SpendingCategory.Dining,
        Paid = true,
        ExpenseId = decision == ImportDecision.Join ? 7 : null,
        BillId = decision == ImportDecision.PayBill ? 9 : null,
        MatchVersion = decision is ImportDecision.Join or ImportDecision.PayBill ? 3 : null,
    };

    [Fact]
    public void New_and_recorded_rows_start_ticked_and_left_out_rows_do_not()
    {
        Assert.True(new ImportPreviewRow(Row(ImportGroup.New, ImportDecision.Add)).Ticked);
        Assert.True(new ImportPreviewRow(Row(ImportGroup.Recorded, ImportDecision.Join)).Ticked);
        Assert.False(new ImportPreviewRow(Row(ImportGroup.LeftOut, ImportDecision.Skip)).Ticked);
    }

    [Fact]
    public void Unticking_a_new_row_skips_it()
    {
        var row = new ImportPreviewRow(Row(ImportGroup.New, ImportDecision.Add));

        row.Toggle();

        Assert.Equal(ImportGroup.New, row.Shown);
        Assert.False(row.Ticked);
        Assert.Equal(ImportDecision.Skip, row.Decision);
        Assert.False(row.Counts);
    }

    [Fact]
    public void Unticking_a_recorded_row_moves_it_to_new_and_ticked()
    {
        var row = new ImportPreviewRow(Row(ImportGroup.Recorded, ImportDecision.Join, reason: "joined to Tim Hortons"));

        row.Toggle();

        Assert.Equal(ImportGroup.New, row.Shown);
        Assert.True(row.Ticked);
        Assert.Equal(ImportDecision.Add, row.Decision);
        Assert.Equal(string.Empty, row.Reason);
    }

    [Fact]
    public void Ticking_a_left_out_row_moves_it_to_new_and_money_in_becomes_a_refund()
    {
        var row = new ImportPreviewRow(Row(ImportGroup.LeftOut, ImportDecision.Skip, amount: -2000m, reason: ImportReasons.MoneyIn));

        row.Toggle();

        Assert.Equal(ImportGroup.New, row.Shown);
        Assert.True(row.Ticked);
        Assert.Equal(ImportDecision.Add, row.Decision);
        Assert.Equal(ImportReasons.Refund, row.Reason);
    }

    [Fact]
    public void A_recorded_row_keeps_its_decision_and_reason()
    {
        var row = new ImportPreviewRow(Row(ImportGroup.Recorded, ImportDecision.PayBill, reason: "pays Rogers (due Dec 5)"));

        Assert.Equal(ImportDecision.PayBill, row.Decision);
        Assert.Equal("pays Rogers (due Dec 5)", row.Reason);
        Assert.True(row.Counts);
    }

    [Fact]
    public void A_decision_carries_the_match_only_when_it_uses_it()
    {
        var join = new ImportPreviewRow(Row(ImportGroup.Recorded, ImportDecision.Join)).ToDecision();

        Assert.Equal(ImportDecision.Join, join.Decision);
        Assert.Equal(7, join.ExpenseId);
        Assert.Null(join.BillId);
        Assert.Equal(3, join.Version);

        var moved = new ImportPreviewRow(Row(ImportGroup.Recorded, ImportDecision.Join));
        moved.Toggle();
        var add = moved.ToDecision();

        Assert.Equal(ImportDecision.Add, add.Decision);
        Assert.Null(add.ExpenseId);
        Assert.Null(add.Version);
    }

    [Fact]
    public void A_decision_carries_the_row_and_the_edits()
    {
        var row = new ImportPreviewRow(Row(ImportGroup.New, ImportDecision.Add))
        {
            StoreName = "Tim Hortons",
            Category = SpendingCategory.Groceries,
        };

        var decision = row.ToDecision();

        Assert.Equal(new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc), decision.Date);
        Assert.Equal(12.5m, decision.Amount);
        Assert.Equal("TIM HORTONS #1234 TORONTO ON", decision.Description);
        Assert.Equal(1, decision.Occurrence);
        Assert.Equal("Tim Hortons", decision.StoreName);
        Assert.Equal(SpendingCategory.Groceries, decision.Category);
    }
}
```

- [ ] **Step 2: Run the tests to see them fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~ImportLayoutTests|FullyQualifiedName~ImportPreviewRowTests"`
Expected: FAIL to compile (`ImportLayout`, `ImportPreviewRow` and others do not exist).

- [ ] **Step 3: Write the enums, names and reasons**

`BillsMinimalApi.Contracts/BankImport.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

/// <summary>What kind of account a bank file comes from. Chequing rows arrive
/// paid; credit card rows arrive pending until the card is paid off.</summary>
public enum AccountKind
{
    Chequing = 0,
    CreditCard = 1,
}

/// <summary>What became of a bank row that was imported.</summary>
public enum BankRowOutcome
{
    Added = 0,
    Joined = 1,
    PaidBill = 2,
    Skipped = 3,
}

/// <summary>The preview's three groups.</summary>
public enum ImportGroup
{
    New = 0,
    Recorded = 1,
    LeftOut = 2,
}

/// <summary>What Import does with one row.</summary>
public enum ImportDecision
{
    Add = 0,
    Join = 1,
    PayBill = 2,
    Skip = 3,
}

/// <summary>How a numeric date in which day and month could swap is read.
/// Year-first dates are always year/month/day.</summary>
public enum DateOrder
{
    MonthDayYear = 0,
    DayMonthYear = 1,
    YearMonthDay = 2,
}

/// <summary>What a column of the file holds, as the confirm step offers it.</summary>
public enum ColumnRole
{
    Ignore = 0,
    Date = 1,
    Description = 2,
    Amount = 3,
    MoneyOut = 4,
    MoneyIn = 5,
}

/// <summary>The words the import sheet shows for these choices.</summary>
public static class ImportNames
{
    /// <summary>The confirm step's role choices, in the order offered.</summary>
    public static IReadOnlyList<ColumnRole> Roles { get; } = new[]
    {
        ColumnRole.Date,
        ColumnRole.Description,
        ColumnRole.Amount,
        ColumnRole.MoneyOut,
        ColumnRole.MoneyIn,
        ColumnRole.Ignore,
    };

    public static IReadOnlyList<DateOrder> Orders { get; } = new[]
    {
        DateOrder.MonthDayYear,
        DateOrder.DayMonthYear,
        DateOrder.YearMonthDay,
    };

    public static string DisplayName(this AccountKind kind) =>
        kind == AccountKind.CreditCard ? "Credit card" : "Chequing";

    public static string DisplayName(this ColumnRole role) => role switch
    {
        ColumnRole.Date => "Date",
        ColumnRole.Description => "Description",
        ColumnRole.Amount => "Amount",
        ColumnRole.MoneyOut => "Money out",
        ColumnRole.MoneyIn => "Money in",
        _ => "Ignore",
    };

    public static string DisplayName(this DateOrder order) => order switch
    {
        DateOrder.DayMonthYear => "day/month/year",
        DateOrder.YearMonthDay => "year/month/day",
        _ => "month/day/year",
    };
}

/// <summary>The preview's fixed reasons. The others name a store or a bill
/// and are written where they are found.</summary>
public static class ImportReasons
{
    public const string Refund = "refund";

    public const string CardPayment = "card payment";

    public const string MoneyIn = "money in";

    public const string Transfer = "transfer";

    public const string CashWithdrawal = "cash withdrawal";
}
```

- [ ] **Step 4: Write the messages and limits**

`BillsMinimalApi.Contracts/ImportMessages.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

/// <summary>
/// The import's refusals, which the web app shows word for word. Here rather
/// than in the API so both ends hold the same sentence.
/// </summary>
public static class ImportMessages
{
    public const string TooLarge = "That file is too large. Export a shorter date range.";

    public const string NoTable = "Couldn't find dates and amounts in this file. Is it your bank's CSV export?";

    public const string Changed = "Something changed while you were checking. Read the file again.";

    public const string NameTaken = "You already have an account with that name.";

    public const string BadName = "Give the account a name of 1 to 60 characters.";

    public const string BadKind = "Choose Chequing or Credit card.";

    /// <summary>A request the web app would never send: a row with no store
    /// name, a zero amount, or a join with no expense.</summary>
    public const string BadRows = "Some rows can't be imported as sent. Read the file again.";
}

public static class ImportLimits
{
    /// <summary>One megabyte: years of a personal account.</summary>
    public const long MaxBytes = 1_048_576;

    public const int MaxRows = 5_000;

    public const int MaxNameLength = 60;

    public const int MaxDescriptionLength = 500;

    /// <summary>An expense's store name, as the expense table holds it.</summary>
    public const int MaxStoreNameLength = 255;
}
```

- [ ] **Step 5: Write the layout**

`BillsMinimalApi.Contracts/ImportLayout.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

/// <summary>
/// Which column of a bank's file is which, learned from the account's first
/// file and kept on the account. A later file with the same
/// <see cref="Signature"/> is read with it without asking. Column numbers count
/// from 0.
/// <para>
/// The checks are methods, not properties, so none of them crosses the wire:
/// this travels in the reading, back in the import request, and into the
/// account's jsonb column.
/// </para>
/// </summary>
public sealed class ImportLayout
{
    public bool HasHeader { get; set; }

    public int ColumnCount { get; set; }

    public int DateColumn { get; set; }

    /// <summary>Joined with one space, in this order.</summary>
    public List<int> DescriptionColumns { get; set; } = new();

    /// <summary>One column of signed amounts; null when there is a pair.</summary>
    public int? AmountColumn { get; set; }

    public int? MoneyOutColumn { get; set; }

    public int? MoneyInColumn { get; set; }

    public DateOrder DateOrder { get; set; }

    /// <summary>For one signed column: purchases are the negative values.
    /// Unused with a pair, whose columns say which way the money went.</summary>
    public bool MoneyOutIsNegative { get; set; } = true;

    /// <summary>The header as read, fields joined with commas, or
    /// "no header, N columns".</summary>
    public string Signature { get; set; } = string.Empty;

    public ColumnRole RoleOf(int column) =>
        column == DateColumn ? ColumnRole.Date
        : column == AmountColumn ? ColumnRole.Amount
        : column == MoneyOutColumn ? ColumnRole.MoneyOut
        : column == MoneyInColumn ? ColumnRole.MoneyIn
        : DescriptionColumns.Contains(column) ? ColumnRole.Description
        : ColumnRole.Ignore;

    public IReadOnlyList<ColumnRole> Roles() => Enumerable.Range(0, ColumnCount).Select(RoleOf).ToList();

    /// <summary>
    /// Fits a file of <paramref name="columnCount"/> columns: one date column,
    /// at least one description column, and either one amount column or a
    /// money-out and money-in pair, each a different column of the file.
    /// </summary>
    public bool Fits(int columnCount)
    {
        if (ColumnCount != columnCount || DescriptionColumns is not { Count: > 0 } || !Enum.IsDefined(DateOrder))
        {
            return false;
        }

        var named = new List<int> { DateColumn };

        if (AmountColumn is { } amount)
        {
            if (MoneyOutColumn is not null || MoneyInColumn is not null)
            {
                return false;
            }

            named.Add(amount);
        }
        else if (MoneyOutColumn is { } moneyOut && MoneyInColumn is { } moneyIn)
        {
            named.Add(moneyOut);
            named.Add(moneyIn);
        }
        else
        {
            return false;
        }

        named.AddRange(DescriptionColumns);

        return named.All(c => c >= 0 && c < columnCount) && named.Distinct().Count() == named.Count;
    }

    /// <summary>
    /// The layout the confirm step's choices make, keeping this one's header
    /// and signature, or null when they do not make one (see
    /// <see cref="Fits"/>).
    /// </summary>
    public ImportLayout? WithRoles(IReadOnlyList<ColumnRole> roles, DateOrder order, bool moneyOutIsNegative)
    {
        List<int> At(ColumnRole role) => Enumerable.Range(0, roles.Count).Where(c => roles[c] == role).ToList();

        var dates = At(ColumnRole.Date);
        var amounts = At(ColumnRole.Amount);
        var outs = At(ColumnRole.MoneyOut);
        var ins = At(ColumnRole.MoneyIn);

        if (dates.Count != 1)
        {
            return null;
        }

        var made = new ImportLayout
        {
            HasHeader = HasHeader,
            ColumnCount = roles.Count,
            DateColumn = dates[0],
            DescriptionColumns = At(ColumnRole.Description),
            DateOrder = order,
            MoneyOutIsNegative = moneyOutIsNegative,
            Signature = Signature,
        };

        if (amounts.Count == 1 && outs.Count == 0 && ins.Count == 0)
        {
            made.AmountColumn = amounts[0];
        }
        else if (amounts.Count == 0 && outs.Count == 1 && ins.Count == 1)
        {
            made.MoneyOutColumn = outs[0];
            made.MoneyInColumn = ins[0];
        }
        else
        {
            return null;
        }

        return made.Fits(roles.Count) ? made : null;
    }
}
```

- [ ] **Step 6: Write the DTOs**

`BillsMinimalApi.Contracts/ImportDtos.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

/// <summary>A bank account, as listed and as sent to create or rename one.
/// Id, HasLayout and Version are the server's; a create ignores them.</summary>
public sealed class BankAccountDto
{
    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public AccountKind Kind { get; set; }

    /// <summary>It has learned a file layout, so its next file with the same
    /// header needs no confirming.</summary>
    public bool HasLayout { get; set; }

    public int Version { get; set; }
}

/// <summary>One column of the file, for the confirm step.</summary>
public sealed class ImportColumn
{
    public int Index { get; set; }

    /// <summary>The header's text, or "Column N" when there is none.</summary>
    public string Header { get; set; } = string.Empty;

    /// <summary>The column's first value that is not empty.</summary>
    public string Sample { get; set; } = string.Empty;
}

/// <summary>A row as read, for the confirm step's first five.</summary>
public sealed class ImportSampleRow
{
    public int Line { get; set; }

    public DateTime Date { get; set; }

    public string Description { get; set; } = string.Empty;

    public decimal Amount { get; set; }
}

/// <summary>One row of the preview: the row as read, where it was sorted, and
/// what Import would do with it.</summary>
public sealed class ImportRowDto
{
    /// <summary>The file's line it was read from, counted from 1.</summary>
    public int Line { get; set; }

    public DateTime Date { get; set; }

    /// <summary>Money out positive, money in negative.</summary>
    public decimal Amount { get; set; }

    public string Description { get; set; } = string.Empty;

    public int Occurrence { get; set; }

    public ImportGroup Group { get; set; }

    public string Reason { get; set; } = string.Empty;

    public ImportDecision Decision { get; set; }

    /// <summary>The store name a new expense would have: learned, or cleaned
    /// from the description.</summary>
    public string StoreName { get; set; } = string.Empty;

    public SpendingCategory Category { get; set; }

    /// <summary>Paid from chequing, pending on a card.</summary>
    public bool Paid { get; set; }

    /// <summary>The expense a Join would join.</summary>
    public long? ExpenseId { get; set; }

    /// <summary>The bill a PayBill would pay.</summary>
    public long? BillId { get; set; }

    /// <summary>The version of that expense or bill when read.</summary>
    public int? MatchVersion { get; set; }
}

/// <summary>What <c>POST /restapi/imports/read</c> answers. Nothing is stored
/// by reading.</summary>
public sealed class ImportReading
{
    public ImportLayout Layout { get; set; } = new();

    /// <summary>The layout was recognised afresh, for the account's first file
    /// or a changed header, and should be shown for confirming.</summary>
    public bool NeedsConfirming { get; set; }

    public List<ImportColumn> Columns { get; set; } = new();

    /// <summary>The first five rows as read.</summary>
    public List<ImportSampleRow> Sample { get; set; } = new();

    /// <summary>Every row not imported before, in file order.</summary>
    public List<ImportRowDto> Rows { get; set; } = new();

    public int AlreadyImported { get; set; }

    /// <summary>Line numbers of rows whose date, amount or description did
    /// not read, or whose amount is zero.</summary>
    public List<int> Unreadable { get; set; } = new();
}

/// <summary>One row of an import, as the preview left it.</summary>
public sealed class ImportRowDecision
{
    public DateTime Date { get; set; }

    public decimal Amount { get; set; }

    public string Description { get; set; } = string.Empty;

    public int Occurrence { get; set; }

    public ImportDecision Decision { get; set; }

    /// <summary>For Add.</summary>
    public string? StoreName { get; set; }

    /// <summary>For Add.</summary>
    public SpendingCategory Category { get; set; }

    /// <summary>For Join.</summary>
    public long? ExpenseId { get; set; }

    /// <summary>For PayBill.</summary>
    public long? BillId { get; set; }

    /// <summary>The expense's or the bill's version when read, for Join and PayBill.</summary>
    public int? Version { get; set; }
}

/// <summary>The body of <c>POST /restapi/imports</c>.</summary>
public sealed class ImportRequest
{
    public long AccountId { get; set; }

    /// <summary>Saved to the account, so the next file with this header
    /// needs no confirming.</summary>
    public ImportLayout? Layout { get; set; }

    public List<ImportRowDecision>? Rows { get; set; }
}

/// <summary>What one import did.</summary>
public sealed record ImportOutcome(int Added, int Joined, int BillsPaid, int Skipped, int AlreadyImported)
{
    /// <summary>"Imported 3 · joined 2 · 1 bill paid", leaving out the parts
    /// that are 0.</summary>
    public string Describe()
    {
        var parts = new List<string>();

        if (Added > 0)
        {
            parts.Add($"imported {Added}");
        }

        if (Joined > 0)
        {
            parts.Add($"joined {Joined}");
        }

        if (BillsPaid > 0)
        {
            parts.Add(BillsPaid == 1 ? "1 bill paid" : $"{BillsPaid} bills paid");
        }

        if (parts.Count == 0)
        {
            return "Nothing new to import";
        }

        var text = string.Join(" · ", parts);
        return char.ToUpperInvariant(text[0]) + text[1..];
    }
}
```

- [ ] **Step 7: Write the preview row**

`BillsMinimalApi.Contracts/ImportPreviewRow.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

/// <summary>
/// One row of the preview as the person has left it: the group it shows in,
/// its tick, and the store name and category it would be added with. The tick
/// rules are the spec's:
/// <list type="bullet">
/// <item>unticking a New row skips it;</item>
/// <item>unticking an Already recorded row means "not the same charge" — it
/// moves to New, ticked;</item>
/// <item>ticking a Left out row moves it to New, ticked.</item>
/// </list>
/// A row that has moved to New stays a New row.
/// </summary>
public sealed class ImportPreviewRow
{
    public ImportPreviewRow(ImportRowDto row)
    {
        Row = row;
        Shown = row.Group;
        Ticked = row.Group != ImportGroup.LeftOut;
        StoreName = row.StoreName;
        Category = row.Category;
    }

    public ImportRowDto Row { get; }

    public ImportGroup Shown { get; private set; }

    public bool Ticked { get; private set; }

    public string StoreName { get; set; }

    public SpendingCategory Category { get; set; }

    public ImportDecision Decision => Shown switch
    {
        ImportGroup.Recorded => Row.Decision,
        ImportGroup.New when Ticked => ImportDecision.Add,
        _ => ImportDecision.Skip,
    };

    /// <summary>Counted by the Import button.</summary>
    public bool Counts => Decision != ImportDecision.Skip;

    /// <summary>The server's reason while the row is where it was sorted; once
    /// moved to New, "refund" for money in and nothing otherwise.</summary>
    public string Reason => Shown == Row.Group
        ? Row.Reason
        : Row.Amount < 0 ? ImportReasons.Refund : string.Empty;

    public void Toggle()
    {
        if (Shown == ImportGroup.New)
        {
            Ticked = !Ticked;
            return;
        }

        Shown = ImportGroup.New;
        Ticked = true;
    }

    public ImportRowDecision ToDecision()
    {
        var decision = Decision;

        return new ImportRowDecision
        {
            Date = Row.Date,
            Amount = Row.Amount,
            Description = Row.Description,
            Occurrence = Row.Occurrence,
            Decision = decision,
            StoreName = StoreName,
            Category = Category,
            ExpenseId = decision == ImportDecision.Join ? Row.ExpenseId : null,
            BillId = decision == ImportDecision.PayBill ? Row.BillId : null,
            Version = decision is ImportDecision.Join or ImportDecision.PayBill ? Row.MatchVersion : null,
        };
    }
}
```

- [ ] **Step 8: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~ImportLayoutTests|FullyQualifiedName~ImportPreviewRowTests"`
Expected: PASS.

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: PASS, every test.

- [ ] **Step 9: Commit**

```bash
git add BillsMinimalApi.Contracts/BankImport.cs BillsMinimalApi.Contracts/ImportMessages.cs BillsMinimalApi.Contracts/ImportLayout.cs BillsMinimalApi.Contracts/ImportDtos.cs BillsMinimalApi.Contracts/ImportPreviewRow.cs tests/BillsMinimalApi.UnitTests/ImportLayoutTests.cs tests/BillsMinimalApi.UnitTests/ImportPreviewRowTests.cs
git commit -m "Add the bank import's shared types to Contracts: accounts, layouts, the reading and request shapes, its messages, and the preview's tick rules" -- BillsMinimalApi.Contracts/BankImport.cs BillsMinimalApi.Contracts/ImportMessages.cs BillsMinimalApi.Contracts/ImportLayout.cs BillsMinimalApi.Contracts/ImportDtos.cs BillsMinimalApi.Contracts/ImportPreviewRow.cs tests/BillsMinimalApi.UnitTests/ImportLayoutTests.cs tests/BillsMinimalApi.UnitTests/ImportPreviewRowTests.cs
git status --short
```

Expected `git status --short`: exactly the two lines in Global Constraints.

---


### Task 3: Reading a file — the table, money, dates and words

**Files:**
- Create: `BillsMinimalApi/Importing/CsvTable.cs`
- Create: `BillsMinimalApi/Importing/ImportValues.cs`
- Create: `BillsMinimalApi/Importing/ImportText.cs`
- Test: `tests/BillsMinimalApi.UnitTests/CsvTableTests.cs`
- Test: `tests/BillsMinimalApi.UnitTests/ImportValuesTests.cs`
- Test: `tests/BillsMinimalApi.UnitTests/ImportTextTests.cs`

**Interfaces:**
- Consumes: `DateOrder`, `ImportLimits` (Task 2).
- Produces (namespace `BillsMinimalApi.Importing`):
  - `sealed record CsvRecord(int Line, IReadOnlyList<string> Fields)`;
  - `sealed class CsvTable`: `char Separator`, `IReadOnlyList<CsvRecord> Records` (the header
    included), `int ColumnCount`, `static CsvTable? Read(byte[] bytes)`, and
    `static string? Decode(byte[] bytes)`;
  - `static class ImportValues`:
    - `bool TryReadMoney(string text, out decimal amount)`;
    - `bool TryReadDate(string text, DateOrder order, out DateTime date)`;
    - `bool LooksLikeDate(string text)`;
    - `bool IsYearFirst(string text)`;
    - `(int First, int Second)? DayMonthParts(string text)`;
  - `static class ImportText`:
    - `string Fold(string text)`, `string Collapse(string text)`, `string Normalize(string description)`;
    - `IReadOnlyList<string> Words(string text)`;
    - `bool HasPhrase(IReadOnlyList<string> words, string phrase)`;
    - `bool HasAny(IReadOnlyList<string> words, IEnumerable<string> phrases)`;
    - `bool SharesWord(string a, string b)`;
    - `string Key(string text)`, `string StoreName(string description)`;
    - `string Fingerprint(DateTime date, decimal amount, string description, int occurrence)`;
    - `const int MaxKeyLength = 60`.

The unit test project already references `BillsMinimalApi`, so these are tested directly.

- [ ] **Step 1: Write the failing tests**

`tests/BillsMinimalApi.UnitTests/CsvTableTests.cs`:

```csharp
using System.Text;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// Bytes to a table: the encoding, the separator, RFC 4180 quoting, and the
/// lines a bank puts above the table.
/// </summary>
public sealed class CsvTableTests
{
    private static CsvTable Read(string text) => CsvTable.Read(Encoding.UTF8.GetBytes(text))!;

    [Theory]
    [InlineData(',')]
    [InlineData(';')]
    [InlineData('\t')]
    public void Each_separator_is_found(char separator)
    {
        var table = Read($"Date{separator}Description{separator}Amount\n2026-12-03{separator}COFFEE{separator}4.35\n");

        Assert.Equal(separator, table.Separator);
        Assert.Equal(3, table.ColumnCount);
        Assert.Equal(new[] { "2026-12-03", "COFFEE", "4.35" }, table.Records[1].Fields);
    }

    [Fact]
    public void Quoted_fields_keep_separators_quotes_and_line_breaks()
    {
        var table = Read(
            "Date,Description,Amount\r\n"
            + "2026-12-03,\"SMITH, JOHN \"\"JJ\"\"\",4.35\r\n"
            + "2026-12-04,\"TWO\r\nLINES\",5.00\r\n"
            + "2026-12-05,AFTER,6.00\r\n");

        Assert.Equal("SMITH, JOHN \"JJ\"", table.Records[1].Fields[1]);
        Assert.Equal("TWO\nLINES", table.Records[2].Fields[1]);
        Assert.Equal(3, table.Records[2].Line);
        Assert.Equal(5, table.Records[3].Line);
    }

    [Fact]
    public void Fields_are_trimmed()
    {
        var table = Read("Date , Amount \n 2026-12-03 ,  4.35\n");

        Assert.Equal(new[] { "Date", "Amount" }, table.Records[0].Fields);
        Assert.Equal(new[] { "2026-12-03", "4.35" }, table.Records[1].Fields);
    }

    [Fact]
    public void A_byte_order_mark_is_dropped()
    {
        var bytes = Encoding.UTF8.GetPreamble()
            .Concat(Encoding.UTF8.GetBytes("Date,Amount\n2026-12-03,4.35\n"))
            .ToArray();

        Assert.Equal("Date", CsvTable.Read(bytes)!.Records[0].Fields[0]);
    }

    [Fact]
    public void Bytes_that_are_not_utf8_are_read_as_windows_1252()
    {
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes("Date;Dépôt\n2026-12-03;4,35\n");

        var table = CsvTable.Read(bytes)!;

        Assert.Equal(';', table.Separator);
        Assert.Equal("Dépôt", table.Records[0].Fields[1]);
    }

    [Fact]
    public void Lines_above_the_table_and_blank_lines_are_skipped()
    {
        var table = Read(
            "Following data is valid as of 20261210093015\n"
            + "\n"
            + "Date,Description,Amount\n"
            + "\n"
            + "2026-12-03,COFFEE,4.35\n"
            + "2026-12-04,TEA,3.10\n");

        Assert.Equal(3, table.Records.Count);
        Assert.Equal("Date", table.Records[0].Fields[0]);
        Assert.Equal(3, table.Records[0].Line);
        Assert.Equal(6, table.Records[2].Line);
    }

    [Fact]
    public void An_empty_file_or_one_that_is_not_text_has_no_table()
    {
        Assert.Null(CsvTable.Read(Array.Empty<byte>()));
        Assert.Null(CsvTable.Read(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00, 0x1A }));
        Assert.Null(CsvTable.Read(Encoding.UTF8.GetBytes("just one line of words\n")));
    }
}
```

`tests/BillsMinimalApi.UnitTests/ImportValuesTests.cs`:

```csharp
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>Money and dates as Canadian banks write them.</summary>
public sealed class ImportValuesTests
{
    private static readonly DateTime December3 = new(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("84.12", 84.12)]
    [InlineData("$1,234.56", 1234.56)]
    [InlineData("1 234,56", 1234.56)]
    [InlineData("1.234,56", 1234.56)]
    [InlineData("4,35", 4.35)]
    [InlineData("1,234", 1234)]
    [InlineData("-4.35", -4.35)]
    [InlineData("-$4.35", -4.35)]
    [InlineData("$-4.35", -4.35)]
    [InlineData("(42.99)", -42.99)]
    [InlineData("42.99-", -42.99)]
    [InlineData("+12", 12)]
    [InlineData("CAD 12.00", 12)]
    [InlineData(".50", 0.5)]
    public void Money_reads(string text, double expected)
    {
        Assert.True(ImportValues.TryReadMoney(text, out var amount));
        Assert.Equal((decimal)expected, amount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("abc")]
    [InlineData("00102-1234567")]
    [InlineData("4520********1234")]
    [InlineData("12345678901")]
    [InlineData("12/03/2026")]
    [InlineData("2026-12-03")]
    public void These_are_not_money(string text) => Assert.False(ImportValues.TryReadMoney(text, out _));

    [Theory]
    [InlineData("2026-12-03", DateOrder.DayMonthYear)]
    [InlineData("2026/12/03", DateOrder.DayMonthYear)]
    [InlineData("12/03/2026", DateOrder.MonthDayYear)]
    [InlineData("3/12/2026", DateOrder.DayMonthYear)]
    [InlineData("12-03-2026", DateOrder.MonthDayYear)]
    [InlineData("12/03/26", DateOrder.MonthDayYear)]
    [InlineData("03/12/26", DateOrder.DayMonthYear)]
    [InlineData("20261203", DateOrder.DayMonthYear)]
    [InlineData("Dec 3, 2026", DateOrder.DayMonthYear)]
    [InlineData("December 3, 2026", DateOrder.MonthDayYear)]
    [InlineData("Dec. 3, 2026", DateOrder.MonthDayYear)]
    [InlineData("03 Dec 2026", DateOrder.MonthDayYear)]
    [InlineData("3-Dec-2026", DateOrder.MonthDayYear)]
    [InlineData("3-Dec-26", DateOrder.MonthDayYear)]
    [InlineData("3 déc. 2026", DateOrder.MonthDayYear)]
    [InlineData("3 décembre 2026", DateOrder.MonthDayYear)]
    public void Every_format_reads_as_3_december_2026(string text, DateOrder order)
    {
        Assert.True(ImportValues.TryReadDate(text, order, out var date));
        Assert.Equal(December3, date);
        Assert.Equal(DateTimeKind.Utc, date.Kind);
    }

    [Theory]
    [InlineData("13/13/2026")]
    [InlineData("2026-02-30")]
    [InlineData("hello")]
    [InlineData("4.35")]
    [InlineData("1234")]
    [InlineData("Dec 2026")]
    public void These_are_not_dates(string text)
    {
        Assert.False(ImportValues.TryReadDate(text, DateOrder.MonthDayYear, out _));
        Assert.False(ImportValues.TryReadDate(text, DateOrder.DayMonthYear, out _));
    }

    [Fact]
    public void A_date_with_a_day_above_12_reads_only_one_way()
    {
        Assert.True(ImportValues.LooksLikeDate("25/11/2026"));
        Assert.False(ImportValues.TryReadDate("25/11/2026", DateOrder.MonthDayYear, out _));
    }

    [Theory]
    [InlineData("12/03/2026", 12, 3)]
    [InlineData("3-12-26", 3, 12)]
    public void A_year_last_date_gives_its_first_two_parts(string text, int first, int second) =>
        Assert.Equal((first, second), ImportValues.DayMonthParts(text));

    [Theory]
    [InlineData("2026-12-03")]
    [InlineData("20261203")]
    [InlineData("Dec 3, 2026")]
    public void Other_dates_give_no_parts(string text) => Assert.Null(ImportValues.DayMonthParts(text));

    [Theory]
    [InlineData("2026-12-03", true)]
    [InlineData("20261203", true)]
    [InlineData("12/03/2026", false)]
    [InlineData("Dec 3, 2026", false)]
    public void Year_first_dates_are_known(string text, bool expected) =>
        Assert.Equal(expected, ImportValues.IsYearFirst(text));
}
```

`tests/BillsMinimalApi.UnitTests/ImportTextTests.cs`:

```csharp
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>Words, store names, keys and fingerprints.</summary>
public sealed class ImportTextTests
{
    private static readonly DateTime December3 = new(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);

    private static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [Theory]
    [InlineData("LOBLAWS 1029 TORONTO ON", "Loblaws Toronto")]
    [InlineData("TIM HORTONS #1234 TORONTO ON", "Tim Hortons Toronto")]
    [InlineData("MÉTRO 123 MONTRÉAL QC", "Métro Montréal")]
    [InlineData("BILL PAYMENT ROGERS", "Bill Payment Rogers")]
    [InlineData("ON", "On")]
    [InlineData("12345", "12345")]
    public void Store_names_are_cleaned(string description, string expected) =>
        Assert.Equal(expected, ImportText.StoreName(description));

    [Fact]
    public void A_long_store_name_is_cut_at_255() =>
        Assert.Equal(255, ImportText.StoreName(string.Join(' ', Enumerable.Repeat("ABCDEFGHI", 40))).Length);

    [Theory]
    [InlineData("TIM HORTONS #1234 TORONTO ON", "TIM HORTONS")]
    [InlineData("Tim Hortons", "TIM HORTONS")]
    [InlineData("7-ELEVEN 123", "ELEVEN")]
    [InlineData("Café Olimpico", "CAFE OLIMPICO")]
    [InlineData("1234", "")]
    public void A_key_is_the_first_two_words_without_digits(string text, string expected) =>
        Assert.Equal(expected, ImportText.Key(text));

    [Fact]
    public void Words_match_whole_ignoring_case_and_accents()
    {
        var words = ImportText.Words("Paiement reçu - Merci");

        Assert.True(ImportText.HasAny(words, new[] { "MERCI" }));
        Assert.True(ImportText.HasAny(words, new[] { "RECU" }));
        Assert.False(ImportText.HasAny(words, new[] { "PAY" }));
        Assert.True(ImportText.HasAny(ImportText.Words("PAYMENT - THANK YOU"), new[] { "THANK YOU" }));
        Assert.False(ImportText.HasAny(ImportText.Words("THANKS YOU"), new[] { "THANK YOU" }));
    }

    [Theory]
    [InlineData("Rogers", "BILL PAYMENT ROGERS", true)]
    [InlineData("Corner Grocery", "CORNER STORE 12", true)]
    [InlineData("Shop 123", "SHOP456 TORONTO", true)]
    [InlineData("Rogers", "BELL CANADA", false)]
    [InlineData("A&W", "A&W #123", false)]
    public void Sharing_a_word_needs_three_letters(string a, string b, bool expected) =>
        Assert.Equal(expected, ImportText.SharesWord(a, b));

    [Fact]
    public void The_fingerprint_is_sha256_of_the_row_as_text() =>
        Assert.Equal(
            Hash("2026-12-03|4.35|TIM HORTONS #1234|2"),
            ImportText.Fingerprint(December3, 4.35m, "Tim  Hortons   #1234 ", 2));

    [Fact]
    public void The_amount_has_two_decimals_and_its_sign() =>
        Assert.Equal(Hash("2026-12-03|-42.90|REFUND|1"), ImportText.Fingerprint(December3, -42.9m, "refund", 1));

    [Fact]
    public void The_fingerprint_does_not_depend_on_the_culture()
    {
        var before = CultureInfo.CurrentCulture;

        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-CA");
            Assert.Equal(Hash("2026-12-03|4.35|COFFEE|1"), ImportText.Fingerprint(December3, 4.35m, "coffee", 1));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
```

- [ ] **Step 2: Run the tests to see them fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~CsvTableTests|FullyQualifiedName~ImportValuesTests|FullyQualifiedName~ImportTextTests"`
Expected: FAIL to compile (the `BillsMinimalApi.Importing` types do not exist).

- [ ] **Step 3: Write the table reader**

`BillsMinimalApi/Importing/CsvTable.cs`:

```csharp
using System.Text;

namespace BillsMinimalApi.Importing;

/// <summary>One record of a CSV file: its fields, trimmed, and the line it
/// starts on, counted from 1, for the preview's "Couldn't read" list.</summary>
public sealed record CsvRecord(int Line, IReadOnlyList<string> Fields);

/// <summary>
/// The table in a bank's CSV export.
/// <list type="bullet">
/// <item>Text is UTF-8, with or without a byte-order mark, or else Windows-1252,
/// which is how French accents often arrive.</item>
/// <item>The separator is whichever of comma, semicolon and tab gives the
/// longest table; a comma when two tie.</item>
/// <item>Fields may be quoted as RFC 4180 has it, with "" for a quote.</item>
/// <item>A bank may put lines above the table (BMO does), so the table is the
/// records from the first one after which every record has as many fields as
/// the last, and at least two. Blank lines are ignored.</item>
/// </list>
/// </summary>
public sealed class CsvTable
{
    private static readonly char[] Separators = { ',', ';', '\t' };

    private static readonly Encoding StrictUtf8 =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Encoding Windows1252 =
        CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;

    private CsvTable(char separator, IReadOnlyList<CsvRecord> records)
    {
        Separator = separator;
        Records = records;
    }

    public char Separator { get; }

    /// <summary>The table's records, a header included. Each has
    /// <see cref="ColumnCount"/> fields.</summary>
    public IReadOnlyList<CsvRecord> Records { get; }

    public int ColumnCount => Records[0].Fields.Count;

    /// <summary>The table in a file, or null when there is none: empty, not
    /// text, or no run of lines with at least two fields.</summary>
    public static CsvTable? Read(byte[] bytes)
    {
        if (Decode(bytes) is not { } text)
        {
            return null;
        }

        CsvTable? best = null;

        foreach (var separator in Separators)
        {
            var table = TableOf(Parse(text, separator));

            if (table.Count > 0 && (best is null || table.Count > best.Records.Count))
            {
                best = new CsvTable(separator, table);
            }
        }

        return best;
    }

    /// <summary>The file as text, or null for an empty file or one holding a
    /// NUL byte, which is not text.</summary>
    public static string? Decode(byte[] bytes)
    {
        if (bytes.Length == 0 || Array.IndexOf(bytes, (byte)0) >= 0)
        {
            return null;
        }

        string text;

        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            text = Windows1252.GetString(bytes);
        }

        // A byte-order mark decodes as U+FEFF at the start.
        return text.TrimStart('﻿');
    }

    private static List<CsvRecord> Parse(string text, char separator)
    {
        var records = new List<CsvRecord>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;

        // Something other than leading spaces has been seen in this field, so
        // a quote is no longer the start of a quoted field.
        var started = false;
        var line = 1;
        var recordLine = 1;

        void EndField()
        {
            fields.Add(field.ToString().Trim());
            field.Clear();
            started = false;
        }

        void EndRecord()
        {
            EndField();

            // A blank line reads as one empty field, and is not a record.
            if (fields.Count > 1 || fields[0].Length > 0)
            {
                records.Add(new CsvRecord(recordLine, fields.ToArray()));
            }

            fields.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var crlf = c == '\r' && i + 1 < text.Length && text[i + 1] == '\n';

            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else if (c is '\r' or '\n')
                {
                    // A line break inside quotes belongs to the field.
                    if (crlf)
                    {
                        i++;
                    }

                    field.Append('\n');
                    line++;
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            if (c == '"' && !started)
            {
                field.Clear();
                quoted = true;
                started = true;
            }
            else if (c == separator)
            {
                EndField();
            }
            else if (c is '\r' or '\n')
            {
                if (crlf)
                {
                    i++;
                }

                EndRecord();
                line++;
                recordLine = line;
            }
            else
            {
                field.Append(c);

                if (!char.IsWhiteSpace(c))
                {
                    started = true;
                }
            }
        }

        if (started || field.Length > 0 || fields.Count > 0)
        {
            EndRecord();
        }

        return records;
    }

    private static List<CsvRecord> TableOf(List<CsvRecord> records)
    {
        if (records.Count == 0 || records[^1].Fields.Count < 2)
        {
            return new List<CsvRecord>();
        }

        var width = records[^1].Fields.Count;
        var start = records.Count - 1;

        while (start > 0 && records[start - 1].Fields.Count == width)
        {
            start--;
        }

        return records.GetRange(start, records.Count - start);
    }
}
```

- [ ] **Step 4: Write money and dates**

`BillsMinimalApi/Importing/ImportValues.cs`:

```csharp
using System.Globalization;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Importing;

/// <summary>Money and dates as Canadian banks write them, English or French.</summary>
public static class ImportValues
{
    /// <summary>Month names, English and French, full or short, upper case and
    /// without accents (see <see cref="ImportText.Fold"/>).</summary>
    private static readonly Dictionary<string, int> Months = new(StringComparer.Ordinal)
    {
        ["JAN"] = 1, ["JANUARY"] = 1, ["JANV"] = 1, ["JANVIER"] = 1,
        ["FEB"] = 2, ["FEBRUARY"] = 2, ["FEV"] = 2, ["FEVR"] = 2, ["FEVRIER"] = 2,
        ["MAR"] = 3, ["MARCH"] = 3, ["MARS"] = 3,
        ["APR"] = 4, ["APRIL"] = 4, ["AVR"] = 4, ["AVRIL"] = 4,
        ["MAY"] = 5, ["MAI"] = 5,
        ["JUN"] = 6, ["JUNE"] = 6, ["JUIN"] = 6,
        ["JUL"] = 7, ["JULY"] = 7, ["JUIL"] = 7, ["JUILLET"] = 7,
        ["AUG"] = 8, ["AUGUST"] = 8, ["AOU"] = 8, ["AOUT"] = 8,
        ["SEP"] = 9, ["SEPT"] = 9, ["SEPTEMBER"] = 9, ["SEPTEMBRE"] = 9,
        ["OCT"] = 10, ["OCTOBER"] = 10, ["OCTOBRE"] = 10,
        ["NOV"] = 11, ["NOVEMBER"] = 11, ["NOVEMBRE"] = 11,
        ["DEC"] = 12, ["DECEMBER"] = 12, ["DECEMBRE"] = 12,
    };

    private static readonly char[] DateSeparators = { '/', '-', ' ', ',' };

    private static readonly char[] DecimalPoints = { '.', ',' };

    /// <summary>
    /// An amount, with or without "$" or "CAD", thousands separators (comma,
    /// point or space), and a negative written as a leading or trailing minus
    /// or in parentheses. The last point or comma is the decimal point when one
    /// or two digits follow it; any other is a thousands separator. At most ten
    /// digits before the point, so account numbers are not money.
    /// </summary>
    public static bool TryReadMoney(string text, out decimal amount)
    {
        amount = 0m;

        var s = text.Trim();
        var negative = false;

        if (s.Length > 1 && s[0] == '(' && s[^1] == ')')
        {
            negative = true;
            s = s[1..^1];
        }

        s = s.Replace("CAD", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("$", string.Empty)
            .Replace(" ", string.Empty)
            .Replace(" ", string.Empty)
            .Replace(" ", string.Empty);

        if (s.EndsWith('-'))
        {
            negative = true;
            s = s[..^1];
        }
        else if (s.StartsWith('-'))
        {
            negative = true;
            s = s[1..];
        }
        else if (s.StartsWith('+'))
        {
            s = s[1..];
        }

        var point = s.LastIndexOfAny(DecimalPoints);
        var cents = point >= 0 && s.Length - point - 1 is 1 or 2 ? s[(point + 1)..] : string.Empty;
        var whole = (cents.Length > 0 ? s[..point] : s).Replace(",", string.Empty).Replace(".", string.Empty);

        if ((whole.Length == 0 && cents.Length == 0)
            || whole.Length > 10
            || !whole.All(char.IsAsciiDigit)
            || !cents.All(char.IsAsciiDigit))
        {
            return false;
        }

        amount = decimal.Parse(
            $"{(whole.Length == 0 ? "0" : whole)}.{(cents.Length == 0 ? "0" : cents)}",
            CultureInfo.InvariantCulture);

        if (negative)
        {
            amount = -amount;
        }

        return true;
    }

    /// <summary>Reads as a date in either day/month order.</summary>
    public static bool LooksLikeDate(string text) =>
        TryReadDate(text, DateOrder.MonthDayYear, out _) || TryReadDate(text, DateOrder.DayMonthYear, out _);

    /// <summary>A numeric date that starts with its year: 2026-12-03, 20261203.</summary>
    public static bool IsYearFirst(string text)
    {
        var s = text.Trim();
        return (s.Length == 8 && s.All(char.IsAsciiDigit)) || NumericParts(s) is { } parts && parts[0].Length == 4;
    }

    /// <summary>
    /// The first two parts of a numeric date with the year last — 12/03/2026,
    /// 3-12-26 — for deciding which is the day. Null for any other value.
    /// </summary>
    public static (int First, int Second)? DayMonthParts(string text)
    {
        if (NumericParts(text.Trim()) is not { } parts
            || parts[0].Length > 2
            || parts[1].Length > 2
            || parts[2].Length is not (2 or 4))
        {
            return null;
        }

        return (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// 2026-12-03, 2026/12/03, 12/03/2026, 3/12/2026, 12-03-2026, 20261203,
    /// Dec 3, 2026, 03 Dec 2026, 3-Dec-2026, and the same with two-digit years
    /// (20xx). <paramref name="order"/> decides numeric dates with the year
    /// last; year-first dates are always year/month/day. The date is UTC midnight.
    /// </summary>
    public static bool TryReadDate(string text, DateOrder order, out DateTime date)
    {
        date = default;

        var s = text.Trim();

        if (s.Length == 8 && s.All(char.IsAsciiDigit))
        {
            return Make(Int(s[..4]), Int(s[4..6]), Int(s[6..]), out date);
        }

        if (NumericParts(s) is { } numbers)
        {
            if (numbers[0].Length == 4)
            {
                return numbers[1].Length <= 2 && numbers[2].Length <= 2
                    && Make(Int(numbers[0]), Int(numbers[1]), Int(numbers[2]), out date);
            }

            if (numbers[0].Length > 2 || numbers[1].Length > 2 || numbers[2].Length is not (2 or 4))
            {
                return false;
            }

            var year = Year(numbers[2]);

            return order == DateOrder.DayMonthYear
                ? Make(year, Int(numbers[1]), Int(numbers[0]), out date)
                : Make(year, Int(numbers[0]), Int(numbers[1]), out date);
        }

        // A month name: "Dec 3, 2026", "03 Dec 2026", "3-Dec-26". The year is last.
        var parts = s.Split(DateSeparators, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length != 3)
        {
            return false;
        }

        var monthAt = Array.FindIndex(parts, p => MonthOf(p) is not null);

        if (monthAt is < 0 or 2)
        {
            return false;
        }

        var others = parts.Where((_, i) => i != monthAt).ToArray();
        var (dayText, yearText) = (others[0], others[1]);

        if (!dayText.All(char.IsAsciiDigit) || dayText.Length > 2
            || !yearText.All(char.IsAsciiDigit) || yearText.Length is not (2 or 4))
        {
            return false;
        }

        return Make(Year(yearText), MonthOf(parts[monthAt])!.Value, Int(dayText), out date);
    }

    private static string[]? NumericParts(string s)
    {
        var parts = s.Split(DateSeparators, StringSplitOptions.RemoveEmptyEntries);

        return parts.Length == 3 && parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit)) ? parts : null;
    }

    private static int? MonthOf(string word) =>
        Months.TryGetValue(ImportText.Fold(word).TrimEnd('.'), out var month) ? month : null;

    private static int Int(string digits) => int.Parse(digits, CultureInfo.InvariantCulture);

    private static int Year(string digits) => digits.Length == 2 ? 2000 + Int(digits) : Int(digits);

    private static bool Make(int year, int month, int day, out DateTime date)
    {
        date = default;

        if (year is < 1900 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        date = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc);
        return true;
    }
}
```

- [ ] **Step 5: Write the word rules**

`BillsMinimalApi/Importing/ImportText.cs`:

```csharp
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Importing;

/// <summary>What the import makes of a row's description: words to match,
/// a store name, the key it learns by, and its fingerprint.</summary>
public static class ImportText
{
    public const int MaxKeyLength = 60;

    private static readonly HashSet<string> Provinces = new(StringComparer.Ordinal)
    {
        "AB", "BC", "MB", "NB", "NL", "NS", "NT", "NU", "ON", "PE", "QC", "SK", "YT",
    };

    /// <summary>Upper case, accents dropped: "Café" is "CAFE".</summary>
    public static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var kept = new StringBuilder(decomposed.Length);

        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                kept.Append(c);
            }
        }

        return kept.ToString().ToUpperInvariant();
    }

    /// <summary>Runs of whitespace as one space, trimmed.</summary>
    public static string Collapse(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The description as fingerprints and occurrences count it:
    /// upper case, whitespace collapsed.</summary>
    public static string Normalize(string description) => Collapse(description).ToUpperInvariant();

    /// <summary>The runs of letters and digits, folded.</summary>
    public static IReadOnlyList<string> Words(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();

        foreach (var c in Fold(text))
        {
            if (char.IsLetterOrDigit(c))
            {
                word.Append(c);
            }
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }

        if (word.Length > 0)
        {
            words.Add(word.ToString());
        }

        return words;
    }

    /// <summary>The phrase's words appear as whole words, in order: "THANK YOU".</summary>
    public static bool HasPhrase(IReadOnlyList<string> words, string phrase)
    {
        var wanted = phrase.Split(' ');

        for (var i = 0; i + wanted.Length <= words.Count; i++)
        {
            var match = true;

            for (var j = 0; j < wanted.Length && match; j++)
            {
                match = words[i + j] == wanted[j];
            }

            if (match)
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasAny(IReadOnlyList<string> words, IEnumerable<string> phrases) =>
        phrases.Any(phrase => HasPhrase(words, phrase));

    /// <summary>A word of at least three letters, digits removed, appears in both.</summary>
    public static bool SharesWord(string a, string b) => Significant(a).Overlaps(Significant(b));

    private static HashSet<string> Significant(string text) =>
        Words(text)
            .Select(w => new string(w.Where(c => !char.IsAsciiDigit(c)).ToArray()))
            .Where(w => w.Length >= 3)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// What a row learns by: the first two words, upper case, accents and
    /// digits dropped. "TIM HORTONS #1234 TORONTO ON" and the store name
    /// "Tim Hortons" are both "TIM HORTONS".
    /// </summary>
    public static string Key(string text)
    {
        var words = new List<string>(2);
        var word = new StringBuilder();

        foreach (var c in Fold(text))
        {
            if (char.IsAsciiDigit(c))
            {
                continue;
            }

            if (char.IsLetter(c))
            {
                word.Append(c);
                continue;
            }

            if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();

                if (words.Count == 2)
                {
                    break;
                }
            }
        }

        if (word.Length > 0 && words.Count < 2)
        {
            words.Add(word.ToString());
        }

        var key = string.Join(' ', words);
        return key.Length > MaxKeyLength ? key[..MaxKeyLength] : key;
    }

    /// <summary>
    /// The store name for a new row: words that are only digits, or "#" and
    /// digits, removed; a trailing province or territory code removed; each word
    /// capitalised with the rest lower case; cut at 255 characters.
    /// "LOBLAWS 1029 TORONTO ON" is "Loblaws Toronto".
    /// </summary>
    public static string StoreName(string description)
    {
        var words = description
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !IsNumber(w))
            .ToList();

        if (words.Count > 1 && Provinces.Contains(words[^1].ToUpperInvariant()))
        {
            words.RemoveAt(words.Count - 1);
        }

        var name = words.Count == 0 ? Collapse(description) : string.Join(' ', words.Select(Capitalise));

        return name.Length > ImportLimits.MaxStoreNameLength
            ? name[..ImportLimits.MaxStoreNameLength].TrimEnd()
            : name;
    }

    /// <summary>
    /// SHA-256, as lowercase hex, of
    /// <c>{date:yyyy-MM-dd}|{amount:0.00}|{normalized description}|{occurrence}</c>
    /// in the invariant culture. Unique per account, so a row already imported
    /// is known in any later file that covers its day.
    /// </summary>
    public static string Fingerprint(DateTime date, decimal amount, string description, int occurrence)
    {
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"{date:yyyy-MM-dd}|{amount:0.00}|{Normalize(description)}|{occurrence}");

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static bool IsNumber(string word) =>
        word.All(char.IsAsciiDigit) || (word.Length > 1 && word[0] == '#' && word[1..].All(char.IsAsciiDigit));

    private static string Capitalise(string word) =>
        char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();
}
```

- [ ] **Step 6: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~CsvTableTests|FullyQualifiedName~ImportValuesTests|FullyQualifiedName~ImportTextTests"`
Expected: PASS.

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: PASS, every test.

- [ ] **Step 7: Commit**

```bash
git add BillsMinimalApi/Importing/CsvTable.cs BillsMinimalApi/Importing/ImportValues.cs BillsMinimalApi/Importing/ImportText.cs tests/BillsMinimalApi.UnitTests/CsvTableTests.cs tests/BillsMinimalApi.UnitTests/ImportValuesTests.cs tests/BillsMinimalApi.UnitTests/ImportTextTests.cs
git commit -m "Read bank CSV files into tables, money and dates the way Canadian banks write them, and turn descriptions into words, store names, keys and fingerprints" -- BillsMinimalApi/Importing/CsvTable.cs BillsMinimalApi/Importing/ImportValues.cs BillsMinimalApi/Importing/ImportText.cs tests/BillsMinimalApi.UnitTests/CsvTableTests.cs tests/BillsMinimalApi.UnitTests/ImportValuesTests.cs tests/BillsMinimalApi.UnitTests/ImportTextTests.cs
git status --short
```

Expected `git status --short`: exactly the two lines in Global Constraints.

---

### Task 4: Recognising the columns, and reading the rows

**Files:**
- Create: `BillsMinimalApi/Importing/LayoutGuess.cs`
- Create: `BillsMinimalApi/Importing/BankRowReader.cs`
- Test: `tests/BillsMinimalApi.UnitTests/LayoutGuessTests.cs`
- Test: `tests/BillsMinimalApi.UnitTests/BankRowReaderTests.cs`
- Test: `tests/BillsMinimalApi.UnitTests/BankSampleTests.cs`

**Interfaces:**
- Consumes: `CsvTable`, `CsvRecord`, `ImportValues`, `ImportText` (Task 3); `ImportLayout`,
  `ImportColumn`, `DateOrder`, `ImportLimits` (Task 2).
- Produces (namespace `BillsMinimalApi.Importing`):
  - `static class LayoutGuess`:
    - `bool HasHeader(CsvTable table)`;
    - `string Signature(CsvTable table)`;
    - `List<ImportColumn> Columns(CsvTable table)`;
    - `DateOrder DecideOrder(IEnumerable<string> dates, DateOrder? saved)`;
    - `ImportLayout? Guess(CsvTable table, DateOrder? savedOrder)`;
  - `sealed record BankFileRow(int Line, DateTime Date, decimal Amount, string Description, int Occurrence)`;
  - `sealed record BankFile(IReadOnlyList<BankFileRow> Rows, IReadOnlyList<int> Unreadable)`;
  - `static class BankRowReader`: `BankFile Read(CsvTable table, ImportLayout layout)`.

- [ ] **Step 1: Write the failing tests**

`tests/BillsMinimalApi.UnitTests/LayoutGuessTests.cs`:

```csharp
using System.Text;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// Recognising the columns: values decide first, header names break ties.
/// </summary>
public sealed class LayoutGuessTests
{
    private static CsvTable Table(string text) => CsvTable.Read(Encoding.UTF8.GetBytes(text))!;

    private static ImportLayout Guess(string text, DateOrder? saved = null) => LayoutGuess.Guess(Table(text), saved)!;

    [Fact]
    public void A_file_with_a_header()
    {
        var layout = Guess(
            "Date,Description,Amount\n"
            + "12/03/2026,COFFEE,-4.35\n"
            + "12/04/2026,TEA,-3.10\n"
            + "12/05/2026,PAY,2000.00\n");

        Assert.True(layout.HasHeader);
        Assert.Equal(3, layout.ColumnCount);
        Assert.Equal(0, layout.DateColumn);
        Assert.Equal(new[] { 1 }, layout.DescriptionColumns);
        Assert.Equal(2, layout.AmountColumn);
        Assert.True(layout.MoneyOutIsNegative);
        Assert.Equal("Date,Description,Amount", layout.Signature);
    }

    [Fact]
    public void A_file_without_a_header()
    {
        var layout = Guess("12/03/2026,COFFEE,4.35\n12/04/2026,TEA,3.10\n");

        Assert.False(layout.HasHeader);
        Assert.Equal("no header, 3 columns", layout.Signature);
        Assert.Equal(2, layout.AmountColumn);
    }

    [Fact]
    public void One_signed_column_with_purchases_positive()
    {
        var layout = Guess("12/03/2026,COFFEE,4.35\n12/04/2026,TEA,3.10\n12/05/2026,PAYMENT,-50.00\n");

        Assert.False(layout.MoneyOutIsNegative);
    }

    [Fact]
    public void On_a_tie_negative_is_money_out()
    {
        var layout = Guess("12/03/2026,COFFEE,4.35\n12/05/2026,PAYMENT,-50.00\n");

        Assert.True(layout.MoneyOutIsNegative);
    }

    [Theory]
    [InlineData(new[] { "25/11/2026", "03/12/2026" }, null, DateOrder.DayMonthYear)]
    [InlineData(new[] { "11/25/2026", "12/03/2026" }, null, DateOrder.MonthDayYear)]
    [InlineData(new[] { "11/10/2026", "12/03/2026" }, DateOrder.DayMonthYear, DateOrder.DayMonthYear)]
    [InlineData(new[] { "11/10/2026", "12/03/2026" }, null, DateOrder.MonthDayYear)]
    [InlineData(new[] { "2026-12-03", "2026-12-04" }, null, DateOrder.YearMonthDay)]
    [InlineData(new[] { "Dec 3, 2026" }, null, DateOrder.MonthDayYear)]
    public void The_date_order(string[] dates, DateOrder? saved, DateOrder expected) =>
        Assert.Equal(expected, LayoutGuess.DecideOrder(dates, saved));

    [Fact]
    public void A_named_debit_and_credit_pair()
    {
        var layout = Guess(
            "Date,Description,Debit,Credit\n"
            + "12/03/2026,COFFEE,4.35,\n"
            + "12/04/2026,PAY,,2000.00\n");

        Assert.Null(layout.AmountColumn);
        Assert.Equal(2, layout.MoneyOutColumn);
        Assert.Equal(3, layout.MoneyInColumn);
    }

    [Fact]
    public void A_balance_is_ignored_by_its_name()
    {
        var layout = Guess(
            "Date,Description,Amount,Balance\n"
            + "12/03/2026,COFFEE,-4.35,10.00\n"
            + "12/04/2026,TEA,-3.10,99.00\n"
            + "12/05/2026,PAY,2000.00,5.00\n");

        Assert.Equal(2, layout.AmountColumn);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(3));
    }

    [Fact]
    public void A_balance_is_ignored_by_its_running_sum_even_before_the_amount()
    {
        var layout = Guess(
            "12/01/2026,COFFEE,95.65,-4.35\n"
            + "12/02/2026,TEA,92.55,-3.10\n"
            + "12/03/2026,PAY,192.55,100.00\n");

        Assert.Equal(3, layout.AmountColumn);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(2));
    }

    [Fact]
    public void Of_two_date_columns_the_transaction_date_wins()
    {
        var layout = Guess(
            "Posting Date,Transaction Date,Description,Amount\n"
            + "12/04/2026,12/03/2026,COFFEE,-4.35\n"
            + "12/05/2026,12/04/2026,TEA,-3.10\n");

        Assert.Equal(1, layout.DateColumn);
        Assert.Equal(new[] { 2 }, layout.DescriptionColumns);
    }

    [Fact]
    public void Of_two_unnamed_date_columns_the_first_wins()
    {
        var layout = Guess("12/03/2026,12/04/2026,COFFEE,-4.35\n12/04/2026,12/05/2026,TEA,-3.10\n");

        Assert.Equal(0, layout.DateColumn);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(1));
    }

    [Fact]
    public void A_column_the_same_on_every_row_is_ignored_from_three_rows()
    {
        var layout = Guess(
            "12/03/2026,Chequing,COFFEE,-4.35\n"
            + "12/04/2026,Chequing,TEA,-3.10\n"
            + "12/05/2026,Chequing,PAY,2000.00\n");

        Assert.Equal(new[] { 2 }, layout.DescriptionColumns);
    }

    [Fact]
    public void A_file_with_no_dates_or_no_money_has_no_layout()
    {
        Assert.Null(LayoutGuess.Guess(Table("Name,Amount\nCOFFEE,4.35\nTEA,3.10\n"), null));
        Assert.Null(LayoutGuess.Guess(Table("Date,Name\n12/03/2026,COFFEE\n12/04/2026,TEA\n"), null));
        Assert.Null(LayoutGuess.Guess(Table("Date,Description,Amount\n"), null));
    }

    [Fact]
    public void Columns_have_their_header_and_first_value()
    {
        var columns = LayoutGuess.Columns(Table("Date,,Amount\n12/03/2026,,4.35\n12/04/2026,TEA,3.10\n"));

        Assert.Equal(new[] { "Date", "Column 2", "Amount" }, columns.Select(c => c.Header));
        Assert.Equal(new[] { "12/03/2026", "TEA", "4.35" }, columns.Select(c => c.Sample));
        Assert.Equal(new[] { 0, 1, 2 }, columns.Select(c => c.Index));
    }

    [Fact]
    public void The_same_header_gives_the_same_signature_and_another_does_not()
    {
        var first = LayoutGuess.Signature(Table("Date,Description,Amount\n12/03/2026,COFFEE,-4.35\n"));
        var later = LayoutGuess.Signature(Table("Date,Description,Amount\n01/09/2027,TEA,-3.10\n"));
        var other = LayoutGuess.Signature(Table("Date,Details,Amount\n12/03/2026,COFFEE,-4.35\n"));

        Assert.Equal(first, later);
        Assert.NotEqual(first, other);
    }
}
```

`tests/BillsMinimalApi.UnitTests/BankRowReaderTests.cs`:

```csharp
using System.Text;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>A table and a layout to rows: amounts signed money-out positive,
/// occurrences counted, and the lines that could not be read.</summary>
public sealed class BankRowReaderTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static BankFile Read(string text)
    {
        var table = CsvTable.Read(Encoding.UTF8.GetBytes(text))!;
        return BankRowReader.Read(table, LayoutGuess.Guess(table, null)!);
    }

    [Fact]
    public void Money_out_is_positive_and_money_in_negative()
    {
        var file = Read("Date,Description,Amount\n12/03/2026,COFFEE,-4.35\n12/04/2026,TEA,-3.10\n12/05/2026,PAY,2000.00\n");

        Assert.Equal(new[] { 4.35m, 3.10m, -2000.00m }, file.Rows.Select(r => r.Amount));
    }

    [Fact]
    public void A_pair_gives_money_out_positive_and_money_in_negative()
    {
        var file = Read("Date,Description,Debit,Credit\n12/03/2026,COFFEE,4.35,\n12/04/2026,PAY,,2000.00\n");

        Assert.Equal(new[] { 4.35m, -2000.00m }, file.Rows.Select(r => r.Amount));
    }

    [Fact]
    public void Rows_that_cannot_be_read_are_listed_by_line()
    {
        var file = Read(
            "Date,Description,Amount\n"
            + "12/03/2026,COFFEE,-4.35\n"
            + "someday,TEA,-3.10\n"
            + "12/05/2026,LUNCH,lots\n"
            + "12/06/2026,NOTHING,0.00\n"
            + "12/07/2026,,-9.00\n"
            + "12/08/2026,DINNER,-30.00\n");

        Assert.Equal(new[] { 3, 4, 5, 6 }, file.Unreadable);
        Assert.Equal(new[] { 2, 7 }, file.Rows.Select(r => r.Line));
    }

    [Fact]
    public void Identical_rows_are_counted_as_occurrences()
    {
        var file = Read(
            "Date,Description,Amount\n"
            + "12/03/2026,COFFEE,-4.35\n"
            + "12/03/2026,coffee ,-4.35\n"
            + "12/03/2026,COFFEE,-2.00\n");

        Assert.Equal(new[] { 1, 2, 1 }, file.Rows.Select(r => r.Occurrence));
    }

    [Fact]
    public void Descriptions_are_joined_collapsed_and_cut_at_500()
    {
        var file = Read(
            "Date,Description 1,Description 2,Amount\n"
            + $"12/03/2026,TIM HORTONS  #1234,TORONTO ON,-4.35\n"
            + $"12/04/2026,{new string('A', 600)},,-3.10\n");

        Assert.Equal("TIM HORTONS #1234 TORONTO ON", file.Rows[0].Description);
        Assert.Equal(D(2026, 12, 3), file.Rows[0].Date);
        Assert.Equal(500, file.Rows[1].Description.Length);
    }
}
```

`tests/BillsMinimalApi.UnitTests/BankSampleTests.cs`:

```csharp
using System.Text;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// Made-up files shaped like what RBC, TD, Scotiabank, BMO and CIBC exports
/// are generally known to look like, and one with French headers, each read
/// end to end. The live check confirms the shapes against real files.
/// </summary>
public sealed class BankSampleTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static (ImportLayout Layout, BankFile File) ReadAll(byte[] bytes)
    {
        var table = CsvTable.Read(bytes)!;
        var layout = LayoutGuess.Guess(table, null)!;
        return (layout, BankRowReader.Read(table, layout));
    }

    private static (ImportLayout Layout, BankFile File) ReadAll(string text) => ReadAll(Encoding.UTF8.GetBytes(text));

    private static void AssertRow(BankFileRow row, int line, DateTime date, decimal amount, string description)
    {
        Assert.Equal(line, row.Line);
        Assert.Equal(date, row.Date);
        Assert.Equal(amount, row.Amount);
        Assert.Equal(description, row.Description);
    }

    [Fact]
    public void Rbc_chequing()
    {
        var (layout, file) = ReadAll(
            "\"Account Type\",\"Account Number\",\"Transaction Date\",\"Cheque Number\",\"Description 1\",\"Description 2\",\"CAD$\",\"USD$\"\n"
            + "\"Chequing\",\"00102-1234567\",\"12/1/2026\",\"\",\"PAYROLL DEPOSIT\",\"MAPLE CORP\",2150.00,\n"
            + "\"Chequing\",\"00102-1234567\",\"12/3/2026\",\"\",\"TIM HORTONS #1234\",\"TORONTO ON\",-4.35,\n"
            + "\"Chequing\",\"00102-1234567\",\"12/4/2026\",\"\",\"LOBLAWS 1029\",\"TORONTO ON\",-84.12,\n"
            + "\"Chequing\",\"00102-1234567\",\"12/14/2026\",\"\",\"BILL PAYMENT\",\"ROGERS\",-85.00,\n");

        Assert.True(layout.HasHeader);
        Assert.Equal(2, layout.DateColumn);
        Assert.Equal(new[] { 4, 5 }, layout.DescriptionColumns);
        Assert.Equal(6, layout.AmountColumn);
        Assert.True(layout.MoneyOutIsNegative);
        Assert.Equal(DateOrder.MonthDayYear, layout.DateOrder);

        Assert.Equal(4, file.Rows.Count);
        AssertRow(file.Rows[0], 2, D(2026, 12, 1), -2150.00m, "PAYROLL DEPOSIT MAPLE CORP");
        AssertRow(file.Rows[1], 3, D(2026, 12, 3), 4.35m, "TIM HORTONS #1234 TORONTO ON");
        AssertRow(file.Rows[3], 5, D(2026, 12, 14), 85.00m, "BILL PAYMENT ROGERS");
    }

    [Fact]
    public void Td_credit_card_with_a_balance()
    {
        var (layout, file) = ReadAll(
            "12/02/2026,AMAZON.CA*AB12C3,42.99,,1042.99\n"
            + "12/03/2026,TIM HORTONS #1234 TORONTO ON,4.35,,1047.34\n"
            + "12/05/2026,PAYMENT - THANK YOU,,500.00,547.34\n"
            + "12/09/2026,AMAZON.CA*AB12C3,,42.99,504.35\n");

        Assert.False(layout.HasHeader);
        Assert.Equal("no header, 5 columns", layout.Signature);
        Assert.Equal(new[] { 1 }, layout.DescriptionColumns);
        Assert.Equal(2, layout.MoneyOutColumn);
        Assert.Equal(3, layout.MoneyInColumn);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(4));

        Assert.Equal(new[] { 42.99m, 4.35m, -500.00m, -42.99m }, file.Rows.Select(r => r.Amount));
        AssertRow(file.Rows[2], 3, D(2026, 12, 5), -500.00m, "PAYMENT - THANK YOU");
    }

    [Fact]
    public void Scotiabank_chequing()
    {
        var (layout, file) = ReadAll(
            "12/01/2026,2150.00,-,DEPOSIT,PAYROLL MAPLE CORP\n"
            + "12/03/2026,-4.35,-,POS PURCHASE,TIM HORTONS #1234 TORONTO ON\n"
            + "12/04/2026,-84.12,-,POS PURCHASE,LOBLAWS 1029 TORONTO ON\n"
            + "12/05/2026,-500.00,-,TRANSFER,TO VISA\n");

        Assert.Equal(1, layout.AmountColumn);
        Assert.Equal(new[] { 3, 4 }, layout.DescriptionColumns);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(2));

        AssertRow(file.Rows[1], 2, D(2026, 12, 3), 4.35m, "POS PURCHASE TIM HORTONS #1234 TORONTO ON");
        AssertRow(file.Rows[0], 1, D(2026, 12, 1), -2150.00m, "DEPOSIT PAYROLL MAPLE CORP");
    }

    [Fact]
    public void Bmo_credit_card_with_lines_above_the_table()
    {
        var (layout, file) = ReadAll(
            "Following data is valid as of 20261210093015 (Year/Month/Day/Hour/Minute/Second)\n"
            + "\n"
            + "Item #,Card #,Transaction Date,Posting Date,Transaction Amount,Description\n"
            + "1,'4520********1234',20261202,20261203,42.99,AMAZON.CA*AB12C3\n"
            + "2,'4520********1234',20261203,20261204,4.35,TIM HORTONS #1234 TORONTO ON\n"
            + "3,'4520********1234',20261204,20261205,84.12,LOBLAWS 1029 TORONTO ON\n"
            + "4,'4520********1234',20261205,20261205,-500.00,PAYMENT RECEIVED - THANK YOU\n"
            + "5,'4520********1234',20261208,20261209,-42.99,AMAZON.CA*AB12C3\n");

        Assert.True(layout.HasHeader);
        Assert.Equal(2, layout.DateColumn);
        Assert.Equal(4, layout.AmountColumn);
        Assert.False(layout.MoneyOutIsNegative);
        Assert.Equal(new[] { 5 }, layout.DescriptionColumns);
        Assert.Equal(DateOrder.YearMonthDay, layout.DateOrder);

        Assert.Equal(5, file.Rows.Count);
        AssertRow(file.Rows[0], 4, D(2026, 12, 2), 42.99m, "AMAZON.CA*AB12C3");
        AssertRow(file.Rows[3], 7, D(2026, 12, 5), -500.00m, "PAYMENT RECEIVED - THANK YOU");
    }

    [Fact]
    public void Cibc_chequing()
    {
        var (layout, file) = ReadAll(
            "2026-12-01,PAYROLL DEPOSIT MAPLE CORP,,2150.00\n"
            + "2026-12-03,TIM HORTONS #1234 TORONTO ON,4.35,\n"
            + "2026-12-04,LOBLAWS 1029 TORONTO ON,84.12,\n"
            + "2026-12-05,INTERNET BILL PAY ROGERS,85.00,\n");

        Assert.Equal(2, layout.MoneyOutColumn);
        Assert.Equal(3, layout.MoneyInColumn);
        Assert.Equal(DateOrder.YearMonthDay, layout.DateOrder);
        Assert.Equal(new[] { -2150.00m, 4.35m, 84.12m, 85.00m }, file.Rows.Select(r => r.Amount));
    }

    [Fact]
    public void Cibc_credit_card_with_masked_card_numbers()
    {
        var (layout, file) = ReadAll(
            "2026-12-02,AMAZON.CA*AB12C3,42.99,,4500********1234\n"
            + "2026-12-03,TIM HORTONS #1234 TORONTO ON,4.35,,4500********5678\n"
            + "2026-12-05,PAYMENT THANK YOU/PAIEMENT MERCI,,500.00,4500********1234\n");

        Assert.Equal(new[] { 1 }, layout.DescriptionColumns);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(4));
        Assert.Equal("PAYMENT THANK YOU/PAIEMENT MERCI", file.Rows[2].Description);
    }

    [Fact]
    public void French_headers_in_windows_1252_with_decimal_commas()
    {
        var bytes = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes(
            "Date de l'opération;Description;Retrait;Dépôt;Solde\n"
            + "2026-12-01;DÉPÔT PAIE MAPLE CORP;;2150,00;3150,00\n"
            + "2026-12-03;TIM HORTONS #1234 MONTRÉAL QC;4,35;;3145,65\n"
            + "2026-12-04;MÉTRO 123 MONTRÉAL QC;84,12;;3061,53\n");

        var (layout, file) = ReadAll(bytes);

        Assert.True(layout.HasHeader);
        Assert.Equal(2, layout.MoneyOutColumn);
        Assert.Equal(3, layout.MoneyInColumn);
        Assert.Equal(ColumnRole.Ignore, layout.RoleOf(4));

        AssertRow(file.Rows[0], 2, D(2026, 12, 1), -2150.00m, "DÉPÔT PAIE MAPLE CORP");
        AssertRow(file.Rows[2], 4, D(2026, 12, 4), 84.12m, "MÉTRO 123 MONTRÉAL QC");
        Assert.Equal("Métro Montréal", ImportText.StoreName(file.Rows[2].Description));
    }
}
```

- [ ] **Step 2: Run the tests to see them fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~LayoutGuessTests|FullyQualifiedName~BankRowReaderTests|FullyQualifiedName~BankSampleTests"`
Expected: FAIL to compile (`LayoutGuess`, `BankRowReader` do not exist).

- [ ] **Step 3: Write the column recogniser**

`BillsMinimalApi/Importing/LayoutGuess.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Importing;

/// <summary>
/// Recognises a bank file's columns. Values decide first; header names break
/// ties. In order:
/// <list type="number">
/// <item>the date column: at least 90% of rows hold a date; of two, the one
/// named Transaction (or Opération), otherwise the first;</item>
/// <item>columns ignored before the amount is decided: empty, named for
/// another currency, a balance (by name or running sum), the same on every row
/// (text, from three rows), only digits, *, X and dashes, or named Account,
/// Type, Card or Cheque (or Compte, Carte, Chèque);</item>
/// <item>the amount: a named Debit/Credit pair, else two money columns never
/// both filled and each filled somewhere (the left one money out), else one
/// signed column (one named Amount or Montant first);</item>
/// <item>the description: every other text column, in order.</item>
/// </list>
/// </summary>
public static class LayoutGuess
{
    /// <summary>The share of rows that must hold a date.</summary>
    public const double DateShare = 0.9;

    /// <summary>The share of a column's filled values that must be money.</summary>
    public const double MoneyShare = 0.9;

    private static readonly string[] OtherCurrency = { "USD", "US$" };
    private static readonly string[] BalanceNames = { "BALANCE", "SOLDE" };
    private static readonly string[] NumberNames = { "ACCOUNT", "TYPE", "CARD", "CHEQUE", "COMPTE", "CARTE" };
    private static readonly string[] MoneyOutNames = { "DEBIT", "WITHDRAWAL", "RETRAIT" };
    private static readonly string[] MoneyInNames = { "CREDIT", "DEPOSIT", "DEPOT" };
    private static readonly string[] AmountNames = { "AMOUNT", "MONTANT" };
    private static readonly string[] TransactionNames = { "TRANSACTION", "OPERATION" };

    /// <summary>The first record is a header when none of its values reads as
    /// a date or an amount.</summary>
    public static bool HasHeader(CsvTable table) =>
        table.Records[0].Fields.All(f => !ImportValues.LooksLikeDate(f) && !ImportValues.TryReadMoney(f, out _));

    /// <summary>The header as read, fields joined with commas, or
    /// "no header, N columns". A later file with the same signature reuses the
    /// account's layout.</summary>
    public static string Signature(CsvTable table) =>
        HasHeader(table) ? string.Join(",", table.Records[0].Fields) : $"no header, {table.ColumnCount} columns";

    /// <summary>Each column's header (or "Column N") and first value, for the
    /// confirm step.</summary>
    public static List<ImportColumn> Columns(CsvTable table)
    {
        var hasHeader = HasHeader(table);
        var rows = table.Records.Skip(hasHeader ? 1 : 0).ToList();

        return Enumerable.Range(0, table.ColumnCount)
            .Select(c => new ImportColumn
            {
                Index = c,
                Header = hasHeader && table.Records[0].Fields[c].Length > 0
                    ? table.Records[0].Fields[c]
                    : $"Column {c + 1}",
                Sample = rows.Select(r => r.Fields[c]).FirstOrDefault(v => v.Length > 0) ?? string.Empty,
            })
            .ToList();
    }

    /// <summary>
    /// Day/month/year when any date's first part is above 12; month/day/year
    /// when any second part is; year/month/day for year-first dates; otherwise
    /// the account's saved order, and month/day/year on its first import.
    /// </summary>
    public static DateOrder DecideOrder(IEnumerable<string> dates, DateOrder? saved)
    {
        var values = dates.ToList();
        var parts = values
            .Select(ImportValues.DayMonthParts)
            .Where(p => p is not null)
            .Select(p => p!.Value)
            .ToList();

        if (parts.Any(p => p.First > 12))
        {
            return DateOrder.DayMonthYear;
        }

        if (parts.Any(p => p.Second > 12))
        {
            return DateOrder.MonthDayYear;
        }

        if (parts.Count == 0 && values.Any(ImportValues.IsYearFirst))
        {
            return DateOrder.YearMonthDay;
        }

        return saved ?? DateOrder.MonthDayYear;
    }

    /// <summary>The layout of a file, or null when it has no rows, no date
    /// column, no money column or no description.</summary>
    public static ImportLayout? Guess(CsvTable table, DateOrder? savedOrder)
    {
        var hasHeader = HasHeader(table);
        var headers = hasHeader ? table.Records[0].Fields : null;
        var rows = table.Records.Skip(hasHeader ? 1 : 0).Select(r => r.Fields).ToList();
        var width = table.ColumnCount;

        if (rows.Count == 0)
        {
            return null;
        }

        bool Named(int column, string[] words)
        {
            if (headers is null)
            {
                return false;
            }

            var header = ImportText.Fold(headers[column]);
            return words.Any(w => header.Contains(w, StringComparison.Ordinal));
        }

        List<string> Values(int column) => rows.Select(r => r[column]).ToList();

        List<string> Filled(int column) => rows.Select(r => r[column]).Where(v => v.Length > 0).ToList();

        bool IsMoney(int column)
        {
            var filled = Filled(column);
            return filled.Count > 0
                && filled.Count(v => ImportValues.TryReadMoney(v, out _)) >= MoneyShare * filled.Count;
        }

        var dateColumns = Enumerable.Range(0, width)
            .Where(c => Values(c).Count(ImportValues.LooksLikeDate) >= DateShare * rows.Count)
            .ToList();

        if (dateColumns.Count == 0)
        {
            return null;
        }

        var dateColumn = dateColumns.FirstOrDefault(c => Named(c, TransactionNames), dateColumns[0]);
        var others = Enumerable.Range(0, width).Except(dateColumns).ToList();

        var ignored = others
            .Where(c => Filled(c).Count == 0
                || Named(c, OtherCurrency)
                || Named(c, BalanceNames)
                || Named(c, NumberNames)
                || (!IsMoney(c) && rows.Count >= 3 && Values(c).Distinct().Count() == 1)
                || (!IsMoney(c) && Filled(c).All(IsNumberLike)))
            .ToHashSet();

        var money = others.Where(c => !ignored.Contains(c) && IsMoney(c)).ToList();
        var balances = money.Where(c => IsRunningBalance(rows, c, money)).ToList();
        money.RemoveAll(balances.Contains);

        int? amountColumn = null;
        int? moneyOutColumn = null;
        int? moneyInColumn = null;

        var namedOut = money.Where(c => Named(c, MoneyOutNames)).ToList();
        var namedIn = money.Where(c => Named(c, MoneyInNames)).ToList();

        if (namedOut.Count > 0 && namedIn.Count > 0 && namedOut[0] != namedIn[0])
        {
            moneyOutColumn = namedOut[0];
            moneyInColumn = namedIn[0];
        }
        else if (UnnamedPair(rows, money) is { } pair)
        {
            moneyOutColumn = pair.Out;
            moneyInColumn = pair.In;
        }
        else if (money.Count > 0)
        {
            amountColumn = money.FirstOrDefault(c => Named(c, AmountNames), money[0]);
        }
        else
        {
            return null;
        }

        // Every remaining text column; leftover money columns are not text.
        var description = others.Where(c => !ignored.Contains(c) && !IsMoney(c)).ToList();

        if (description.Count == 0)
        {
            return null;
        }

        // With one signed column, the sign more rows use is money out, since
        // most rows are purchases; on a tie, negative.
        var moneyOutIsNegative = true;

        if (amountColumn is { } single)
        {
            var amounts = Values(single)
                .Select(v => ImportValues.TryReadMoney(v, out var amount) ? amount : 0m)
                .ToList();

            moneyOutIsNegative = amounts.Count(a => a < 0) >= amounts.Count(a => a > 0);
        }

        return new ImportLayout
        {
            HasHeader = hasHeader,
            ColumnCount = width,
            DateColumn = dateColumn,
            DescriptionColumns = description,
            AmountColumn = amountColumn,
            MoneyOutColumn = moneyOutColumn,
            MoneyInColumn = moneyInColumn,
            DateOrder = DecideOrder(Values(dateColumn), savedOrder),
            MoneyOutIsNegative = moneyOutIsNegative,
            Signature = Signature(table),
        };
    }

    /// <summary>Account, card and cheque numbers: only digits, *, X and dashes.</summary>
    private static bool IsNumberLike(string value) =>
        value.All(c => char.IsAsciiDigit(c) || c is '*' or 'X' or 'x' or '-');

    /// <summary>Two money columns never both filled on a row and each filled
    /// on some row: the left one is money out.</summary>
    private static (int Out, int In)? UnnamedPair(List<IReadOnlyList<string>> rows, List<int> money)
    {
        foreach (var left in money)
        {
            foreach (var right in money.Where(c => c > left))
            {
                if (rows.All(r => r[left].Length == 0 || r[right].Length == 0)
                    && rows.Any(r => r[left].Length > 0)
                    && rows.Any(r => r[right].Length > 0))
                {
                    return (left, right);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// A money column, filled on every row, in which each value is the
    /// previous one plus that row's amount — read from another money column, or
    /// from a pair as money in minus money out — in either sign convention and
    /// for rows oldest-first or newest-first.
    /// </summary>
    private static bool IsRunningBalance(List<IReadOnlyList<string>> rows, int column, List<int> money)
    {
        if (rows.Count < 2)
        {
            return false;
        }

        var balance = new decimal[rows.Count];

        for (var i = 0; i < rows.Count; i++)
        {
            if (!ImportValues.TryReadMoney(rows[i][column], out balance[i]))
            {
                return false;
            }
        }

        var changes = new List<decimal[]>();
        var candidates = money.Where(c => c != column).ToList();

        foreach (var a in candidates)
        {
            changes.Add(rows.Select(r => MoneyOrZero(r[a])).ToArray());

            foreach (var b in candidates.Where(c => c > a))
            {
                changes.Add(rows.Select(r => MoneyOrZero(r[b]) - MoneyOrZero(r[a])).ToArray());
            }
        }

        return changes.Any(change =>
            Steps(balance, i => change[i])
            || Steps(balance, i => -change[i])
            || Steps(balance, i => change[i - 1])
            || Steps(balance, i => -change[i - 1]));
    }

    private static bool Steps(decimal[] balance, Func<int, decimal> step) =>
        Enumerable.Range(1, balance.Length - 1).All(i => balance[i] - balance[i - 1] == step(i));

    private static decimal MoneyOrZero(string value) =>
        ImportValues.TryReadMoney(value, out var amount) ? amount : 0m;
}
```

- [ ] **Step 4: Write the row reader**

`BillsMinimalApi/Importing/BankRowReader.cs`:

```csharp
using System.Globalization;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Importing;

/// <summary>One row of a bank file, read. Money out is positive, money in negative.</summary>
/// <param name="Occurrence">1 for the first row in the file with this date,
/// amount and description, 2 for the second, and so on.</param>
public sealed record BankFileRow(int Line, DateTime Date, decimal Amount, string Description, int Occurrence);

/// <summary>A file's rows, and the lines that could not be read.</summary>
public sealed record BankFile(IReadOnlyList<BankFileRow> Rows, IReadOnlyList<int> Unreadable);

public static class BankRowReader
{
    /// <summary>
    /// Every data record as a row. A record whose date or amount does not
    /// read, whose amount is zero, or whose description is empty is listed by
    /// its line instead, and does not stop the rest.
    /// </summary>
    public static BankFile Read(CsvTable table, ImportLayout layout)
    {
        var rows = new List<BankFileRow>();
        var unreadable = new List<int>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var record in table.Records.Skip(layout.HasHeader ? 1 : 0))
        {
            var fields = record.Fields;
            var description = Describe(fields, layout);

            if (!ImportValues.TryReadDate(fields[layout.DateColumn], layout.DateOrder, out var date)
                || AmountOf(fields, layout) is not { } amount
                || amount == 0m
                || description.Length == 0)
            {
                unreadable.Add(record.Line);
                continue;
            }

            var same = string.Create(
                CultureInfo.InvariantCulture,
                $"{date:yyyy-MM-dd}|{amount:0.00}|{ImportText.Normalize(description)}");

            var occurrence = seen[same] = seen.GetValueOrDefault(same) + 1;

            rows.Add(new BankFileRow(record.Line, date, amount, description, occurrence));
        }

        return new BankFile(rows, unreadable);
    }

    private static string Describe(IReadOnlyList<string> fields, ImportLayout layout)
    {
        var text = ImportText.Collapse(string.Join(' ', layout.DescriptionColumns.Select(c => fields[c])));

        return text.Length > ImportLimits.MaxDescriptionLength
            ? text[..ImportLimits.MaxDescriptionLength].TrimEnd()
            : text;
    }

    /// <summary>Signed the import's way, or null when it does not read.</summary>
    private static decimal? AmountOf(IReadOnlyList<string> fields, ImportLayout layout)
    {
        if (layout.AmountColumn is { } column)
        {
            if (!ImportValues.TryReadMoney(fields[column], out var value))
            {
                return null;
            }

            return layout.MoneyOutIsNegative ? -value : value;
        }

        var outText = fields[layout.MoneyOutColumn!.Value];
        var inText = fields[layout.MoneyInColumn!.Value];
        var moneyOut = 0m;
        var moneyIn = 0m;

        if ((outText.Length == 0 && inText.Length == 0)
            || (outText.Length > 0 && !ImportValues.TryReadMoney(outText, out moneyOut))
            || (inText.Length > 0 && !ImportValues.TryReadMoney(inText, out moneyIn)))
        {
            return null;
        }

        // A pair's values are amounts: the column, not a sign, says which way
        // the money went.
        return Math.Abs(moneyOut) - Math.Abs(moneyIn);
    }
}
```

- [ ] **Step 5: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~LayoutGuessTests|FullyQualifiedName~BankRowReaderTests|FullyQualifiedName~BankSampleTests"`
Expected: PASS.

If a sample test fails, trace the sample through the rules in `LayoutGuess`'s summary before
changing anything. The samples are written to those rules, so a failure is most likely a slip in
the code. Change a sample only if it breaks one of the rules, and say which rule in the report.

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: PASS, every test.

- [ ] **Step 6: Commit**

```bash
git add BillsMinimalApi/Importing/LayoutGuess.cs BillsMinimalApi/Importing/BankRowReader.cs tests/BillsMinimalApi.UnitTests/LayoutGuessTests.cs tests/BillsMinimalApi.UnitTests/BankRowReaderTests.cs tests/BillsMinimalApi.UnitTests/BankSampleTests.cs
git commit -m "Recognise a bank file's date, amount and description columns from their values and headers, and read its rows with occurrences and the lines that could not be read" -- BillsMinimalApi/Importing/LayoutGuess.cs BillsMinimalApi/Importing/BankRowReader.cs tests/BillsMinimalApi.UnitTests/LayoutGuessTests.cs tests/BillsMinimalApi.UnitTests/BankRowReaderTests.cs tests/BillsMinimalApi.UnitTests/BankSampleTests.cs
git status --short
```

Expected `git status --short`: exactly the two lines in Global Constraints.

---


### Task 5: Sorting the rows, and learning from history

**Files:**
- Create: `BillsMinimalApi/Importing/ImportSorting.cs`
- Test: `tests/BillsMinimalApi.UnitTests/ImportSortingTests.cs`

**Interfaces:**
- Consumes: `BankFileRow` (Task 4); `ImportText` (Task 3); `AccountKind`, `ImportGroup`,
  `ImportDecision`, `ImportReasons`, `ImportRowDto`, `SpendingCategory` (Task 2 and existing).
- Produces (namespace `BillsMinimalApi.Importing`):
  - `sealed record BillCandidate(long Id, string Payee, DateTime DueDate, decimal Amount, bool IsCardPayment, int Version)`;
  - `sealed record ExpenseCandidate(long Id, string Merchant, DateTime Date, decimal Total, bool Paid, long? BillId, bool BillChargedToCard, int Version)`;
  - `sealed record Learned(string? StoreName, SpendingCategory Category)`;
  - `sealed record AddedHistory(string Key, string Merchant, SpendingCategory Category)`;
  - `sealed record ExpenseHistory(string Merchant, SpendingCategory Category)`;
  - `sealed record SortedRows(IReadOnlyList<ImportRowDto> Rows, int AlreadyImported)`;
  - `static class ImportSorting`:
    - constants `BillWindowDays = 7`, `ExpenseDaysBefore = 4`, `ExpenseDaysAfter = 1`;
    - `SortedRows Sort(AccountKind kind, IReadOnlyList<BankFileRow> rows, IReadOnlySet<string> storedFingerprints, IReadOnlyList<BillCandidate> bills, IReadOnlyList<ExpenseCandidate> expenses, IReadOnlyDictionary<string, Learned> learned)`;
    - `Dictionary<string, Learned> Learn(IEnumerable<string> keys, IReadOnlyList<AddedHistory> added, IReadOnlyList<ExpenseHistory> recorded)`;
    - `string? LeftOutReason(IReadOnlyList<string> words)`.

The database loads the candidates and history (Task 7). Everything here is plain code: it decides
from what it is given.

- [ ] **Step 1: Write the failing tests**

`tests/BillsMinimalApi.UnitTests/ImportSortingTests.cs`:

```csharp
using System.Globalization;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Importing;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The sorting rules, in the spec's order: already imported, money in, pays a
/// bill, matches something recorded, left out by its words, new.
/// </summary>
public sealed class ImportSortingTests
{
    private static DateTime D(int month, int day) => new(2026, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static BankFileRow Row(decimal amount, string description, DateTime? date = null, int line = 2, int occurrence = 1) =>
        new(line, date ?? D(12, 10), amount, description, occurrence);

    private static BillCandidate Bill(long id, string payee, DateTime due, decimal amount = 85m, bool isCardPayment = false, int version = 1) =>
        new(id, payee, due, amount, isCardPayment, version);

    private static ExpenseCandidate Expense(
        long id, string merchant, DateTime date, decimal total = 4.35m, bool paid = true,
        long? billId = null, bool billChargedToCard = false, int version = 1) =>
        new(id, merchant, date, total, paid, billId, billChargedToCard, version);

    private static SortedRows Sort(
        AccountKind kind,
        IEnumerable<BankFileRow> rows,
        IEnumerable<BillCandidate>? bills = null,
        IEnumerable<ExpenseCandidate>? expenses = null,
        IEnumerable<string>? stored = null,
        IReadOnlyDictionary<string, Learned>? learned = null) =>
        ImportSorting.Sort(
            kind,
            rows.ToList(),
            (stored ?? Enumerable.Empty<string>()).ToHashSet(),
            (bills ?? Enumerable.Empty<BillCandidate>()).ToList(),
            (expenses ?? Enumerable.Empty<ExpenseCandidate>()).ToList(),
            learned ?? new Dictionary<string, Learned>());

    private static ImportRowDto One(
        AccountKind kind,
        BankFileRow row,
        IEnumerable<BillCandidate>? bills = null,
        IEnumerable<ExpenseCandidate>? expenses = null,
        IReadOnlyDictionary<string, Learned>? learned = null) =>
        Assert.Single(Sort(kind, new[] { row }, bills, expenses, learned: learned).Rows);

    private static string Print(BankFileRow row) =>
        ImportText.Fingerprint(row.Date, row.Amount, row.Description, row.Occurrence);

    [Fact]
    public void A_row_already_imported_is_counted_and_not_listed()
    {
        var row = Row(84.12m, "LOBLAWS 1029 TORONTO ON");

        var sorted = Sort(AccountKind.Chequing, new[] { row }, stored: new[] { Print(row) });

        Assert.Empty(sorted.Rows);
        Assert.Equal(1, sorted.AlreadyImported);
    }

    [Fact]
    public void The_second_of_two_identical_rows_is_new_when_only_the_first_was_imported()
    {
        var first = Row(4.35m, "TIM HORTONS #1234", line: 2, occurrence: 1);
        var second = Row(4.35m, "TIM HORTONS #1234", line: 3, occurrence: 2);

        var sorted = Sort(AccountKind.Chequing, new[] { first, second }, stored: new[] { Print(first) });

        Assert.Equal(3, Assert.Single(sorted.Rows).Line);
        Assert.Equal(1, sorted.AlreadyImported);
    }

    [Fact]
    public void A_new_purchase_from_chequing_is_added_paid_with_its_cleaned_name()
    {
        var row = One(AccountKind.Chequing, Row(84.12m, "LOBLAWS 1029 TORONTO ON", line: 7));

        Assert.Equal(7, row.Line);
        Assert.Equal(D(12, 10), row.Date);
        Assert.Equal(84.12m, row.Amount);
        Assert.Equal("LOBLAWS 1029 TORONTO ON", row.Description);
        Assert.Equal(1, row.Occurrence);
        Assert.Equal(ImportGroup.New, row.Group);
        Assert.Equal(ImportDecision.Add, row.Decision);
        Assert.Equal(string.Empty, row.Reason);
        Assert.Equal("Loblaws Toronto", row.StoreName);
        Assert.Equal(SpendingCategory.Other, row.Category);
        Assert.True(row.Paid);
        Assert.Null(row.ExpenseId);
        Assert.Null(row.BillId);
        Assert.Null(row.MatchVersion);
    }

    [Fact]
    public void A_card_purchase_arrives_pending() =>
        Assert.False(One(AccountKind.CreditCard, Row(84.12m, "LOBLAWS 1029 TORONTO ON")).Paid);

    [Fact]
    public void Money_in_on_chequing_is_left_out()
    {
        var row = One(AccountKind.Chequing, Row(-2150m, "PAYROLL DEPOSIT MAPLE CORP"));

        Assert.Equal(ImportGroup.LeftOut, row.Group);
        Assert.Equal(ImportDecision.Skip, row.Decision);
        Assert.Equal(ImportReasons.MoneyIn, row.Reason);
    }

    [Theory]
    [InlineData("PAYMENT - THANK YOU")]
    [InlineData("PAYMENT RECEIVED")]
    [InlineData("PAIEMENT MERCI")]
    [InlineData("Paiement reçu - merci")]
    public void A_payment_onto_a_card_is_left_out(string description)
    {
        var row = One(AccountKind.CreditCard, Row(-500m, description));

        Assert.Equal(ImportGroup.LeftOut, row.Group);
        Assert.Equal(ImportReasons.CardPayment, row.Reason);
    }

    [Fact]
    public void Other_money_in_on_a_card_is_a_new_refund()
    {
        var row = One(AccountKind.CreditCard, Row(-42.99m, "AMAZON.CA*AB12C3"));

        Assert.Equal(ImportGroup.New, row.Group);
        Assert.Equal(ImportDecision.Add, row.Decision);
        Assert.Equal(ImportReasons.Refund, row.Reason);
        Assert.False(row.Paid);
    }

    [Fact]
    public void A_card_refund_joins_a_refund_you_recorded()
    {
        var row = One(
            AccountKind.CreditCard,
            Row(-42.99m, "AMAZON.CA*AB12C3"),
            expenses: new[] { Expense(5, "Amazon", D(12, 9), total: -42.99m, paid: false) });

        Assert.Equal(ImportGroup.Recorded, row.Group);
        Assert.Equal(ImportDecision.Join, row.Decision);
        Assert.Equal(5, row.ExpenseId);
        Assert.Equal("joined to Amazon", row.Reason);
    }

    [Fact]
    public void Money_in_on_a_card_never_pays_a_bill()
    {
        var row = One(AccountKind.CreditCard, Row(-85m, "ROGERS CREDIT"), bills: new[] { Bill(1, "Rogers", D(12, 10), amount: -85m) });

        Assert.Equal(ImportReasons.Refund, row.Reason);
    }

    [Theory]
    [InlineData(7, true)]
    [InlineData(-7, true)]
    [InlineData(8, false)]
    [InlineData(-8, false)]
    public void A_row_pays_an_unpaid_bill_due_within_7_days(int dueOffset, bool pays)
    {
        var row = One(
            AccountKind.Chequing,
            Row(85m, "BILL PAYMENT ROGERS", D(12, 10)),
            bills: new[] { Bill(3, "Rogers", D(12, 10).AddDays(dueOffset), version: 4) });

        if (pays)
        {
            Assert.Equal(ImportGroup.Recorded, row.Group);
            Assert.Equal(ImportDecision.PayBill, row.Decision);
            Assert.Equal(3, row.BillId);
            Assert.Equal(4, row.MatchVersion);
            Assert.Equal(
                string.Create(CultureInfo.InvariantCulture, $"pays Rogers (due {D(12, 10).AddDays(dueOffset):MMM d})"),
                row.Reason);
        }
        else
        {
            Assert.Equal(ImportGroup.New, row.Group);
            Assert.Null(row.BillId);
        }
    }

    [Fact]
    public void A_bill_of_another_amount_is_not_paid() =>
        Assert.Equal(
            ImportGroup.New,
            One(AccountKind.Chequing, Row(85m, "BILL PAYMENT ROGERS"), bills: new[] { Bill(3, "Rogers", D(12, 10), amount: 85.01m) }).Group);

    [Fact]
    public void A_bill_paid_from_a_card_says_it_is_charged_to_a_card()
    {
        var row = One(AccountKind.CreditCard, Row(16.99m, "NETFLIX.COM"), bills: new[] { Bill(3, "Netflix", D(12, 14), amount: 16.99m) });

        Assert.Equal("pays Netflix (due Dec 14) · charged to a card", row.Reason);
    }

    [Fact]
    public void A_card_payment_bill_is_never_charged_to_a_card()
    {
        var row = One(
            AccountKind.CreditCard,
            Row(500m, "TD VISA PAYMENT"),
            bills: new[] { Bill(3, "TD Visa", D(12, 14), amount: 500m, isCardPayment: true) });

        Assert.Equal("pays TD Visa (due Dec 14)", row.Reason);
    }

    [Fact]
    public void A_card_payment_from_chequing_finds_its_card_payment_bill_before_the_word_rules()
    {
        var row = One(
            AccountKind.Chequing,
            Row(500m, "TD VISA PAYMENT"),
            bills: new[] { Bill(3, "TD Visa", D(12, 14), amount: 500m, isCardPayment: true) });

        Assert.Equal(ImportDecision.PayBill, row.Decision);
        Assert.Equal("pays TD Visa (due Dec 14)", row.Reason);
    }

    [Fact]
    public void Of_several_bills_the_nearest_due_date_wins()
    {
        var row = One(
            AccountKind.Chequing,
            Row(85m, "BILL PAYMENT", D(12, 10)),
            bills: new[] { Bill(1, "Rogers", D(12, 14)), Bill(2, "Bell", D(12, 8)) });

        Assert.Equal(2, row.BillId);
    }

    [Fact]
    public void Of_bills_due_as_near_a_shared_word_wins_then_the_lowest_id()
    {
        var bySharedWord = One(
            AccountKind.Chequing,
            Row(85m, "BILL PAYMENT ROGERS", D(12, 10)),
            bills: new[] { Bill(1, "Bell", D(12, 12)), Bill(2, "Rogers", D(12, 8)) });

        var byId = One(
            AccountKind.Chequing,
            Row(85m, "BILL PAYMENT", D(12, 10)),
            bills: new[] { Bill(9, "Bell", D(12, 12)), Bill(4, "Rogers", D(12, 8)) });

        Assert.Equal(2, bySharedWord.BillId);
        Assert.Equal(4, byId.BillId);
    }

    [Fact]
    public void A_bill_is_paid_by_one_row_of_a_file_only()
    {
        var sorted = Sort(
            AccountKind.Chequing,
            new[] { Row(85m, "BILL PAYMENT ROGERS", line: 2), Row(85m, "BILL PAYMENT ROGERS", line: 3, occurrence: 2) },
            bills: new[] { Bill(1, "Rogers", D(12, 10)) });

        Assert.Equal(ImportDecision.PayBill, sorted.Rows[0].Decision);
        Assert.Equal(ImportDecision.Add, sorted.Rows[1].Decision);
    }

    [Fact]
    public void A_bill_comes_before_an_expense_of_the_same_amount()
    {
        var row = One(
            AccountKind.Chequing,
            Row(85m, "BILL PAYMENT ROGERS"),
            bills: new[] { Bill(1, "Rogers", D(12, 10)) },
            expenses: new[] { Expense(7, "Rogers", D(12, 10), total: 85m) });

        Assert.Equal(ImportDecision.PayBill, row.Decision);
    }

    [Theory]
    [InlineData(-4, true)]
    [InlineData(-5, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void An_expense_joins_from_4_days_before_the_row_to_1_day_after(int expenseOffset, bool joins)
    {
        var row = One(
            AccountKind.Chequing,
            Row(4.35m, "TIM HORTONS #1234", D(12, 10)),
            expenses: new[] { Expense(7, "Tim Hortons", D(12, 10).AddDays(expenseOffset), version: 3) });

        if (joins)
        {
            Assert.Equal(ImportGroup.Recorded, row.Group);
            Assert.Equal(ImportDecision.Join, row.Decision);
            Assert.Equal(7, row.ExpenseId);
            Assert.Equal(3, row.MatchVersion);
            Assert.Equal("joined to Tim Hortons", row.Reason);
        }
        else
        {
            Assert.Equal(ImportGroup.New, row.Group);
        }
    }

    [Fact]
    public void Of_several_expenses_a_shared_word_wins_over_a_nearer_date()
    {
        var row = One(
            AccountKind.Chequing,
            Row(4.35m, "TIM HORTONS #1234", D(12, 10)),
            expenses: new[] { Expense(1, "Corner Store", D(12, 10)), Expense(2, "Tim Hortons", D(12, 7)) });

        Assert.Equal(2, row.ExpenseId);
    }

    [Fact]
    public void Of_expenses_with_no_shared_word_the_nearest_date_wins_then_the_lowest_id()
    {
        var byDate = One(
            AccountKind.Chequing,
            Row(4.35m, "SQ *CAFE", D(12, 10)),
            expenses: new[] { Expense(1, "Corner Store", D(12, 7)), Expense(2, "Bakery", D(12, 9)) });

        var byId = One(
            AccountKind.Chequing,
            Row(4.35m, "SQ *CAFE", D(12, 10)),
            expenses: new[] { Expense(8, "Corner Store", D(12, 9)), Expense(3, "Bakery", D(12, 9)) });

        Assert.Equal(2, byDate.ExpenseId);
        Assert.Equal(3, byId.ExpenseId);
    }

    [Fact]
    public void An_expense_is_joined_by_one_row_of_a_file_only()
    {
        var sorted = Sort(
            AccountKind.Chequing,
            new[] { Row(4.35m, "TIM HORTONS", line: 2), Row(4.35m, "TIM HORTONS", line: 3, occurrence: 2) },
            expenses: new[] { Expense(7, "Tim Hortons", D(12, 10)) });

        Assert.Equal(ImportDecision.Join, sorted.Rows[0].Decision);
        Assert.Equal(ImportDecision.Add, sorted.Rows[1].Decision);
    }

    [Theory]
    [InlineData(AccountKind.CreditCard, true, null, false, "joined to Tim Hortons · becomes pending")]
    [InlineData(AccountKind.CreditCard, false, null, false, "joined to Tim Hortons")]
    [InlineData(AccountKind.CreditCard, true, 4L, false, "joined to Tim Hortons · bill becomes charged to a card")]
    [InlineData(AccountKind.CreditCard, true, 4L, true, "joined to Tim Hortons")]
    [InlineData(AccountKind.Chequing, true, null, false, "joined to Tim Hortons")]
    [InlineData(AccountKind.Chequing, true, 4L, false, "joined to Tim Hortons")]
    public void A_join_says_what_it_will_change(AccountKind kind, bool paid, long? billId, bool charged, string reason)
    {
        var row = One(
            kind,
            Row(4.35m, "TIM HORTONS"),
            expenses: new[] { Expense(7, "Tim Hortons", D(12, 10), paid: paid, billId: billId, billChargedToCard: charged) });

        Assert.Equal(reason, row.Reason);
    }

    [Theory]
    [InlineData("TRANSFER TO SAVINGS", ImportReasons.Transfer)]
    [InlineData("E-TRANSFER SENT J SMITH", ImportReasons.Transfer)]
    [InlineData("TFR-TO 1234567", ImportReasons.Transfer)]
    [InlineData("VIREMENT ENVOYÉ", ImportReasons.Transfer)]
    [InlineData("TD VISA PAYMENT", ImportReasons.CardPayment)]
    [InlineData("PMT MASTERCARD", ImportReasons.CardPayment)]
    [InlineData("AMERICAN EXPRESS PAIEMENT", ImportReasons.CardPayment)]
    [InlineData("ATM WITHDRAWAL", ImportReasons.CashWithdrawal)]
    [InlineData("RETRAIT GAB", ImportReasons.CashWithdrawal)]
    public void Chequing_money_out_is_left_out_by_its_words(string description, string reason)
    {
        var row = One(AccountKind.Chequing, Row(100m, description));

        Assert.Equal(ImportGroup.LeftOut, row.Group);
        Assert.Equal(ImportDecision.Skip, row.Decision);
        Assert.Equal(reason, row.Reason);
    }

    [Theory]
    [InlineData("BILL PAYMENT ROGERS")]
    [InlineData("VISA DEBIT PURCHASE BOOKSHOP")]
    [InlineData("TRANSFERRED GOODS INC")]
    public void Bill_payments_and_lone_card_brands_stay_spending(string description) =>
        Assert.Equal(ImportGroup.New, One(AccountKind.Chequing, Row(100m, description)).Group);

    [Fact]
    public void The_word_rules_are_for_chequing_only() =>
        Assert.Equal(ImportGroup.New, One(AccountKind.CreditCard, Row(2.50m, "TRANSFER FEE")).Group);

    [Fact]
    public void A_matched_row_is_not_left_out_by_its_words()
    {
        var row = One(
            AccountKind.Chequing,
            Row(500m, "TRANSFER TO LANDLORD"),
            expenses: new[] { Expense(7, "Rent", D(12, 10), total: 500m) });

        Assert.Equal(ImportDecision.Join, row.Decision);
    }

    [Fact]
    public void A_learned_store_name_and_category_are_used()
    {
        var learned = new Dictionary<string, Learned> { ["TIM HORTONS"] = new("Tim Hortons", SpendingCategory.Dining) };

        var row = One(AccountKind.Chequing, Row(4.35m, "TIM HORTONS #1234 TORONTO ON"), learned: learned);

        Assert.Equal("Tim Hortons", row.StoreName);
        Assert.Equal(SpendingCategory.Dining, row.Category);
    }

    [Fact]
    public void A_learned_category_alone_keeps_the_cleaned_name()
    {
        var learned = new Dictionary<string, Learned> { ["TIM HORTONS"] = new(null, SpendingCategory.Dining) };

        var row = One(AccountKind.Chequing, Row(4.35m, "TIM HORTONS #1234 TORONTO ON"), learned: learned);

        Assert.Equal("Tim Hortons Toronto", row.StoreName);
        Assert.Equal(SpendingCategory.Dining, row.Category);
    }

    [Fact]
    public void Left_out_and_recorded_rows_carry_a_name_and_category_for_moving_to_new()
    {
        var learned = new Dictionary<string, Learned> { ["PAYROLL DEPOSIT"] = new("Payroll", SpendingCategory.Other) };

        var row = One(AccountKind.Chequing, Row(-2150m, "PAYROLL DEPOSIT MAPLE CORP"), learned: learned);

        Assert.Equal(ImportGroup.LeftOut, row.Group);
        Assert.Equal("Payroll", row.StoreName);
        Assert.True(row.Paid);
    }

    [Fact]
    public void Rows_keep_the_files_order()
    {
        var sorted = Sort(
            AccountKind.Chequing,
            new[] { Row(-2150m, "PAYROLL", line: 2), Row(84.12m, "LOBLAWS", line: 3), Row(500m, "TRANSFER", line: 4) });

        Assert.Equal(new[] { 2, 3, 4 }, sorted.Rows.Select(r => r.Line));
    }

    [Fact]
    public void Learning_prefers_the_newest_row_added_by_an_import()
    {
        var learned = ImportSorting.Learn(
            new[] { "TIM HORTONS" },
            new[]
            {
                new AddedHistory("TIM HORTONS", "Tim's", SpendingCategory.Dining),
                new AddedHistory("TIM HORTONS", "Tim Hortons old", SpendingCategory.Groceries),
            },
            new[] { new ExpenseHistory("Tim Hortons", SpendingCategory.Shopping) });

        Assert.Equal(new Learned("Tim's", SpendingCategory.Dining), learned["TIM HORTONS"]);
    }

    [Fact]
    public void Without_an_imported_row_learning_takes_the_newest_expense_category()
    {
        var learned = ImportSorting.Learn(
            new[] { "TIM HORTONS" },
            Array.Empty<AddedHistory>(),
            new[]
            {
                new ExpenseHistory("Tim Hortons", SpendingCategory.Dining),
                new ExpenseHistory("Tim Hortons", SpendingCategory.Groceries),
            });

        Assert.Equal(new Learned(null, SpendingCategory.Dining), learned["TIM HORTONS"]);
    }

    [Fact]
    public void Learning_ignores_keys_not_asked_for_and_empty_keys()
    {
        var learned = ImportSorting.Learn(
            new[] { "LOBLAWS TORONTO", string.Empty },
            new[] { new AddedHistory("TIM HORTONS", "Tim Hortons", SpendingCategory.Dining) },
            new[] { new ExpenseHistory("12345", SpendingCategory.Dining) });

        Assert.Empty(learned);
    }
}
```

- [ ] **Step 2: Run the tests to see them fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~ImportSortingTests"`
Expected: FAIL to compile (`ImportSorting` and the records do not exist).

- [ ] **Step 3: Write the sorting**

`BillsMinimalApi/Importing/ImportSorting.cs`:

```csharp
using System.Globalization;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Importing;

/// <summary>An unpaid bill a row could pay.</summary>
public sealed record BillCandidate(long Id, string Payee, DateTime DueDate, decimal Amount, bool IsCardPayment, int Version);

/// <summary>An expense no bank row points at yet, which a row could join.</summary>
/// <param name="BillChargedToCard">The expense was made by paying a bill, and
/// that bill is already charged to a card.</param>
public sealed record ExpenseCandidate(
    long Id,
    string Merchant,
    DateTime Date,
    decimal Total,
    bool Paid,
    long? BillId,
    bool BillChargedToCard,
    int Version);

/// <summary>What a row's key has taught: a store name (only from a row an
/// import added) and a category.</summary>
public sealed record Learned(string? StoreName, SpendingCategory Category);

/// <summary>A row an import added, with the name and category its expense has now.</summary>
public sealed record AddedHistory(string Key, string Merchant, SpendingCategory Category);

/// <summary>An expense's name and category.</summary>
public sealed record ExpenseHistory(string Merchant, SpendingCategory Category);

public sealed record SortedRows(IReadOnlyList<ImportRowDto> Rows, int AlreadyImported);

/// <summary>
/// Sorts a file's rows into New, Already recorded and Left out. Each row is
/// checked in this order, and the first rule that fits decides:
/// <list type="number">
/// <item>already imported: its fingerprint is stored for this account;</item>
/// <item>money in: on chequing, left out; on a card, a payment onto the card is
/// left out and anything else is a refund, which may still join a refund you
/// recorded (rule 4);</item>
/// <item>pays an unpaid bill of the same amount due within 7 days;</item>
/// <item>matches an expense of the same total dated from 4 days before to
/// 1 day after;</item>
/// <item>chequing money out left out by its words: transfers, card payments,
/// cash withdrawals;</item>
/// <item>new.</item>
/// </list>
/// A bill or expense is matched by one row of a file at most, the first.
/// </summary>
public static class ImportSorting
{
    public const int BillWindowDays = 7;

    public const int ExpenseDaysBefore = 4;

    public const int ExpenseDaysAfter = 1;

    /// <summary>Money in on a card that is a payment onto it.</summary>
    private static readonly string[] CardPaymentInWords = { "PAYMENT", "PAIEMENT", "THANK YOU", "MERCI" };

    private static readonly string[] TransferWords = { "TRANSFER", "TFR", "VIREMENT" };

    private static readonly string[] CardBrands = { "VISA", "MASTERCARD", "AMEX", "AMERICAN EXPRESS" };

    private static readonly string[] PaymentWords = { "PAYMENT", "PMT", "PAIEMENT" };

    private static readonly string[] CashWords = { "ATM", "WITHDRAWAL", "RETRAIT" };

    public static SortedRows Sort(
        AccountKind kind,
        IReadOnlyList<BankFileRow> rows,
        IReadOnlySet<string> storedFingerprints,
        IReadOnlyList<BillCandidate> bills,
        IReadOnlyList<ExpenseCandidate> expenses,
        IReadOnlyDictionary<string, Learned> learned)
    {
        var sorted = new List<ImportRowDto>();
        var alreadyImported = 0;
        var claimedBills = new HashSet<long>();
        var claimedExpenses = new HashSet<long>();

        foreach (var row in rows)
        {
            if (storedFingerprints.Contains(ImportText.Fingerprint(row.Date, row.Amount, row.Description, row.Occurrence)))
            {
                alreadyImported++;
                continue;
            }

            var dto = NewRow(kind, row, learned);
            Place(kind, row, dto, bills, expenses, claimedBills, claimedExpenses);
            sorted.Add(dto);
        }

        return new SortedRows(sorted, alreadyImported);
    }

    /// <summary>
    /// What each key has taught, for the keys asked for:
    /// <list type="bullet">
    /// <item>the newest row an import added with that key: its expense's name
    /// and category as they are now;</item>
    /// <item>otherwise the newest expense whose store name has that key: its
    /// category.</item>
    /// </list>
    /// Both lists come newest first. A key with nothing to learn is absent.
    /// </summary>
    public static Dictionary<string, Learned> Learn(
        IEnumerable<string> keys,
        IReadOnlyList<AddedHistory> added,
        IReadOnlyList<ExpenseHistory> recorded)
    {
        var wanted = keys.Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
        var learned = new Dictionary<string, Learned>(StringComparer.Ordinal);

        foreach (var row in added)
        {
            if (wanted.Contains(row.Key))
            {
                learned.TryAdd(row.Key, new Learned(row.Merchant, row.Category));
            }
        }

        foreach (var expense in recorded)
        {
            var key = ImportText.Key(expense.Merchant);

            if (wanted.Contains(key))
            {
                learned.TryAdd(key, new Learned(null, expense.Category));
            }
        }

        return learned;
    }

    /// <summary>Why chequing money out is not spending, or null when it is.
    /// "BILL PAYMENT ROGERS" is spending; a bill payment names no card brand.</summary>
    public static string? LeftOutReason(IReadOnlyList<string> words)
    {
        if (ImportText.HasAny(words, TransferWords))
        {
            return ImportReasons.Transfer;
        }

        if (ImportText.HasAny(words, CardBrands) && ImportText.HasAny(words, PaymentWords))
        {
            return ImportReasons.CardPayment;
        }

        return ImportText.HasAny(words, CashWords) ? ImportReasons.CashWithdrawal : null;
    }

    /// <summary>A New row: added, with the learned or cleaned store name. Every
    /// row carries these, so one moved to New in the preview has them too.</summary>
    private static ImportRowDto NewRow(AccountKind kind, BankFileRow row, IReadOnlyDictionary<string, Learned> learned)
    {
        var known = learned.GetValueOrDefault(ImportText.Key(row.Description));

        return new ImportRowDto
        {
            Line = row.Line,
            Date = row.Date,
            Amount = row.Amount,
            Description = row.Description,
            Occurrence = row.Occurrence,
            Group = ImportGroup.New,
            Decision = ImportDecision.Add,
            StoreName = known?.StoreName ?? ImportText.StoreName(row.Description),
            Category = known?.Category ?? SpendingCategory.Other,

            // Chequing money has left the account; a card's is owed until the
            // card is paid off. Refunds the same way.
            Paid = kind == AccountKind.Chequing,
        };
    }

    private static void Place(
        AccountKind kind,
        BankFileRow row,
        ImportRowDto dto,
        IReadOnlyList<BillCandidate> bills,
        IReadOnlyList<ExpenseCandidate> expenses,
        HashSet<long> claimedBills,
        HashSet<long> claimedExpenses)
    {
        var words = ImportText.Words(row.Description);

        if (row.Amount < 0)
        {
            if (kind == AccountKind.Chequing)
            {
                LeaveOut(dto, ImportReasons.MoneyIn);
            }
            else if (ImportText.HasAny(words, CardPaymentInWords))
            {
                LeaveOut(dto, ImportReasons.CardPayment);
            }
            else if (!TryJoin(kind, row, dto, expenses, claimedExpenses))
            {
                dto.Reason = ImportReasons.Refund;
            }

            return;
        }

        if (TryPayBill(kind, row, dto, bills, claimedBills) || TryJoin(kind, row, dto, expenses, claimedExpenses))
        {
            return;
        }

        if (kind == AccountKind.Chequing && LeftOutReason(words) is { } reason)
        {
            LeaveOut(dto, reason);
        }
    }

    private static void LeaveOut(ImportRowDto dto, string reason)
    {
        dto.Group = ImportGroup.LeftOut;
        dto.Decision = ImportDecision.Skip;
        dto.Reason = reason;
    }

    private static bool TryPayBill(
        AccountKind kind,
        BankFileRow row,
        ImportRowDto dto,
        IReadOnlyList<BillCandidate> bills,
        HashSet<long> claimed)
    {
        var bill = bills
            .Where(b => !claimed.Contains(b.Id)
                && b.Amount == row.Amount
                && Math.Abs((b.DueDate - row.Date).TotalDays) <= BillWindowDays)
            .OrderBy(b => Math.Abs((b.DueDate - row.Date).TotalDays))
            .ThenByDescending(b => ImportText.SharesWord(b.Payee, row.Description))
            .ThenBy(b => b.Id)
            .FirstOrDefault();

        if (bill is null)
        {
            return false;
        }

        claimed.Add(bill.Id);

        dto.Group = ImportGroup.Recorded;
        dto.Decision = ImportDecision.PayBill;
        dto.BillId = bill.Id;
        dto.MatchVersion = bill.Version;
        dto.Reason = string.Create(CultureInfo.InvariantCulture, $"pays {bill.Payee} (due {bill.DueDate:MMM d})")
            + (kind == AccountKind.CreditCard && !bill.IsCardPayment ? " · charged to a card" : string.Empty);

        return true;
    }

    private static bool TryJoin(
        AccountKind kind,
        BankFileRow row,
        ImportRowDto dto,
        IReadOnlyList<ExpenseCandidate> expenses,
        HashSet<long> claimed)
    {
        var from = row.Date.AddDays(-ExpenseDaysBefore);
        var to = row.Date.AddDays(ExpenseDaysAfter);

        var expense = expenses
            .Where(e => !claimed.Contains(e.Id) && e.Total == row.Amount && e.Date >= from && e.Date <= to)
            .OrderByDescending(e => ImportText.SharesWord(e.Merchant, row.Description))
            .ThenBy(e => Math.Abs((e.Date - row.Date).TotalDays))
            .ThenBy(e => e.Id)
            .FirstOrDefault();

        if (expense is null)
        {
            return false;
        }

        claimed.Add(expense.Id);

        dto.Group = ImportGroup.Recorded;
        dto.Decision = ImportDecision.Join;
        dto.ExpenseId = expense.Id;
        dto.MatchVersion = expense.Version;
        dto.Reason = JoinReason(kind, expense);

        return true;
    }

    /// <summary>From a card, a charge recorded as paid is really on credit:
    /// joining turns it pending, or, when a bill made it, charges the bill to
    /// the card.</summary>
    private static string JoinReason(AccountKind kind, ExpenseCandidate expense)
    {
        var reason = $"joined to {expense.Merchant}";

        if (kind != AccountKind.CreditCard || !expense.Paid)
        {
            return reason;
        }

        if (expense.BillId is null)
        {
            return reason + " · becomes pending";
        }

        return expense.BillChargedToCard ? reason : reason + " · bill becomes charged to a card";
    }
}
```

- [ ] **Step 4: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~ImportSortingTests"`
Expected: PASS.

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: PASS, every test.

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi/Importing/ImportSorting.cs tests/BillsMinimalApi.UnitTests/ImportSortingTests.cs
git commit -m "Sort imported rows into new, already recorded and left out by the spec's rules in order, and learn store names and categories from earlier imports and recorded spending" -- BillsMinimalApi/Importing/ImportSorting.cs tests/BillsMinimalApi.UnitTests/ImportSortingTests.cs
git status --short
```

Expected `git status --short`: exactly the two lines in Global Constraints.

---

### Task 6: Bank accounts and bank rows — tables and account routes

**Files:**
- Create: `BillsMinimalApi/Models/BankAccount.cs`
- Create: `BillsMinimalApi/Models/BankRow.cs`
- Modify: `BillsMinimalApi/Data/AppDbContext.cs`
- Create: `BillsMinimalApi/Migrations/<timestamp>_AddBankImport.cs` and `.Designer.cs` (generated), and the
  updated `BillsMinimalApi/Migrations/AppDbContextModelSnapshot.cs`
- Create: `BillsMinimalApi/Endpoints/BankAccountEndpoints.cs`
- Modify: `BillsMinimalApi/Program.cs`
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`
- Test: `tests/BillsMinimalApi.Tests/BankAccountTests.cs`

**Interfaces:**
- Consumes: `AccountKind`, `BankRowOutcome`, `ImportLayout`, `BankAccountDto`, `ImportMessages`,
  `ImportLimits` (Task 2); `BillMessages.Changed` (existing).
- Produces:
  - `BankAccount` (namespace `BillsMinimalApi.Models`, `IAuditedRecord`): `Id`, `OwnerId`, `Name`, `Kind`,
    `string? Layout` (jsonb), `Version`, `CreateTime`, `UpdateTime`; `ImportLayout? ReadLayout()`,
    `void SaveLayout(ImportLayout)`;
  - `BankRow` (`IOwnedRecord`): `Id`, `OwnerId`, `AccountId`, `Date`, `Amount`, `Description`, `Key`,
    `Fingerprint`, `Outcome`, `ExpenseId`, `Expense?`, `BillId`, `CreateTime`;
  - `AppDbContext.BankAccounts`, `AppDbContext.BankRows`;
  - `BankAccountEndpoints.Route = "/restapi/bank-accounts"`, `BankAccountEndpoints.ToDto(BankAccount)`;
  - fixture: `CreateAccountAsync`, `ReadAccountAsync`, `ReadBankRowsAsync`, `SaveBankRowsAsync`;
    `Routes.BankAccounts`, `Routes.ImportRead`, `Routes.Imports`.

- [ ] **Step 1: Add the fixture helpers and routes**

In `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`:

1. In `ResetAsync`, replace the `TRUNCATE` statement with:

```csharp
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE \"BankRows\", \"BankAccounts\", \"Bills\", \"BillSeries\", \"Expenses\", \"ExpenseItems\", \"ReceiptPhotos\" RESTART IDENTITY CASCADE");
```

   and change the comment above it from "All five named" to "All seven named".

2. Add these members to `PostgresApiFixture`, after `GetExpenseSummaryAsync`:

```csharp
    /// <summary>Arranges one bank account through the API.</summary>
    public async Task<BankAccountDto> CreateAccountAsync(
        string name = "TD Visa",
        AccountKind kind = AccountKind.CreditCard,
        HttpClient? client = null)
    {
        var response = await (client ?? Client).PostAsJsonAsync(
            Routes.BankAccounts, new BankAccountDto { Name = name, Kind = kind });

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BankAccountDto>())!;
    }

    /// <summary>An account as stored, past the ownership filter (there is no
    /// request here).</summary>
    public async Task<BankAccount?> ReadAccountAsync(long id)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.BankAccounts
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == id);
    }

    /// <summary>Every stored bank row, in the order they were saved.</summary>
    public async Task<List<BankRow>> ReadBankRowsAsync()
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.BankRows
            .IgnoreQueryFilters()
            .AsNoTracking()
            .OrderBy(r => r.Id)
            .ToListAsync();
    }

    /// <summary>Stores bank rows straight through the DbContext. Each keeps
    /// the OwnerId it was built with.</summary>
    public async Task SaveBankRowsAsync(params BankRow[] rows)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.BankRows.AddRange(rows);
        await db.SaveChangesAsync();
    }
```

3. In `public static class Routes`, add:

```csharp
    public const string BankAccounts = "/restapi/bank-accounts";

    public const string Imports = "/restapi/imports";

    public const string ImportRead = Imports + "/read";
```

- [ ] **Step 2: Write the failing tests**

`tests/BillsMinimalApi.Tests/BankAccountTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Bank accounts: a name of your choosing, unique among yours ignoring case,
/// and whether it is chequing or a card. Deleting one deletes its imported-row
/// records and nothing else.
/// </summary>
public sealed class BankAccountTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private async Task<string?> MessageOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<string>();

    [Fact]
    public async Task An_account_is_created_with_its_name_trimmed_and_no_layout()
    {
        var response = await Client.PostAsJsonAsync(
            Routes.BankAccounts, new BankAccountDto { Name = "  TD Visa  ", Kind = AccountKind.CreditCard });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var account = (await response.Content.ReadFromJsonAsync<BankAccountDto>())!;

        Assert.Equal("TD Visa", account.Name);
        Assert.Equal(AccountKind.CreditCard, account.Kind);
        Assert.False(account.HasLayout);
        Assert.Equal(1, account.Version);

        var stored = (await Fixture.ReadAccountAsync(account.Id))!;
        Assert.Equal(Fixture.OwnerId, stored.OwnerId);
        Assert.Null(stored.Layout);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_empty_name_is_refused(string name)
    {
        var response = await Client.PostAsJsonAsync(Routes.BankAccounts, new BankAccountDto { Name = name });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.BadName, await MessageOf(response));
    }

    [Fact]
    public async Task A_name_of_61_characters_is_refused_and_60_is_kept()
    {
        var tooLong = await Client.PostAsJsonAsync(Routes.BankAccounts, new BankAccountDto { Name = new string('a', 61) });
        var longest = await Client.PostAsJsonAsync(Routes.BankAccounts, new BankAccountDto { Name = new string('a', 60) });

        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.Created, longest.StatusCode);
    }

    [Fact]
    public async Task A_kind_that_is_not_chequing_or_a_card_is_refused()
    {
        var response = await Client.PostAsJsonAsync(Routes.BankAccounts, new { name = "Savings", kind = 7 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.BadKind, await MessageOf(response));
    }

    [Fact]
    public async Task A_name_you_already_use_is_taken_ignoring_case()
    {
        await Fixture.CreateAccountAsync("TD Visa");

        var response = await Client.PostAsJsonAsync(
            Routes.BankAccounts, new BankAccountDto { Name = "td visa", Kind = AccountKind.Chequing });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ImportMessages.NameTaken, await MessageOf(response));
    }

    [Fact]
    public async Task Another_user_may_use_the_same_name()
    {
        await Fixture.CreateAccountAsync("TD Visa", client: Fixture.OtherClient);

        var mine = await Fixture.CreateAccountAsync("TD Visa");

        Assert.Equal("TD Visa", mine.Name);
    }

    [Fact]
    public async Task Accounts_are_listed_by_name()
    {
        await Fixture.CreateAccountAsync("TD Visa");
        await Fixture.CreateAccountAsync("chequing", AccountKind.Chequing);
        await Fixture.CreateAccountAsync("Amex");

        var accounts = (await Client.GetFromJsonAsync<List<BankAccountDto>>(Routes.BankAccounts))!;

        Assert.Equal(new[] { "Amex", "chequing", "TD Visa" }, accounts.Select(a => a.Name));
    }

    [Fact]
    public async Task An_account_can_be_renamed_and_its_kind_changed()
    {
        var account = await Fixture.CreateAccountAsync("TD Visa");

        var response = await Client.PutAsJsonAsync(
            $"{Routes.BankAccounts}/{account.Id}",
            new BankAccountDto { Name = "Everyday", Kind = AccountKind.Chequing, Version = account.Version });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var changed = (await response.Content.ReadFromJsonAsync<BankAccountDto>())!;

        Assert.Equal("Everyday", changed.Name);
        Assert.Equal(AccountKind.Chequing, changed.Kind);
        Assert.Equal(2, changed.Version);
    }

    [Fact]
    public async Task An_account_keeps_its_own_name_in_another_case()
    {
        var account = await Fixture.CreateAccountAsync("TD Visa");

        var response = await Client.PutAsJsonAsync(
            $"{Routes.BankAccounts}/{account.Id}",
            new BankAccountDto { Name = "TD VISA", Kind = account.Kind, Version = account.Version });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Renaming_to_a_name_you_already_use_is_taken()
    {
        await Fixture.CreateAccountAsync("Amex");
        var account = await Fixture.CreateAccountAsync("TD Visa");

        var response = await Client.PutAsJsonAsync(
            $"{Routes.BankAccounts}/{account.Id}",
            new BankAccountDto { Name = "AMEX", Kind = account.Kind, Version = account.Version });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ImportMessages.NameTaken, await MessageOf(response));
    }

    [Fact]
    public async Task A_stale_version_is_refused()
    {
        var account = await Fixture.CreateAccountAsync("TD Visa");
        var stale = new BankAccountDto { Name = "Visa", Kind = account.Kind, Version = account.Version };

        (await Client.PutAsJsonAsync($"{Routes.BankAccounts}/{account.Id}", stale)).EnsureSuccessStatusCode();
        var response = await Client.PutAsJsonAsync($"{Routes.BankAccounts}/{account.Id}", stale);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(BillMessages.Changed, await MessageOf(response));
    }

    [Fact]
    public async Task Deleting_an_account_deletes_its_rows_and_keeps_expenses_and_paid_bills()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var expense = await Fixture.CreateExpenseAsync("Loblaws", 84.12m, D(2026, 12, 4));
        var bill = await Fixture.CreateBillAsync("Rogers", 85m, paid: true, dueDate: D(2026, 12, 14));

        await Fixture.SaveBankRowsAsync(
            new BankRow
            {
                OwnerId = Fixture.OwnerId,
                AccountId = account.Id,
                Date = D(2026, 12, 4),
                Amount = 84.12m,
                Description = "LOBLAWS 1029 TORONTO ON",
                Key = "LOBLAWS TORONTO",
                Fingerprint = new string('a', 64),
                Outcome = BankRowOutcome.Added,
                ExpenseId = expense.Id,
            },
            new BankRow
            {
                OwnerId = Fixture.OwnerId,
                AccountId = account.Id,
                Date = D(2026, 12, 14),
                Amount = 85m,
                Description = "BILL PAYMENT ROGERS",
                Key = "BILL PAYMENT",
                Fingerprint = new string('b', 64),
                Outcome = BankRowOutcome.PaidBill,
                BillId = bill.Id,
            });

        var response = await Client.DeleteAsync($"{Routes.BankAccounts}/{account.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(await Fixture.ReadAccountAsync(account.Id));
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.Contains(await Fixture.ReadExpensesAsync(), e => e.Id == expense.Id);
        Assert.True((await Fixture.ReadEntityAsync(bill.Id))!.Paid);
        Assert.NotNull(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Deleting_an_expense_leaves_its_bank_row_without_one()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var expense = await Fixture.CreateExpenseAsync("Loblaws", 84.12m, D(2026, 12, 4));

        await Fixture.SaveBankRowsAsync(new BankRow
        {
            OwnerId = Fixture.OwnerId,
            AccountId = account.Id,
            Date = D(2026, 12, 4),
            Amount = 84.12m,
            Description = "LOBLAWS 1029 TORONTO ON",
            Key = "LOBLAWS TORONTO",
            Fingerprint = new string('a', 64),
            Outcome = BankRowOutcome.Added,
            ExpenseId = expense.Id,
        });

        (await Client.DeleteAsync($"{Routes.Expenses}/{expense.Id}")).EnsureSuccessStatusCode();

        var row = Assert.Single(await Fixture.ReadBankRowsAsync());
        Assert.Null(row.ExpenseId);
        Assert.Equal(BankRowOutcome.Added, row.Outcome);
    }

    [Fact]
    public async Task Another_users_account_is_not_listed_and_cannot_be_changed_or_deleted()
    {
        var theirs = await Fixture.CreateAccountAsync("Their Visa", client: Fixture.OtherClient);

        var listed = (await Client.GetFromJsonAsync<List<BankAccountDto>>(Routes.BankAccounts))!;
        var put = await Client.PutAsJsonAsync(
            $"{Routes.BankAccounts}/{theirs.Id}",
            new BankAccountDto { Name = "Mine now", Kind = AccountKind.Chequing, Version = theirs.Version });
        var delete = await Client.DeleteAsync($"{Routes.BankAccounts}/{theirs.Id}");

        Assert.Empty(listed);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal("Their Visa", (await Fixture.ReadAccountAsync(theirs.Id))!.Name);
    }
}
```

- [ ] **Step 3: Write the entities**

`BillsMinimalApi/Models/BankAccount.cs`:

```csharp
using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Models;

/// <summary>
/// An account files are imported from: a name you chose, whether it is
/// chequing or a card, and the layout it learned from its first file.
/// </summary>
public class BankAccount : IAuditedRecord
{
    private static readonly JsonSerializerOptions LayoutJson = new(JsonSerializerDefaults.Web);

    public long Id { get; set; }

    /// <summary>Stamped from the token and filtered on, as for bills.</summary>
    public string OwnerId { get; set; } = string.Empty;

    /// <summary>1 to 60 characters, unique among the owner's accounts ignoring case.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Changing it affects later imports only.</summary>
    public AccountKind Kind { get; set; }

    /// <summary>The <see cref="ImportLayout"/> as JSON (a jsonb column), or
    /// null until the first import.</summary>
    public string? Layout { get; set; }

    public int Version { get; set; }

    public DateTime CreateTime { get; set; }

    public DateTime? UpdateTime { get; set; }

    /// <summary>The saved layout, or null when there is none or it no longer
    /// reads, so the next file is recognised afresh.</summary>
    public ImportLayout? ReadLayout()
    {
        if (Layout is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ImportLayout>(Layout, LayoutJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void SaveLayout(ImportLayout layout) => Layout = JsonSerializer.Serialize(layout, LayoutJson);
}
```

`BillsMinimalApi/Models/BankRow.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Models;

/// <summary>
/// A row of a bank file that an import decided on, kept so the same row in a
/// later file is known as already imported. Never edited, so it has no
/// version. Deleting the expense it made or joined leaves it, with no expense,
/// so the row stays imported.
/// </summary>
public class BankRow : IOwnedRecord
{
    public long Id { get; set; }

    public string OwnerId { get; set; } = string.Empty;

    public long AccountId { get; set; }

    public DateTime Date { get; set; }

    /// <summary>Money out positive, money in negative.</summary>
    public decimal Amount { get; set; }

    /// <summary>As read: whitespace collapsed, at most 500 characters.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>The first two words of the description, for learning store
    /// names and categories. See <c>ImportText.Key</c>.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>64 hex characters, unique per account. See <c>ImportText.Fingerprint</c>.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    public BankRowOutcome Outcome { get; set; }

    /// <summary>The expense it added or joined.</summary>
    public long? ExpenseId { get; set; }

    /// <summary>The navigation, so a row and the expense it adds go in with one
    /// SaveChanges: the expense has no id until then.</summary>
    public Expense? Expense { get; set; }

    /// <summary>The bill it paid.</summary>
    public long? BillId { get; set; }

    public DateTime CreateTime { get; set; }
}
```

- [ ] **Step 4: Add them to the DbContext**

In `BillsMinimalApi/Data/AppDbContext.cs`:

1. After `public DbSet<ReceiptPhoto> ReceiptPhotos => Set<ReceiptPhoto>();` add:

```csharp
    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();

    public DbSet<BankRow> BankRows => Set<BankRow>();
```

2. At the end of `OnModelCreating`, after the `photo.HasQueryFilter(...)` line, add:

```csharp
        var account = modelBuilder.Entity<BankAccount>();

        account.Property(a => a.OwnerId)
            .IsRequired()
            .HasMaxLength(450);

        // The constraint and the cascade, with no navigation — as for Bill.
        account.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(a => a.OwnerId)
            .OnDelete(DeleteBehavior.Cascade);

        // Unique per owner ignoring case: an index on lower("Name") that EF
        // cannot express, so the AddBankImport migration makes it in SQL.
        account.Property(a => a.Name)
            .IsRequired()
            .HasMaxLength(ImportLimits.MaxNameLength);

        // The name, not the number, as for categories.
        account.Property(a => a.Kind)
            .HasConversion<string>()
            .HasMaxLength(16);

        account.Property(a => a.Layout)
            .HasColumnType("jsonb");

        account.Property(a => a.Version)
            .IsConcurrencyToken();

        account.Property(a => a.CreateTime)
            .IsRequired()
            .HasConversion(UtcConverter);

        account.Property(a => a.UpdateTime).HasConversion(NullableUtcConverter);

        // The same fail-closed ownership rule as Bills — see the comment there.
        account.HasQueryFilter(a => a.OwnerId == _currentUser.Id);

        var bankRow = modelBuilder.Entity<BankRow>();

        bankRow.Property(r => r.OwnerId)
            .IsRequired()
            .HasMaxLength(450);

        bankRow.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(r => r.OwnerId)
            .OnDelete(DeleteBehavior.Cascade);

        // Deleting an account deletes its rows, at the database.
        bankRow.HasOne<BankAccount>()
            .WithMany()
            .HasForeignKey(r => r.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        // Deleting an expense or a bill leaves the row, so it stays imported.
        bankRow.HasOne(r => r.Expense)
            .WithMany()
            .HasForeignKey(r => r.ExpenseId)
            .OnDelete(DeleteBehavior.SetNull);

        bankRow.HasOne<Bill>()
            .WithMany()
            .HasForeignKey(r => r.BillId)
            .OnDelete(DeleteBehavior.SetNull);

        bankRow.Property(r => r.Amount)
            .HasColumnType("numeric(12,2)");

        bankRow.Property(r => r.Description)
            .IsRequired()
            .HasMaxLength(ImportLimits.MaxDescriptionLength);

        bankRow.Property(r => r.Key)
            .IsRequired()
            .HasMaxLength(60);

        bankRow.Property(r => r.Fingerprint)
            .IsRequired()
            .HasMaxLength(64)
            .IsFixedLength();

        bankRow.Property(r => r.Outcome)
            .HasConversion<string>()
            .HasMaxLength(16);

        bankRow.Property(r => r.Date).HasConversion(UtcConverter);

        bankRow.Property(r => r.CreateTime)
            .IsRequired()
            .HasConversion(UtcConverter);

        // A row is imported once per account. The name is what the import
        // matches to answer a clash with its own 409.
        bankRow.HasIndex(r => new { r.AccountId, r.Fingerprint })
            .IsUnique()
            .HasDatabaseName("IX_BankRows_AccountId_Fingerprint");

        // Learning looks rows up by key across all of the owner's accounts.
        bankRow.HasIndex(r => new { r.OwnerId, r.Key });

        // The same fail-closed ownership rule as Bills — see the comment there.
        bankRow.HasQueryFilter(r => r.OwnerId == _currentUser.Id);
```

EF makes the `ExpenseId` and `BillId` indexes itself, as it does for every foreign key.

- [ ] **Step 5: Make the migration**

Run (from the repo root): `dotnet ef migrations add AddBankImport --project BillsMinimalApi --context AppDbContext`
Expected: "Done." and three changed files under `BillsMinimalApi/Migrations/`: the new
`<timestamp>_AddBankImport.cs`, its `.Designer.cs`, and `AppDbContextModelSnapshot.cs`.

Open `<timestamp>_AddBankImport.cs`. At the end of `Up`, after the last `CreateIndex`, add:

```csharp
            // Unique per owner ignoring case. EF cannot express an index on an
            // expression, so it is made here. The endpoint matches the name to
            // answer a clash with NameTaken.
            migrationBuilder.Sql(
                "CREATE UNIQUE INDEX \"IX_BankAccounts_OwnerId_LowerName\" ON \"BankAccounts\" (\"OwnerId\", lower(\"Name\"));");
```

`Down` needs no change: dropping the table drops the index.

Check the generated `Up` creates `BankAccounts` before `BankRows`, has `"Layout"` as `jsonb`,
`"Fingerprint"` as `character(64)`, `"Amount"` as `numeric(12,2)`, and the unique
`IX_BankRows_AccountId_Fingerprint`.

- [ ] **Step 6: Write the account routes**

`BillsMinimalApi/Endpoints/BankAccountEndpoints.cs`:

```csharp
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BillsMinimalApi.Endpoints;

public static class BankAccountEndpoints
{
    public const string Route = "/restapi/bank-accounts";

    /// <summary>The unique index on ("OwnerId", lower("Name")), made in the
    /// AddBankImport migration.</summary>
    public const string NameIndex = "IX_BankAccounts_OwnerId_LowerName";

    public static BankAccountDto ToDto(BankAccount account) => new()
    {
        Id = account.Id,
        Name = account.Name,
        Kind = account.Kind,
        HasLayout = account.Layout is not null,
        Version = account.Version,
    };

    public static void MapBankAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Route).WithTags("Bank accounts");

        // LIST, BY NAME
        group.MapGet("/", async (AppDbContext db, CancellationToken cancellationToken) =>
        {
            var accounts = await db.BankAccounts
                .AsNoTracking()
                .OrderBy(a => a.Name.ToLower())
                .ThenBy(a => a.Id)
                .ToListAsync(cancellationToken);

            return Results.Ok(accounts.Select(ToDto).ToList());
        });

        // CREATE
        group.MapPost("/", async (BankAccountDto dto, AppDbContext db, CancellationToken cancellationToken) =>
        {
            if (Problem(dto, out var name) is { } problem)
                return Results.BadRequest(problem);

            if (await NameTakenAsync(db, name, exceptId: 0, cancellationToken))
                return Results.Conflict(ImportMessages.NameTaken);

            var account = new BankAccount { Name = name, Kind = dto.Kind };
            db.BankAccounts.Add(account);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (IsNameTaken(ex))
            {
                // Two creates at once: the index decides.
                return Results.Conflict(ImportMessages.NameTaken);
            }

            return Results.Created($"{Route}/{account.Id}", ToDto(account));
        });

        // RENAME, OR CHANGE THE KIND
        group.MapPut("/{id:long}", async (long id, BankAccountDto dto, AppDbContext db, CancellationToken cancellationToken) =>
        {
            if (Problem(dto, out var name) is { } problem)
                return Results.BadRequest(problem);

            var account = await db.BankAccounts.SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
            if (account is null)
                return Results.NotFound();

            if (await NameTakenAsync(db, name, exceptId: id, cancellationToken))
                return Results.Conflict(ImportMessages.NameTaken);

            account.Name = name;
            account.Kind = dto.Kind;

            // Optimistic concurrency, exactly as the bill PUT does it.
            db.Entry(account).Property(a => a.Version).OriginalValue = dto.Version;
            account.Version = dto.Version + 1;

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(BillMessages.Changed);
            }
            catch (DbUpdateException ex) when (IsNameTaken(ex))
            {
                return Results.Conflict(ImportMessages.NameTaken);
            }

            return Results.Ok(ToDto(account));
        });

        // DELETE
        //
        // Its bank rows go with it, at the database. The expenses they added or
        // joined, and the bills they paid, stay.
        group.MapDelete("/{id:long}", async (long id, AppDbContext db, CancellationToken cancellationToken) =>
        {
            var account = await db.BankAccounts.SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
            if (account is null)
                return Results.NotFound();

            db.BankAccounts.Remove(account);
            await db.SaveChangesAsync(cancellationToken);

            return Results.NoContent();
        });
    }

    /// <summary>The refusal for a bad name or kind, or null; <paramref name="name"/>
    /// is the name trimmed.</summary>
    private static string? Problem(BankAccountDto dto, out string name)
    {
        name = (dto.Name ?? string.Empty).Trim();

        if (name.Length is < 1 or > ImportLimits.MaxNameLength)
            return ImportMessages.BadName;

        return Enum.IsDefined(dto.Kind) ? null : ImportMessages.BadKind;
    }

    /// <summary>Compared lower-cased, as the unique index compares them. The
    /// index stays the backstop for two writes at once.</summary>
    private static Task<bool> NameTakenAsync(AppDbContext db, string name, long exceptId, CancellationToken cancellationToken) =>
        db.BankAccounts.AnyAsync(a => a.Id != exceptId && a.Name.ToLower() == name.ToLower(), cancellationToken);

    private static bool IsNameTaken(DbUpdateException ex) =>
        ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: NameIndex,
        };
}
```

In `BillsMinimalApi/Program.cs`, after `app.MapReceiptEndpoints();` add:

```csharp
app.MapBankAccountEndpoints();
```

- [ ] **Step 7: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~BankAccountTests"`
Expected: PASS.

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: PASS, every test. Booting the host runs the new migration.

- [ ] **Step 8: Commit**

```bash
git add BillsMinimalApi/Models/BankAccount.cs BillsMinimalApi/Models/BankRow.cs BillsMinimalApi/Data/AppDbContext.cs BillsMinimalApi/Migrations BillsMinimalApi/Endpoints/BankAccountEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/BankAccountTests.cs
git commit -m "Add bank accounts and imported bank rows, with routes to list, create, rename and delete accounts, names unique per owner ignoring case" -- BillsMinimalApi/Models/BankAccount.cs BillsMinimalApi/Models/BankRow.cs BillsMinimalApi/Data/AppDbContext.cs BillsMinimalApi/Migrations BillsMinimalApi/Endpoints/BankAccountEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/BankAccountTests.cs
git status --short
```

Expected `git status --short`: exactly the two lines in Global Constraints.

---


### Task 7: Reading a file through the API — `POST /restapi/imports/read`

**Files:**
- Modify: `BillsMinimalApi/Repeating/CatchUpFilter.cs`
- Create: `BillsMinimalApi/Importing/ImportReads.cs`
- Create: `BillsMinimalApi/Endpoints/ImportEndpoints.cs`
- Modify: `BillsMinimalApi/Program.cs`
- Create: `tests/BillsMinimalApi.Tests/BankFiles.cs`
- Test: `tests/BillsMinimalApi.Tests/ImportReadTests.cs`

**Interfaces:**
- Consumes: `CsvTable`, `LayoutGuess`, `BankRowReader`, `ImportText` (Tasks 3–4); `ImportSorting` and
  its records (Task 5); `BankAccount`, `BankRow`, `AppDbContext.BankAccounts`/`BankRows`, the
  fixture helpers and `Routes` (Task 6); `ImportReading`, `ImportLayout`, `ImportMessages`,
  `ImportLimits` (Task 2).
- Produces:
  - `CatchUpFilter.CatchUpQuietlyAsync(HttpContext http)` (public static);
  - `sealed record ReadAnswer(ImportReading? Reading, string? Refusal)` and
    `ImportReads.ReadAsync(AppDbContext db, BankAccount account, byte[] bytes, ImportLayout? given, CancellationToken ct)`
    (namespace `BillsMinimalApi.Importing`);
  - `ImportEndpoints` with `Route = "/restapi/imports"`, `LogCategory = "BillsMinimalApi.Importing"`,
    `FileField = "file"`, `AccountField = "accountId"`, `LayoutField = "layout"`, and
    `MapImportEndpoints`;
  - test helpers `BankFiles.Chequing`, `BankFiles.Csv(...)`, `BankFiles.Form(...)`,
    `BankFiles.PostReadAsync(...)`, `BankFiles.ReadAsync(...)`.

**The form.** `multipart/form-data` with:
- `file`: the CSV. The web app always names it `statement.csv`, so the user's file name never
  leaves the browser.
- `accountId`;
- optionally `layout`: an `ImportLayout` as JSON, with web defaults and enums as numbers.

- [ ] **Step 1: Write the test helpers**

`tests/BillsMinimalApi.Tests/BankFiles.cs`:

```csharp
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Tests;

/// <summary>Made-up bank files, and the calls that read them.</summary>
public static class BankFiles
{
    /// <summary>
    /// A chequing export with a header and month/day/year dates, purchases
    /// negative. Its rows are lines 2 to 6: pay, a coffee, groceries, a
    /// transfer, and a bill payment.
    /// </summary>
    public static readonly string Chequing = Csv(
        "Date,Description,Amount",
        "12/01/2026,PAYROLL DEPOSIT MAPLE CORP,2150.00",
        "12/03/2026,TIM HORTONS #1234 TORONTO ON,-4.35",
        "12/04/2026,LOBLAWS 1029 TORONTO ON,-84.12",
        "12/05/2026,TRANSFER TO SAVINGS,-500.00",
        "12/14/2026,BILL PAYMENT ROGERS,-85.00");

    public static string Csv(params string[] lines) => string.Join("\n", lines) + "\n";

    /// <summary>The read route's form: the file, the account and, when given,
    /// a layout as JSON.</summary>
    public static MultipartFormDataContent Form(byte[] bytes, long accountId, ImportLayout? layout = null)
    {
        var form = new MultipartFormDataContent();

        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "statement.csv");

        form.Add(new StringContent(accountId.ToString(CultureInfo.InvariantCulture)), "accountId");

        if (layout is not null)
        {
            form.Add(new StringContent(JsonSerializer.Serialize(layout, JsonSerializerOptions.Web)), "layout");
        }

        return form;
    }

    public static Task<HttpResponseMessage> PostReadAsync(
        HttpClient client, long accountId, string csv, ImportLayout? layout = null) =>
        client.PostAsync(Routes.ImportRead, Form(Encoding.UTF8.GetBytes(csv), accountId, layout));

    public static async Task<ImportReading> ReadAsync(
        HttpClient client, long accountId, string csv, ImportLayout? layout = null)
    {
        var response = await PostReadAsync(client, accountId, csv, layout);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ImportReading>())!;
    }
}
```

- [ ] **Step 2: Write the failing tests**

`tests/BillsMinimalApi.Tests/ImportReadTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using System.Text;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Reading a file: it is sorted against your bills, spending and history, and
/// nothing is stored.
/// </summary>
public sealed class ImportReadTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private async Task<string?> MessageOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<string>();

    [Fact]
    public async Task A_file_is_sorted_against_your_bills_and_spending()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));
        var tim = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        Assert.Equal(new[] { 2, 3, 4, 5, 6 }, reading.Rows.Select(r => r.Line));
        Assert.Equal(
            new[] { ImportGroup.LeftOut, ImportGroup.Recorded, ImportGroup.New, ImportGroup.LeftOut, ImportGroup.Recorded },
            reading.Rows.Select(r => r.Group));
        Assert.Equal(
            new[] { ImportReasons.MoneyIn, "joined to Tim Hortons", string.Empty, ImportReasons.Transfer, "pays Rogers (due Dec 14)" },
            reading.Rows.Select(r => r.Reason));

        Assert.Equal(-2150m, reading.Rows[0].Amount);

        var joined = reading.Rows[1];
        Assert.Equal(ImportDecision.Join, joined.Decision);
        Assert.Equal(tim.Id, joined.ExpenseId);
        Assert.Equal(tim.Version, joined.MatchVersion);

        var added = reading.Rows[2];
        Assert.Equal(ImportDecision.Add, added.Decision);
        Assert.Equal(84.12m, added.Amount);
        Assert.Equal("Loblaws Toronto", added.StoreName);
        Assert.Equal(SpendingCategory.Other, added.Category);
        Assert.True(added.Paid);

        var paying = reading.Rows[4];
        Assert.Equal(ImportDecision.PayBill, paying.Decision);
        Assert.Equal(rogers.Id, paying.BillId);
        Assert.Equal(rogers.Version, paying.MatchVersion);

        Assert.Equal(0, reading.AlreadyImported);
        Assert.Empty(reading.Unreadable);
    }

    [Fact]
    public async Task The_first_file_of_an_account_is_shown_for_confirming()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        Assert.True(reading.NeedsConfirming);
        Assert.Equal("Date,Description,Amount", reading.Layout.Signature);
        Assert.Equal(2, reading.Layout.AmountColumn);
        Assert.True(reading.Layout.MoneyOutIsNegative);
        Assert.Equal(DateOrder.MonthDayYear, reading.Layout.DateOrder);
        Assert.Equal(new[] { "Date", "Description", "Amount" }, reading.Columns.Select(c => c.Header));
        Assert.Equal("12/01/2026", reading.Columns[0].Sample);
        Assert.Equal(5, reading.Sample.Count);
        Assert.Equal(D(2026, 12, 3), reading.Sample[1].Date);
        Assert.Equal("TIM HORTONS #1234 TORONTO ON", reading.Sample[1].Description);
        Assert.Equal(4.35m, reading.Sample[1].Amount);
    }

    [Fact]
    public async Task Reading_stores_nothing()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));
        await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3));

        await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.Single(await Fixture.ReadExpensesAsync());
        Assert.False((await Fixture.ReadEntityAsync(rogers.Id))!.Paid);
        Assert.Null((await Fixture.ReadAccountAsync(account.Id))!.Layout);
    }

    [Fact]
    public async Task Reading_brings_repeating_bills_up_to_date_first()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var november = await Fixture.CreateRepeatingBillAsync("Rogers", D(2026, 11, 14), paymentDue: 85m);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        // Catch-up made December's bill, which only then could the row pay.
        var series = await Fixture.ReadSeriesOfAsync(november.Id);
        var december = (await Fixture.ReadSeriesBillsAsync(series.Id)).Single(b => b.DueDate == D(2026, 12, 14));

        Assert.Equal(december.Id, reading.Rows[4].BillId);
    }

    [Fact]
    public async Task A_layout_sent_with_the_file_is_used()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var first = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);
        var dayFirst = first.Layout.WithRoles(first.Layout.Roles(), DateOrder.DayMonthYear, moneyOutIsNegative: true)!;

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing, dayFirst);

        Assert.True(reading.NeedsConfirming);
        Assert.Equal(DateOrder.DayMonthYear, reading.Layout.DateOrder);
        Assert.Equal(D(2026, 1, 12), reading.Rows[0].Date);

        // 12/14/2026 has no 14th month.
        Assert.Equal(new[] { 6 }, reading.Unreadable);
    }

    [Fact]
    public async Task Another_users_spending_and_bills_are_never_matched()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), client: Fixture.OtherClient);
        await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14), client: Fixture.OtherClient);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        Assert.Equal(ImportGroup.New, reading.Rows[1].Group);
        Assert.Equal(ImportGroup.New, reading.Rows[4].Group);
    }

    [Fact]
    public async Task Another_users_account_is_not_found()
    {
        var theirs = await Fixture.CreateAccountAsync("Their Visa", client: Fixture.OtherClient);

        var response = await BankFiles.PostReadAsync(Client, theirs.Id, BankFiles.Chequing);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Signed_out_reads_are_refused()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        var response = await BankFiles.PostReadAsync(Fixture.AnonymousClient, account.Id, BankFiles.Chequing);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_file_that_is_not_a_bank_export_is_refused()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        var picture = await Client.PostAsync(
            Routes.ImportRead, BankFiles.Form(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00, 0x1A }, account.Id));
        var noDates = await BankFiles.PostReadAsync(Client, account.Id, BankFiles.Csv("Name,Amount", "COFFEE,4.35", "TEA,3.10"));

        Assert.Equal(HttpStatusCode.BadRequest, picture.StatusCode);
        Assert.Equal(ImportMessages.NoTable, await MessageOf(picture));
        Assert.Equal(HttpStatusCode.BadRequest, noDates.StatusCode);
        Assert.Equal(ImportMessages.NoTable, await MessageOf(noDates));
    }

    [Fact]
    public async Task A_file_over_1_MB_is_too_large()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var bytes = Enumerable.Repeat((byte)'a', (int)ImportLimits.MaxBytes + 1).ToArray();

        var response = await Client.PostAsync(Routes.ImportRead, BankFiles.Form(bytes, account.Id));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.TooLarge, await MessageOf(response));
    }

    [Fact]
    public async Task A_file_of_more_than_5000_rows_is_too_large()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var csv = new StringBuilder("Date,Description,Amount\n");

        for (var i = 0; i <= ImportLimits.MaxRows; i++)
        {
            csv.Append("12/01/2026,COFFEE,-4.35\n");
        }

        var response = await BankFiles.PostReadAsync(Client, account.Id, csv.ToString());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.TooLarge, await MessageOf(response));
    }
}
```

- [ ] **Step 3: Run the tests to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ImportReadTests"`
Expected: FAIL. Every test gets 404 or 405, because there is no read route yet.

- [ ] **Step 4: Let a POST catch up**

Replace the body of `BillsMinimalApi/Repeating/CatchUpFilter.cs` from `public sealed class CatchUpFilter`
to the end with:

```csharp
public sealed class CatchUpFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (HttpMethods.IsGet(context.HttpContext.Request.Method))
        {
            await CatchUpQuietlyAsync(context.HttpContext);
        }

        return await next(context);
    }

    /// <summary>
    /// Brings the signed-in user's repeating bills up to date, and logs rather
    /// than throws when that fails. Public for a route that reads bills without
    /// being a GET: the bank import's read, which matches rows against them.
    /// </summary>
    public static async Task CatchUpQuietlyAsync(HttpContext http)
    {
        if (http.RequestServices.GetRequiredService<ICurrentUser>().Id is not { } ownerId)
        {
            return;
        }

        var services = http.RequestServices;
        var db = services.GetRequiredService<AppDbContext>();
        var today = UtcDateTime.TodayFrom(services.GetRequiredService<TimeProvider>());

        try
        {
            await RepeatingBills.CatchUpAsync(db, ownerId, today, http.RequestAborted);
        }
        catch (Exception ex) when (!http.RequestAborted.IsCancellationRequested)
        {
            // A read should not fail because the bills it would have made
            // could not be. The transaction rolled back, so nothing of the
            // attempt was kept, and the next read tries again. No payee or
            // amount is logged: the message is fixed, and EF's exceptions
            // carry no parameter values without sensitive-data logging.
            db.ChangeTracker.Clear();

            services.GetRequiredService<ILogger<CatchUpFilter>>()
                .LogError(ex, "Catching up repeating bills failed; answering the read without it.");
        }
    }
}
```

Keep the file's `using` lines and its class summary as they are.

- [ ] **Step 5: Write the reading**

`BillsMinimalApi/Importing/ImportReads.cs`:

```csharp
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Importing;

/// <summary>A reading, or the sentence it was refused with.</summary>
public sealed record ReadAnswer(ImportReading? Reading, string? Refusal);

/// <summary>
/// Reads a file for an account and sorts its rows against what the database
/// holds. Stores nothing.
/// </summary>
public static class ImportReads
{
    /// <summary>How many rows the confirm step shows.</summary>
    public const int SampleRows = 5;

    /// <param name="given">The confirm step's layout, or null to use the
    /// account's saved one or recognise the columns afresh.</param>
    public static async Task<ReadAnswer> ReadAsync(
        AppDbContext db,
        BankAccount account,
        byte[] bytes,
        ImportLayout? given,
        CancellationToken cancellationToken)
    {
        if (bytes.Length > ImportLimits.MaxBytes)
        {
            return Refuse(ImportMessages.TooLarge);
        }

        if (CsvTable.Read(bytes) is not { } table)
        {
            return Refuse(ImportMessages.NoTable);
        }

        var hasHeader = LayoutGuess.HasHeader(table);

        if (table.Records.Count - (hasHeader ? 1 : 0) > ImportLimits.MaxRows)
        {
            return Refuse(ImportMessages.TooLarge);
        }

        var signature = LayoutGuess.Signature(table);
        var saved = account.ReadLayout();
        ImportLayout? layout;
        bool needsConfirming;

        if (given is not null)
        {
            // The header and signature are the file's, whatever was sent.
            given.HasHeader = hasHeader;
            given.Signature = signature;
            layout = given.Fits(table.ColumnCount) ? given : null;
            needsConfirming = true;
        }
        else if (saved is not null && saved.Signature == signature && saved.Fits(table.ColumnCount))
        {
            layout = saved;
            needsConfirming = false;
        }
        else
        {
            layout = LayoutGuess.Guess(table, saved?.DateOrder);
            needsConfirming = true;
        }

        if (layout is null)
        {
            return Refuse(ImportMessages.NoTable);
        }

        var file = BankRowReader.Read(table, layout);

        // A layout from the confirm step may read nothing; the step then shows
        // an empty sample to fix. Otherwise a file with no readable row is not
        // a bank export.
        if (file.Rows.Count == 0 && given is null)
        {
            return Refuse(ImportMessages.NoTable);
        }

        var sorted = file.Rows.Count == 0
            ? new SortedRows(Array.Empty<ImportRowDto>(), 0)
            : await SortAsync(db, account, file.Rows, cancellationToken);

        return new ReadAnswer(
            new ImportReading
            {
                Layout = layout,
                NeedsConfirming = needsConfirming,
                Columns = LayoutGuess.Columns(table),
                Sample = file.Rows
                    .Take(SampleRows)
                    .Select(r => new ImportSampleRow { Line = r.Line, Date = r.Date, Description = r.Description, Amount = r.Amount })
                    .ToList(),
                Rows = sorted.Rows.ToList(),
                AlreadyImported = sorted.AlreadyImported,
                Unreadable = file.Unreadable.ToList(),
            },
            null);
    }

    private static ReadAnswer Refuse(string message) => new(null, message);

    /// <summary>Loads what the rows are sorted against: this account's stored
    /// fingerprints, unpaid bills and unjoined expenses near the file's dates,
    /// and the history to learn from. The ownership filter scopes every query.</summary>
    private static async Task<SortedRows> SortAsync(
        AppDbContext db,
        BankAccount account,
        IReadOnlyList<BankFileRow> rows,
        CancellationToken cancellationToken)
    {
        var first = rows.Min(r => r.Date);
        var last = rows.Max(r => r.Date);

        var prints = rows
            .Select(r => ImportText.Fingerprint(r.Date, r.Amount, r.Description, r.Occurrence))
            .ToList();

        var keys = rows
            .Select(r => ImportText.Key(r.Description))
            .Where(k => k.Length > 0)
            .Distinct()
            .ToList();

        var stored = await db.BankRows
            .Where(r => r.AccountId == account.Id && prints.Contains(r.Fingerprint))
            .Select(r => r.Fingerprint)
            .ToListAsync(cancellationToken);

        var billsFrom = first.AddDays(-ImportSorting.BillWindowDays);
        var billsTo = last.AddDays(ImportSorting.BillWindowDays);

        var bills = await db.Bills
            .AsNoTracking()
            .Where(b => !b.Paid && b.DueDate >= billsFrom && b.DueDate <= billsTo)
            .Select(b => new BillCandidate(b.Id, b.PayeeName, b.DueDate, b.PaymentDue, b.IsCardPayment, b.Version))
            .ToListAsync(cancellationToken);

        var expensesFrom = first.AddDays(-ImportSorting.ExpenseDaysBefore);
        var expensesTo = last.AddDays(ImportSorting.ExpenseDaysAfter);

        // Not one a bank row already added or joined.
        var expenses = await db.Expenses
            .AsNoTracking()
            .Where(e => e.Date >= expensesFrom && e.Date <= expensesTo && !db.BankRows.Any(r => r.ExpenseId == e.Id))
            .Select(e => new ExpenseCandidate(
                e.Id, e.Merchant, e.Date, e.Total, e.Paid, e.BillId, e.Bill != null && e.Bill.ChargedToCard, e.Version))
            .ToListAsync(cancellationToken);

        // Newest first, so the newest teaches.
        var added = await db.BankRows
            .AsNoTracking()
            .Where(r => r.Outcome == BankRowOutcome.Added && r.Expense != null && keys.Contains(r.Key))
            .OrderByDescending(r => r.Id)
            .Select(r => new AddedHistory(r.Key, r.Expense!.Merchant, r.Expense.Category))
            .ToListAsync(cancellationToken);

        // Every expense's name and category, newest first. Two short columns
        // of a personal ledger; the key is computed in .NET, so it cannot be
        // filtered on in SQL.
        var recorded = await db.Expenses
            .AsNoTracking()
            .OrderByDescending(e => e.Date)
            .ThenByDescending(e => e.Id)
            .Select(e => new ExpenseHistory(e.Merchant, e.Category))
            .ToListAsync(cancellationToken);

        return ImportSorting.Sort(
            account.Kind,
            rows,
            stored.ToHashSet(StringComparer.Ordinal),
            bills,
            expenses,
            ImportSorting.Learn(keys, added, recorded));
    }
}
```

- [ ] **Step 6: Write the read route**

`BillsMinimalApi/Endpoints/ImportEndpoints.cs`:

```csharp
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Importing;
using BillsMinimalApi.Repeating;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Endpoints;

public static class ImportEndpoints
{
    public const string Route = "/restapi/imports";

    /// <summary>Where the import logs. Counts and durations only: never a
    /// description, store name, payee, amount or file name.</summary>
    public const string LogCategory = "BillsMinimalApi.Importing";

    public const string FileField = "file";

    public const string AccountField = "accountId";

    public const string LayoutField = "layout";

    public static void MapImportEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Route).WithTags("Imports");

        // READ A FILE
        //
        // Stores nothing: the file is read, sorted against your bills and
        // spending, and forgotten. Only Import saves.
        //
        // The form is read by hand, not bound, because one of its fields is
        // JSON. DisableAntiforgery for the reason given on the photo upload
        // route.
        group.MapPost("/read", async (
            HttpRequest request,
            AppDbContext db,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (!request.HasFormContentType)
                return Results.BadRequest(ImportMessages.NoTable);

            var form = await request.ReadFormAsync(cancellationToken);

            if (!long.TryParse(form[AccountField].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var accountId))
                return Results.NotFound();

            // Not tracked: catch-up below clears the change tracker.
            var account = await db.BankAccounts
                .AsNoTracking()
                .SingleOrDefaultAsync(a => a.Id == accountId, cancellationToken);

            if (account is null)
                return Results.NotFound();

            if (form.Files.GetFile(FileField) is not { Length: > 0 } file)
                return Results.BadRequest(ImportMessages.NoTable);

            if (file.Length > ImportLimits.MaxBytes)
                return Results.BadRequest(ImportMessages.TooLarge);

            ImportLayout? given = null;

            if (form[LayoutField].ToString() is { Length: > 0 } layoutJson)
            {
                try
                {
                    given = JsonSerializer.Deserialize<ImportLayout>(layoutJson, JsonSerializerOptions.Web);
                }
                catch (JsonException)
                {
                    return Results.BadRequest(ImportMessages.NoTable);
                }
            }

            byte[] bytes;

            await using (var stream = file.OpenReadStream())
            using (var buffer = new MemoryStream())
            {
                await stream.CopyToAsync(buffer, cancellationToken);
                bytes = buffer.ToArray();
            }

            // Bills that paid themselves and the next bill of each series are
            // in place before rows are matched against them, as for any read of
            // bills or spending.
            await CatchUpFilter.CatchUpQuietlyAsync(request.HttpContext);

            var clock = Stopwatch.StartNew();
            var answer = await ImportReads.ReadAsync(db, account, bytes, given, cancellationToken);

            if (answer.Reading is not { } reading)
                return Results.BadRequest(answer.Refusal);

            loggers.CreateLogger(LogCategory).LogInformation(
                "Import read: {Rows} rows, {New} new, {Recorded} already recorded, {LeftOut} left out, "
                + "{AlreadyImported} already imported, {Unreadable} unreadable, needs confirming {NeedsConfirming}, {DurationMs} ms",
                reading.Rows.Count,
                CountIn(reading, ImportGroup.New),
                CountIn(reading, ImportGroup.Recorded),
                CountIn(reading, ImportGroup.LeftOut),
                reading.AlreadyImported,
                reading.Unreadable.Count,
                reading.NeedsConfirming,
                clock.ElapsedMilliseconds);

            return Results.Ok(reading);
        })
        .DisableAntiforgery();
    }

    private static int CountIn(ImportReading reading, ImportGroup group) =>
        reading.Rows.Count(r => r.Group == group);
}
```

In `BillsMinimalApi/Program.cs`, after `app.MapBankAccountEndpoints();` add:

```csharp
app.MapImportEndpoints();
```

- [ ] **Step 7: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ImportReadTests|FullyQualifiedName~CatchUpTests"`
Expected: PASS.

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: PASS, every test.

- [ ] **Step 8: Commit**

```bash
git add BillsMinimalApi/Repeating/CatchUpFilter.cs BillsMinimalApi/Importing/ImportReads.cs BillsMinimalApi/Endpoints/ImportEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/BankFiles.cs tests/BillsMinimalApi.Tests/ImportReadTests.cs
git commit -m "Read a bank file through the API after catching up repeating bills, sorting its rows against the user's bills, spending and history without storing anything" -- BillsMinimalApi/Repeating/CatchUpFilter.cs BillsMinimalApi/Importing/ImportReads.cs BillsMinimalApi/Endpoints/ImportEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/BankFiles.cs tests/BillsMinimalApi.Tests/ImportReadTests.cs
git status --short
```

Expected `git status --short`: exactly the two lines in Global Constraints.

---

### Task 8: Importing — `POST /restapi/imports`

**Files:**
- Create: `BillsMinimalApi/Importing/BankImporter.cs`
- Modify: `BillsMinimalApi/Endpoints/ImportEndpoints.cs`
- Modify: `tests/BillsMinimalApi.Tests/BankFiles.cs`
- Modify: `tests/BillsMinimalApi.Tests/CapturedLogs.cs`
- Test: `tests/BillsMinimalApi.Tests/ImportTests.cs`

**Interfaces:**
- Consumes: everything from Tasks 2–7; `BillSpending.ReconcileAsync` and `UtcDateTime` (existing).
- Produces:
  - `ImportRefusedException(bool accountNotFound)`, with `AccountNotFound`;
  - `BankImporter` with:
    - constants `FingerprintIndex` and `AmountLimit`;
    - `string? Check(ImportRequest)`;
    - `Task<ImportOutcome> ImportAsync(AppDbContext, string ownerId, ImportRequest, DateTime today, CancellationToken)`;
    - `bool IsFingerprintTaken(DbUpdateException)`;
  - the import route on `ImportEndpoints`;
  - test helpers `BankFiles.Card`, `BankFiles.Request(...)`, `BankFiles.PostImportAsync(...)`,
    `BankFiles.ImportAsync(...)` and `BankFiles.ReadAndImportAsync(...)`.

**Two imports of one file at once.** The import takes the per-user advisory lock that catch-up
takes, so a second import waits for the first to commit. It then finds every row's fingerprint
already stored, counts them as already imported, and answers 200 "Nothing new to import". Nothing
is saved twice. The unique index on (`AccountId`, `Fingerprint`) stays as the backstop and maps to
409 `Changed`. See "Notes on the spec".

- [ ] **Step 1: Capture the API's information logs in tests**

In `tests/BillsMinimalApi.Tests/CapturedLogs.cs`:

1. Change the first sentence of the class summary to: "Records every log entry at Warning or
   above from the API under test, and the API's own Information entries (categories starting
   `BillsMinimalApi.`), so a test can tell a read that quietly failed from one that did its work,
   and can check that logs hold counts and never what a bank file said."

2. Replace the `CapturingLogger` class with:

```csharp
    private sealed class CapturingLogger(string category, ILogger inner, ConcurrentQueue<Entry> entries) : ILogger
    {
        private bool Captures(LogLevel level) =>
            level >= LogLevel.Warning
            || (level >= LogLevel.Information && category.StartsWith("BillsMinimalApi.", StringComparison.Ordinal));

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => Captures(logLevel) || inner.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (Captures(logLevel))
            {
                entries.Enqueue(new Entry(category, logLevel, formatter(state, exception), exception));
            }

            if (inner.IsEnabled(logLevel))
            {
                inner.Log(logLevel, eventId, state, exception, formatter);
            }
        }
    }
```

- [ ] **Step 2: Add the import helpers**

In `tests/BillsMinimalApi.Tests/BankFiles.cs`, add after `Chequing`:

```csharp
    /// <summary>
    /// A credit card export with a header, purchases positive. Its rows are
    /// lines 2 to 6: a coffee, a refund, a payment onto the card, and two
    /// subscriptions.
    /// </summary>
    public static readonly string Card = Csv(
        "Date,Description,Amount",
        "12/03/2026,TIM HORTONS #1234 TORONTO ON,4.35",
        "12/04/2026,BOOKSHOP 22 TORONTO ON,-42.99",
        "12/05/2026,PAYMENT - THANK YOU,-500.00",
        "12/20/2026,NETFLIX.COM,16.99",
        "12/21/2026,SPOTIFY,11.99");
```

and add after `ReadAsync`:

```csharp
    /// <summary>What Import sends for <paramref name="reading"/>: every row as
    /// the preview leaves it, after ticking or unticking the rows
    /// <paramref name="toggle"/> picks.</summary>
    public static ImportRequest Request(long accountId, ImportReading reading, Func<ImportRowDto, bool>? toggle = null)
    {
        var rows = reading.Rows.Select(r => new ImportPreviewRow(r)).ToList();

        foreach (var row in rows.Where(r => toggle?.Invoke(r.Row) == true))
        {
            row.Toggle();
        }

        return new ImportRequest
        {
            AccountId = accountId,
            Layout = reading.Layout,
            Rows = rows.Select(r => r.ToDecision()).ToList(),
        };
    }

    public static Task<HttpResponseMessage> PostImportAsync(HttpClient client, ImportRequest request) =>
        client.PostAsJsonAsync(Routes.Imports, request);

    public static async Task<ImportOutcome> ImportAsync(HttpClient client, ImportRequest request)
    {
        var response = await PostImportAsync(client, request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ImportOutcome>())!;
    }

    /// <summary>Reads <paramref name="csv"/> and imports it as the preview
    /// suggests.</summary>
    public static async Task<ImportOutcome> ReadAndImportAsync(
        HttpClient client, long accountId, string csv, Func<ImportRowDto, bool>? toggle = null)
    {
        var reading = await ReadAsync(client, accountId, csv);
        return await ImportAsync(client, Request(accountId, reading, toggle));
    }
```

- [ ] **Step 3: Write the failing tests**

`tests/BillsMinimalApi.Tests/ImportTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Endpoints;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Import: one transaction that adds, joins, pays bills and skips, and stores
/// a bank row for each, so nothing is imported twice.
/// </summary>
public sealed class ImportTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private async Task<string?> MessageOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<string>();

    private Task<BankAccountDto> ChequingAsync() => Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

    private Task<BankAccountDto> CardAsync() => Fixture.CreateAccountAsync("TD Visa", AccountKind.CreditCard);

    [Fact]
    public async Task Import_adds_joins_pays_bills_and_skips()
    {
        Fixture.Clock.Set(D(2026, 12, 15));
        var account = await ChequingAsync();
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));
        var tim = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining);

        var outcome = await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);

        Assert.Equal(new ImportOutcome(Added: 1, Joined: 1, BillsPaid: 1, Skipped: 2, AlreadyImported: 0), outcome);

        var expenses = await Fixture.ReadExpensesAsync();

        // Joined from chequing: your entry is left exactly as it was.
        var joined = expenses.Single(e => e.Id == tim.Id);
        Assert.Equal(1, joined.Version);
        Assert.True(joined.Paid);
        Assert.Equal(SpendingCategory.Dining, joined.Category);

        var added = expenses.Single(e => e.Merchant == "Loblaws Toronto");
        Assert.Equal(84.12m, added.Total);
        Assert.Equal(D(2026, 12, 4), added.Date);
        Assert.Equal(SpendingCategory.Other, added.Category);
        Assert.True(added.Paid);
        Assert.Equal(Fixture.OwnerId, added.OwnerId);

        // Paid through the bill's own rules: its spending is recorded as today.
        Assert.True((await Fixture.ReadEntityAsync(rogers.Id))!.Paid);
        var billSpending = (await Fixture.ReadExpenseForBillAsync(rogers.Id))!;
        Assert.Equal(D(2026, 12, 15), billSpending.Date);
        Assert.True(billSpending.Paid);

        var rows = await Fixture.ReadBankRowsAsync();
        Assert.Equal(
            new[] { BankRowOutcome.Skipped, BankRowOutcome.Joined, BankRowOutcome.Added, BankRowOutcome.Skipped, BankRowOutcome.PaidBill },
            rows.Select(r => r.Outcome));
        Assert.Equal(tim.Id, rows[1].ExpenseId);
        Assert.Equal(added.Id, rows[2].ExpenseId);
        Assert.Equal(rogers.Id, rows[4].BillId);
        Assert.Equal("LOBLAWS TORONTO", rows[2].Key);
        Assert.Equal(-2150m, rows[0].Amount);
        Assert.All(rows, r => Assert.Equal(account.Id, r.AccountId));
        Assert.All(rows, r => Assert.Equal(64, r.Fingerprint.Length));

        Assert.Equal("Date,Description,Amount", (await Fixture.ReadAccountAsync(account.Id))!.ReadLayout()!.Signature);
    }

    [Fact]
    public async Task The_saved_layout_reads_the_next_file_with_the_same_header_without_asking()
    {
        var account = await ChequingAsync();
        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);

        var again = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);
        var otherHeader = await BankFiles.ReadAsync(
            Client, account.Id, BankFiles.Csv("Date,Details,Amount", "12/20/2026,COFFEE,-4.35", "12/21/2026,TEA,-3.10"));
        var listed = (await Client.GetFromJsonAsync<List<BankAccountDto>>(Routes.BankAccounts))!;

        Assert.False(again.NeedsConfirming);
        Assert.Empty(again.Rows);
        Assert.Equal(5, again.AlreadyImported);
        Assert.True(otherHeader.NeedsConfirming);
        Assert.True(Assert.Single(listed).HasLayout);
    }

    [Fact]
    public async Task An_overlapping_file_adds_nothing_twice()
    {
        var account = await ChequingAsync();
        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/04/2026,LOBLAWS 1029 TORONTO ON,-84.12",
            "12/14/2026,BILL PAYMENT ROGERS,-85.00",
            "12/16/2026,SHOPPERS DRUG MART 0921 TORONTO ON,-23.40"));

        Assert.Equal(2, reading.AlreadyImported);
        Assert.Equal(4, Assert.Single(reading.Rows).Line);

        var outcome = await BankFiles.ImportAsync(Client, BankFiles.Request(account.Id, reading));

        Assert.Equal(new ImportOutcome(1, 0, 0, 0, 0), outcome);
        Assert.Equal(4, (await Fixture.ReadExpensesAsync()).Count);
    }

    [Fact]
    public async Task Skipped_rows_do_not_come_back()
    {
        var account = await ChequingAsync();

        var outcome = await BankFiles.ReadAndImportAsync(
            Client, account.Id, BankFiles.Chequing, toggle: r => r.Description.StartsWith("LOBLAWS", StringComparison.Ordinal));

        var again = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        Assert.Equal(new ImportOutcome(2, 0, 0, 3, 0), outcome);
        Assert.Empty(again.Rows);
        Assert.Equal(5, again.AlreadyImported);
        Assert.DoesNotContain(await Fixture.ReadExpensesAsync(), e => e.Merchant.StartsWith("Loblaws", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ticked_money_in_from_chequing_is_added_as_a_refund()
    {
        var account = await ChequingAsync();

        await BankFiles.ReadAndImportAsync(
            Client, account.Id, BankFiles.Chequing, toggle: r => r.Description.StartsWith("PAYROLL", StringComparison.Ordinal));

        var refund = (await Fixture.ReadExpensesAsync()).Single(e => e.Total < 0);
        Assert.Equal(-2150m, refund.Total);
        Assert.Equal("Payroll Deposit Maple Corp", refund.Merchant);
        Assert.True(refund.Paid);
    }

    [Fact]
    public async Task A_card_join_turns_a_paid_expense_pending()
    {
        var account = await CardAsync();
        var tim = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Card);
        Assert.Equal("joined to Tim Hortons · becomes pending", reading.Rows[0].Reason);

        await BankFiles.ImportAsync(Client, BankFiles.Request(account.Id, reading));

        var joined = (await Fixture.ReadExpensesAsync()).Single(e => e.Id == tim.Id);
        Assert.False(joined.Paid);
        Assert.Equal(2, joined.Version);
    }

    [Fact]
    public async Task A_card_join_to_a_bills_spending_charges_the_bill_to_the_card()
    {
        var account = await CardAsync();
        var netflix = await Fixture.CreateBillAsync("Netflix", 16.99m, paid: true, dueDate: D(2026, 12, 20));
        await Fixture.ExecuteSqlAsync(
            $"UPDATE \"Expenses\" SET \"Date\" = '2026-12-20T00:00:00Z' WHERE \"BillId\" = {netflix.Id}");

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Card);
        Assert.Equal(
            "joined to Netflix · bill becomes charged to a card",
            reading.Rows.Single(r => r.Description == "NETFLIX.COM").Reason);

        await BankFiles.ImportAsync(Client, BankFiles.Request(account.Id, reading));

        var bill = (await Fixture.ReadEntityAsync(netflix.Id))!;
        Assert.True(bill.ChargedToCard);
        Assert.Equal(netflix.Version + 1, bill.Version);
        Assert.False((await Fixture.ReadExpenseForBillAsync(netflix.Id))!.Paid);
    }

    [Fact]
    public async Task A_bill_paid_from_a_card_is_charged_to_the_card()
    {
        Fixture.Clock.Set(D(2026, 12, 22));
        var account = await CardAsync();
        var spotify = await Fixture.CreateBillAsync("Spotify", 11.99m, dueDate: D(2026, 12, 21));

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Card);
        Assert.Equal(
            "pays Spotify (due Dec 21) · charged to a card",
            reading.Rows.Single(r => r.Description == "SPOTIFY").Reason);

        await BankFiles.ImportAsync(Client, BankFiles.Request(account.Id, reading));

        var bill = (await Fixture.ReadEntityAsync(spotify.Id))!;
        Assert.True(bill.Paid);
        Assert.True(bill.ChargedToCard);

        var spending = (await Fixture.ReadExpenseForBillAsync(spotify.Id))!;
        Assert.False(spending.Paid);
        Assert.Equal(D(2026, 12, 22), spending.Date);
    }

    [Fact]
    public async Task Paying_a_card_payment_bill_records_no_spending()
    {
        var account = await ChequingAsync();
        var created = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "TD Visa",
            DueDate = D(2026, 12, 6),
            PaymentDue = 500m,
            IsCardPayment = true,
        });
        created.EnsureSuccessStatusCode();
        var visa = (await created.Content.ReadFromJsonAsync<BillDto>())!;

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/05/2026,TD VISA PAYMENT,-500.00",
            "12/06/2026,COFFEE,-4.35"));
        Assert.Equal("pays TD Visa (due Dec 6)", reading.Rows[0].Reason);

        var outcome = await BankFiles.ImportAsync(Client, BankFiles.Request(account.Id, reading));

        Assert.Equal(1, outcome.BillsPaid);
        Assert.True((await Fixture.ReadEntityAsync(visa.Id))!.Paid);
        Assert.Null(await Fixture.ReadExpenseForBillAsync(visa.Id));
    }

    [Fact]
    public async Task A_refund_is_stored_negative_and_lowers_spending()
    {
        var account = await CardAsync();
        await Fixture.CreateExpenseAsync("Corner Grocery", 100m, D(2026, 12, 1));

        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Card);

        var refund = (await Fixture.ReadExpensesAsync()).Single(e => e.Total < 0);
        Assert.Equal(-42.99m, refund.Total);
        Assert.Equal("Bookshop Toronto", refund.Merchant);
        Assert.False(refund.Paid);

        // 100 + 4.35 - 42.99 + 16.99 + 11.99
        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-12");
        Assert.Equal(90.34m, summary.Spent);
    }

    [Fact]
    public async Task Your_corrections_carry_to_the_next_file()
    {
        var account = await ChequingAsync();
        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);

        var loblaws = (await Fixture.ReadExpensesAsync()).Single(e => e.Merchant == "Loblaws Toronto");
        var dto = (await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{loblaws.Id}"))!;
        dto.Merchant = "Loblaws";
        dto.Category = SpendingCategory.Groceries;
        (await Client.PutAsJsonAsync($"{Routes.Expenses}/{loblaws.Id}", dto)).EnsureSuccessStatusCode();

        var reading = await BankFiles.ReadAsync(
            Client, account.Id, BankFiles.Csv("Date,Description,Amount", "12/18/2026,LOBLAWS 1031 TORONTO ON,-61.20"));

        var row = Assert.Single(reading.Rows);
        Assert.Equal("Loblaws", row.StoreName);
        Assert.Equal(SpendingCategory.Groceries, row.Category);
    }

    [Fact]
    public async Task A_store_you_recorded_lends_its_category()
    {
        var account = await ChequingAsync();
        await Fixture.CreateExpenseAsync("Tim Hortons", 2.10m, D(2026, 11, 2), SpendingCategory.Dining);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        var tim = reading.Rows[1];
        Assert.Equal(ImportGroup.New, tim.Group);
        Assert.Equal("Tim Hortons Toronto", tim.StoreName);
        Assert.Equal(SpendingCategory.Dining, tim.Category);
    }

    [Fact]
    public async Task Two_imports_of_one_file_at_once_save_it_once()
    {
        var account = await ChequingAsync();
        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);
        var request = BankFiles.Request(account.Id, reading);

        var outcomes = await Task.WhenAll(
            BankFiles.ImportAsync(Client, request),
            BankFiles.ImportAsync(Client, request));

        Assert.Single(outcomes, o => o == new ImportOutcome(3, 0, 0, 2, 0));
        Assert.Single(outcomes, o => o == new ImportOutcome(0, 0, 0, 0, 5));
        Assert.Equal(5, (await Fixture.ReadBankRowsAsync()).Count);
        Assert.Equal(3, (await Fixture.ReadExpensesAsync()).Count);
    }

    [Fact]
    public async Task A_changed_expense_is_refused_and_nothing_is_saved()
    {
        var account = await ChequingAsync();
        var tim = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining);
        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        tim.Category = SpendingCategory.Groceries;
        (await Client.PutAsJsonAsync($"{Routes.Expenses}/{tim.Id}", tim)).EnsureSuccessStatusCode();

        var response = await BankFiles.PostImportAsync(Client, BankFiles.Request(account.Id, reading));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ImportMessages.Changed, await MessageOf(response));
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.Single(await Fixture.ReadExpensesAsync());
        Assert.Null((await Fixture.ReadAccountAsync(account.Id))!.Layout);
    }

    [Fact]
    public async Task A_bill_paid_meanwhile_is_refused_and_nothing_is_saved()
    {
        var account = await ChequingAsync();
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));
        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        rogers.Paid = true;
        (await Client.PutAsJsonAsync($"{Routes.Bills}/{rogers.Id}", rogers)).EnsureSuccessStatusCode();

        var response = await BankFiles.PostImportAsync(Client, BankFiles.Request(account.Id, reading));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ImportMessages.Changed, await MessageOf(response));
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.Single(await Fixture.ReadExpensesAsync());
    }

    [Fact]
    public async Task Another_users_expenses_bills_and_accounts_change_nothing()
    {
        var account = await ChequingAsync();
        var theirExpense = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), client: Fixture.OtherClient);
        var theirBill = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14), client: Fixture.OtherClient);
        var theirAccount = await Fixture.CreateAccountAsync("Their Visa", client: Fixture.OtherClient);

        ImportRequest One(long accountId, ImportDecision decision, long? expenseId = null, long? billId = null) => new()
        {
            AccountId = accountId,
            Rows = new List<ImportRowDecision>
            {
                new()
                {
                    Date = D(2026, 12, 3),
                    Amount = 4.35m,
                    Description = "TIM HORTONS",
                    Occurrence = 1,
                    Decision = decision,
                    ExpenseId = expenseId,
                    BillId = billId,
                    Version = expenseId is null && billId is null ? null : 1,
                },
            },
        };

        var join = await BankFiles.PostImportAsync(Client, One(account.Id, ImportDecision.Join, expenseId: theirExpense.Id));
        var pay = await BankFiles.PostImportAsync(Client, One(account.Id, ImportDecision.PayBill, billId: theirBill.Id));
        var intoTheirs = await BankFiles.PostImportAsync(Client, One(theirAccount.Id, ImportDecision.Skip));

        Assert.Equal(HttpStatusCode.Conflict, join.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, pay.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, intoTheirs.StatusCode);
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.False((await Fixture.ReadEntityAsync(theirBill.Id))!.Paid);
        Assert.Equal(1, (await Fixture.ReadExpensesAsync()).Single(e => e.Id == theirExpense.Id).Version);
    }

    [Fact]
    public async Task Rows_the_preview_would_never_send_are_refused()
    {
        var account = await ChequingAsync();

        ImportRowDecision Row(Action<ImportRowDecision>? change = null)
        {
            var row = new ImportRowDecision
            {
                Date = D(2026, 12, 3),
                Amount = 4.35m,
                Description = "COFFEE",
                Occurrence = 1,
                Decision = ImportDecision.Add,
                StoreName = "Coffee",
                Category = SpendingCategory.Dining,
            };

            change?.Invoke(row);
            return row;
        }

        var bad = new[]
        {
            Row(r => r.Amount = 0m),
            Row(r => r.Amount = 4.355m),
            Row(r => r.Description = " "),
            Row(r => r.Occurrence = 0),
            Row(r => r.StoreName = " "),
            Row(r => r.StoreName = new string('a', 256)),
            Row(r => r.Category = (SpendingCategory)99),
            Row(r => r.Decision = ImportDecision.Join),
            Row(r => r.Decision = ImportDecision.PayBill),
        };

        foreach (var row in bad)
        {
            var response = await BankFiles.PostImportAsync(
                Client, new ImportRequest { AccountId = account.Id, Rows = new List<ImportRowDecision> { row } });

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(ImportMessages.BadRows, await MessageOf(response));
        }

        var tooMany = await BankFiles.PostImportAsync(Client, new ImportRequest
        {
            AccountId = account.Id,
            Rows = Enumerable.Range(1, ImportLimits.MaxRows + 1).Select(n => Row(r => r.Occurrence = n)).ToList(),
        });

        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal(ImportMessages.TooLarge, await MessageOf(tooMany));
        Assert.Empty(await Fixture.ReadBankRowsAsync());
    }

    [Fact]
    public async Task Logs_hold_counts_and_never_what_the_file_said()
    {
        var account = await ChequingAsync();
        await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));

        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);

        var logged = Fixture.Logs.Entries(ImportEndpoints.LogCategory);
        Assert.Equal(2, logged.Count);
        Assert.Contains(logged, e => e.Message.StartsWith("Import read: 5 rows", StringComparison.Ordinal));
        Assert.Contains(logged, e => e.Message.StartsWith("Import saved: 2 added", StringComparison.Ordinal));

        foreach (var secret in new[]
                 {
                     "TIM HORTONS", "Tim Hortons", "LOBLAWS", "Loblaws", "ROGERS", "Rogers", "PAYROLL",
                     "84.12", "2150", "statement.csv",
                 })
        {
            Assert.DoesNotContain(Fixture.Logs.All(), e => e.Message.Contains(secret, StringComparison.Ordinal));
        }
    }
}
```

- [ ] **Step 4: Run the tests to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ImportTests"`
Expected: FAIL. The import route does not exist yet, so the posts answer 404 or 405. The
`A_store_you_recorded_lends_its_category` test passes already, because it only reads.

- [ ] **Step 5: Write the importer**

`BillsMinimalApi/Importing/BankImporter.cs`:

```csharp
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using BillsMinimalApi.Spending;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BillsMinimalApi.Importing;

/// <summary>
/// An import refused after it began: the account is not the user's (404), or
/// something a row matched changed since the file was read (409). Thrown inside
/// the transaction, so nothing of the import is kept.
/// </summary>
public sealed class ImportRefusedException(bool accountNotFound)
    : Exception(accountNotFound ? "The account was not found." : ImportMessages.Changed)
{
    public bool AccountNotFound { get; } = accountNotFound;
}

/// <summary>
/// Saves one import: each row's decision, and a bank row for each, in one
/// transaction under the per-user advisory lock catch-up takes. Each row's
/// fingerprint is computed here, never taken from the request.
/// </summary>
public static class BankImporter
{
    /// <summary>The unique index on (AccountId, Fingerprint).</summary>
    public const string FingerprintIndex = "IX_BankRows_AccountId_Fingerprint";

    /// <summary>A bank row's amount is numeric(12,2), so below ten billion.</summary>
    public const decimal AmountLimit = 10_000_000_000m;

    public static bool IsFingerprintTaken(DbUpdateException ex) =>
        ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: FingerprintIndex,
        };

    /// <summary>The 400 for a request the preview would never send, or null.</summary>
    public static string? Check(ImportRequest request)
    {
        var rows = request.Rows ?? new List<ImportRowDecision>();

        if (rows.Count > ImportLimits.MaxRows)
        {
            return ImportMessages.TooLarge;
        }

        if (request.Layout is { } layout && !layout.Fits(layout.ColumnCount))
        {
            return ImportMessages.BadRows;
        }

        return rows.All(IsSound) ? null : ImportMessages.BadRows;
    }

    private static bool IsSound(ImportRowDecision row)
    {
        var description = ImportText.Collapse(row.Description ?? string.Empty);

        if (row.Date.Year < 1900
            || row.Amount == 0m
            || Math.Abs(row.Amount) >= AmountLimit
            || row.Amount != Math.Round(row.Amount, 2)
            || description.Length is 0 or > ImportLimits.MaxDescriptionLength
            || row.Occurrence < 1)
        {
            return false;
        }

        return row.Decision switch
        {
            ImportDecision.Add =>
                (row.StoreName ?? string.Empty).Trim().Length is >= 1 and <= ImportLimits.MaxStoreNameLength
                && Enum.IsDefined(row.Category),
            ImportDecision.Join => row.ExpenseId is not null && row.Version is not null,
            ImportDecision.PayBill => row.BillId is not null && row.Version is not null,
            ImportDecision.Skip => true,
            _ => false,
        };
    }

    /// <summary>
    /// Saves the import, or throws: <see cref="ImportRefusedException"/>, or
    /// the DbContext's own exception for a change that landed between reading
    /// a match and saving it. Either way nothing is kept.
    /// </summary>
    public static async Task<ImportOutcome> ImportAsync(
        AppDbContext db,
        string ownerId,
        ImportRequest request,
        DateTime today,
        CancellationToken cancellationToken)
    {
        // The configured retrying strategy refuses a transaction it did not
        // start, so the whole unit runs through it, from a clear tracker each
        // try — as catch-up does.
        var strategy = db.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async ct =>
        {
            db.ChangeTracker.Clear();

            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            // The lock catch-up takes. One import per user at a time, and none
            // while catch-up is making or paying bills.
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext({ownerId}))", ct);

            var account = await db.BankAccounts.SingleOrDefaultAsync(a => a.Id == request.AccountId, ct)
                ?? throw new ImportRefusedException(accountNotFound: true);

            if (request.Layout is { } layout)
            {
                account.SaveLayout(layout);
            }

            var outcome = await ApplyAsync(db, account, request.Rows ?? new List<ImportRowDecision>(), today, ct);

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return outcome;
        }, cancellationToken);
    }

    private static async Task<ImportOutcome> ApplyAsync(
        AppDbContext db,
        BankAccount account,
        List<ImportRowDecision> rows,
        DateTime today,
        CancellationToken ct)
    {
        var prints = rows
            .Select(r => ImportText.Fingerprint(Day(r.Date), r.Amount, r.Description, r.Occurrence))
            .ToList();

        var stored = (await db.BankRows
                .Where(r => r.AccountId == account.Id && prints.Contains(r.Fingerprint))
                .Select(r => r.Fingerprint)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var claimedExpenses = new HashSet<long>();
        var claimedBills = new HashSet<long>();
        int added = 0, joined = 0, billsPaid = 0, skipped = 0, alreadyImported = 0;

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];

            // Imported before, perhaps by an import that ran while this one
            // waited for the lock; or sent twice in this request.
            if (stored.Contains(prints[i]) || !seen.Add(prints[i]))
            {
                alreadyImported++;
                continue;
            }

            var description = ImportText.Collapse(row.Description);
            var bankRow = new BankRow
            {
                AccountId = account.Id,
                Date = Day(row.Date),
                Amount = row.Amount,
                Description = description,
                Key = ImportText.Key(description),
                Fingerprint = prints[i],
            };

            switch (row.Decision)
            {
                case ImportDecision.Add:
                    var expense = new Expense
                    {
                        Merchant = row.StoreName!.Trim(),
                        Date = bankRow.Date,
                        Total = row.Amount,
                        Category = row.Category,

                        // Chequing money has left the account; a card's is
                        // owed until the card is paid off. Refunds the same way.
                        Paid = account.Kind == AccountKind.Chequing,
                    };

                    db.Expenses.Add(expense);
                    bankRow.Expense = expense;
                    bankRow.Outcome = BankRowOutcome.Added;
                    added++;
                    break;

                case ImportDecision.Join:
                    bankRow.ExpenseId = await JoinAsync(db, account.Kind, row, claimedExpenses, today, ct);
                    bankRow.Outcome = BankRowOutcome.Joined;
                    joined++;
                    break;

                case ImportDecision.PayBill:
                    bankRow.BillId = await PayBillAsync(db, account.Kind, row, claimedBills, today, ct);
                    bankRow.Outcome = BankRowOutcome.PaidBill;
                    billsPaid++;
                    break;

                default:
                    bankRow.Outcome = BankRowOutcome.Skipped;
                    skipped++;
                    break;
            }

            db.BankRows.Add(bankRow);
        }

        return new ImportOutcome(added, joined, billsPaid, skipped, alreadyImported);
    }

    /// <summary>
    /// Joins the row to your expense, which keeps its name, category, items
    /// and photos. From a card, a paid expense is really on credit: it turns
    /// pending, or, when a bill made it, the bill is charged to the card
    /// through the bill's own rules.
    /// </summary>
    private static async Task<long> JoinAsync(
        AppDbContext db,
        AccountKind kind,
        ImportRowDecision row,
        HashSet<long> claimed,
        DateTime today,
        CancellationToken ct)
    {
        var expense = await db.Expenses
            .Include(e => e.Bill)
            .SingleOrDefaultAsync(e => e.Id == row.ExpenseId, ct);

        if (expense is null
            || expense.Version != row.Version
            || !claimed.Add(expense.Id)
            || await db.BankRows.AnyAsync(r => r.ExpenseId == expense.Id, ct))
        {
            throw new ImportRefusedException(accountNotFound: false);
        }

        if (kind == AccountKind.CreditCard && expense.Paid)
        {
            if (expense.Bill is { } bill)
            {
                if (!bill.ChargedToCard)
                {
                    bill.ChargedToCard = true;
                    bill.Version++;
                    await BillSpending.ReconcileAsync(db, bill, today, ct);
                }
            }
            else
            {
                expense.Paid = false;
                expense.Version++;
            }
        }

        return expense.Id;
    }

    /// <summary>
    /// Marks the bill paid through the same rules as the bill PUT, so its
    /// spending is recorded once, as today. From a card it is charged to the
    /// card, unless it is a bill that pays a card off.
    /// </summary>
    private static async Task<long> PayBillAsync(
        AppDbContext db,
        AccountKind kind,
        ImportRowDecision row,
        HashSet<long> claimed,
        DateTime today,
        CancellationToken ct)
    {
        var bill = await db.Bills.SingleOrDefaultAsync(b => b.Id == row.BillId, ct);

        if (bill is null || bill.Version != row.Version || bill.Paid || !claimed.Add(bill.Id))
        {
            throw new ImportRefusedException(accountNotFound: false);
        }

        bill.Paid = true;

        if (kind == AccountKind.CreditCard && !bill.IsCardPayment)
        {
            bill.ChargedToCard = true;
        }

        bill.Version++;
        await BillSpending.ReconcileAsync(db, bill, today, ct);

        return bill.Id;
    }

    private static DateTime Day(DateTime date) => UtcDateTime.Normalize(date).Date;
}
```

- [ ] **Step 6: Add the import route**

In `BillsMinimalApi/Endpoints/ImportEndpoints.cs`:

1. Add `using BillsMinimalApi.Auth;` to the usings.
2. Inside `MapImportEndpoints`, after the read route's `.DisableAntiforgery();`, add:

```csharp

        // IMPORT
        //
        // One transaction under the per-user lock catch-up takes; see
        // BankImporter. A refusal saves nothing, the layout included.
        group.MapPost("/", async (
            ImportRequest request,
            AppDbContext db,
            ICurrentUser user,
            TimeProvider time,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (BankImporter.Check(request) is { } problem)
                return Results.BadRequest(problem);

            if (user.Id is not { } ownerId)
                return Results.Unauthorized();

            var clock = Stopwatch.StartNew();
            ImportOutcome outcome;

            try
            {
                outcome = await BankImporter.ImportAsync(
                    db, ownerId, request, UtcDateTime.TodayFrom(time), cancellationToken);
            }
            catch (ImportRefusedException ex) when (ex.AccountNotFound)
            {
                return Results.NotFound();
            }
            catch (ImportRefusedException)
            {
                return Results.Conflict(ImportMessages.Changed);
            }
            catch (DbUpdateConcurrencyException)
            {
                // An expense or bill changed between being read here and saved.
                return Results.Conflict(ImportMessages.Changed);
            }
            catch (DbUpdateException ex) when (BankImporter.IsFingerprintTaken(ex))
            {
                // The lock makes this unreachable for one user; the index is the backstop.
                return Results.Conflict(ImportMessages.Changed);
            }

            loggers.CreateLogger(LogCategory).LogInformation(
                "Import saved: {Added} added, {Joined} joined, {BillsPaid} bills paid, {Skipped} skipped, "
                + "{AlreadyImported} already imported, {DurationMs} ms",
                outcome.Added,
                outcome.Joined,
                outcome.BillsPaid,
                outcome.Skipped,
                outcome.AlreadyImported,
                clock.ElapsedMilliseconds);

            return Results.Ok(outcome);
        });
```

- [ ] **Step 7: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ImportTests|FullyQualifiedName~ImportReadTests|FullyQualifiedName~CatchUpTests"`
Expected: PASS.

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: PASS, every test.

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: PASS, every test.

- [ ] **Step 8: Commit**

```bash
git add BillsMinimalApi/Importing/BankImporter.cs BillsMinimalApi/Endpoints/ImportEndpoints.cs tests/BillsMinimalApi.Tests/BankFiles.cs tests/BillsMinimalApi.Tests/CapturedLogs.cs tests/BillsMinimalApi.Tests/ImportTests.cs
git commit -m "Import a previewed file in one transaction under the per-user lock: add, join, pay bills and skip, store a bank row for each so nothing is imported twice, and refuse stale matches with nothing saved" -- BillsMinimalApi/Importing/BankImporter.cs BillsMinimalApi/Endpoints/ImportEndpoints.cs tests/BillsMinimalApi.Tests/BankFiles.cs tests/BillsMinimalApi.Tests/CapturedLogs.cs tests/BillsMinimalApi.Tests/ImportTests.cs
git status --short
```

Expected `git status --short`: exactly the two lines in Global Constraints.

---


### Task 9: The Import button and the import sheet

**Files:**
- Create: `bills-frontend/BillsFrontEndBlazor/Services/ImportService.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Services/BillService.cs` (`ReadMessageAsync` becomes internal)
- Modify: `bills-frontend/BillsFrontEndBlazor/Program.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/ImportSheet.razor`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/ImportSheet.razor.css`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css`

**Interfaces:**
- Consumes:
  - from Task 2: `BankAccountDto`, `AccountKind`, `ImportLayout` (`Roles()`, `WithRoles(...)`),
    `ImportReading`, `ImportRowDto`, `ImportRequest`, `ImportOutcome` (`Describe()`),
    `ImportPreviewRow` (`Shown`, `Ticked`, `StoreName`, `Category`, `Counts`, `Reason`,
    `Toggle()`, `ToDecision()`), `ImportGroup`, `ColumnRole`, `DateOrder`, `ImportNames`,
    `ImportReasons`, `ImportMessages`, `ImportLimits`;
  - from Task 1: `Money.Format(decimal)`;
  - existing: `InlineEdit`, `CategoryPicker`, `Icon`, `ToastService`, `ApiTokenAccessor`.
- Produces:
  - `ImportResult<T>(bool Success, T? Value, HttpStatusCode? Status, string? Message)` with
    `ToMessage()`;
  - `ImportService` (registered with `AddHttpClient<ImportService>`), with these methods:
    `GetAccountsAsync`, `CreateAccountAsync(name, kind)`, `UpdateAccountAsync(dto)`,
    `DeleteAccountAsync(id)`, `ReadAsync(accountId, bytes, layout)`, `ImportAsync(request)`;
  - `ImportSheet` with `[Parameter] EventCallback<ImportOutcome> OnImported` and
    `[Parameter] EventCallback OnClose`.

**How it is checked.** The Blazor app has no component test project. Every rule the sheet applies
is already unit tested in Contracts: the tick rules, the layout roles and the outcome sentence. So
this task is checked by a clean build and the full test runs. Task 10 then drives the sheet in a
browser at 390px, 320px and desktop width.

- [ ] **Step 1: Let other services read the API's refusal sentence**

In `bills-frontend/BillsFrontEndBlazor/Services/BillService.cs`, change

```csharp
        private static async Task<string?> ReadMessageAsync(HttpResponseMessage response, CancellationToken ct)
```

to

```csharp
        internal static async Task<string?> ReadMessageAsync(HttpResponseMessage response, CancellationToken ct)
```

and add this line to the end of its summary, before `/// </summary>`:

```csharp
        /// Internal so ImportService reads the import routes' refusals the same way.
```

- [ ] **Step 2: Write the service**

`bills-frontend/BillsFrontEndBlazor/Services/ImportService.cs`:

```csharp
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Services
{
    /// <summary>
    /// Outcome of one call to the account or import routes: the answer, or the
    /// status and the API's own sentence it was refused with.
    /// </summary>
    /// <param name="Message">The refusal's sentence, word for word, when the
    /// API sent one (ImportMessages, BillMessages.Changed).</param>
    public sealed record ImportResult<T>(bool Success, T? Value, HttpStatusCode? Status, string? Message)
    {
        public string ToMessage() => Message ?? Status switch
        {
            HttpStatusCode.Unauthorized => "Your session has expired. Reload the page to sign in again.",
            HttpStatusCode.NotFound => "That account no longer exists. Close this and open Import again.",
            HttpStatusCode.Conflict => ImportMessages.Changed,
            HttpStatusCode.RequestEntityTooLarge => ImportMessages.TooLarge,
            HttpStatusCode.BadRequest => "That wasn't accepted. Check it and try again.",
            { } code when code >= HttpStatusCode.OK && code < HttpStatusCode.MultipleChoices =>
                "The server's answer couldn't be read. Reload the page to see where things are.",
            _ => "Couldn't reach the API. Is it running?",
        };
    }

    /// <summary>
    /// The import sheet's calls to <c>/restapi/bank-accounts</c> and
    /// <c>/restapi/imports</c>. Shaped like <see cref="ExpenseService"/>: the
    /// token is attached once per instance, and every failure comes back as a
    /// result rather than an exception, because an unhandled exception tears
    /// down a Blazor Server circuit.
    /// </summary>
    public class ImportService
    {
        private const string AccountsRoute = "restapi/bank-accounts";

        private const string ImportsRoute = "restapi/imports";

        private const string ReadRoute = "restapi/imports/read";

        /// <summary>What the API is told the file is called, whatever it is
        /// called on the phone: the file's own name never leaves the browser.</summary>
        private const string FileName = "statement.csv";

        private readonly HttpClient _http;
        private readonly ApiTokenAccessor _tokens;
        private bool _tokenAttached;

        public ImportService(HttpClient http, ApiTokenAccessor tokens)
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

        /// <summary>Your accounts, by name.</summary>
        public Task<ImportResult<List<BankAccountDto>>> GetAccountsAsync(CancellationToken ct = default) =>
            SendAsync<List<BankAccountDto>>(t => _http.GetAsync(AccountsRoute, t), ct);

        public Task<ImportResult<BankAccountDto>> CreateAccountAsync(
            string name, AccountKind kind, CancellationToken ct = default) =>
            SendAsync<BankAccountDto>(
                t => _http.PostAsJsonAsync(AccountsRoute, new BankAccountDto { Name = name, Kind = kind }, t), ct);

        /// <summary>Renames the account and sets its kind; 409 on a stale
        /// version or a name you already use.</summary>
        public Task<ImportResult<BankAccountDto>> UpdateAccountAsync(
            BankAccountDto account, CancellationToken ct = default) =>
            SendAsync<BankAccountDto>(t => _http.PutAsJsonAsync($"{AccountsRoute}/{account.Id}", account, t), ct);

        /// <summary>Deletes the account. The expenses it imported stay.</summary>
        public Task<ImportResult<bool>> DeleteAccountAsync(long id, CancellationToken ct = default) =>
            SendAsync<bool>(t => _http.DeleteAsync($"{AccountsRoute}/{id}", t), ct);

        /// <summary>
        /// Reads the file for the account and stores nothing. With
        /// <paramref name="layout"/>, the file is read that way; without it, the
        /// API uses the account's saved layout or recognises the columns.
        /// </summary>
        public async Task<ImportResult<ImportReading>> ReadAsync(
            long accountId, byte[] bytes, ImportLayout? layout, CancellationToken ct = default)
        {
            using var form = new MultipartFormDataContent();

            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
            form.Add(file, "file", FileName);

            form.Add(new StringContent(accountId.ToString(CultureInfo.InvariantCulture)), "accountId");

            if (layout is not null)
            {
                form.Add(new StringContent(JsonSerializer.Serialize(layout, JsonSerializerOptions.Web)), "layout");
            }

            return await SendAsync<ImportReading>(t => _http.PostAsync(ReadRoute, form, t), ct);
        }

        public Task<ImportResult<ImportOutcome>> ImportAsync(ImportRequest request, CancellationToken ct = default) =>
            SendAsync<ImportOutcome>(t => _http.PostAsJsonAsync(ImportsRoute, request, t), ct);

        /// <summary>One call, as a result. 204 is a success with no value.</summary>
        private async Task<ImportResult<T>> SendAsync<T>(
            Func<CancellationToken, Task<HttpResponseMessage>> send,
            CancellationToken ct)
        {
            await AuthorizeAsync();

            try
            {
                using var response = await send(ct);

                if (!response.IsSuccessStatusCode)
                {
                    return new ImportResult<T>(
                        false, default, response.StatusCode, await BillService.ReadMessageAsync(response, ct));
                }

                if (response.StatusCode == HttpStatusCode.NoContent)
                {
                    return new ImportResult<T>(true, default, response.StatusCode, null);
                }

                try
                {
                    var value = await response.Content.ReadFromJsonAsync<T>(ct);
                    return new ImportResult<T>(value is not null, value, response.StatusCode, null);
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException)
                {
                    return new ImportResult<T>(false, default, response.StatusCode, null);
                }
            }
            catch (HttpRequestException)
            {
                return new ImportResult<T>(false, default, null, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The HttpClient timeout; see BillService. A caller that
                // cancels its own call gets its OperationCanceledException back.
                return new ImportResult<T>(false, default, null, null);
            }
        }
    }
}
```

- [ ] **Step 3: Register the service**

In `bills-frontend/BillsFrontEndBlazor/Program.cs`, after the `AddHttpClient<ExpenseService>` registration,
add:

```csharp

// The import sheet's client. Same base address and the same reason for
// AddHttpClient<T> rather than AddScoped — see the BillService registration.
builder.Services.AddHttpClient<ImportService>(client =>
{
    client.BaseAddress = new Uri(apiBaseUrl);
});
```

- [ ] **Step 4: Write the sheet**

`bills-frontend/BillsFrontEndBlazor/Shared/ImportSheet.razor`:

```razor
@using System.Globalization
@using System.Net
@inject ImportService Imports
@inject ToastService Toasts
@implements IDisposable

@* Bringing a bank's CSV export in, in three steps: From and File, "Is this
   right?" when the columns need confirming, then Preview and Import.

   The page renders this only while it is open, so each Import starts at the
   account picker. Nothing is saved until Import: the file is read by the API
   and forgotten, and only the rows' decisions come back with Import.

   Full screen on a phone, a centred dialog when there is room: the same
   Bootstrap classes, driven the same way, as ReceiptScanSheet. *@
<div class="modal fade show d-block" tabindex="-1" role="dialog" aria-label="@Title"
     style="background-color: var(--scrim);">
    <div class="modal-dialog modal-dialog-centered modal-dialog-scrollable modal-fullscreen-sm-down">
        <div class="modal-content">

            <div class="modal-header">
                <h5 class="modal-title">@Title</h5>
                <button type="button" class="btn-close" aria-label="Close" disabled="@_busy" @onclick="CloseAsync"></button>
            </div>

            <div class="modal-body">

                @if (_error is not null)
                {
                    <div class="alert alert-danger" role="alert">
                        <p class="mb-0">@_error</p>
                        @if (_canReadAgain)
                        {
                            <button type="button" class="btn btn-sm btn-outline-danger mt-2" disabled="@_busy"
                                    @onclick="ReadAgainAsync">
                                Read again
                            </button>
                        }
                    </div>
                }

                @if (_step == Step.Choose)
                {
                    @if (_loadingAccounts)
                    {
                        <p class="status" role="status">
                            <span class="spinner-border spinner-border-sm me-2"></span>
                            Loading your accounts…
                        </p>
                    }
                    else
                    {
                        <label class="form-label" for="import-account">From</label>
                        <div class="from">
                            <select id="import-account" class="form-select" value="@AccountValue" disabled="@_busy"
                                    @onchange="OnAccountChanged">
                                @foreach (var option in _accounts)
                                {
                                    <option value="@option.Id">@option.Name</option>
                                }
                                <option value="@NewValue">+ New account…</option>
                            </select>

                            @if (Chosen is { } chosen)
                            {
                                <button type="button" class="more" aria-label="Rename or delete @chosen.Name"
                                        aria-expanded="@(_menuOpen ? "true" : "false")" disabled="@_busy"
                                        @onclick="ToggleMenu">
                                    <Icon Name="dots-three" Size="20" />
                                </button>
                            }
                        </div>

                        @if (_addingAccount)
                        {
                            <div class="panel">
                                <label class="form-label" for="import-new-name">Account name</label>
                                <input id="import-new-name" class="form-control" autocomplete="off"
                                       maxlength="@ImportLimits.MaxNameLength" placeholder="TD Visa" @bind="_newName" />

                                <label class="form-label" for="import-new-kind">Kind</label>
                                <select id="import-new-kind" class="form-select" @bind="_newKind">
                                    <option value="@AccountKind.Chequing">@AccountKind.Chequing.DisplayName()</option>
                                    <option value="@AccountKind.CreditCard">@AccountKind.CreditCard.DisplayName()</option>
                                </select>

                                <button type="button" class="btn btn-outline-primary" disabled="@_busy"
                                        @onclick="AddAccountAsync">
                                    Add
                                </button>
                            </div>
                        }
                        else if (Chosen is { } current)
                        {
                            @if (_menuOpen)
                            {
                                <div class="panel menu">
                                    <button type="button" class="btn btn-outline-secondary" @onclick="StartRename">
                                        Rename
                                    </button>
                                    <button type="button" class="btn btn-outline-danger" @onclick="StartDelete">
                                        Delete
                                    </button>
                                </div>
                            }

                            @if (_renaming)
                            {
                                <div class="panel">
                                    <label class="form-label" for="import-rename">Account name</label>
                                    <input id="import-rename" class="form-control" autocomplete="off"
                                           maxlength="@ImportLimits.MaxNameLength" @bind="_renameName" />

                                    <label class="form-label" for="import-rename-kind">Kind</label>
                                    <select id="import-rename-kind" class="form-select" @bind="_renameKind">
                                        <option value="@AccountKind.Chequing">@AccountKind.Chequing.DisplayName()</option>
                                        <option value="@AccountKind.CreditCard">@AccountKind.CreditCard.DisplayName()</option>
                                    </select>

                                    <div class="buttons">
                                        <button type="button" class="btn btn-secondary" disabled="@_busy" @onclick="CloseMenu">
                                            Cancel
                                        </button>
                                        <button type="button" class="btn btn-outline-primary" disabled="@_busy"
                                                @onclick="RenameAsync">
                                            Save
                                        </button>
                                    </div>
                                </div>
                            }

                            @if (_confirmingDelete)
                            {
                                <div class="panel">
                                    <p class="mb-0">Delete @current.Name? The expenses it imported stay.</p>
                                    <div class="buttons">
                                        <button type="button" class="btn btn-secondary" disabled="@_busy" @onclick="CloseMenu">
                                            Keep
                                        </button>
                                        <button type="button" class="btn btn-danger" disabled="@_busy"
                                                @onclick="DeleteAccountAsync">
                                            Delete
                                        </button>
                                    </div>
                                </div>
                            }

                            <label class="file @(_busy ? "is-disabled" : null)">
                                <Icon Name="file-csv" Size="18" Class="me-1" />
                                @(_busy ? "Reading…" : "Choose your bank's CSV file")
                                <InputFile @key="_inputKey" class="visually-hidden" accept=".csv,text/csv"
                                           disabled="@_busy" OnChange="OnFileChosenAsync" />
                            </label>
                            <p class="hint">Download it from your bank's website. Nothing is saved until you tap Import.</p>
                        }
                    }
                }
                else if (_step == Step.Confirm && _reading is { } reading)
                {
                    <p class="lede">Check that these rows read the way your bank shows them.</p>

                    @if (reading.Sample.Count == 0)
                    {
                        <p class="problem" role="status">No rows can be read this way.</p>
                    }
                    else
                    {
                        <table class="sample">
                            <thead>
                                <tr>
                                    <th scope="col">Date</th>
                                    <th scope="col">Description</th>
                                    <th scope="col" class="num">Amount</th>
                                </tr>
                            </thead>
                            <tbody>
                                @foreach (var row in reading.Sample)
                                {
                                    <tr @key="row.Line">
                                        <td class="when">@row.Date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)</td>
                                        <td class="desc">@row.Description</td>
                                        <td class="num">@Money.Format(row.Amount)</td>
                                    </tr>
                                }
                            </tbody>
                        </table>
                        <p class="hint">Purchases show as plain amounts; refunds and money in with a minus sign.</p>
                    }

                    <h6 class="section">Columns</h6>
                    <ul class="columns">
                        @foreach (var column in reading.Columns)
                        {
                            var index = column.Index;

                            <li @key="index">
                                <span class="column-text">
                                    <span class="column-name">@column.Header</span>
                                    <span class="column-sample">@column.Sample</span>
                                </span>
                                <select class="form-select" aria-label="What @column.Header holds"
                                        value="@_roles[index]" disabled="@_busy"
                                        @onchange="@(e => OnRoleChangedAsync(index, e))">
                                    @foreach (var role in ImportNames.Roles)
                                    {
                                        <option value="@role">@role.DisplayName()</option>
                                    }
                                </select>
                            </li>
                        }
                    </ul>

                    <label class="form-label" for="import-order">Dates are</label>
                    <select id="import-order" class="form-select" value="@_order" disabled="@_busy"
                            @onchange="OnOrderChangedAsync">
                        @foreach (var order in ImportNames.Orders)
                        {
                            <option value="@order">@order.DisplayName()</option>
                        }
                    </select>

                    @if (_roles.Count(r => r == ColumnRole.Amount) == 1)
                    {
                        <label class="form-label mt-2" for="import-sign">Money out shows as</label>
                        <select id="import-sign" class="form-select" value="@(_moneyOutIsNegative ? Negative : Positive)"
                                disabled="@_busy" @onchange="OnSignChangedAsync">
                            <option value="@Negative">negative (−4.35)</option>
                            <option value="@Positive">positive (4.35)</option>
                        </select>
                    }

                    @if (_layoutProblem is not null)
                    {
                        <p class="problem" role="alert">@_layoutProblem</p>
                    }
                }
                else if (_step == Step.Preview && _reading is { } preview)
                {
                    <p class="heading">@PreviewHeading</p>

                    @if (PreviewNote is { } note)
                    {
                        <p class="hint">@note</p>
                    }

                    @if (_rows.Count == 0)
                    {
                        <p class="status">Nothing new in this file.</p>
                    }

                    @foreach (var group in Groups)
                    {
                        var rows = _rows.Where(r => r.Shown == group).ToList();

                        if (rows.Count == 0)
                        {
                            continue;
                        }

                        var ticked = rows.Where(r => r.Ticked).Sum(r => r.Row.Amount);

                        <details @key="group" class="group" open="@(group == ImportGroup.New)">
                            <summary>
                                <span class="title">@GroupName(group)</span>
                                <span class="count">@rows.Count</span>
                                @if (group != ImportGroup.LeftOut)
                                {
                                    <span class="sum">@Money.Format(ticked)</span>
                                }
                            </summary>

                            <ul class="rows">
                                @foreach (var row in rows)
                                {
                                    <li @key="row" class="@(row.Ticked ? null : "off")">
                                        <label class="tick">
                                            <input type="checkbox" class="form-check-input" checked="@row.Ticked"
                                                   disabled="@_busy" aria-label="Import @row.Row.Description"
                                                   @onchange="@(() => row.Toggle())" />
                                        </label>

                                        <span class="name">
                                            @if (row.Shown == ImportGroup.New)
                                            {
                                                <InlineEdit Kind="InlineEditKind.Text"
                                                            Display="@row.StoreName"
                                                            Label="@($"store name for {row.Row.Description}")"
                                                            Payee="@row.StoreName"
                                                            Disabled="@_busy"
                                                            PayeeCommitted="@(name => Rename(row, name))" />
                                            }
                                            else if (row.Shown == ImportGroup.LeftOut)
                                            {
                                                @row.Row.Description
                                            }
                                            else
                                            {
                                                @row.StoreName
                                            }
                                        </span>

                                        <span class="amount">@Money.Format(row.Row.Amount)</span>

                                        <span class="meta">
                                            <span class="date">@Day(row.Row.Date)</span>
                                            @if (row.Shown == ImportGroup.New)
                                            {
                                                <CategoryPicker Value="@row.Category"
                                                                Label="@($"category for {row.StoreName}")"
                                                                Disabled="@_busy"
                                                                Changed="@(choice => SetCategory(row, choice))" />
                                            }
                                            @if (row.Reason.Length > 0)
                                            {
                                                <span class="@(row.Reason == ImportReasons.Refund ? "tag" : "reason")">@row.Reason</span>
                                            }
                                        </span>
                                    </li>
                                }
                            </ul>
                        </details>
                    }

                    @if (preview.Unreadable.Count > 0)
                    {
                        <p class="hint">
                            Couldn't read @(preview.Unreadable.Count == 1 ? "line" : "lines")
                            @string.Join(", ", preview.Unreadable).
                        </p>
                    }
                }

            </div>

            @* Stays in view: the dialog body scrolls, the footer does not. *@
            <div class="modal-footer">
                <button type="button" class="btn btn-secondary" disabled="@_busy" @onclick="CloseAsync">
                    Cancel
                </button>

                @if (_step == Step.Confirm)
                {
                    <button type="button" class="btn btn-primary"
                            disabled="@(_busy || _layoutProblem is not null || _reading is not { Sample.Count: > 0 })"
                            @onclick="ConfirmLayout">
                        Looks right
                    </button>
                }
                else if (_step == Step.Preview)
                {
                    <button type="button" class="btn btn-primary" disabled="@(_busy || ImportCount == 0)"
                            @onclick="ImportAsync">
                        @if (_busy)
                        {
                            <span class="spinner-border spinner-border-sm me-1" role="status"></span>
                        }
                        Import @ImportCount
                    </button>
                }
            </div>

        </div>
    </div>
</div>

@code {
    private enum Step
    {
        Choose,
        Confirm,
        Preview,
    }

    /// <summary>The From select's last choice. Cannot parse as an id.</summary>
    private const string NewValue = "new";

    private const string Negative = "negative";

    private const string Positive = "positive";

    private const string LayoutProblem =
        "Choose one Date column, at least one Description, and an Amount column or a Money out and Money in pair.";

    private static readonly ImportGroup[] Groups = { ImportGroup.New, ImportGroup.Recorded, ImportGroup.LeftOut };

    /// <summary>Raised with what Import did. The page closes the sheet, says
    /// so in a toast, and reloads.</summary>
    [Parameter]
    public EventCallback<ImportOutcome> OnImported { get; set; }

    [Parameter]
    public EventCallback OnClose { get; set; }

    /// <summary>Cancelled when the sheet goes (the page closed it, or the tab
    /// did), so no answer arrives for a component that is gone.</summary>
    private readonly CancellationTokenSource _lifetime = new();

    private bool _disposed;

    private Step _step = Step.Choose;

    private List<BankAccountDto> _accounts = new();
    private bool _loadingAccounts = true;
    private long? _accountId;
    private bool _addingAccount;
    private string _newName = string.Empty;
    private AccountKind _newKind = AccountKind.Chequing;

    private bool _menuOpen;
    private bool _renaming;
    private string _renameName = string.Empty;
    private AccountKind _renameKind;
    private bool _confirmingDelete;

    /// <summary>Changing it replaces the file input, which is the only way to
    /// empty one: otherwise choosing the same file twice fires no change.</summary>
    private int _inputKey;

    /// <summary>The file, kept here for reading again with other choices. It
    /// never leaves this circuit except to be read by the API.</summary>
    private byte[]? _bytes;

    private ImportReading? _reading;

    /// <summary>The confirm step's choices, kept apart from the reading so an
    /// unfinished combination stays on screen while it is being fixed.</summary>
    private List<ColumnRole> _roles = new();
    private DateOrder _order;
    private bool _moneyOutIsNegative = true;
    private string? _layoutProblem;

    private List<ImportPreviewRow> _rows = new();

    private bool _busy;
    private string? _error;
    private bool _canReadAgain;

    private BankAccountDto? Chosen => _addingAccount ? null : _accounts.FirstOrDefault(a => a.Id == _accountId);

    private string AccountValue => Chosen?.Id.ToString(CultureInfo.InvariantCulture) ?? NewValue;

    private string Title => _step switch
    {
        Step.Confirm => "Is this right?",
        Step.Preview => "Preview",
        _ => "Import from your bank",
    };

    /// <summary>Ticked New and Already recorded rows.</summary>
    private int ImportCount => _rows.Count(r => r.Counts);

    /// <summary>"Chequing · Dec 1 – Dec 14 · 5 rows".</summary>
    private string PreviewHeading
    {
        get
        {
            var name = Chosen?.Name ?? string.Empty;

            if (_rows.Count == 0)
            {
                return $"{name} · 0 rows";
            }

            var first = _rows.Min(r => r.Row.Date);
            var last = _rows.Max(r => r.Row.Date);
            var span = first == last ? Day(first) : $"{Day(first)} – {Day(last)}";

            return $"{name} · {span} · {_rows.Count} {(_rows.Count == 1 ? "row" : "rows")}";
        }
    }

    /// <summary>"2 already imported · 1 couldn't be read", leaving out a part
    /// that is 0, or null when both are.</summary>
    private string? PreviewNote
    {
        get
        {
            if (_reading is not { } reading)
            {
                return null;
            }

            var parts = new List<string>();

            if (reading.AlreadyImported > 0)
            {
                parts.Add($"{reading.AlreadyImported} already imported");
            }

            if (reading.Unreadable.Count > 0)
            {
                parts.Add($"{reading.Unreadable.Count} couldn't be read");
            }

            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }

    private static string Day(DateTime date) => date.ToString("MMM d", CultureInfo.InvariantCulture);

    private static string GroupName(ImportGroup group) => group switch
    {
        ImportGroup.Recorded => "Already recorded",
        ImportGroup.LeftOut => "Left out",
        _ => "New",
    };

    protected override async Task OnInitializedAsync()
    {
        await LoadAccountsAsync();
        _loadingAccounts = false;
    }

    /// <summary>Loads your accounts, keeping the chosen one when it is still
    /// there. With none, the New account form is open.</summary>
    private async Task LoadAccountsAsync()
    {
        var error = _error;
        var result = await CallAsync(ct => Imports.GetAccountsAsync(ct));

        if (result is null)
        {
            return;
        }

        if (result.Value is not { } accounts)
        {
            _error = result.ToMessage();
            return;
        }

        // A reload after a refusal keeps the refusal's sentence on screen.
        _error = error;
        _accounts = accounts;

        if (_accounts.All(a => a.Id != _accountId))
        {
            _accountId = _accounts.FirstOrDefault()?.Id;
        }

        _addingAccount = _accounts.Count == 0;
    }

    /// <summary>
    /// Runs one call with the sheet busy and the last error cleared. Null when
    /// the sheet went while it ran: there is nobody left to show anything to.
    /// </summary>
    private async Task<ImportResult<T>?> CallAsync<T>(Func<CancellationToken, Task<ImportResult<T>>> call)
    {
        if (_disposed)
        {
            return null;
        }

        _busy = true;
        _error = null;
        _canReadAgain = false;

        try
        {
            return await call(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            _busy = false;
        }
    }

    private Task CloseAsync() => OnClose.InvokeAsync();

    // -- Accounts -----------------------------------------------------------------

    private void OnAccountChanged(ChangeEventArgs e)
    {
        var value = e.Value?.ToString();

        CloseMenu();
        _error = null;

        if (value == NewValue)
        {
            _addingAccount = true;
            return;
        }

        if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            _accountId = id;
            _addingAccount = false;
        }
    }

    private async Task AddAccountAsync()
    {
        var name = _newName.Trim();

        if (name.Length is 0 or > ImportLimits.MaxNameLength)
        {
            _error = ImportMessages.BadName;
            return;
        }

        var result = await CallAsync(ct => Imports.CreateAccountAsync(name, _newKind, ct));

        if (result is null)
        {
            return;
        }

        if (result.Value is not { } created)
        {
            _error = result.ToMessage();
            return;
        }

        _accounts = _accounts
            .Append(created)
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Id)
            .ToList();

        _accountId = created.Id;
        _addingAccount = false;
        _newName = string.Empty;
        _newKind = AccountKind.Chequing;
    }

    private void ToggleMenu()
    {
        var open = !_menuOpen;
        CloseMenu();
        _menuOpen = open;
    }

    private void CloseMenu()
    {
        _menuOpen = false;
        _renaming = false;
        _confirmingDelete = false;
    }

    private void StartRename()
    {
        if (Chosen is not { } account)
        {
            return;
        }

        CloseMenu();
        _renaming = true;
        _renameName = account.Name;
        _renameKind = account.Kind;
    }

    private void StartDelete()
    {
        CloseMenu();
        _confirmingDelete = true;
    }

    private async Task RenameAsync()
    {
        if (Chosen is not { } account)
        {
            return;
        }

        var name = _renameName.Trim();

        if (name.Length is 0 or > ImportLimits.MaxNameLength)
        {
            _error = ImportMessages.BadName;
            return;
        }

        var changed = new BankAccountDto { Id = account.Id, Name = name, Kind = _renameKind, Version = account.Version };
        var result = await CallAsync(ct => Imports.UpdateAccountAsync(changed, ct));

        if (result is null)
        {
            return;
        }

        if (result.Value is not { } saved)
        {
            _error = result.ToMessage();

            // A name you already use keeps the form open to change it. Any
            // other refusal means the list is out of date: it is read again.
            if (result.Message != ImportMessages.NameTaken && result.Status != HttpStatusCode.BadRequest)
            {
                CloseMenu();
                await LoadAccountsAsync();
            }

            return;
        }

        _accounts = _accounts
            .Select(a => a.Id == saved.Id ? saved : a)
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Id)
            .ToList();

        CloseMenu();
    }

    private async Task DeleteAccountAsync()
    {
        if (Chosen is not { } account)
        {
            return;
        }

        var result = await CallAsync(ct => Imports.DeleteAccountAsync(account.Id, ct));

        if (result is null)
        {
            return;
        }

        // Not found is gone all the same.
        if (!result.Success && result.Status != HttpStatusCode.NotFound)
        {
            _error = result.ToMessage();
            return;
        }

        _accounts = _accounts.Where(a => a.Id != account.Id).ToList();
        _accountId = _accounts.FirstOrDefault()?.Id;
        _addingAccount = _accounts.Count == 0;
        CloseMenu();

        Toasts.ShowSuccess($"Deleted {account.Name}");
    }

    // -- Reading ------------------------------------------------------------------

    /// <summary>Choosing a file reads it at once.</summary>
    private async Task OnFileChosenAsync(InputFileChangeEventArgs e)
    {
        if (_busy || Chosen is null)
        {
            _inputKey++;
            return;
        }

        if (e.File.Size > ImportLimits.MaxBytes)
        {
            _error = ImportMessages.TooLarge;
            _inputKey++;
            return;
        }

        _busy = true;
        _error = null;

        try
        {
            await using var stream = e.File.OpenReadStream(ImportLimits.MaxBytes, _lifetime.Token);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, _lifetime.Token);
            _bytes = buffer.ToArray();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return;
        }
        catch (JSDisconnectedException)
        {
            // The circuit is gone; there is no one to tell.
            return;
        }
        catch (Exception)
        {
            // Deliberately broad, as in ReceiptScanSheet: it is the user's own
            // file and the browser may fail on it in any way. It must never
            // escape and take the circuit down.
            _bytes = null;
            _error = "That file couldn't be opened. Choose it again.";
            return;
        }
        finally
        {
            _busy = false;

            // After the read, not before: the stream is read through the input
            // element, which a new key removes.
            _inputKey++;
        }

        await ReadAsync(layout: null);
    }

    /// <summary>
    /// Reads the file with <paramref name="layout"/>, or the account's way when
    /// null. From the first step it goes on to the step the reading asks for;
    /// the confirm step stays where it is; the preview is built again.
    /// </summary>
    private async Task ReadAsync(ImportLayout? layout)
    {
        if (_bytes is not { } bytes || Chosen is not { } account)
        {
            return;
        }

        var result = await CallAsync(ct => Imports.ReadAsync(account.Id, bytes, layout, ct));

        if (result is null)
        {
            return;
        }

        if (result.Value is not { } reading)
        {
            _error = result.ToMessage();
            return;
        }

        _reading = reading;

        if (_step == Step.Choose && reading.NeedsConfirming)
        {
            StartConfirming(reading.Layout);
        }
        else if (_step != Step.Confirm)
        {
            ShowPreview(reading);
        }
    }

    /// <summary>After a refusal: the same file, read the same way, against how
    /// things are now.</summary>
    private Task ReadAgainAsync() => ReadAsync(_reading?.Layout);

    private void StartConfirming(ImportLayout layout)
    {
        _roles = layout.Roles().ToList();
        _order = layout.DateOrder;
        _moneyOutIsNegative = layout.MoneyOutIsNegative;
        _layoutProblem = null;
        _step = Step.Confirm;
    }

    private Task OnRoleChangedAsync(int column, ChangeEventArgs e)
    {
        if (Enum.TryParse<ColumnRole>(e.Value?.ToString(), out var role))
        {
            _roles[column] = role;
        }

        return ReadWithChoicesAsync();
    }

    private Task OnOrderChangedAsync(ChangeEventArgs e)
    {
        if (Enum.TryParse<DateOrder>(e.Value?.ToString(), out var order))
        {
            _order = order;
        }

        return ReadWithChoicesAsync();
    }

    private Task OnSignChangedAsync(ChangeEventArgs e)
    {
        _moneyOutIsNegative = e.Value?.ToString() != Positive;
        return ReadWithChoicesAsync();
    }

    /// <summary>Changing any choice reads the file again that way, once the
    /// choices make a layout.</summary>
    private async Task ReadWithChoicesAsync()
    {
        if (_reading is null)
        {
            return;
        }

        var layout = _reading.Layout.WithRoles(_roles, _order, _moneyOutIsNegative);
        _layoutProblem = layout is null ? LayoutProblem : null;

        if (layout is not null)
        {
            await ReadAsync(layout);
        }
    }

    private void ConfirmLayout()
    {
        if (_reading is { } reading && _layoutProblem is null)
        {
            ShowPreview(reading);
        }
    }

    // -- Preview ------------------------------------------------------------------

    /// <summary>The reading's rows as the preview shows them. A row read again
    /// keeps the store name and category you gave it.</summary>
    private void ShowPreview(ImportReading reading)
    {
        var before = _rows.ToDictionary(r => r.Row.Line);

        _rows = reading.Rows.Select(r => new ImportPreviewRow(r)).ToList();

        foreach (var row in _rows)
        {
            if (before.TryGetValue(row.Row.Line, out var earlier))
            {
                row.StoreName = earlier.StoreName;
                row.Category = earlier.Category;
            }
        }

        _step = Step.Preview;
    }

    private static void Rename(ImportPreviewRow row, string name) =>
        row.StoreName = name.Length > ImportLimits.MaxStoreNameLength
            ? name[..ImportLimits.MaxStoreNameLength].TrimEnd()
            : name;

    private static void SetCategory(ImportPreviewRow row, CategoryChoice choice) => row.Category = choice.Category;

    private async Task ImportAsync()
    {
        if (_reading is not { } reading || Chosen is not { } account || ImportCount == 0)
        {
            return;
        }

        var request = new ImportRequest
        {
            AccountId = account.Id,
            Layout = reading.Layout,
            Rows = _rows.Select(r => r.ToDecision()).ToList(),
        };

        var result = await CallAsync(ct => Imports.ImportAsync(request, ct));

        if (result is null)
        {
            return;
        }

        if (result.Value is not { } outcome)
        {
            // The sheet stays open with everything as you set it.
            _error = result.ToMessage();
            _canReadAgain = result.Status == HttpStatusCode.Conflict;
            return;
        }

        await OnImported.InvokeAsync(outcome);
    }

    public void Dispose()
    {
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
```

- [ ] **Step 5: Style the sheet**

`bills-frontend/BillsFrontEndBlazor/Shared/ImportSheet.razor.css`:

```css
/* Phone first, like ReceiptScanSheet: on a phone the dialog is the whole
   screen, so these rules are that layout. */
.modal-body {
    container-type: inline-size;
}

/* Thumb-sized controls, as everywhere in the app. */
.form-select,
.form-control,
.modal-footer .btn,
.panel .btn {
    min-height: 2.75rem;
}

.modal-header .btn-close {
    box-sizing: border-box;
    min-height: 2.75rem;
    min-width: 2.75rem;
}

.from {
    display: flex;
    gap: .5rem;
}

.from .form-select {
    flex: 1 1 auto;
    min-width: 0;
}

/* The ⋯ beside the account: a 44px square, drawn like ReceiptScanSheet's
   remove button. */
.more {
    align-items: center;
    background: none;
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius);
    color: var(--text);
    cursor: pointer;
    display: inline-flex;
    flex: 0 0 2.75rem;
    height: 2.75rem;
    justify-content: center;
}

.more:hover:not(:disabled) {
    border-color: var(--accent);
    color: var(--accent-text);
}

.more:disabled {
    cursor: default;
    opacity: .5;
}

/* New account, Rename, Delete: an outlined box under the select. */
.panel {
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius);
    display: flex;
    flex-direction: column;
    gap: .5rem;
    margin-top: .75rem;
    padding: .75rem;
}

.panel .form-label {
    margin-bottom: 0;
}

.menu,
.buttons {
    display: flex;
    flex-direction: row;
    gap: .5rem;
}

.menu .btn,
.buttons .btn {
    flex: 1 1 0;
}

/* A label around a hidden file input, drawn like ReceiptScanSheet's Add
   another photo. */
.file {
    align-items: center;
    border: var(--border-width) dashed var(--border);
    border-radius: var(--radius);
    color: var(--accent-text);
    cursor: pointer;
    display: flex;
    justify-content: center;
    margin-top: 1rem;
    min-height: 2.75rem;
    width: 100%;
}

.file:focus-within {
    border-color: var(--accent);
    outline: 2px solid var(--accent);
    outline-offset: 2px;
}

.file.is-disabled {
    cursor: default;
    opacity: .5;
}

.hint,
.status,
.lede {
    color: var(--muted);
    font-size: .82rem;
    margin: .75rem 0 0;
}

.lede {
    margin-top: 0;
}

.status {
    align-items: center;
    color: var(--text);
    display: flex;
    font-size: 1rem;
}

.problem {
    color: var(--late);
    font-size: .88rem;
    margin: .75rem 0 0;
}

/* The confirm step's first rows. */
.sample {
    border-collapse: collapse;
    font-size: .85rem;
    margin-top: .75rem;
    width: 100%;
}

.sample th {
    color: var(--muted);
    font-weight: 500;
    text-align: left;
}

.sample th,
.sample td {
    border-bottom: var(--border-width) solid var(--border);
    padding: .35rem .25rem;
    vertical-align: top;
}

.sample .when {
    white-space: nowrap;
}

.sample .desc {
    overflow-wrap: anywhere;
}

.num {
    font-variant-numeric: tabular-nums;
    text-align: right;
    white-space: nowrap;
}

.section {
    color: var(--text);
    font-size: .9rem;
    font-weight: 600;
    margin: 1.25rem 0 .5rem;
}

/* Each column: its header and first value on the left, its role on the right. */
.columns {
    display: flex;
    flex-direction: column;
    gap: .5rem;
    list-style: none;
    margin: 0 0 1rem;
    padding: 0;
}

.columns li {
    align-items: center;
    display: grid;
    gap: .5rem;
    grid-template-columns: minmax(0, 1fr) 9.5rem;
}

.column-text {
    display: flex;
    flex-direction: column;
    min-width: 0;
}

.column-name {
    color: var(--text);
    font-weight: 500;
    overflow-wrap: anywhere;
}

.column-sample {
    color: var(--muted);
    font-size: .8rem;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
}

/* The preview. */
.heading {
    color: var(--text);
    font-weight: 600;
    margin: 0;
}

/* A group is a card, as on the Bills page; New starts open. */
.group {
    background: var(--surface);
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius);
    margin-top: .75rem;
    padding: 0 .75rem;
}

.group summary {
    align-items: center;
    cursor: pointer;
    display: flex;
    gap: .6rem;
    min-height: 2.75rem;
}

.title {
    color: var(--text);
    font-size: .95rem;
    font-weight: 600;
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
    margin: 0;
    padding: 0;
}

/* Two lines a row: the tick, the name and the amount; under them the date,
   the category and the reason. */
.rows li {
    align-items: center;
    border-top: var(--border-width) solid var(--border);
    column-gap: .5rem;
    display: grid;
    grid-template-areas:
        "tick name amount"
        "tick meta meta";
    grid-template-columns: 2.75rem minmax(0, 1fr) auto;
    padding: .4rem 0;
}

/* The checkbox is small to look at and 44px to hit. */
.tick {
    align-items: center;
    cursor: pointer;
    display: flex;
    grid-area: tick;
    height: 2.75rem;
    justify-content: center;
    margin: 0;
    width: 2.75rem;
}

.tick .form-check-input {
    margin: 0;
}

.name {
    color: var(--text);
    grid-area: name;
    min-width: 0;
    overflow-wrap: anywhere;
}

.amount {
    color: var(--text);
    font-variant-numeric: tabular-nums;
    grid-area: amount;
    white-space: nowrap;
}

.meta {
    align-items: center;
    color: var(--muted);
    display: flex;
    flex-wrap: wrap;
    font-size: .8rem;
    gap: .35rem .5rem;
    grid-area: meta;
    min-width: 0;
}

/* The refund tag, as ExpenseGroup draws it. */
.tag {
    border: var(--border-width) dashed var(--border);
    border-radius: 999px;
    font-size: .72rem;
    padding: 0 .5rem;
}

.rows li.off .name,
.rows li.off .amount {
    color: var(--muted);
}
```

- [ ] **Step 6: Put the Import button on the Spending page**

In `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor`:

1. Replace the comment above `<div class="actions">`:

```razor
    @* The page's two verbs, side by side. Scan receipt is a label around a
       file input, so tapping it opens the phone's own chooser — Take Photo or
       Photo Library — with no script of ours. What is chosen goes to the scan
       sheet at the foot of this file. *@
```

with

```razor
    @* The page's three verbs: Scan receipt and Import side by side, Add expense
       under them on a phone. Scan receipt is a label around a file input, so
       tapping it opens the phone's own chooser — Take Photo or Photo Library —
       with no script of ours. What is chosen goes to the scan sheet at the foot
       of this file; Import opens the import sheet there. *@
```

2. Inside `<div class="actions">`, between the Scan receipt `</label>` and the Add expense button,
   add:

```razor

        <button type="button" class="add" @onclick="OpenImport">
            <Icon Name="bank" Size="16" Class="me-1" />
            Import
        </button>
```

3. After `<ReceiptScanSheet @ref="_scanSheet" OnScanned="@OpenScanned" />`, add:

```razor

@* Rendered only while open, so each Import starts at the account picker.
   Outside .spending for the reason the other dialogs are. *@
@if (_isImporting)
{
    <ImportSheet OnImported="@OnImportedAsync" OnClose="@CloseImport" />
}
```

In `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs`:

1. After the `_isRetryingUpload` field, add:

```csharp

        /// <summary>The import sheet is open.</summary>
        private bool _isImporting;
```

2. Before the `// -- Scanning` comment line, add:

```csharp
        // -- Importing ----------------------------------------------------------------

        private void OpenImport()
        {
            DisarmPaid();
            _isImporting = true;
        }

        private void CloseImport() => _isImporting = false;

        /// <summary>Closes the sheet, says what the import did, and reloads the
        /// page, which now holds the added rows.</summary>
        private async Task OnImportedAsync(ImportOutcome outcome)
        {
            _isImporting = false;
            Toasts.ShowSuccess(outcome.Describe());
            await LoadAsync();
        }

```

In `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css`, replace

```css
/* Scan receipt and Add expense, side by side at every width. Equal halves on
   a phone, so each is a full thumb wide. */
.actions {
    display: grid;
    gap: .5rem;
    grid-template-columns: repeat(2, minmax(0, 1fr));
}
```

with

```css
/* Scan receipt and Import side by side in equal halves on a phone, so each is
   a full thumb wide, with Add expense the width of both under them. */
.actions {
    display: grid;
    gap: .5rem;
    grid-template-columns: repeat(2, minmax(0, 1fr));
}

.actions > .add:last-child {
    grid-column: 1 / -1;
}
```

The `@container (min-width: 48rem)` rule already turns `.actions` into a row of buttons as wide as
their labels. `grid-column` has no effect in a flex row, so nothing changes there.

- [ ] **Step 7: Build and run the tests**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: `Build succeeded.` with `0 Warning(s)` and `0 Error(s)`.

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: PASS, every test.

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: PASS, every test.

- [ ] **Step 8: Commit**

```bash
git add bills-frontend/BillsFrontEndBlazor/Services/ImportService.cs bills-frontend/BillsFrontEndBlazor/Services/BillService.cs bills-frontend/BillsFrontEndBlazor/Program.cs bills-frontend/BillsFrontEndBlazor/Shared/ImportSheet.razor bills-frontend/BillsFrontEndBlazor/Shared/ImportSheet.razor.css bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css
git commit -m "Add an Import button to the Spending page that opens a sheet to pick or manage an account, read a bank file, confirm its columns, and preview and import its rows" -- bills-frontend/BillsFrontEndBlazor/Services/ImportService.cs bills-frontend/BillsFrontEndBlazor/Services/BillService.cs bills-frontend/BillsFrontEndBlazor/Program.cs bills-frontend/BillsFrontEndBlazor/Shared/ImportSheet.razor bills-frontend/BillsFrontEndBlazor/Shared/ImportSheet.razor.css bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css
git status --short
```

Expected `git status --short`: exactly the two lines in Global Constraints.

---

### Task 10: The live check and the docs

**Files:**
- Create: `docs/screenshots/import-preview-phone.png`
- Modify: `README.md`
- Modify: `BillsMinimalApi/README.md`
- Modify: `bills-frontend/BillsFrontEndBlazor/README.md`
- Modify: `docs/superpowers/specs/2026-12-10-bank-csv-import-design.md` (an addendum at the end)

**Interfaces:**
- Consumes: the whole feature (Tasks 1–9).
- Produces: nothing later tasks use.

**Rules for this task:**
- Every file used here is made up and lives in the session scratchpad, never in the repo.
- Never screenshot, paste or commit a real bank file.
- Use a throwaway account registered for this check, not the demo account.
- Never read, print, set or export `ANTHROPIC_API_KEY`. The import never calls the model.

- [ ] **Step 1: Write the made-up files**

`$SCRATCH` is the session scratchpad. Create `$SCRATCH/import-check/` holding these four files.

`chequing.csv`, the shape of a chequing export with a header, month/day/year dates and purchases
negative:

```
Date,Description,Amount
12/01/2026,PAYROLL DEPOSIT MAPLE CORP,2150.00
12/03/2026,TIM HORTONS #1234 TORONTO ON,-4.35
12/04/2026,LOBLAWS 1029 TORONTO ON,-84.12
12/05/2026,TRANSFER TO SAVINGS,-500.00
12/14/2026,BILL PAYMENT ROGERS,-85.00
```

`td-visa.csv`, the shape of a card export with no header and debit, credit and balance columns:

```
12/01/2026,TIM HORTONS #2210 TORONTO ON,4.35,,1204.35
12/02/2026,SHOPPERS DRUG MART 0921 TORONTO ON,23.40,,1227.75
12/04/2026,BOOKSHOP 22 TORONTO ON,,42.99,1184.76
12/05/2026,PAYMENT - THANK YOU,,500.00,684.76
12/06/2026,NETFLIX.COM,16.99,,701.75
```

`chequing-2.csv`, which overlaps `chequing.csv`:

```
Date,Description,Amount
12/04/2026,LOBLAWS 1029 TORONTO ON,-84.12
12/14/2026,BILL PAYMENT ROGERS,-85.00
12/16/2026,LOBLAWS 1031 TORONTO ON,-61.20
```

`not-a-bank-file.csv`:

```
Name,Notes
Groceries,weekly
```

- [ ] **Step 2: Start the app**

From the repo root run `docker compose up --build -d`. Then wait until
`curl -s http://localhost:5131/health/ready` answers and `http://localhost:5254` serves the sign-in
page.

With Playwright, at a 390×844 window:
- register a throwaway user at `http://localhost:5254/Account/Register`;
- on **Bills**, add an unpaid bill: Rogers, $85.00, due Dec 14, 2026;
- on **Spending**, add an expense: Tim Hortons, $4.35, Dec 3, 2026, Dining.

- [ ] **Step 3: Check the sheet at 390×844**

Check each item in order. Take screenshots to `$SCRATCH/import-check/`; only the one in item 5 goes
into the repo.

1. **The page.** On Spending, **Scan receipt** and **Import** share the first row; **Add expense**
   fills the second.
2. **The first account.** Tap **Import**. With no accounts yet, the New account form is open.
   - Add **Chequing** as Chequing.
   - Pick **+ New account…** and add **TD Visa** as Credit card.
   - Pick **+ New account…** and add **Chequing** again. The sheet shows "You already have an
     account with that name." Set the name to **Spare** and add it.
3. **Rename and delete.**
   - Open ⋯ on Spare and rename it to **Spare card**. The select shows the new name.
   - Open ⋯ → Delete. The sheet asks "Delete Spare card? The expenses it imported stay.", with
     **Keep** and **Delete**. Tap **Delete**; a toast says "Deleted Spare card".
4. **A file that isn't an export.** Pick Chequing, then choose `not-a-bank-file.csv`. The sheet shows
   "Couldn't find dates and amounts in this file. Is it your bank's CSV export?" and stays on the
   first step.
5. **Confirming, then the preview.** Choose `chequing.csv`. The title is "Is this right?". It shows
   five sample rows: Dec 1 is −$2,150.00, Dec 3 is $4.35. The columns are Date, Description and
   Amount, and the dates read month/day/year.
   - Set **Dates are** to day/month/year. The sample reads again, with fewer rows.
   - Set it back to month/day/year.
   - Set the Description column to Ignore. The problem sentence shows and **Looks right** is
     disabled. Set it back.
   - Tap **Looks right**. The heading is "Chequing · Dec 1 – Dec 14 · 5 rows". The groups are:

     | Group | Count | Rows |
     |---|---|---|
     | New | 1 | Loblaws Toronto, Other |
     | Already recorded | 2 | "joined to Tim Hortons" and "pays Rogers (due Dec 14)" |
     | Left out | 2 | "money in" and "transfer" |

   - Open **Already recorded** and **Left out**. Take the phone screenshot of the preview to
     `docs/screenshots/import-preview-phone.png`. It holds only the made-up rows above.
6. **Ticks and edits.**
   - Untick the Tim Hortons row. It moves to New, ticked. Untick it there; it stays in New,
     unticked.
   - Tick the payroll row in Left out. It moves to New with the *refund* tag. Untick it.
   - Rename the Loblaws row to **Loblaws** where it sits, and set its category to Groceries.
   - The button reads **Import 2**: Loblaws and Rogers.
7. **Importing.** Tap **Import 2**. The sheet closes, a toast says "Imported 1 · 1 bill paid", and
   Spending shows Loblaws at $84.12. Bills shows Rogers paid.
8. **A card file.** Import `td-visa.csv` into TD Visa.
   - "Is this right?" shows Column 1 to Column 5 with roles Date, Description, Money out, Money in
     and Ignore, the balance being ignored.
   - The preview's New group holds Tim Hortons Toronto, Shoppers Drug Mart Toronto, Bookshop
     Toronto (−$42.99, *refund*) and Netflix.com. Left out holds "card payment".
   - Import. Spending shows Bookshop Toronto at −$42.99 with the *refund* tag, pending.
9. **An overlapping file.** Import `chequing-2.csv` into Chequing.
   - It goes straight to Preview, with no confirm step.
   - It says "2 already imported", and its one New row is named **Loblaws**, Groceries, learned from
     step 6.
   - Import it.
10. **A stale preview.** Read `chequing.csv` into TD Visa, but don't import yet. In a second tab,
    edit the Tim Hortons expense's category and save. Back in the sheet, tap Import. The sheet stays
    open and shows "Something changed while you were checking. Read the file again." with
    **Read again**. Tap Read again and the preview comes back. Cancel.

- [ ] **Step 4: Check 320px and desktop**

Resize to 320×640, open Import, and read `chequing-2.csv` into TD Visa, so it is not already
imported. Check two things:
- `document.documentElement.scrollWidth <= window.innerWidth`, both on the confirm step and in the
  preview;
- the footer buttons stay in view while the body scrolls.

Then resize to 1280×800 and repeat: the sheet is a centred dialog, and the Spending page's three
buttons sit in one row, each as wide as its label. Cancel.

- [ ] **Step 5: Check the logs**

Run:

```bash
docker compose logs api 2>&1 | grep -c -E "LOBLAWS|Loblaws|TIM HORTONS|Tim Hortons|BOOKSHOP|ROGERS|PAYROLL|84\.12|statement\.csv|td-visa|chequing\.csv"
```

Expected: `0`.

Then run `docker compose logs api 2>&1 | grep -E "Import (read|saved):"`. Expected: lines of counts
and milliseconds only.

If the first command prints anything but `0`, stop and report: that is a privacy bug, not a docs
problem.

- [ ] **Step 6: Count the tests**

Run `dotnet test tests/BillsMinimalApi.UnitTests` and `dotnet test tests/BillsMinimalApi.Tests`. Note
each run's `Passed:` total. Below, `UNIT` and `INTEGRATION` stand for those two numbers and `TOTAL`
for their sum. Write the real numbers in their place.

- [ ] **Step 7: Update the root README**

In `README.md`:

1. In `### Spending`, after the paragraph that begins "Pending means a purchase that is still on a
   card." and before the paragraph that begins "The search box reaches item names", add:

```markdown
**Import** brings a month in from your bank's CSV export — RBC, TD, Scotiabank,
BMO, CIBC and others that export a CSV. Pick the account it came from (add your
chequing account and each card once), choose the file, and the first time an
account's file has a new shape you confirm its columns: which is the date, the
description and the amount, and which way round the dates are. After that, files
with the same header go straight to a preview in three groups:

- **New** — purchases to add, with a store name and a category you can change
  where they sit. A name you correct is remembered for that store next time, and
  a store you have recorded before lends its category.
- **Already recorded** — a charge you already entered is joined to its bank row
  rather than added twice, and a row that pays one of your unpaid bills marks
  the bill paid.
- **Left out** — pay and other money in, transfers, card payments and cash
  withdrawals. Tick one to add it after all.

Nothing is saved until **Import**, and a file that overlaps one you imported
before only brings in what is new. Rows from a card arrive pending; a refund is
kept as a refund and shows as −$42.99 with a *refund* tag, lowering the month's
total. The file itself is not kept.

<img src="docs/screenshots/import-preview-phone.png" width="300" alt="The import preview on a phone: a made-up chequing file sorted into New, Already recorded and Left out">
```

2. In `## Tests`, change `907 tests in two projects` to `TOTAL tests in two projects`.
3. Change `**340 integration tests**` to `**INTEGRATION integration tests**`. In that sentence,
   after "the backfill that does the same for bills paid before the ledger existed,", add "bank
   accounts and importing a bank file — reading, sorting, joining, paying bills, refunds, overlaps
   and two imports at once —".
4. Change `**567 unit tests**` to `**UNIT unit tests**`. In that sentence, after "the request sent
   to the model,", add "reading bank CSV files — encodings, separators, dates, money, columns and
   the sample exports of five banks — and the rules that sort their rows,".

- [ ] **Step 8: Update the API README**

In `BillsMinimalApi/README.md`:

1. In `## Project structure`:
   - Under `├── Endpoints/`, add `│   ├── BankAccountEndpoints.cs   the bank accounts route group`
     and `│   ├── ImportEndpoints.cs        reading a bank file, and importing it`.
   - Add an `Importing/` block after `├── Dtos/ …` and its lines:

```
├── Importing/
│   ├── CsvTable.cs               bytes to a table: encoding, separator, quotes, lines above
│   ├── ImportValues.cs           money and dates the way Canadian banks write them
│   ├── ImportText.cs             words, store names, keys and fingerprints
│   ├── LayoutGuess.cs            recognising the date, amount and description columns
│   ├── BankRowReader.cs          a table and a layout to rows
│   ├── ImportSorting.cs          New, Already recorded and Left out, and learning
│   ├── ImportReads.cs            what a file is sorted against
│   └── BankImporter.cs           the import transaction
```

   - Under `├── Models/`, add `│   ├── BankAccount.cs            an account a bank file comes from`
     and `│   ├── BankRow.cs                one imported row, and what became of it`.

2. In `### Expenses`, after the paragraph beginning "**Marking paid.**", add:

```markdown
**Refunds.** A total may be negative — money back — but never zero: the API
answers 400 with "The total can't be zero." A refund counts against the month's
spending and its category, and lowers the pending figure when it is pending.
```

3. After the `#### Repeating bills` section and before `#### Migrations`, add:

````markdown
#### Bank accounts and imports

| Method | Route | What it does |
|---|---|---|
| `GET` | `/restapi/bank-accounts` | Your accounts by name: `id`, `name`, `kind` (0 chequing, 1 credit card), `hasLayout`, `version` |
| `POST` | `/restapi/bank-accounts` | Add one; 400 for a name outside 1–60 characters or an unknown kind, 409 for a name you already use (ignoring case) |
| `PUT` | `/restapi/bank-accounts/{id}` | Rename it and set its kind; 409 on a stale `version` or a name you already use |
| `DELETE` | `/restapi/bank-accounts/{id}` | Delete it and its imported rows. The expenses it added and the bills it paid stay; 204 |
| `POST` | `/restapi/imports/read` | Read a file and sort its rows. Stores nothing |
| `POST` | `/restapi/imports` | Import a previewed file in one transaction |

**Reading** takes `multipart/form-data` with `file`, `accountId` and,
optionally, `layout` (an `ImportLayout` as JSON). It brings repeating bills up to
date first, as a GET of bills would. The file may be UTF-8 or Windows-1252, with
commas, semicolons or tabs, and lines above the table. Dates may be numeric in
any order, year first, or with month names; money may carry `$`, thousands
separators, parentheses or a trailing minus. The columns are recognised from
their values and headers. A layout the account has saved is reused when the
header matches, and otherwise the answer has `needsConfirming: true` with
`columns` and a five-row `sample` to confirm. Inside the import money out is
positive and money in negative, as an expense total is.

**Sorting.** Each row is checked in this order, and the first rule that fits
decides:

1. Already imported — the same date, amount, description and occurrence is
   stored for this account. It is counted, not listed.
2. Money in — left out on chequing; on a card, a payment onto the card is left
   out and anything else is a refund.
3. Pays an unpaid bill of the same amount due within 7 days either way.
4. Matches an expense of the same total dated from 4 days before to 1 day after
   that no bank row has joined yet.
5. Chequing money out whose words make it a transfer, a card payment or a cash
   withdrawal is left out. "BILL PAYMENT" stays spending.
6. Otherwise new, with a store name cleaned from the description and a category
   learned from the newest import of that store, or from your newest expense of
   that store, or Other.

**Importing** posts the account, the confirmed layout and every row with its
decision: `Add`, `Join`, `PayBill` or `Skip`. It runs in one transaction under
the per-user lock catch-up takes, so two imports of one file at once save it
once. The second answers 200 with everything already imported. Each row is
stored with a SHA-256 fingerprint, unique per account, so no row is imported
twice, a skipped one included. Joining from a card turns a paid expense pending,
or charges the bill that made it to a card. A bill paid from a card is charged
to it. Paying a bill goes through the bill's own rules, so its spending is
recorded once, as today, and none for a credit card payment. An expense or bill
that changed since the read, or that is not yours, is 409 and nothing is saved.
The answer is `{ "added": 3, "joined": 2, "billsPaid": 1, "skipped": 2, "alreadyImported": 0 }`.

| Message | When |
|---|---|
| That file is too large. Export a shorter date range. | Over 1 MB or over 5,000 rows (400) |
| Couldn't find dates and amounts in this file. Is it your bank's CSV export? | Empty, not text, or no date and amount columns (400) |
| Something changed while you were checking. Read the file again. | A stale or claimed match (409) |
| You already have an account with that name. | Adding or renaming an account (409) |
| Give the account a name of 1 to 60 characters. | Adding or renaming an account (400) |
| Choose Chequing or Credit card. | Adding or renaming an account (400) |
| Some rows can't be imported as sent. Read the file again. | A row the preview would never send (400) |

Logs hold counts and milliseconds only, never a description, store name, payee,
amount or file name.
````

4. In `## Testing`, change `907 tests across two projects` to `TOTAL tests across two projects`.
   In the table, change `| 567 |` to `| UNIT |` and `| 340 |` to `| INTEGRATION |`.
5. In `#### Integration tests`, change `340 tests in` to `INTEGRATION tests in`.

- [ ] **Step 9: Update the frontend README**

In `bills-frontend/BillsFrontEndBlazor/README.md`, at the end of the `### 🛍️ Spending (`/spending`)`
section, just before `#### Phone first`, add:

```markdown
**Import** sits beside **Scan receipt**, with **Add expense** under both on a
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
- **Preview** — New, Already recorded and Left out as groups with counts and
  ticked totals, New open. A row's tick follows the rules in
  `ImportPreviewRow`; in New the store name is an `InlineEdit` and the category a
  `CategoryPicker`. **Import {n}** stays in view at the foot of the sheet.

After Import the sheet closes, a toast says what happened ("Imported 3 · joined
2 · 1 bill paid"), and the page reloads. A refusal shows the API's own sentence
in the sheet, which stays open, with **Read again** when something changed.

A refund is an expense with a negative total. The form's **Refund** tick stores
it that way, and the list shows it as **−$42.99** with a *refund* tag.
```

- [ ] **Step 10: Add the addendum to the spec**

At the end of `docs/superpowers/specs/2026-12-10-bank-csv-import-design.md`, add the "Notes on the
spec" section of this plan as `## Addendum: as built`, with the same bullets.

- [ ] **Step 11: Stop the app and commit**

Run `docker compose down`. Keep the volume.

Then:

```bash
git add docs/screenshots/import-preview-phone.png README.md BillsMinimalApi/README.md bills-frontend/BillsFrontEndBlazor/README.md docs/superpowers/specs/2026-12-10-bank-csv-import-design.md
git commit -m "Document bank CSV import in the three READMEs with a phone screenshot of the preview, record how the build differs from the spec, and update the test counts" -- docs/screenshots/import-preview-phone.png README.md BillsMinimalApi/README.md bills-frontend/BillsFrontEndBlazor/README.md docs/superpowers/specs/2026-12-10-bank-csv-import-design.md
git status --short
```

Expected `git status --short`: exactly the two lines in Global Constraints.

---

## Notes on the spec

Where this plan and the spec differ, the plan wins. Each difference:

- **Refunds in the form.** The edit form has a **Refund** tick beside a positive total, not a
  "Total (negative for a refund)" field that takes a minus sign. On a phone's number keypad a minus
  sign is often missing, and a tick says what it means. It stores the same negative total.
- **Where reading and sorting live.** `CsvTable`, `ImportValues`, `ImportText`, `LayoutGuess`,
  `BankRowReader` and `ImportSorting` are in `BillsMinimalApi/Importing`, not in Contracts. Only
  the API reads files and sorts rows; the Blazor app never does. They are unit tested from
  `tests/BillsMinimalApi.UnitTests`, which references the API. Contracts keeps what both sides use:
  the enums, the layout, the DTOs, the messages and the preview's tick rules.
- **How enums are stored.** An account's kind and a bank row's outcome are stored as their names, as
  categories and repeat units are. On the wire they are numbers.
- **Two imports of one file at once.** They answer 200 and 200, not 200 and 409. The import takes
  the per-user advisory lock that catch-up takes, so the second waits for the first. It then finds
  every row's fingerprint stored and answers "Nothing new to import". Nothing is saved twice. A
  fingerprint clash at the unique index still answers 409 `Changed`, as the backstop.
- **What a layout stores.** It stores no separator and no number of lines to skip, because both are
  found again each time a file is read. It does store the signature, the header flag, the column
  count, each column's role, the date order and the sign of money out.
- **More messages.** `BadName`, `BadKind` and `BadRows` were added for requests the screens would
  never send.
- **Rename also changes the kind.** The rename form changes the kind too, so an account added as
  the wrong kind can be fixed.
- **What a bank row points at.** A row that paid a bill points at the bill only, not at the bill's
  expense. The bill's spending follows the bill, as it always has.
- **The file name.** It is never sent: the web app names every file `statement.csv`.
- **Read again keeps your edits.** After a refusal, reading the file again keeps the store names and
  categories you set on rows that come back.
