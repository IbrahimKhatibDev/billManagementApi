# Receipt Scanning Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Photograph a receipt on the phone, have Claude read the store, date, total, category and line items, check the reading in the add-expense form, and save the expense with its photos kept beside it.

**Architecture:** Reading and storing are separate: `POST /restapi/receipts/read` sends 1–4 photos to an `IReceiptReader` (in production `ClaudeReceiptReader`, one structured-output Messages request) and stores nothing; the reading fills the existing `ExpenseForm`, and only saving it creates the expense, whose photos are then uploaded into a new `ReceiptPhotos` table that expense reads never load. The model's raw answer becomes a `ReceiptReading` through one pure function in `BillsMinimalApi.Contracts`, so every rule about it is unit tested without a model. The Blazor Server app shrinks photos in the browser with `InputFile`/`RequestImageFileAsync`, and shows stored ones through a cookie-protected endpoint of its own, because the browser never holds the API token.

**Tech Stack:** .NET 10, ASP.NET Core Minimal APIs with `AddValidation()`, EF Core 10.0.11 + Npgsql 10.0.3 on PostgreSQL 16, the official `Anthropic` NuGet package 13.18.0 (API project only), Blazor Server, Bootstrap 5.3 (vendored, no JS bundle), Phosphor icons, xUnit 2.9, Testcontainers PostgreSQL.

**Spec:** [docs/superpowers/specs/2026-12-09-receipt-scanning-design.md](../specs/2026-12-09-receipt-scanning-design.md)

## Global Constraints

- The only new NuGet package is `Anthropic` (pinned to `13.18.0`), in `BillsMinimalApi` only. `BillsMinimalApi.Contracts` stays dependency-free: plain types and arithmetic, no EF, no ASP.NET, no serializer attributes. The Blazor project keeps having no `PackageReference` at all.
- No JavaScript of our own and no new JS interop. Blazor's built-in `InputFile` and `IBrowserFile.RequestImageFileAsync` are the framework's own script and are allowed. Modals are conditional rendering with Bootstrap classes.
- Keep the existing visual design: colours only through the tokens in `wwwroot/css/tokens.css` (`var(--surface)`, `var(--accent)` …), accents as outlines never flood fills, icons through `<Icon Name="…" />`. No restyle of existing pages beyond the changes this plan shows.
- New UI is phone-first: base CSS is the 390px layout; wider layouts are added with `@container (min-width: …)`. Every tap target on the Spending page is at least 44px (2.75rem).
- Money is `decimal(18,2)`. Blazor formats with `ToString("C")` (en-US is pinned in `Program.cs`); Contracts formats with `CultureInfo.InvariantCulture`.
- Dates are UTC midnight. API input goes through `UtcDateTime.Normalize`.
- Ownership is the EF global query filter. Another user's row is **404**, never 403.
- Enums cross the wire as numbers (no `JsonStringEnumConverter`).
- Upload rules, both upload routes: multipart field `photos`, 1–4 images in a request; each `image/jpeg`, `image/png` or `image/webp`, at most 5 MB; for `/photos`, no more than 4 on the expense in total.
- The model request: model from `Receipts:Model`, default `claude-sonnet-5-5`; effort `low`; `max_tokens` 16000; a 60-second timeout; `fallbacks: "default"` with beta `server-side-fallback-2026-07-01`; structured outputs (`output_config.format`) with a JSON schema whose category is an enum of the 13 member names. Never forced `tool_choice`, never `thinking: disabled` — both are a 400 on this model.
- Rate limit for `/restapi/receipts/read` only: 30 requests an hour, per signed-in user, configured as `RateLimiting:ReceiptReads`; over it is 429.
- `ANTHROPIC_API_KEY` comes from the environment only and is never in a committed file, a test, a log line or a screenshot. No automated test and no implementer step calls the model: integration tests use a fake `IReceiptReader`, and the one live read (Task 9) is done by the controller with the owner.
- Receipt contents are never logged. Logged per read: model, input and output token counts, duration, readable or not.
- Commit messages follow the repo's style: one plain sentence saying what changed and why, no `feat:` prefix.
- Commits name their paths twice — `git add <paths>` then `git commit -m "<message>" -- <the same paths>` — because the index holds the owner's unrelated staged deletion of `docs/mobile-layout-follow-up.md`, and `overview.png` is untracked. Neither may ever be committed: never `git add -A`, never `git commit -a`, never a bare `git commit -m`.
- Commands, all from the repo root: unit tests `dotnet test tests/BillsMinimalApi.UnitTests` (no Docker). Integration tests `dotnet test tests/BillsMinimalApi.Tests` (Docker daemon must be running). Whole solution `dotnet test BillsMinimalApi/BillsMinimalApi.sln`. Blazor build `dotnet build bills-frontend/BillsFrontEndBlazor`.
- Test counts before this plan: 318 unit, 227 integration. After it: 373 unit, 293 integration.
- A ` ```diff ` block in a step is the exact change to make to a file that already exists: lines starting `-` are removed, lines starting `+` are added, the other lines are there to find the place. Make the change by hand, or save the block to a file and `git apply` it; either way the file must end up exactly as the block says.

## Deviations from the spec, decided while planning

1. **The read limit is an endpoint filter, not a `RequireRateLimiting` policy.** `app.UseRateLimiter()` runs before `UseAuthentication()` in this API on purpose (a flood is refused before any token is validated), so a policy there cannot see who is signed in and could only count per IP. `ReceiptReadLimiter` is a singleton with its own per-user fixed window, applied by `ReceiptReadLimitFilter` after authorization. It is still configured as `RateLimiting:ReceiptReads`, and going over it is still a 429 problem document with `Retry-After`.
2. **Try again is a notice on the Spending page, not a button inside the toast.** Toasts in this app vanish after four seconds and have no buttons. The toast still says "Saved, but the photos couldn't be stored"; a notice above the buttons then holds **Try again** (the upload only) and **Discard** until the photos are stored.
3. **`IAuditedRecord` is split in two.** `ReceiptPhoto` has no `Version` and no `UpdateTime` (the spec's column list), so the owner and create-time half becomes `IOwnedRecord`, which `IAuditedRecord` extends. `StampAuditFields` loops over `IOwnedRecord`, so a photo's owner is stamped by exactly the code that stamps an expense's.
4. **The scan sheet does not contain the Scan receipt button.** `.spending` is a CSS container, which makes it the containing block for fixed-position descendants, so every dialog on the page is rendered outside it. The button (a label around an `InputFile`) is in the page; the sheet is a component outside `.spending` that the page hands the chosen files to (`ReceiptScanSheet.AddFilesAsync`). The sheet owns everything from there: shrinking, thumbnails, add, remove, read, cancel.
5. **A deleted photo's position is reused.** An upload takes the lowest free positions in 1–4. With no gaps that is "after any it already has"; after a delete it fills the gap, which keeps `Position` inside 1–4 without renumbering rows. The page never uploads onto an expense that already has photos, so the order on screen is unaffected. A check constraint holds `Position` to 1–4.
6. **The model's raw answer is a type in Contracts** (`RawReceiptReading`), so the function that turns it into a `ReceiptReading` is pure and unit tested there. Parsing the model's JSON text into it stays in the API.
7. **"Readable" is defined:** a reading is readable when it has a store, a total, or at least one item. A date or a category alone fills nothing worth checking.
8. **Small rules the spec leaves open:** an empty file is refused (400); item names are cut to 255 characters like the store; the note is cut to 500; a named line whose price could not be read is kept with amount 0, for search.
9. **With no key, a different reader is registered** (`UnconfiguredReceiptReader`) rather than `ClaudeReceiptReader` checking for the key on every call.
10. **The 60 seconds is one deadline over the whole call**, the SDK's own retries included, enforced with a `CancellationTokenSource` — not the SDK's per-attempt timeout, which with two retries would be three minutes.
11. **Two failure sentences are added** to the spec's two: "The model declined to read this receipt." and "Reading the receipt took too long."
12. **Two uploads racing for one expense is a 409** ("The expense changed while its photos were being stored — try again."), from the unique index on `(ExpenseId, Position)`.
13. **`ExpenseWriteResult` gains `CreatedId`**, and `ExpenseService.CreateAsync` reads the response body, because the upload needs the new expense's id.
14. **The filled form is checked in the browser in Task 9, not Task 8.** An implementer has no API key, so Task 8's browser check uses the "isn't set up" path (the form opens empty with the photos), and the filled form and its README screenshot are done by the controller with the owner's key during the live read.

## File map

**Contracts** (`BillsMinimalApi.Contracts/`)
- Create `ReceiptReading.cs` — `ReceiptReading`, `ReceiptReadingItem`, `ReceiptDuplicate`, `RawReceiptReading`, `RawReceiptItem`, and `ReceiptReadings` (the builder).

**API** (`BillsMinimalApi/`)
- Modify `Models/IAuditedRecord.cs` — split out `IOwnedRecord`.
- Create `Models/ReceiptPhoto.cs`.
- Modify `Data/AppDbContext.cs` — `ReceiptPhotos`, its mapping and filter, stamping by `IOwnedRecord`.
- Create migration `AddReceiptPhotos` (generated).
- Modify `Dtos/ExpenseDto.cs`, `Mappers/ExpenseMappers.cs`, `Endpoints/ExpenseEndpoints.cs` — `photoIds`.
- Create `Queries/ReceiptPhotoQueryable.cs` — photo ids without bytes.
- Create `Receipts/ImageUploadRules.cs` — the shared upload checks.
- Create `Endpoints/ReceiptPhotoEndpoints.cs` — store, serve, delete.
- Create `Receipts/IReceiptReader.cs` — `ReceiptImage`, `ReceiptReaderResult`, `IReceiptReader`, `UnconfiguredReceiptReader`.
- Create `Receipts/ReceiptSetup.cs` — DI registration.
- Create `RateLimiting/ReceiptReadLimiter.cs` — the limiter and its endpoint filter; modify `RateLimiting/RateLimitOptions.cs`.
- Create `Endpoints/ReceiptEndpoints.cs` — the read route; modify `Queries/ExpenseQueryable.cs` — possible duplicates.
- Create `Receipts/ReceiptOptions.cs`, `Receipts/ReceiptRequest.cs`, `Receipts/ClaudeReceiptReader.cs`.
- Modify `Program.cs`, `appsettings.json`, `BillsMinimalApi.csproj`; modify `docker-compose.yml` at the repo root.

**Blazor** (`bills-frontend/BillsFrontEndBlazor/`)
- Create `Models/ScannedPhoto.cs`; modify `Models/Expense.cs`, `Services/ExpenseService.cs`, `Program.cs`.
- Create `Shared/ReceiptScanSheet.razor(.css)`.
- Modify `Shared/ExpenseForm.razor(.css)`, `Shared/ExpenseGroup.razor(.css)`, `Pages/Spending.razor`, `Pages/Spending.razor.cs`, `Pages/Spending.razor.css`.

**Tests**
- Unit (`tests/BillsMinimalApi.UnitTests/`): `ReceiptReadingsTests.cs`, `ReceiptRequestTests.cs`.
- Integration (`tests/BillsMinimalApi.Tests/`): modify `PostgresApiFixture.cs`; create `FakeReceiptReader.cs`, `ExpensePhotoIdsTests.cs`, `ReceiptPhotoTests.cs`, `ReceiptReadTests.cs`, `ReceiptReadLimitTests.cs`.

**Docs:** `README.md`, `BillsMinimalApi/README.md`, `bills-frontend/BillsFrontEndBlazor/README.md`, `docs/screenshots/receipt-scan-phone.png`, `docs/screenshots/receipt-photos-phone.png`.

---

### Task 1: The reading, and the rules that make it safe to put in a form

**Files:**
- Create: `BillsMinimalApi.Contracts/ReceiptReading.cs`
- Test: `tests/BillsMinimalApi.UnitTests/ReceiptReadingsTests.cs`

**Interfaces:**
- Consumes: `SpendingCategory`, `SpendingCategories.TryParse(string? value, out SpendingCategory category)` (already in `BillsMinimalApi.Contracts/SpendingCategory.cs`).
- Produces, all in namespace `BillsMinimalApi.Contracts`:
  - `sealed class ReceiptReading { bool Readable; string? Merchant; DateTime? Date; decimal? Total; SpendingCategory Category; List<ReceiptReadingItem> Items; string? Note; List<ReceiptDuplicate> PossibleDuplicates }`
  - `sealed class ReceiptReadingItem { string Name; decimal Amount }`
  - `sealed class ReceiptDuplicate { long Id; string Merchant; DateTime Date; decimal Total }`
  - `sealed class RawReceiptReading { string? Merchant; string? Date; decimal? Total; string? Category; List<RawReceiptItem>? Items; string? Note }`
  - `sealed class RawReceiptItem { string? Name; decimal? Amount }`
  - `static class ReceiptReadings` with `const int MaxNameLength = 255`, `const int MaxItems = 200`, `const int MaxNoteLength = 500`, `const string CouldNotRead = "Couldn't read this receipt."`, `const string NotSetUp = "Receipt reading isn't set up on this server."`, `static ReceiptReading FromRaw(RawReceiptReading? raw)`, `static ReceiptReading Unreadable(string? note)`.

**Constraints that apply here:** Contracts stays dependency-free — no package, no serializer attribute. The date is midnight with `DateTimeKind.Utc`. `FromRaw` never fills `PossibleDuplicates`; the API route does.

- [ ] **Step 1: Write the failing tests**

`tests/BillsMinimalApi.UnitTests/ReceiptReadingsTests.cs`:

```csharp
using System.Globalization;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The step between what the model said and what the form is filled with. The
/// model is asked for clean values and usually gives them; these are the rules
/// that hold when it does not, so a bad reading can never fail a save.
/// </summary>
public sealed class ReceiptReadingsTests
{
    private static RawReceiptReading Raw(
        string? merchant = "Corner Grocery",
        string? date = "2026-12-03",
        decimal? total = 47.49m,
        string? category = "Groceries",
        List<RawReceiptItem>? items = null,
        string? note = null) => new()
    {
        Merchant = merchant,
        Date = date,
        Total = total,
        Category = category,
        Items = items,
        Note = note,
    };

    private static RawReceiptItem Item(string? name, decimal? amount) => new() { Name = name, Amount = amount };

    [Fact]
    public void A_clean_reading_comes_through_as_it_was_read()
    {
        var reading = ReceiptReadings.FromRaw(Raw(
            items: new() { Item("Bananas", 1.20m), Item("Coupon", -1.00m) },
            note: "Two item prices were unreadable."));

        Assert.True(reading.Readable);
        Assert.Equal("Corner Grocery", reading.Merchant);
        Assert.Equal(new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc), reading.Date);
        Assert.Equal(DateTimeKind.Utc, reading.Date!.Value.Kind);
        Assert.Equal(47.49m, reading.Total);
        Assert.Equal(SpendingCategory.Groceries, reading.Category);
        Assert.Equal(new[] { "Bananas", "Coupon" }, reading.Items.Select(i => i.Name));
        Assert.Equal(-1.00m, reading.Items[1].Amount);
        Assert.Equal("Two item prices were unreadable.", reading.Note);
        Assert.Empty(reading.PossibleDuplicates);
    }

    [Fact]
    public void The_merchant_is_trimmed_and_cut_to_what_an_expense_allows()
    {
        var reading = ReceiptReadings.FromRaw(Raw(merchant: "  " + new string('a', 300) + "  "));

        Assert.Equal(ReceiptReadings.MaxNameLength, reading.Merchant!.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_merchant_is_no_merchant(string? merchant)
    {
        Assert.Null(ReceiptReadings.FromRaw(Raw(merchant: merchant)).Merchant);
    }

    [Theory]
    [InlineData("47.494", "47.49")]
    [InlineData("47.495", "47.50")]
    [InlineData("0.01", "0.01")]
    public void The_total_is_rounded_to_cents(string read, string expected)
    {
        var reading = ReceiptReadings.FromRaw(Raw(total: decimal.Parse(read, CultureInfo.InvariantCulture)));

        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), reading.Total);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.004")]
    [InlineData("-12.50")]
    public void A_total_below_one_cent_is_no_total(string read)
    {
        // The expense form refuses anything under 0.01, so a zero here would
        // only be a field the user has to clear before typing the real one.
        var reading = ReceiptReadings.FromRaw(Raw(total: decimal.Parse(read, CultureInfo.InvariantCulture)));

        Assert.Null(reading.Total);
    }

    [Fact]
    public void A_missing_total_stays_missing()
    {
        Assert.Null(ReceiptReadings.FromRaw(Raw(total: null)).Total);
    }

    [Theory]
    [InlineData("groceries", SpendingCategory.Groceries)]
    [InlineData("GasTransport", SpendingCategory.GasTransport)]
    [InlineData(" Dining ", SpendingCategory.Dining)]
    [InlineData("Gas & Transport", SpendingCategory.Other)]
    [InlineData("Pets", SpendingCategory.Other)]
    [InlineData("3", SpendingCategory.Other)]
    [InlineData("", SpendingCategory.Other)]
    [InlineData(null, SpendingCategory.Other)]
    public void The_category_is_read_by_member_name_and_anything_else_is_Other(
        string? read, SpendingCategory expected)
    {
        Assert.Equal(expected, ReceiptReadings.FromRaw(Raw(category: read)).Category);
    }

    [Theory]
    [InlineData("12/03/2026")]
    [InlineData("2026-13-40")]
    [InlineData("yesterday")]
    [InlineData("")]
    [InlineData(null)]
    public void A_date_that_is_not_year_month_day_is_no_date(string? read)
    {
        Assert.Null(ReceiptReadings.FromRaw(Raw(date: read)).Date);
    }

    [Fact]
    public void Lines_with_no_name_are_dropped_and_the_rest_keep_their_order()
    {
        var reading = ReceiptReadings.FromRaw(Raw(items: new()
        {
            Item("Milk", 4.50m),
            Item(null, 2.00m),
            Item("   ", 3.00m),
            Item("  Bread  ", 3.255m),
        }));

        Assert.Equal(new[] { "Milk", "Bread" }, reading.Items.Select(i => i.Name));
        Assert.Equal(3.26m, reading.Items[1].Amount);
    }

    [Fact]
    public void A_named_line_with_no_price_is_kept_at_zero()
    {
        // The name is worth keeping for search; the user can type the price.
        var reading = ReceiptReadings.FromRaw(Raw(items: new() { Item("Smudged line", null) }));

        Assert.Equal(0m, Assert.Single(reading.Items).Amount);
    }

    [Fact]
    public void An_item_name_is_cut_to_what_an_expense_allows()
    {
        var reading = ReceiptReadings.FromRaw(Raw(items: new() { Item(new string('b', 400), 1m) }));

        Assert.Equal(ReceiptReadings.MaxNameLength, Assert.Single(reading.Items).Name.Length);
    }

    [Fact]
    public void At_most_200_items_are_kept_counted_after_the_unnamed_ones_are_dropped()
    {
        var items = new List<RawReceiptItem> { Item(null, 1m) };
        items.AddRange(Enumerable.Range(1, 250).Select(n => Item($"Item {n}", 1m)));

        var reading = ReceiptReadings.FromRaw(Raw(items: items));

        Assert.Equal(ReceiptReadings.MaxItems, reading.Items.Count);
        Assert.Equal("Item 1", reading.Items[0].Name);
        Assert.Equal("Item 200", reading.Items[^1].Name);
    }

    [Fact]
    public void The_note_is_trimmed_and_a_blank_one_is_no_note()
    {
        Assert.Equal("Faded.", ReceiptReadings.FromRaw(Raw(note: "  Faded.  ")).Note);
        Assert.Null(ReceiptReadings.FromRaw(Raw(note: "   ")).Note);
    }

    [Fact]
    public void A_reading_with_no_store_no_total_and_no_items_is_not_readable()
    {
        var reading = ReceiptReadings.FromRaw(Raw(merchant: null, total: null, note: "This is a photo of a cat."));

        Assert.False(reading.Readable);
        Assert.Equal("This is a photo of a cat.", reading.Note);
    }

    [Fact]
    public void An_unreadable_reading_with_no_note_says_so_itself()
    {
        var reading = ReceiptReadings.FromRaw(Raw(merchant: null, total: null));

        Assert.False(reading.Readable);
        Assert.Equal(ReceiptReadings.CouldNotRead, reading.Note);
    }

    [Theory]
    [InlineData("Corner Grocery", null, false)]
    [InlineData(null, "47.49", false)]
    [InlineData(null, null, true)]
    public void Any_one_of_store_total_or_items_makes_it_readable(string? merchant, string? total, bool withItem)
    {
        var reading = ReceiptReadings.FromRaw(Raw(
            merchant: merchant,
            total: total is null ? null : decimal.Parse(total, CultureInfo.InvariantCulture),
            items: withItem ? new() { Item("Milk", 4.50m) } : null));

        Assert.True(reading.Readable);
    }

    [Fact]
    public void No_reading_at_all_is_unreadable()
    {
        var reading = ReceiptReadings.FromRaw(null);

        Assert.False(reading.Readable);
        Assert.Equal(ReceiptReadings.CouldNotRead, reading.Note);
        Assert.Equal(SpendingCategory.Other, reading.Category);
    }

    [Fact]
    public void Unreadable_carries_the_reason_given()
    {
        var reading = ReceiptReadings.Unreadable(ReceiptReadings.NotSetUp);

        Assert.False(reading.Readable);
        Assert.Equal("Receipt reading isn't set up on this server.", reading.Note);
        Assert.Null(reading.Merchant);
        Assert.Null(reading.Date);
        Assert.Null(reading.Total);
        Assert.Empty(reading.Items);
    }

    [Fact]
    public void Unreadable_with_no_reason_says_it_could_not_be_read()
    {
        Assert.Equal("Couldn't read this receipt.", ReceiptReadings.Unreadable(null).Note);
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: the build fails with `error CS0246: The type or namespace name 'RawReceiptReading' could not be found` (and the same for `RawReceiptItem`, and `CS0103` for `ReceiptReadings`). No test runs.

- [ ] **Step 3: Write the types and the builder**

`BillsMinimalApi.Contracts/ReceiptReading.cs`:

```csharp
using System.Globalization;

namespace BillsMinimalApi.Contracts;

/// <summary>
/// What reading a receipt produced, as <c>POST /restapi/receipts/read</c>
/// returns it and as the Spending page fills its form from it. Nothing here is
/// stored: it becomes an ordinary expense only when the form is saved.
/// </summary>
public sealed class ReceiptReading
{
    /// <summary>False when the model could not be used, or read nothing
    /// useful. <see cref="Note"/> then says why.</summary>
    public bool Readable { get; set; }

    public string? Merchant { get; set; }

    /// <summary>Midnight UTC.</summary>
    public DateTime? Date { get; set; }

    public decimal? Total { get; set; }

    public SpendingCategory Category { get; set; }

    public List<ReceiptReadingItem> Items { get; set; } = new();

    /// <summary>The model's short note, or the reason reading failed.</summary>
    public string? Note { get; set; }

    /// <summary>Expenses the user already has that look like this receipt.
    /// Filled by the API route, never by <see cref="ReceiptReadings"/>.</summary>
    public List<ReceiptDuplicate> PossibleDuplicates { get; set; } = new();
}

public sealed class ReceiptReadingItem
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Negative for a discount or a coupon line.</summary>
    public decimal Amount { get; set; }
}

public sealed class ReceiptDuplicate
{
    public long Id { get; set; }

    public string Merchant { get; set; } = string.Empty;

    public DateTime Date { get; set; }

    public decimal Total { get; set; }
}

/// <summary>
/// The model's answer exactly as it gave it: every value optional, the date
/// and the category still text. <see cref="ReceiptReadings.FromRaw"/> turns it
/// into a <see cref="ReceiptReading"/>.
/// </summary>
public sealed class RawReceiptReading
{
    public string? Merchant { get; set; }

    /// <summary><c>YYYY-MM-DD</c>.</summary>
    public string? Date { get; set; }

    public decimal? Total { get; set; }

    /// <summary>A <see cref="SpendingCategory"/> member name.</summary>
    public string? Category { get; set; }

    public List<RawReceiptItem>? Items { get; set; }

    public string? Note { get; set; }
}

public sealed class RawReceiptItem
{
    public string? Name { get; set; }

    public decimal? Amount { get; set; }
}

/// <summary>
/// Turns what the model said into what the app will accept. Pure, so every
/// rule in it is unit tested without a model or a database.
/// </summary>
public static class ReceiptReadings
{
    /// <summary>The longest store or item name an expense allows.</summary>
    public const int MaxNameLength = 255;

    /// <summary>As many items as an expense allows.</summary>
    public const int MaxItems = 200;

    public const int MaxNoteLength = 500;

    public const string CouldNotRead = "Couldn't read this receipt.";

    public const string NotSetUp = "Receipt reading isn't set up on this server.";

    public static ReceiptReading Unreadable(string? note) => new()
    {
        Readable = false,
        Note = Clean(note, MaxNoteLength) ?? CouldNotRead,
    };

    public static ReceiptReading FromRaw(RawReceiptReading? raw)
    {
        if (raw is null)
        {
            return Unreadable(null);
        }

        var reading = new ReceiptReading
        {
            Merchant = Clean(raw.Merchant, MaxNameLength),
            Date = ParseDate(raw.Date),
            Total = Cents(raw.Total) is { } total && total >= 0.01m ? total : null,
            Category = SpendingCategories.TryParse(raw.Category, out var category)
                ? category
                : SpendingCategory.Other,
            Items = (raw.Items ?? new List<RawReceiptItem>())
                .Where(item => item is not null && Clean(item.Name, MaxNameLength) is not null)
                .Take(MaxItems)
                .Select(item => new ReceiptReadingItem
                {
                    Name = Clean(item.Name, MaxNameLength)!,
                    Amount = Cents(item.Amount) ?? 0m,
                })
                .ToList(),
            Note = Clean(raw.Note, MaxNoteLength),
        };

        // A date or a category alone fills nothing worth checking.
        reading.Readable = reading.Merchant is not null || reading.Total is not null || reading.Items.Count > 0;

        if (!reading.Readable)
        {
            reading.Note ??= CouldNotRead;
        }

        return reading;
    }

    private static string? Clean(string? value, int maxLength)
    {
        var trimmed = value?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength].TrimEnd();
    }

    private static decimal? Cents(decimal? value) =>
        value is { } amount ? Math.Round(amount, 2, MidpointRounding.AwayFromZero) : null;

    private static DateTime? ParseDate(string? value) =>
        DateTime.TryParseExact(
            value?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? DateTime.SpecifyKind(date, DateTimeKind.Utc)
            : null;
}
```

- [ ] **Step 4: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~ReceiptReadingsTests"`
Expected: `Passed!  - Failed: 0, Passed: 38`.

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: `Passed!  - Failed: 0, Passed: 356` (318 before, 38 new).

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi.Contracts/ReceiptReading.cs tests/BillsMinimalApi.UnitTests/ReceiptReadingsTests.cs
git commit -m "Turn what a model reads off a receipt into values the expense form will accept" -- BillsMinimalApi.Contracts/ReceiptReading.cs tests/BillsMinimalApi.UnitTests/ReceiptReadingsTests.cs
```

---

### Task 2: A table for the photos, and `photoIds` on every expense read

**Files:**
- Modify: `BillsMinimalApi/Models/IAuditedRecord.cs`
- Create: `BillsMinimalApi/Models/ReceiptPhoto.cs`
- Modify: `BillsMinimalApi/Data/AppDbContext.cs`
- Create: migration `AddReceiptPhotos` under `BillsMinimalApi/Migrations/` (generated; also rewrites `AppDbContextModelSnapshot.cs`)
- Create: `BillsMinimalApi/Queries/ReceiptPhotoQueryable.cs`
- Modify: `BillsMinimalApi/Dtos/ExpenseDto.cs`
- Modify: `BillsMinimalApi/Mappers/ExpenseMappers.cs`
- Modify: `BillsMinimalApi/Endpoints/ExpenseEndpoints.cs`
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`
- Test: `tests/BillsMinimalApi.Tests/ExpensePhotoIdsTests.cs`

**Interfaces:**
- Consumes: `Expense`, `IAuditedRecord`, `AppDbContext`, `ExpenseDto`, `ExpenseMapper`, `ExpenseEndpoints` as they are on `main`; fixture helpers `CreateExpenseAsync(...)`, `GetExpensesAsync(string? query)`, `QueryScalarAsync<T>(string sql)`.
- Produces:
  - `interface IOwnedRecord { string OwnerId; DateTime CreateTime }`; `interface IAuditedRecord : IOwnedRecord { int Version; DateTime? UpdateTime }`.
  - `class ReceiptPhoto : IOwnedRecord { long Id; long ExpenseId; string OwnerId; int Position; string ContentType; byte[] Bytes; DateTime CreateTime }` in `BillsMinimalApi.Models`.
  - `AppDbContext.ReceiptPhotos` (`DbSet<ReceiptPhoto>`), with the owner query filter, a unique index on `(ExpenseId, Position)`, cascade delete from `Expenses`, and check constraint `CK_ReceiptPhotos_Position`.
  - `ReceiptPhotoQueryable.PhotoIdsByExpenseAsync(this AppDbContext db, IReadOnlyCollection<long> expenseIds, CancellationToken cancellationToken = default) → Task<ILookup<long, long>>` and `ReceiptPhotoQueryable.PhotoIdsOfAsync(this AppDbContext db, long expenseId, CancellationToken cancellationToken = default) → Task<long[]>`, both in `BillsMinimalApi.Queries`.
  - `ExpenseDto.PhotoIds` (`long[]`, JSON `photoIds`); `ExpenseMapper.ToDto(Expense entity, IEnumerable<long>? photoIds = null)`.
  - Fixture: `SavePhotosAsync(long expenseId, string? ownerId = null, params byte[][] images) → Task<long[]>`; `ResetAsync` also truncates `ReceiptPhotos`.

**Constraints that apply here:** ownership is the EF global query filter, so another user's row is a 404, never a 403. `ReceiptPhoto` is a separate entity with no navigation from `Expense`, so reading expenses never loads image bytes — every query added here selects ids only. The migration adds one table and touches no existing rows. The demo seeder adds no photos (nothing to change there).

- [ ] **Step 1: Extend the fixture and write the failing tests**

In the fixture, `ResetAsync` learns about the new table and a helper stores photos straight through the `DbContext`:

`tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`:

```diff
--- a/tests/BillsMinimalApi.Tests/PostgresApiFixture.cs
+++ b/tests/BillsMinimalApi.Tests/PostgresApiFixture.cs
@@ -150,21 +150,22 @@ public sealed class PostgresApiFixture : IAsyncLifetime
     /// own data.
     /// <para>
     /// The bills and the ledger — the two registered accounts have to outlive
     /// this, or the tokens handed out in <see cref="InitializeAsync"/> would name
-    /// users that no longer exist. All three tables are named explicitly; see the
+    /// users that no longer exist. Every table is named explicitly; see the
     /// comment in the body for why CASCADE is not relied on.
     /// </para>
     /// </summary>
     public async Task ResetAsync()
     {
         await using var scope = _factory!.Services.CreateAsyncScope();
         var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
-        // All three named rather than left to CASCADE: Expenses points at Bills,
-        // so CASCADE would empty it anyway, but a reset that only works because
-        // of a foreign key is one refactor away from leaving rows behind.
+        // All four named rather than left to CASCADE: Expenses points at Bills
+        // and ReceiptPhotos at Expenses, so CASCADE would empty them anyway, but
+        // a reset that only works because of a foreign key is one refactor away
+        // from leaving rows behind.
         await db.Database.ExecuteSqlRawAsync(
-            "TRUNCATE \"Bills\", \"Expenses\", \"ExpenseItems\" RESTART IDENTITY CASCADE");
+            "TRUNCATE \"Bills\", \"Expenses\", \"ExpenseItems\", \"ReceiptPhotos\" RESTART IDENTITY CASCADE");
     }
 
     /// <summary>
     /// Reads a bill straight out of the database, bypassing the API — the audit
@@ -245,8 +246,36 @@ public sealed class PostgresApiFixture : IAsyncLifetime
         db.Expenses.AddRange(expenses);
         await db.SaveChangesAsync();
     }
 
+    /// <summary>
+    /// Stores receipt photos straight through the DbContext and returns their
+    /// ids in the order given — for arranging photos without the upload route.
+    /// Positions run from 1 in the order given; the owner is the primary test
+    /// user unless told otherwise.
+    /// </summary>
+    public async Task<long[]> SavePhotosAsync(long expenseId, string? ownerId = null, params byte[][] images)
+    {
+        await using var scope = _factory!.Services.CreateAsyncScope();
+        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
+
+        var photos = images
+            .Select((bytes, index) => new ReceiptPhoto
+            {
+                ExpenseId = expenseId,
+                OwnerId = ownerId ?? OwnerId,
+                Position = index + 1,
+                ContentType = "image/jpeg",
+                Bytes = bytes,
+            })
+            .ToList();
+
+        db.ReceiptPhotos.AddRange(photos);
+        await db.SaveChangesAsync();
+
+        return photos.Select(p => p.Id).ToArray();
+    }
+
     /// <summary>A purchase owned by the primary test user unless told
     /// otherwise, ready for <see cref="SaveExpensesAsync"/>.</summary>
     public Expense Purchase(
         string merchant,
```

`tests/BillsMinimalApi.Tests/ExpensePhotoIdsTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// <c>photoIds</c> on an expense: there on every read, in receipt order, never
/// taken from a client — and the photos themselves gone when the expense goes.
/// The photos are arranged straight in the database here; the routes that
/// store and serve them have tests of their own.
/// </summary>
public class ExpensePhotoIdsTests : ApiTestBase
{
    public ExpensePhotoIdsTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private static readonly byte[] First = { 1, 2, 3 };

    private static readonly byte[] Second = { 4, 5, 6 };

    private Task<int> PhotoRowsAsync() =>
        Fixture.QueryScalarAsync<int>("SELECT COUNT(*)::int AS \"Value\" FROM \"ReceiptPhotos\"");

    [Fact]
    public async Task An_expense_with_no_photos_reads_with_an_empty_list()
    {
        var created = await Fixture.CreateExpenseAsync();

        var single = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{created.Id}");
        var listed = Assert.Single((await Fixture.GetExpensesAsync("month=2026-11")).Items);

        Assert.Empty(created.PhotoIds);
        Assert.Empty(single!.PhotoIds);
        Assert.Empty(listed.PhotoIds);
    }

    [Fact]
    public async Task A_single_read_lists_the_photos_in_receipt_order()
    {
        var created = await Fixture.CreateExpenseAsync();
        var ids = await Fixture.SavePhotosAsync(created.Id, null, First, Second);

        var read = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{created.Id}");

        Assert.Equal(ids, read!.PhotoIds);
    }

    [Fact]
    public async Task The_month_list_gives_each_expense_its_own_photos()
    {
        var with = await Fixture.CreateExpenseAsync("With Photos");
        var without = await Fixture.CreateExpenseAsync("Without Photos");
        var ids = await Fixture.SavePhotosAsync(with.Id, null, First, Second);

        var list = await Fixture.GetExpensesAsync("month=2026-11");

        Assert.Equal(ids, list.Items.Single(e => e.Id == with.Id).PhotoIds);
        Assert.Empty(list.Items.Single(e => e.Id == without.Id).PhotoIds);
    }

    [Fact]
    public async Task Search_results_carry_photo_ids_too()
    {
        var created = await Fixture.CreateExpenseAsync("Hardware Barn");
        var ids = await Fixture.SavePhotosAsync(created.Id, null, First);

        var found = Assert.Single((await Fixture.GetExpensesAsync("search=hardware")).Items);

        Assert.Equal(ids, found.PhotoIds);
    }

    [Fact]
    public async Task Post_ignores_photo_ids_from_the_client()
    {
        var other = await Fixture.CreateExpenseAsync("Has A Photo");
        var ids = await Fixture.SavePhotosAsync(other.Id, null, First);

        var response = await Client.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Borrower",
            Date = new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc),
            Total = 5m,
            PhotoIds = ids,
        });

        response.EnsureSuccessStatusCode();
        var created = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;

        Assert.Empty(created.PhotoIds);
        Assert.Equal(1, await PhotoRowsAsync());
        Assert.Equal(other.Id, await Fixture.QueryScalarAsync<long>(
            "SELECT \"ExpenseId\" AS \"Value\" FROM \"ReceiptPhotos\""));
    }

    [Fact]
    public async Task Put_ignores_photo_ids_from_the_client_and_answers_with_the_real_ones()
    {
        var created = await Fixture.CreateExpenseAsync();
        var ids = await Fixture.SavePhotosAsync(created.Id, null, First, Second);

        created.Merchant = "Renamed";
        created.PhotoIds = Array.Empty<long>();
        var response = await Client.PutAsJsonAsync($"{Routes.Expenses}/{created.Id}", created);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;

        Assert.Equal("Renamed", updated.Merchant);
        Assert.Equal(ids, updated.PhotoIds);
        Assert.Equal(2, await PhotoRowsAsync());
    }

    [Fact]
    public async Task Deleting_an_expense_deletes_its_photos()
    {
        var doomed = await Fixture.CreateExpenseAsync("Doomed");
        var kept = await Fixture.CreateExpenseAsync("Kept");
        await Fixture.SavePhotosAsync(doomed.Id, null, First, Second);
        var keptIds = await Fixture.SavePhotosAsync(kept.Id, null, First);

        var response = await Client.DeleteAsync($"{Routes.Expenses}/{doomed.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, await PhotoRowsAsync());
        Assert.Equal(keptIds[0], await Fixture.QueryScalarAsync<long>(
            "SELECT \"Id\" AS \"Value\" FROM \"ReceiptPhotos\""));
    }

    [Fact]
    public async Task Another_users_photos_never_show_on_my_expenses()
    {
        // Cannot happen through the API — a photo is stamped with its
        // uploader — so it is arranged directly: the ownership filter on
        // ReceiptPhotos, not the one on Expenses, is what is being asked.
        var mine = await Fixture.CreateExpenseAsync();
        await Fixture.SavePhotosAsync(mine.Id, Fixture.OtherOwnerId, First);

        var read = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{mine.Id}");

        Assert.Empty(read!.PhotoIds);
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ExpensePhotoIdsTests"`
Expected: the build fails with `error CS0246: The type or namespace name 'ReceiptPhoto' could not be found` and `error CS1061: 'AppDbContext' does not contain a definition for 'ReceiptPhotos'` and `'ExpenseDto' does not contain a definition for 'PhotoIds'`.

- [ ] **Step 3: Split the audit interface and add the entity**

Replace the whole of `BillsMinimalApi/Models/IAuditedRecord.cs` (both interfaces stay in this one file; `Bill` and `Expense` keep implementing `IAuditedRecord` and need no change):

`BillsMinimalApi/Models/IAuditedRecord.cs`:

```csharp
namespace BillsMinimalApi.Models;

/// <summary>
/// The two server-owned columns every user-owned row carries: whose it is and
/// when it was made. <c>AppDbContext.StampAuditFields</c> stamps both, and the
/// owner is what each entity's query filter compares.
/// </summary>
public interface IOwnedRecord
{
    string OwnerId { get; set; }

    DateTime CreateTime { get; set; }
}

/// <summary>
/// An owned row that can also be edited, so it carries a version for
/// optimistic concurrency and the time of its last change. One pair of
/// interfaces so that <c>AppDbContext.StampAuditFields</c> stamps bills,
/// expenses and receipt photos with one loop — two copies of the ownership rule
/// is one more place for them to drift apart.
/// </summary>
public interface IAuditedRecord : IOwnedRecord
{
    int Version { get; set; }

    DateTime? UpdateTime { get; set; }
}
```

`BillsMinimalApi/Models/ReceiptPhoto.cs`:

```csharp
namespace BillsMinimalApi.Models;

/// <summary>
/// One photo of the receipt behind an expense. An entity of its own rather
/// than something <see cref="Expense"/> owns, so that reading expenses never
/// loads image bytes: nothing reaches <see cref="Bytes"/> except the one route
/// that serves a photo.
/// </summary>
public class ReceiptPhoto : IOwnedRecord
{
    public long Id { get; set; }

    /// <summary>The expense this is a photo of. Deleting the expense deletes
    /// its photos, at the database.</summary>
    public long ExpenseId { get; set; }

    /// <summary>Stamped from the token and filtered on, exactly as
    /// <see cref="Expense.OwnerId"/> is.</summary>
    public string OwnerId { get; set; } = string.Empty;

    /// <summary>1 to 4: the order the photos were taken in, top of the receipt
    /// first. Unique within the expense.</summary>
    public int Position { get; set; }

    /// <summary><c>image/jpeg</c>, <c>image/png</c> or <c>image/webp</c>.</summary>
    public string ContentType { get; set; } = string.Empty;

    public byte[] Bytes { get; set; } = Array.Empty<byte>();

    public DateTime CreateTime { get; set; }
}
```

- [ ] **Step 4: Map it, filter it and stamp it**

`BillsMinimalApi/Data/AppDbContext.cs`:

```diff
--- a/BillsMinimalApi/Data/AppDbContext.cs
+++ b/BillsMinimalApi/Data/AppDbContext.cs
@@ -20,8 +20,10 @@ public class AppDbContext : IdentityDbContext<AppUser>
     public DbSet<Bill> Bills => Set<Bill>();
 
     public DbSet<Expense> Expenses => Set<Expense>();
 
+    public DbSet<ReceiptPhoto> ReceiptPhotos => Set<ReceiptPhoto>();
+
     // Last line of defence for the Npgsql "timestamp with time zone" rule — see
     // UtcDateTime for what the rule is and why Unspecified is re-stamped rather
     // than converted. The mappers normalise on the way in, so by the time an
     // entity reaches here it is usually already UTC; this catches anything that
@@ -180,8 +182,52 @@ public class AppDbContext : IdentityDbContext<AppUser>
 
             item.Property(i => i.Amount)
                 .HasColumnType("decimal(18,2)");
         });
+
+        var photo = modelBuilder.Entity<ReceiptPhoto>();
+
+        photo.Property(p => p.OwnerId)
+            .IsRequired()
+            .HasMaxLength(450);
+
+        photo.Property(p => p.ContentType)
+            .IsRequired()
+            .HasMaxLength(32);
+
+        // byte[] maps to bytea.
+        photo.Property(p => p.Bytes)
+            .IsRequired();
+
+        photo.Property(p => p.CreateTime)
+            .IsRequired()
+            .HasConversion(UtcConverter);
+
+        // The constraint and the cascade, with no navigation — as for Expense.
+        photo.HasOne<AppUser>()
+            .WithMany()
+            .HasForeignKey(p => p.OwnerId)
+            .OnDelete(DeleteBehavior.Cascade);
+
+        // No navigation here either, and that is the point of the separate
+        // entity: there is no Expense.Photos for an Include to drag image
+        // bytes through. Deleting an expense deletes its photos at the
+        // database, so it holds however the expense is deleted — including
+        // through its bill.
+        photo.HasOne<Expense>()
+            .WithMany()
+            .HasForeignKey(p => p.ExpenseId)
+            .OnDelete(DeleteBehavior.Cascade);
+
+        // Also the index every "this expense's photos" lookup uses.
+        photo.HasIndex(p => new { p.ExpenseId, p.Position })
+            .IsUnique();
+
+        photo.ToTable(table => table.HasCheckConstraint(
+            "CK_ReceiptPhotos_Position", "\"Position\" BETWEEN 1 AND 4"));
+
+        // The same fail-closed ownership rule as Bills — see the comment there.
+        photo.HasQueryFilter(p => p.OwnerId == _currentUser.Id);
     }
 
     // Every endpoint calls SaveChangesAsync, so overriding only the synchronous
     // SaveChanges() meant the audit fields were never stamped in practice. These
@@ -204,18 +250,26 @@ public class AppDbContext : IdentityDbContext<AppUser>
     private void StampAuditFields()
     {
         var now = DateTime.UtcNow;
 
-        // IAuditedRecord rather than Bill: expenses carry the same server-owned
-        // columns and need exactly the same rules, and one loop is one rule.
-        foreach (var entry in ChangeTracker.Entries<IAuditedRecord>())
+        // IOwnedRecord rather than Bill: expenses and receipt photos carry the
+        // same server-owned columns and need exactly the same rules, and one
+        // loop is one rule. The rows that can be edited are IAuditedRecord as
+        // well, and get a version and an update time on top.
+        foreach (var entry in ChangeTracker.Entries<IOwnedRecord>())
         {
+            var audited = entry.Entity as IAuditedRecord;
+
             if (entry.State == EntityState.Added)
             {
                 entry.Entity.CreateTime = now;
+
                 // Version is server-owned: a new row always starts at 1,
                 // whatever the client sent.
-                entry.Entity.Version = 1;
+                if (audited is not null)
+                {
+                    audited.Version = 1;
+                }
 
                 // Ownership comes from the token, not the request body. The
                 // seeder runs with no current user and assigns OwnerId itself,
                 // which is why this assigns rather than overwrites
@@ -235,14 +289,17 @@ public class AppDbContext : IdentityDbContext<AppUser>
                 }
             }
             else if (entry.State == EntityState.Modified)
             {
-                entry.Entity.UpdateTime = now;
+                if (audited is not null)
+                {
+                    audited.UpdateTime = now;
+                }
 
                 // Ownership is immutable. Named by string because the entry is
                 // typed as the interface, and EF resolves the property on the
                 // real entity type either way.
-                entry.Property(nameof(IAuditedRecord.OwnerId)).IsModified = false;
+                entry.Property(nameof(IOwnedRecord.OwnerId)).IsModified = false;
             }
         }
     }
 }
```

- [ ] **Step 5: Generate the migration**

Run: `dotnet ef migrations add AddReceiptPhotos --project BillsMinimalApi`
Expected: `Done. To undo this action, use 'ef migrations remove'`. It needs no database. Three files change under `BillsMinimalApi/Migrations/`: `<timestamp>_AddReceiptPhotos.cs`, `<timestamp>_AddReceiptPhotos.Designer.cs` and `AppDbContextModelSnapshot.cs`.

Open `<timestamp>_AddReceiptPhotos.cs` and check that `Up` and `Down` are exactly this — one new table, two indexes, nothing that alters or drops anything that exists. If the generated file contains anything else (an `AlterColumn`, a change to `Bills` or `Expenses`), the model was changed somewhere Step 4 did not say to: run `dotnet ef migrations remove --project BillsMinimalApi`, fix the model, and generate again. Do not edit the migration by hand.

```csharp
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReceiptPhotos",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ExpenseId = table.Column<long>(type: "bigint", nullable: false),
                    OwnerId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    ContentType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Bytes = table.Column<byte[]>(type: "bytea", nullable: false),
                    CreateTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReceiptPhotos", x => x.Id);
                    table.CheckConstraint("CK_ReceiptPhotos_Position", "\"Position\" BETWEEN 1 AND 4");
                    table.ForeignKey(
                        name: "FK_ReceiptPhotos_AspNetUsers_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ReceiptPhotos_Expenses_ExpenseId",
                        column: x => x.ExpenseId,
                        principalTable: "Expenses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReceiptPhotos_ExpenseId_Position",
                table: "ReceiptPhotos",
                columns: new[] { "ExpenseId", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReceiptPhotos_OwnerId",
                table: "ReceiptPhotos",
                column: "OwnerId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReceiptPhotos");
        }
```

- [ ] **Step 6: Put `photoIds` on the DTO and fill it on every read**

`BillsMinimalApi/Dtos/ExpenseDto.cs`:

```diff
--- a/BillsMinimalApi/Dtos/ExpenseDto.cs
+++ b/BillsMinimalApi/Dtos/ExpenseDto.cs
@@ -30,8 +30,14 @@ public class ExpenseDto
 
     [MaxLength(200, ErrorMessage = "An expense can have at most 200 items.")]
     public List<ExpenseItemDto> Items { get; set; } = new();
 
+    /// <summary>The expense's receipt photos, in receipt order — each one is
+    /// served by <c>GET /restapi/receipt-photos/{id}</c>. Read-only: filled on
+    /// every read and ignored on the way in, because photos are added and
+    /// removed through their own routes.</summary>
+    public long[] PhotoIds { get; set; } = Array.Empty<long>();
+
     public int Version { get; set; }
 }
 
 public class ExpenseItemDto
```

`BillsMinimalApi/Mappers/ExpenseMappers.cs`:

```diff
--- a/BillsMinimalApi/Mappers/ExpenseMappers.cs
+++ b/BillsMinimalApi/Mappers/ExpenseMappers.cs
@@ -5,9 +5,12 @@ using BillsMinimalApi.Models;
 namespace BillsMinimalApi.Mappers;
 
 public static class ExpenseMapper
 {
-    public static ExpenseDto ToDto(Expense entity) => new()
+    /// <param name="photoIds">The expense's photo ids in receipt order, from
+    /// <c>ReceiptPhotoQueryable</c>. Left out for an expense that was only just
+    /// created, which cannot have any yet.</param>
+    public static ExpenseDto ToDto(Expense entity, IEnumerable<long>? photoIds = null) => new()
     {
         Id = entity.Id,
         Merchant = entity.Merchant,
         Date = entity.Date,
@@ -19,13 +22,14 @@ public static class ExpenseMapper
         Items = entity.Items
             .OrderBy(i => i.Position)
             .Select(i => new ExpenseItemDto { Name = i.Name, Amount = i.Amount })
             .ToList(),
+        PhotoIds = photoIds?.ToArray() ?? Array.Empty<long>(),
     };
 
     /// <summary>
-    /// A new entity from a DTO. Id, Version, OwnerId and BillId are all
-    /// server-owned and none of them is copied — see BillMapper.ToNewEntity for
+    /// A new entity from a DTO. Id, Version, OwnerId, BillId and PhotoIds are
+    /// all server-owned and none of them is copied — see BillMapper.ToNewEntity for
     /// what a client-supplied Id does to a Postgres identity column.
     /// </summary>
     public static Expense ToNewEntity(ExpenseDto dto)
     {
```

`BillsMinimalApi/Queries/ReceiptPhotoQueryable.cs`:

```csharp
using BillsMinimalApi.Data;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Queries;

/// <summary>
/// Which photos each expense has, as ids only. A projection on purpose: the
/// image bytes stay in the database, so filling <c>photoIds</c> on a month of
/// expenses costs one small query and not a megabyte per receipt.
/// </summary>
public static class ReceiptPhotoQueryable
{
    /// <summary>Photo ids keyed by expense id, each expense's in receipt
    /// order. An expense with no photos is simply not a key — and indexing an
    /// <see cref="ILookup{TKey,TElement}"/> by a missing key gives an empty
    /// sequence, not an exception.</summary>
    public static async Task<ILookup<long, long>> PhotoIdsByExpenseAsync(
        this AppDbContext db,
        IReadOnlyCollection<long> expenseIds,
        CancellationToken cancellationToken = default)
    {
        if (expenseIds.Count == 0)
        {
            return Enumerable.Empty<long>().ToLookup(id => id);
        }

        var rows = await db.ReceiptPhotos
            .AsNoTracking()
            .Where(p => expenseIds.Contains(p.ExpenseId))
            .OrderBy(p => p.Position)
            .Select(p => new { p.ExpenseId, p.Id })
            .ToListAsync(cancellationToken);

        return rows.ToLookup(row => row.ExpenseId, row => row.Id);
    }

    /// <summary>One expense's photo ids, in receipt order.</summary>
    public static async Task<long[]> PhotoIdsOfAsync(
        this AppDbContext db,
        long expenseId,
        CancellationToken cancellationToken = default) =>
        await db.ReceiptPhotos
            .AsNoTracking()
            .Where(p => p.ExpenseId == expenseId)
            .OrderBy(p => p.Position)
            .Select(p => p.Id)
            .ToArrayAsync(cancellationToken);
}
```

In the endpoints, the list, the single read and both PUTs fill it. `POST` keeps calling `ExpenseMapper.ToDto(entity)` — a new expense has no photos — and neither `POST` nor `PUT` copies `PhotoIds` in, because `ExpenseMapper.ApplyEditableFields` does not mention it:

`BillsMinimalApi/Endpoints/ExpenseEndpoints.cs`:

```diff
--- a/BillsMinimalApi/Endpoints/ExpenseEndpoints.cs
+++ b/BillsMinimalApi/Endpoints/ExpenseEndpoints.cs
@@ -46,11 +46,15 @@ public static class ExpenseEndpoints
             var rows = query.IsSearch
                 ? await ordered.Take(ExpenseQuery.SearchCap).ToListAsync(cancellationToken)
                 : await ordered.ToListAsync(cancellationToken);
 
+            // One more query for the whole page of rows, ids only.
+            var photoIds = await db.PhotoIdsByExpenseAsync(
+                rows.Select(e => e.Id).ToList(), cancellationToken);
+
             return Results.Ok(new CappedList<ExpenseDto>
             {
-                Items = rows.Select(ExpenseMapper.ToDto).ToList(),
+                Items = rows.Select(e => ExpenseMapper.ToDto(e, photoIds[e.Id])).ToList(),
                 TotalCount = totalCount,
             });
         });
 
@@ -70,9 +74,11 @@ public static class ExpenseEndpoints
             var expense = await db.Expenses
                 .AsNoTracking()
                 .SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
 
-            return expense is null ? Results.NotFound() : Results.Ok(ExpenseMapper.ToDto(expense));
+            return expense is null
+                ? Results.NotFound()
+                : Results.Ok(ExpenseMapper.ToDto(expense, await db.PhotoIdsOfAsync(id, cancellationToken)));
         });
 
         // POST
         group.MapPost("/", async (ExpenseDto dto, AppDbContext db) =>
@@ -150,9 +156,9 @@ public static class ExpenseEndpoints
             {
                 return Results.Conflict("The data has changed since your last read.");
             }
 
-            return Results.Ok(ExpenseMapper.ToDto(existing));
+            return Results.Ok(ExpenseMapper.ToDto(existing, await db.PhotoIdsOfAsync(id)));
         });
 
         // PUT THE DATE
         //
@@ -181,9 +187,9 @@ public static class ExpenseEndpoints
             {
                 return Results.Conflict("The data has changed since your last read.");
             }
 
-            return Results.Ok(ExpenseMapper.ToDto(existing));
+            return Results.Ok(ExpenseMapper.ToDto(existing, await db.PhotoIdsOfAsync(id)));
         });
 
         // DELETE
         group.MapDelete("/{id:long}", async (long id, AppDbContext db) =>
```

- [ ] **Step 7: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ExpensePhotoIdsTests"`
Expected: `Passed!  - Failed: 0, Passed: 8`.

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: `Passed!  - Failed: 0, Passed: 235` (227 before, 8 new). Booting the test host applies the new migration, so this run is also the migration's test.

- [ ] **Step 8: Commit**

```bash
git add BillsMinimalApi/Models/IAuditedRecord.cs BillsMinimalApi/Models/ReceiptPhoto.cs BillsMinimalApi/Data/AppDbContext.cs BillsMinimalApi/Migrations BillsMinimalApi/Queries/ReceiptPhotoQueryable.cs BillsMinimalApi/Dtos/ExpenseDto.cs BillsMinimalApi/Mappers/ExpenseMappers.cs BillsMinimalApi/Endpoints/ExpenseEndpoints.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/ExpensePhotoIdsTests.cs
git commit -m "Add a table for receipt photos and list each expense's photo ids on every read, without loading the images" -- BillsMinimalApi/Models/IAuditedRecord.cs BillsMinimalApi/Models/ReceiptPhoto.cs BillsMinimalApi/Data/AppDbContext.cs BillsMinimalApi/Migrations BillsMinimalApi/Queries/ReceiptPhotoQueryable.cs BillsMinimalApi/Dtos/ExpenseDto.cs BillsMinimalApi/Mappers/ExpenseMappers.cs BillsMinimalApi/Endpoints/ExpenseEndpoints.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/ExpensePhotoIdsTests.cs
```

Check with `git show --stat HEAD` that the commit holds the three migration files and neither `docs/mobile-layout-follow-up.md` nor `overview.png`.

---

### Task 3: Store, serve and delete a photo

**Files:**
- Create: `BillsMinimalApi/Receipts/ImageUploadRules.cs`
- Create: `BillsMinimalApi/Endpoints/ReceiptPhotoEndpoints.cs`
- Modify: `BillsMinimalApi/Program.cs`
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`
- Test: `tests/BillsMinimalApi.Tests/ReceiptPhotoTests.cs`

**Interfaces:**
- Consumes: `ReceiptPhoto`, `AppDbContext.ReceiptPhotos`, `ReceiptPhotoQueryable.PhotoIdsOfAsync(this AppDbContext db, long expenseId, CancellationToken cancellationToken = default) → Task<long[]>`, `ExpenseDto.PhotoIds` (Task 2); `ExpenseEndpoints.Route` (`"/restapi/expenses"`); fixture helpers `CreateExpenseAsync(string merchant = "Corner Grocery", …, HttpClient? client = null)`, `CreateBillAsync(string payeeName, …, bool paid)`, `ReadExpenseForBillAsync(long billId)`, `QueryScalarAsync<T>(string sql)`, `Fixture.OtherClient`, `Fixture.AnonymousClient`, `Fixture.OwnerId`.
- Produces:
  - `static class ImageUploadRules` in `BillsMinimalApi.Receipts`: `const string FieldName = "photos"`, `const int MaxPhotos = 4`, `const long MaxBytes = 5 * 1024 * 1024`, message constants `NoPhotosMessage`, `TooManyMessage`, `WrongTypeMessage`, `EmptyMessage`, `TooBigMessage`, `ExpenseFullMessage`, `static string? Check(IReadOnlyList<(string? ContentType, long Length)> files)`, `static string? Check(IReadOnlyList<IFormFile> files)`, `static string? NormalizeType(string? contentType)`, `static Task<byte[]> ReadAsync(IFormFile file, CancellationToken cancellationToken)`.
  - `ReceiptPhotoEndpoints.MapReceiptPhotoEndpoints(this IEndpointRouteBuilder app)`, `ReceiptPhotoEndpoints.Route` (`"/restapi/receipt-photos"`), `ReceiptPhotoEndpoints.OnBillExpenseMessage`, `ReceiptPhotoEndpoints.CacheControl` (`"private, max-age=86400"`).
  - Routes: `POST /restapi/expenses/{id}/photos` (multipart, field `photos`; 201 with a JSON array of the expense's photo ids), `GET /restapi/receipt-photos/{id}` (the bytes), `DELETE /restapi/receipt-photos/{id}` (204).
  - Fixture: `Routes.ReceiptPhotos`, `Routes.ExpensePhotos(long expenseId)`; `static class TestPhotos` with `const string Jpeg = "image/jpeg"`, `Bytes(byte fill = 7, int length = 16) → byte[]`, `Form(IEnumerable<(string ContentType, byte[] Bytes)> photos, string field = "photos") → MultipartFormDataContent`, `Jpegs(int count) → MultipartFormDataContent`.

**Constraints that apply here:** 1–4 files in a request and no more than 4 on the expense; each `image/jpeg`, `image/png` or `image/webp`, at most 5 MB; otherwise 400 with a sentence saying which rule failed. Photos on an expense a bill recorded: 409, "Photos go on purchases, not on expenses a bill recorded." Another user's expense or photo: 404. A minimal API endpoint that binds form files demands an antiforgery token unless it calls `.DisableAntiforgery()`; this API authenticates with bearer tokens and has no antiforgery middleware, so without that call every upload fails (this was checked: the first test below fails without it).

- [ ] **Step 1: Extend the fixture and write the failing tests**

`tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`:

```diff
--- a/tests/BillsMinimalApi.Tests/PostgresApiFixture.cs
+++ b/tests/BillsMinimalApi.Tests/PostgresApiFixture.cs
@@ -392,8 +392,51 @@ public static class Routes
 
     public const string ExpenseSummary = Expenses + "/summary";
 
     public const string ExpensesPaid = Expenses + "/paid";
+
+    public const string ReceiptPhotos = "/restapi/receipt-photos";
+
+    public static string ExpensePhotos(long expenseId) => $"{Expenses}/{expenseId}/photos";
+}
+
+/// <summary>
+/// Photos for the upload routes. Nothing decodes them — the API checks the
+/// declared type and the size, and the model is faked — so a few recognisable
+/// bytes stand in for an image.
+/// </summary>
+public static class TestPhotos
+{
+    public const string Jpeg = "image/jpeg";
+
+    /// <summary><paramref name="length"/> bytes, every one of them
+    /// <paramref name="fill"/> — so two photos can be told apart when they are
+    /// read back.</summary>
+    public static byte[] Bytes(byte fill = 7, int length = 16) =>
+        Enumerable.Repeat(fill, length).ToArray();
+
+    /// <summary>A multipart body with each photo under the field the API
+    /// reads, <c>photos</c>, unless another field is named.</summary>
+    public static MultipartFormDataContent Form(
+        IEnumerable<(string ContentType, byte[] Bytes)> photos,
+        string field = "photos")
+    {
+        var form = new MultipartFormDataContent();
+        var number = 0;
+
+        foreach (var (contentType, bytes) in photos)
+        {
+            var part = new ByteArrayContent(bytes);
+            part.Headers.ContentType = new MediaTypeHeaderValue(contentType);
+            form.Add(part, field, $"receipt-{++number}");
+        }
+
+        return form;
+    }
+
+    /// <summary><paramref name="count"/> small JPEGs, filled 1, 2, 3…</summary>
+    public static MultipartFormDataContent Jpegs(int count) =>
+        Form(Enumerable.Range(1, count).Select(n => (Jpeg, Bytes((byte)n))));
 }
 
 /// <summary>
 /// Every test class joins this collection, so xUnit runs them serially and the
```

`tests/BillsMinimalApi.Tests/ReceiptPhotoTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Endpoints;
using BillsMinimalApi.Receipts;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Storing, serving and deleting the photos kept with an expense.
/// </summary>
public class ReceiptPhotoTests : ApiTestBase
{
    public ReceiptPhotoTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private async Task<long[]> UploadAsync(long expenseId, int count, HttpClient? client = null)
    {
        var response = await (client ?? Client).PostAsync(Routes.ExpensePhotos(expenseId), TestPhotos.Jpegs(count));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<long[]>())!;
    }

    private Task<int> PhotoRowsAsync() =>
        Fixture.QueryScalarAsync<int>("SELECT COUNT(*)::int AS \"Value\" FROM \"ReceiptPhotos\"");

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string message)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(message, await response.Content.ReadAsStringAsync());
    }

    // -- Storing ----------------------------------------------------------------

    [Fact]
    public async Task Upload_returns_201_with_the_photo_ids_in_the_order_sent()
    {
        var expense = await Fixture.CreateExpenseAsync();

        var response = await Client.PostAsync(Routes.ExpensePhotos(expense.Id), TestPhotos.Jpegs(3));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"{Routes.Expenses}/{expense.Id}", response.Headers.Location?.ToString());

        var ids = (await response.Content.ReadFromJsonAsync<long[]>())!;
        Assert.Equal(3, ids.Length);

        // Each was filled with its own number, so the bytes say which is which.
        for (var i = 0; i < ids.Length; i++)
        {
            var bytes = await Client.GetByteArrayAsync($"{Routes.ReceiptPhotos}/{ids[i]}");
            Assert.Equal(TestPhotos.Bytes((byte)(i + 1)), bytes);
        }

        var read = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{expense.Id}");
        Assert.Equal(ids, read!.PhotoIds);
    }

    [Fact]
    public async Task A_second_upload_goes_after_the_photos_already_there()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var first = await UploadAsync(expense.Id, 2);

        var all = await UploadAsync(expense.Id, 1);

        Assert.Equal(3, all.Length);
        Assert.Equal(first, all.Take(2));
    }

    [Fact]
    public async Task A_stored_photo_is_owned_by_whoever_uploaded_it()
    {
        var expense = await Fixture.CreateExpenseAsync();
        await UploadAsync(expense.Id, 1);

        var owner = await Fixture.QueryScalarAsync<string>("SELECT \"OwnerId\" AS \"Value\" FROM \"ReceiptPhotos\"");

        Assert.Equal(Fixture.OwnerId, owner);
    }

    [Theory]
    [InlineData("image/jpeg")]
    [InlineData("image/png")]
    [InlineData("image/webp")]
    [InlineData("IMAGE/JPEG")]
    public async Task Jpeg_png_and_webp_are_accepted_and_served_back_as_what_they_are(string contentType)
    {
        var expense = await Fixture.CreateExpenseAsync();

        var response = await Client.PostAsync(
            Routes.ExpensePhotos(expense.Id),
            TestPhotos.Form(new[] { (contentType, TestPhotos.Bytes()) }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = Assert.Single((await response.Content.ReadFromJsonAsync<long[]>())!);

        var served = await Client.GetAsync($"{Routes.ReceiptPhotos}/{id}");
        Assert.Equal(contentType.ToLowerInvariant(), served.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_form_with_no_files_is_refused()
    {
        var expense = await Fixture.CreateExpenseAsync();

        // A text field and nothing else. (A multipart body with no parts at
        // all is malformed, and the framework refuses it before the route.)
        var form = new MultipartFormDataContent { { new StringContent("no photo here"), "note" } };

        var response = await Client.PostAsync(Routes.ExpensePhotos(expense.Id), form);

        await AssertRefusedAsync(response, ImageUploadRules.NoPhotosMessage);
    }

    [Fact]
    public async Task Files_under_another_field_name_are_not_photos()
    {
        var expense = await Fixture.CreateExpenseAsync();

        var response = await Client.PostAsync(
            Routes.ExpensePhotos(expense.Id),
            TestPhotos.Form(new[] { (TestPhotos.Jpeg, TestPhotos.Bytes()) }, field: "attachments"));

        await AssertRefusedAsync(response, ImageUploadRules.NoPhotosMessage);
        Assert.Equal(0, await PhotoRowsAsync());
    }

    [Fact]
    public async Task Five_files_in_one_request_are_refused_and_none_is_stored()
    {
        var expense = await Fixture.CreateExpenseAsync();

        var response = await Client.PostAsync(Routes.ExpensePhotos(expense.Id), TestPhotos.Jpegs(5));

        await AssertRefusedAsync(response, ImageUploadRules.TooManyMessage);
        Assert.Equal(0, await PhotoRowsAsync());
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/gif")]
    [InlineData("image/heic")]
    [InlineData("text/html")]
    public async Task Anything_but_jpeg_png_or_webp_is_refused(string contentType)
    {
        var expense = await Fixture.CreateExpenseAsync();

        var response = await Client.PostAsync(
            Routes.ExpensePhotos(expense.Id),
            TestPhotos.Form(new[]
            {
                (TestPhotos.Jpeg, TestPhotos.Bytes()),
                (contentType, TestPhotos.Bytes()),
            }));

        await AssertRefusedAsync(response, ImageUploadRules.WrongTypeMessage);
        Assert.Equal(0, await PhotoRowsAsync());
    }

    [Fact]
    public async Task A_photo_of_exactly_5_MB_is_stored_and_one_byte_more_is_refused()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var atLimit = TestPhotos.Bytes(length: (int)ImageUploadRules.MaxBytes);
        var overLimit = TestPhotos.Bytes(length: (int)ImageUploadRules.MaxBytes + 1);

        var accepted = await Client.PostAsync(
            Routes.ExpensePhotos(expense.Id), TestPhotos.Form(new[] { (TestPhotos.Jpeg, atLimit) }));
        var refused = await Client.PostAsync(
            Routes.ExpensePhotos(expense.Id), TestPhotos.Form(new[] { (TestPhotos.Jpeg, overLimit) }));

        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        await AssertRefusedAsync(refused, ImageUploadRules.TooBigMessage);
        Assert.Equal(1, await PhotoRowsAsync());
    }

    [Fact]
    public async Task An_empty_file_is_refused()
    {
        var expense = await Fixture.CreateExpenseAsync();

        var response = await Client.PostAsync(
            Routes.ExpensePhotos(expense.Id),
            TestPhotos.Form(new[] { (TestPhotos.Jpeg, Array.Empty<byte>()) }));

        await AssertRefusedAsync(response, ImageUploadRules.EmptyMessage);
    }

    [Fact]
    public async Task An_expense_holds_at_most_4_photos_across_uploads()
    {
        var expense = await Fixture.CreateExpenseAsync();
        await UploadAsync(expense.Id, 3);

        var tooMany = await Client.PostAsync(Routes.ExpensePhotos(expense.Id), TestPhotos.Jpegs(2));

        await AssertRefusedAsync(tooMany, ImageUploadRules.ExpenseFullMessage);
        Assert.Equal(3, await PhotoRowsAsync());

        // One more still fits, and then it is full.
        Assert.Equal(4, (await UploadAsync(expense.Id, 1)).Length);

        var full = await Client.PostAsync(Routes.ExpensePhotos(expense.Id), TestPhotos.Jpegs(1));
        await AssertRefusedAsync(full, ImageUploadRules.ExpenseFullMessage);
    }

    [Fact]
    public async Task Deleting_a_photo_makes_room_for_another_and_positions_stay_within_1_to_4()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var ids = await UploadAsync(expense.Id, 4);

        await Client.DeleteAsync($"{Routes.ReceiptPhotos}/{ids[0]}");
        var after = await UploadAsync(expense.Id, 1);

        Assert.Equal(4, after.Length);
        Assert.Equal(4, await Fixture.QueryScalarAsync<int>(
            "SELECT MAX(\"Position\")::int AS \"Value\" FROM \"ReceiptPhotos\""));
        Assert.Equal(1, await Fixture.QueryScalarAsync<int>(
            "SELECT MIN(\"Position\")::int AS \"Value\" FROM \"ReceiptPhotos\""));
    }

    [Fact]
    public async Task Photos_cannot_go_on_an_expense_a_bill_recorded()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paid: true);
        var recorded = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;

        var response = await Client.PostAsync(Routes.ExpensePhotos(recorded.Id), TestPhotos.Jpegs(1));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(
            "Photos go on purchases, not on expenses a bill recorded.",
            await response.Content.ReadAsStringAsync());
        Assert.Equal(0, await PhotoRowsAsync());
    }

    [Fact]
    public async Task Uploading_to_an_expense_that_does_not_exist_is_404()
    {
        var response = await Client.PostAsync(Routes.ExpensePhotos(999_999), TestPhotos.Jpegs(1));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // -- Serving ----------------------------------------------------------------

    [Fact]
    public async Task Get_serves_the_bytes_with_their_type_and_a_private_one_day_cache()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var id = Assert.Single(await UploadAsync(expense.Id, 1));

        var response = await Client.GetAsync($"{Routes.ReceiptPhotos}/{id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(TestPhotos.Bytes(1), await response.Content.ReadAsByteArrayAsync());

        var cache = response.Headers.CacheControl;
        Assert.NotNull(cache);
        Assert.True(cache.Private);
        Assert.Equal(TimeSpan.FromSeconds(86400), cache.MaxAge);
    }

    [Fact]
    public async Task Get_returns_404_for_a_photo_that_does_not_exist()
    {
        var response = await Client.GetAsync($"{Routes.ReceiptPhotos}/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // -- Deleting ---------------------------------------------------------------

    [Fact]
    public async Task Delete_removes_one_photo_and_leaves_the_others()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var ids = await UploadAsync(expense.Id, 3);

        var response = await Client.DeleteAsync($"{Routes.ReceiptPhotos}/{ids[1]}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"{Routes.ReceiptPhotos}/{ids[1]}")).StatusCode);

        var read = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{expense.Id}");
        Assert.Equal(new[] { ids[0], ids[2] }, read!.PhotoIds);
    }

    [Fact]
    public async Task Deleting_a_photo_twice_is_404_the_second_time()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var id = Assert.Single(await UploadAsync(expense.Id, 1));

        await Client.DeleteAsync($"{Routes.ReceiptPhotos}/{id}");
        var again = await Client.DeleteAsync($"{Routes.ReceiptPhotos}/{id}");

        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task A_photo_goes_with_its_expense()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var id = Assert.Single(await UploadAsync(expense.Id, 1));

        await Client.DeleteAsync($"{Routes.Expenses}/{expense.Id}");

        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"{Routes.ReceiptPhotos}/{id}")).StatusCode);
        Assert.Equal(0, await PhotoRowsAsync());
    }

    // -- Ownership --------------------------------------------------------------

    public static TheoryData<string, string> AnonymousRequests() => new()
    {
        { "POST", Routes.ExpensePhotos(1) },
        { "GET", $"{Routes.ReceiptPhotos}/1" },
        { "DELETE", $"{Routes.ReceiptPhotos}/1" },
    };

    [Theory]
    [MemberData(nameof(AnonymousRequests))]
    public async Task Every_photo_route_rejects_a_request_with_no_token(string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);

        if (method == "POST")
        {
            request.Content = TestPhotos.Jpegs(1);
        }

        var response = await Fixture.AnonymousClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Another_users_expense_takes_no_photos_from_me()
    {
        var theirs = await Fixture.CreateExpenseAsync("Their Store", client: Fixture.OtherClient);

        var response = await Client.PostAsync(Routes.ExpensePhotos(theirs.Id), TestPhotos.Jpegs(1));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await PhotoRowsAsync());
    }

    [Fact]
    public async Task Another_users_photo_is_404_to_read_and_to_delete_and_survives_both()
    {
        var theirs = await Fixture.CreateExpenseAsync("Their Store", client: Fixture.OtherClient);
        var id = Assert.Single(await UploadAsync(theirs.Id, 1, Fixture.OtherClient));

        var get = await Client.GetAsync($"{Routes.ReceiptPhotos}/{id}");
        var delete = await Client.DeleteAsync($"{Routes.ReceiptPhotos}/{id}");

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Fixture.OtherClient.GetAsync($"{Routes.ReceiptPhotos}/{id}")).StatusCode);
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ReceiptPhotoTests"`
Expected: the build fails with `error CS0234: The type or namespace name 'Receipts' does not exist in the namespace 'BillsMinimalApi'` and `error CS0103: The name 'ImageUploadRules' does not exist in the current context`.

- [ ] **Step 3: Write the upload rules**

`BillsMinimalApi/Receipts/ImageUploadRules.cs`:

```csharp
namespace BillsMinimalApi.Receipts;

/// <summary>
/// What an uploaded receipt photo has to be. One place, because two routes take
/// photos — the one that reads them and the one that stores them — and a file
/// the first accepted must never be one the second refuses.
/// </summary>
public static class ImageUploadRules
{
    /// <summary>The multipart field both routes read. Files under any other
    /// name are not photos and are not counted.</summary>
    public const string FieldName = "photos";

    /// <summary>In one request, and on one expense.</summary>
    public const int MaxPhotos = 4;

    public const long MaxBytes = 5 * 1024 * 1024;

    public const string NoPhotosMessage = "Send at least one photo, in the form field named photos.";

    public const string TooManyMessage = "At most 4 photos at a time.";

    public const string WrongTypeMessage = "Photos must be JPEG, PNG or WebP images.";

    public const string EmptyMessage = "One of the photos is empty.";

    public const string TooBigMessage = "Each photo can be at most 5 MB.";

    public const string ExpenseFullMessage = "An expense can have at most 4 photos.";

    private static readonly string[] AllowedTypes = { "image/jpeg", "image/png", "image/webp" };

    /// <summary>
    /// The sentence for the first rule these files break, or null when they
    /// are all acceptable. Takes the declared type and the length rather than
    /// the form files themselves so the rules can be tested without a request.
    /// </summary>
    public static string? Check(IReadOnlyList<(string? ContentType, long Length)> files)
    {
        if (files.Count == 0)
        {
            return NoPhotosMessage;
        }

        if (files.Count > MaxPhotos)
        {
            return TooManyMessage;
        }

        foreach (var (contentType, length) in files)
        {
            if (NormalizeType(contentType) is null)
            {
                return WrongTypeMessage;
            }

            if (length == 0)
            {
                return EmptyMessage;
            }

            if (length > MaxBytes)
            {
                return TooBigMessage;
            }
        }

        return null;
    }

    public static string? Check(IReadOnlyList<IFormFile> files) =>
        Check(files.Select(f => ((string?)f.ContentType, f.Length)).ToList());

    /// <summary>
    /// The content type as it is stored and sent on: lower case, with any
    /// parameters dropped ("image/jpeg; charset=binary" is still a JPEG). Null
    /// when it is not one of the three types allowed.
    /// </summary>
    public static string? NormalizeType(string? contentType)
    {
        var type = contentType?.Split(';')[0].Trim().ToLowerInvariant();

        return type is not null && AllowedTypes.Contains(type) ? type : null;
    }

    public static async Task<byte[]> ReadAsync(IFormFile file, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream(capacity: (int)file.Length);
        await file.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }
}
```

- [ ] **Step 4: Write the routes and map them**

`BillsMinimalApi/Endpoints/ReceiptPhotoEndpoints.cs`:

```csharp
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using BillsMinimalApi.Queries;
using BillsMinimalApi.Receipts;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Endpoints;

/// <summary>
/// The photos kept with an expense: stored after it is saved, served one at a
/// time, and deleted singly. Never listed — an expense's <c>photoIds</c> is the
/// list.
/// </summary>
public static class ReceiptPhotoEndpoints
{
    public const string Route = "/restapi/receipt-photos";

    /// <summary>The 409 for photos sent to an expense a bill recorded.</summary>
    public const string OnBillExpenseMessage =
        "Photos go on purchases, not on expenses a bill recorded.";

    public const string CacheControl = "private, max-age=86400";

    public static void MapReceiptPhotoEndpoints(this IEndpointRouteBuilder app)
    {
        // STORE PHOTOS ON AN EXPENSE
        //
        // Multipart, so the files are bound from the form — and a form-bound
        // minimal API endpoint demands an antiforgery token unless told
        // otherwise. This API has no cookies to forge a request with: every
        // call carries a bearer token the browser never holds. Hence
        // DisableAntiforgery.
        app.MapPost(ExpenseEndpoints.Route + "/{id:long}/photos", async (
            long id,
            IFormFileCollection files,
            AppDbContext db,
            CancellationToken cancellationToken) =>
        {
            var photos = files.GetFiles(ImageUploadRules.FieldName);

            if (ImageUploadRules.Check(photos) is { } problem)
                return Results.BadRequest(problem);

            // Just the one column: the ownership filter still applies, and
            // nothing else about the expense matters here.
            var expense = await db.Expenses
                .Where(e => e.Id == id)
                .Select(e => new { e.BillId })
                .SingleOrDefaultAsync(cancellationToken);

            if (expense is null)
                return Results.NotFound();

            if (expense.BillId is not null)
                return Results.Conflict(OnBillExpenseMessage);

            var taken = await db.ReceiptPhotos
                .Where(p => p.ExpenseId == id)
                .Select(p => p.Position)
                .ToListAsync(cancellationToken);

            if (taken.Count + photos.Count > ImageUploadRules.MaxPhotos)
                return Results.BadRequest(ImageUploadRules.ExpenseFullMessage);

            // The lowest free positions, in order. With no gaps that is "after
            // any it already has"; after a delete it reuses the gap, which
            // keeps every position inside 1 to 4.
            var free = Enumerable.Range(1, ImageUploadRules.MaxPhotos).Except(taken).ToList();

            for (var i = 0; i < photos.Count; i++)
            {
                db.ReceiptPhotos.Add(new ReceiptPhoto
                {
                    ExpenseId = id,
                    Position = free[i],
                    ContentType = ImageUploadRules.NormalizeType(photos[i].ContentType)!,
                    Bytes = await ImageUploadRules.ReadAsync(photos[i], cancellationToken),
                });
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Two uploads to one expense at once: the unique index on
                // (ExpenseId, Position) let one in, and the expense being
                // deleted meanwhile lands here too. Nothing of this request
                // was stored.
                return Results.Conflict("The expense changed while its photos were being stored — try again.");
            }

            return Results.Created(
                $"{ExpenseEndpoints.Route}/{id}",
                await db.PhotoIdsOfAsync(id, cancellationToken));
        })
        .DisableAntiforgery()
        .WithTags("Receipts");

        var group = app.MapGroup(Route)
                       .WithTags("Receipts");

        // GET ONE PHOTO
        //
        // The only query in the API that reads Bytes. Private, because the
        // bytes are one user's; a day, because a stored photo never changes —
        // it can only be deleted.
        group.MapGet("/{id:long}", async (
            long id,
            AppDbContext db,
            HttpContext http,
            CancellationToken cancellationToken) =>
        {
            var photo = await db.ReceiptPhotos
                .AsNoTracking()
                .Where(p => p.Id == id)
                .Select(p => new { p.ContentType, p.Bytes })
                .SingleOrDefaultAsync(cancellationToken);

            if (photo is null)
                return Results.NotFound();

            http.Response.Headers.CacheControl = CacheControl;

            return Results.File(photo.Bytes, photo.ContentType);
        });

        // DELETE ONE PHOTO
        //
        // ExecuteDelete, so the bytes are never loaded just to be thrown away.
        // The ownership filter applies to it like any other query, so someone
        // else's photo deletes nothing and is a 404.
        group.MapDelete("/{id:long}", async (long id, AppDbContext db, CancellationToken cancellationToken) =>
        {
            var deleted = await db.ReceiptPhotos
                .Where(p => p.Id == id)
                .ExecuteDeleteAsync(cancellationToken);

            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        });
    }
}
```

`BillsMinimalApi/Program.cs`:

```diff
--- a/BillsMinimalApi/Program.cs
+++ b/BillsMinimalApi/Program.cs
@@ -279,8 +279,9 @@ app.UseAuthorization();
 app.MapHealthEndpoints();
 app.MapAuthEndpoints();
 app.MapBillEndpoints();
 app.MapExpenseEndpoints();
+app.MapReceiptPhotoEndpoints();
 
 app.Run();
 
 // Exposed so WebApplicationFactory<Program> in the test project can find the
```

- [ ] **Step 5: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ReceiptPhotoTests"`
Expected: `Passed!  - Failed: 0, Passed: 30`.

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: `Passed!  - Failed: 0, Passed: 265` (235 before, 30 new).

- [ ] **Step 6: Commit**

```bash
git add BillsMinimalApi/Receipts/ImageUploadRules.cs BillsMinimalApi/Endpoints/ReceiptPhotoEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/ReceiptPhotoTests.cs
git commit -m "Let an expense's receipt photos be stored, served and deleted, four at most and images only" -- BillsMinimalApi/Receipts/ImageUploadRules.cs BillsMinimalApi/Endpoints/ReceiptPhotoEndpoints.cs BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/ReceiptPhotoTests.cs
```

---

### Task 4: Read a receipt, find possible duplicates, and cap reads per user

**Files:**
- Create: `BillsMinimalApi/Receipts/IReceiptReader.cs`
- Create: `BillsMinimalApi/Receipts/ReceiptSetup.cs`
- Create: `BillsMinimalApi/RateLimiting/ReceiptReadLimiter.cs`
- Modify: `BillsMinimalApi/RateLimiting/RateLimitOptions.cs`
- Create: `BillsMinimalApi/Endpoints/ReceiptEndpoints.cs`
- Modify: `BillsMinimalApi/Queries/ExpenseQueryable.cs`
- Modify: `BillsMinimalApi/appsettings.json`
- Modify: `BillsMinimalApi/Program.cs`
- Create: `tests/BillsMinimalApi.Tests/FakeReceiptReader.cs`
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`
- Test: `tests/BillsMinimalApi.Tests/ReceiptReadTests.cs`
- Test: `tests/BillsMinimalApi.Tests/ReceiptReadLimitTests.cs`

**Interfaces:**
- Consumes:
  - From Task 1 (`BillsMinimalApi.Contracts`): `ReceiptReading`, `ReceiptDuplicate { long Id; string Merchant; DateTime Date; decimal Total }`, `RawReceiptReading { string? Merchant; string? Date; decimal? Total; string? Category; List<RawReceiptItem>? Items; string? Note }`, `RawReceiptItem { string? Name; decimal? Amount }`, `ReceiptReadings.FromRaw(RawReceiptReading? raw)`, `ReceiptReadings.Unreadable(string? note)`, `ReceiptReadings.CouldNotRead`, `ReceiptReadings.NotSetUp`.
  - From Task 3 (`BillsMinimalApi.Receipts`): `ImageUploadRules.FieldName`, `ImageUploadRules.Check(IReadOnlyList<IFormFile> files) → string?`, `ImageUploadRules.NormalizeType(string? contentType) → string?`, `ImageUploadRules.ReadAsync(IFormFile file, CancellationToken cancellationToken) → Task<byte[]>`, the message constants `NoPhotosMessage`, `TooManyMessage`, `WrongTypeMessage`, `TooBigMessage`, `MaxBytes`; fixture `TestPhotos.Jpegs(int count)`, `TestPhotos.Form(...)`, `TestPhotos.Bytes(byte fill = 7, int length = 16)`, `TestPhotos.Jpeg`.
  - Already there: `ICurrentUser.Id` (`BillsMinimalApi.Auth`), `RateLimitOptions`, `ExpenseQueryable.Newest()`, fixture `SaveExpensesAsync(params Expense[])`, `Purchase(string merchant, DateTime date, decimal total = 10m, …, string? ownerId = null, …)`, `ReadExpensesAsync()`, `LoginRequest`, `AuthResponse` (`BillsMinimalApi.Dtos`).
- Produces:
  - In `BillsMinimalApi.Receipts`: `sealed record ReceiptImage(string ContentType, byte[] Bytes)`; `sealed record ReceiptReaderResult(RawReceiptReading? Reading, string? FailureReason, string? Model = null, long? InputTokens = null, long? OutputTokens = null)` with `static Read(RawReceiptReading reading, string? model = null, long? inputTokens = null, long? outputTokens = null)` and `static Failed(string reason, string? model = null, long? inputTokens = null, long? outputTokens = null)`; `interface IReceiptReader { Task<ReceiptReaderResult> ReadAsync(IReadOnlyList<ReceiptImage> images, CancellationToken cancellationToken); }`; `sealed class UnconfiguredReceiptReader : IReceiptReader`; `ReceiptSetup.AddReceiptReading(this IServiceCollection services)`.
  - In `BillsMinimalApi.RateLimiting`: `RateLimitOptions.ReceiptReads` (`WindowOptions`, default 30 per 3600 s); `sealed class ReceiptReadLimiter(IConfiguration configuration)`; `sealed class ReceiptReadLimitFilter : IEndpointFilter`.
  - `ReceiptEndpoints.MapReceiptEndpoints(this IEndpointRouteBuilder app)`, `ReceiptEndpoints.ReadRoute` (`"/restapi/receipts/read"`). Route: `POST /restapi/receipts/read`, multipart field `photos`, 200 with a `ReceiptReading`.
  - `ExpenseQueryable.PossibleDuplicatesOfAsync(this IQueryable<Expense> expenses, DateTime date, decimal total, CancellationToken cancellationToken = default) → Task<List<ReceiptDuplicate>>`, `ExpenseQueryable.DuplicateWindowDays` (3), `ExpenseQueryable.MaxDuplicates` (3).
  - Tests: `FakeReceiptReader` (`Respond`, `Calls`, `Returns(RawReceiptReading)`, `Fails(string)`, `Reset()`); fixture `ReceiptReader` (`FakeReceiptReader`), `static WithReceiptReader(WebApplicationFactory<Program> factory, IReceiptReader reader) → WebApplicationFactory<Program>`, constants `UserEmail`, `OtherUserEmail`, `Password`; `Routes.ReceiptRead`.

**Constraints that apply here:** reading stores nothing. Once the photos pass the upload rules the answer is always 200: a reader that fails — or throws — gives `readable: false` with the reason, never an HTTP error. Possible duplicates: up to 3 of the user's expenses with the same total dated within 3 days either side, newest first, and only when both a date and a total were read. The read limit is 30 an hour per signed-in user, configured as `RateLimiting:ReceiptReads`; over it is 429. It is an endpoint filter rather than a `RequireRateLimiting` policy because `app.UseRateLimiter()` runs before authentication in this API and so cannot know the user. No test calls a model: the fixture swaps in `FakeReceiptReader`. Never log anything a receipt said — only counts, the model's name, the duration and readable or not.

- [ ] **Step 1: Write the fake reader and extend the fixture**

`tests/BillsMinimalApi.Tests/FakeReceiptReader.cs`:

```csharp
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Receipts;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Stands in for the model, so no test ever calls one. A test sets what the
/// next reading returns; the fake records what it was handed.
/// </summary>
public sealed class FakeReceiptReader : IReceiptReader
{
    /// <summary>What every read returns until changed. A reader may throw
    /// from here too — the route has to survive that.</summary>
    public Func<IReadOnlyList<ReceiptImage>, ReceiptReaderResult> Respond { get; set; } = DefaultResponse;

    /// <summary>The images of each call, oldest first.</summary>
    public List<IReadOnlyList<ReceiptImage>> Calls { get; } = new();

    public Task<ReceiptReaderResult> ReadAsync(IReadOnlyList<ReceiptImage> images, CancellationToken cancellationToken)
    {
        Calls.Add(images);
        return Task.FromResult(Respond(images));
    }

    public void Returns(RawReceiptReading reading) => Respond = _ => ReceiptReaderResult.Read(reading);

    public void Fails(string reason) => Respond = _ => ReceiptReaderResult.Failed(reason);

    public void Reset()
    {
        Respond = DefaultResponse;
        Calls.Clear();
    }

    private static ReceiptReaderResult DefaultResponse(IReadOnlyList<ReceiptImage> images) =>
        ReceiptReaderResult.Read(new RawReceiptReading
        {
            Merchant = "Corner Grocery",
            Date = "2026-12-03",
            Total = 47.49m,
            Category = "Groceries",
        });
}
```

`tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`:

```diff
--- a/tests/BillsMinimalApi.Tests/PostgresApiFixture.cs
+++ b/tests/BillsMinimalApi.Tests/PostgresApiFixture.cs
@@ -3,11 +3,14 @@ using System.Net.Http.Json;
 using BillsMinimalApi.Contracts;
 using BillsMinimalApi.Data;
 using BillsMinimalApi.Dtos;
 using BillsMinimalApi.Models;
+using BillsMinimalApi.Receipts;
 using Microsoft.AspNetCore.Mvc.Testing;
+using Microsoft.AspNetCore.TestHost;
 using Microsoft.EntityFrameworkCore;
 using Microsoft.Extensions.DependencyInjection;
+using Microsoft.Extensions.DependencyInjection.Extensions;
 using Testcontainers.PostgreSql;
 
 namespace BillsMinimalApi.Tests;
 
@@ -56,8 +59,36 @@ public sealed class PostgresApiFixture : IAsyncLifetime
 
     /// <summary>Identity id of the user behind <see cref="OtherClient"/>.</summary>
     public string OtherOwnerId { get; private set; } = string.Empty;
 
+    public const string UserEmail = "user-a@tests.local";
+
+    public const string OtherUserEmail = "user-b@tests.local";
+
+    /// <summary>Both test accounts' password — public so a test class with a
+    /// host of its own can sign in to it as either of them.</summary>
+    public const string Password = "Test-Password-1";
+
+    /// <summary>
+    /// What the read route is given instead of a model. One instance for the
+    /// whole run, put back to its default by <see cref="ResetAsync"/>.
+    /// </summary>
+    public FakeReceiptReader ReceiptReader { get; } = new();
+
+    /// <summary>
+    /// A host whose receipt reader is <paramref name="reader"/>. Every host the
+    /// suite builds that can reach the read route goes through this, so no
+    /// test calls a model even on a machine with ANTHROPIC_API_KEY set.
+    /// </summary>
+    public static WebApplicationFactory<Program> WithReceiptReader(
+        WebApplicationFactory<Program> factory,
+        IReceiptReader reader) =>
+        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
+        {
+            services.RemoveAll<IReceiptReader>();
+            services.AddSingleton(reader);
+        }));
+
     public async Task InitializeAsync()
     {
         await _container.StartAsync();
 
@@ -84,10 +115,11 @@ public sealed class PostgresApiFixture : IAsyncLifetime
         // limiter is still exercised — just not by every test at once.
         Environment.SetEnvironmentVariable("RateLimiting__Global__PermitLimit", "1000000");
         Environment.SetEnvironmentVariable("RateLimiting__Auth__PermitLimit", "1000000");
         Environment.SetEnvironmentVariable("RateLimiting__Ready__PermitLimit", "1000000");
+        Environment.SetEnvironmentVariable("RateLimiting__ReceiptReads__PermitLimit", "1000000");
 
-        _factory = new WebApplicationFactory<Program>();
+        _factory = WithReceiptReader(new WebApplicationFactory<Program>(), ReceiptReader);
 
         // Booting the host runs MigrateAsync() and DbSeeder for real, so the
         // migration and the seeder's UTC handling are exercised on every run
         // before a single test body executes.
@@ -100,18 +132,18 @@ public sealed class PostgresApiFixture : IAsyncLifetime
         //
         // The API signs with a key generated at startup (Development, no
         // Jwt__SigningKey set), which is exactly why the tokens are minted here
         // from the running host instead of being constructed by the test.
-        (Client, OwnerId) = await RegisterAsync("user-a@tests.local");
-        (OtherClient, OtherOwnerId) = await RegisterAsync("user-b@tests.local");
+        (Client, OwnerId) = await RegisterAsync(UserEmail);
+        (OtherClient, OtherOwnerId) = await RegisterAsync(OtherUserEmail);
     }
 
     private async Task<(HttpClient Client, string UserId)> RegisterAsync(string email)
     {
         var response = await AnonymousClient.PostAsJsonAsync("/auth/register", new RegisterRequest
         {
             Email = email,
-            Password = "Test-Password-1",
+            Password = Password,
         });
 
         response.EnsureSuccessStatusCode();
         var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
@@ -156,8 +188,10 @@ public sealed class PostgresApiFixture : IAsyncLifetime
     /// </para>
     /// </summary>
     public async Task ResetAsync()
     {
+        ReceiptReader.Reset();
+
         await using var scope = _factory!.Services.CreateAsyncScope();
         var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
         // All four named rather than left to CASCADE: Expenses points at Bills
         // and ReceiptPhotos at Expenses, so CASCADE would empty them anyway, but
@@ -396,8 +430,10 @@ public static class Routes
 
     public const string ReceiptPhotos = "/restapi/receipt-photos";
 
     public static string ExpensePhotos(long expenseId) => $"{Expenses}/{expenseId}/photos";
+
+    public const string ReceiptRead = "/restapi/receipts/read";
 }
 
 /// <summary>
 /// Photos for the upload routes. Nothing decodes them — the API checks the
```

- [ ] **Step 2: Write the failing tests**

`tests/BillsMinimalApi.Tests/ReceiptReadTests.cs`:

```csharp
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Receipts;

namespace BillsMinimalApi.Tests;

/// <summary>
/// <c>POST /restapi/receipts/read</c> with the model faked: what the route
/// makes of a reading, what it does when there is none, and that it stores
/// nothing either way.
/// </summary>
public class ReceiptReadTests : ApiTestBase
{
    public ReceiptReadTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private FakeReceiptReader Reader => Fixture.ReceiptReader;

    private static readonly DateTime December3 = new(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);

    private async Task<ReceiptReading> ReadAsync(int photos = 1, HttpClient? client = null)
    {
        var response = await (client ?? Client).PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(photos));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ReceiptReading>())!;
    }

    // -- A reading ----------------------------------------------------------------

    [Fact]
    public async Task A_reading_comes_back_mapped()
    {
        Reader.Returns(new RawReceiptReading
        {
            Merchant = "  Corner Grocery  ",
            Date = "2026-12-03",
            Total = 47.494m,
            Category = "Groceries",
            Items = new()
            {
                new() { Name = "Bananas", Amount = 1.20m },
                new() { Name = null, Amount = 9.99m },
                new() { Name = "Coupon", Amount = -1.005m },
            },
            Note = "One line was unreadable.",
        });

        var reading = await ReadAsync();

        Assert.True(reading.Readable);
        Assert.Equal("Corner Grocery", reading.Merchant);
        Assert.Equal(December3, reading.Date);
        Assert.Equal(47.49m, reading.Total);
        Assert.Equal(SpendingCategory.Groceries, reading.Category);
        Assert.Equal(new[] { "Bananas", "Coupon" }, reading.Items.Select(i => i.Name));
        Assert.Equal(-1.01m, reading.Items[1].Amount);
        Assert.Equal("One line was unreadable.", reading.Note);
        Assert.Empty(reading.PossibleDuplicates);
    }

    [Fact]
    public async Task The_category_crosses_the_wire_as_a_number()
    {
        Reader.Returns(new RawReceiptReading { Merchant = "Cafe", Total = 5m, Category = "Dining" });

        var response = await Client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
        var json = await response.Content.ReadAsStringAsync();

        Assert.Contains($"\"category\":{(int)SpendingCategory.Dining}", json);
    }

    [Theory]
    [InlineData("Pets")]
    [InlineData("Gas & Transport")]
    [InlineData(null)]
    public async Task A_category_that_is_not_one_of_the_13_becomes_Other(string? category)
    {
        Reader.Returns(new RawReceiptReading { Merchant = "Somewhere", Total = 5m, Category = category });

        var reading = await ReadAsync();

        Assert.Equal(SpendingCategory.Other, reading.Category);
    }

    [Fact]
    public async Task The_reader_is_handed_every_photo_in_the_order_sent()
    {
        await ReadAsync(photos: 3);

        var images = Assert.Single(Reader.Calls);
        Assert.Equal(3, images.Count);

        for (var i = 0; i < images.Count; i++)
        {
            Assert.Equal("image/jpeg", images[i].ContentType);
            Assert.Equal(TestPhotos.Bytes((byte)(i + 1)), images[i].Bytes);
        }
    }

    [Fact]
    public async Task Reading_stores_nothing()
    {
        await ReadAsync(photos: 2);

        Assert.Empty(await Fixture.ReadExpensesAsync());
        Assert.Equal(0, await Fixture.QueryScalarAsync<int>(
            "SELECT COUNT(*)::int AS \"Value\" FROM \"ReceiptPhotos\""));
    }

    // -- No reading ---------------------------------------------------------------

    [Theory]
    [InlineData("Receipt reading isn't set up on this server.")]
    [InlineData("Reading the receipt took too long.")]
    public async Task A_reader_that_fails_is_a_200_that_says_why(string reason)
    {
        Reader.Fails(reason);

        var reading = await ReadAsync();

        Assert.False(reading.Readable);
        Assert.Equal(reason, reading.Note);
        Assert.Null(reading.Merchant);
        Assert.Null(reading.Date);
        Assert.Null(reading.Total);
        Assert.Equal(SpendingCategory.Other, reading.Category);
        Assert.Empty(reading.Items);
        Assert.Empty(reading.PossibleDuplicates);
    }

    [Fact]
    public async Task A_reader_that_throws_is_still_a_200()
    {
        Reader.Respond = _ => throw new InvalidOperationException("the model fell over");

        var reading = await ReadAsync();

        Assert.False(reading.Readable);
        Assert.Equal(ReceiptReadings.CouldNotRead, reading.Note);
    }

    [Fact]
    public async Task A_reading_with_nothing_useful_in_it_is_not_readable()
    {
        Reader.Returns(new RawReceiptReading { Date = "2026-12-03", Note = "This is a photo of a cat." });

        var reading = await ReadAsync();

        Assert.False(reading.Readable);
        Assert.Equal("This is a photo of a cat.", reading.Note);
    }

    // -- Possible duplicates ------------------------------------------------------

    [Fact]
    public async Task Expenses_with_the_same_total_within_three_days_either_side_are_possible_duplicates()
    {
        // The default reading: Corner Grocery, 3 December, 47.49.
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Three before", December3.AddDays(-3), total: 47.49m),
            Fixture.Purchase("Same day", December3, total: 47.49m),
            Fixture.Purchase("Three after", December3.AddDays(3), total: 47.49m));

        var reading = await ReadAsync();

        // Newest first.
        Assert.Equal(
            new[] { "Three after", "Same day", "Three before" },
            reading.PossibleDuplicates.Select(d => d.Merchant));

        var first = reading.PossibleDuplicates[0];
        Assert.True(first.Id > 0);
        Assert.Equal(December3.AddDays(3), first.Date);
        Assert.Equal(47.49m, first.Total);
    }

    [Fact]
    public async Task Nothing_outside_the_window_or_with_another_total_is_a_duplicate()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Four before", December3.AddDays(-4), total: 47.49m),
            Fixture.Purchase("Four after", December3.AddDays(4), total: 47.49m),
            Fixture.Purchase("A cent less", December3, total: 47.48m),
            Fixture.Purchase("A cent more", December3, total: 47.50m));

        var reading = await ReadAsync();

        Assert.Empty(reading.PossibleDuplicates);
    }

    [Fact]
    public async Task At_most_three_duplicates_come_back_the_newest_ones()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Dec 1", December3.AddDays(-2), total: 47.49m),
            Fixture.Purchase("Dec 2", December3.AddDays(-1), total: 47.49m),
            Fixture.Purchase("Dec 3", December3, total: 47.49m),
            Fixture.Purchase("Dec 4", December3.AddDays(1), total: 47.49m));

        var reading = await ReadAsync();

        Assert.Equal(new[] { "Dec 4", "Dec 3", "Dec 2" }, reading.PossibleDuplicates.Select(d => d.Merchant));
    }

    [Fact]
    public async Task Another_users_expense_is_never_a_duplicate_of_mine()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Theirs", December3, total: 47.49m, ownerId: Fixture.OtherOwnerId));

        var reading = await ReadAsync();

        Assert.Empty(reading.PossibleDuplicates);
    }

    [Theory]
    [InlineData(null, "47.49")]
    [InlineData("2026-12-03", null)]
    public async Task Without_both_a_date_and_a_total_nothing_is_looked_for(string? date, string? total)
    {
        await Fixture.SaveExpensesAsync(Fixture.Purchase("Same day", December3, total: 47.49m));

        Reader.Returns(new RawReceiptReading
        {
            Merchant = "Corner Grocery",
            Date = date,
            Total = total is null ? null : decimal.Parse(total, CultureInfo.InvariantCulture),
        });

        var reading = await ReadAsync();

        Assert.True(reading.Readable);
        Assert.Empty(reading.PossibleDuplicates);
    }

    // -- The upload rules, here too -----------------------------------------------

    private async Task AssertRefusedAsync(HttpContent form, string message)
    {
        var response = await Client.PostAsync(Routes.ReceiptRead, form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(message, await response.Content.ReadAsStringAsync());

        // Refused before the model was asked anything.
        Assert.Empty(Reader.Calls);
    }

    [Fact]
    public Task A_form_with_no_photos_is_refused() =>
        AssertRefusedAsync(
            new MultipartFormDataContent { { new StringContent("no photo here"), "note" } },
            ImageUploadRules.NoPhotosMessage);

    [Fact]
    public Task Five_photos_are_refused() =>
        AssertRefusedAsync(TestPhotos.Jpegs(5), ImageUploadRules.TooManyMessage);

    [Fact]
    public Task Four_photos_are_read() => ReadAsync(photos: 4);

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/gif")]
    public Task Anything_but_jpeg_png_or_webp_is_refused(string contentType) =>
        AssertRefusedAsync(
            TestPhotos.Form(new[] { (contentType, TestPhotos.Bytes()) }),
            ImageUploadRules.WrongTypeMessage);

    [Fact]
    public Task A_photo_over_5_MB_is_refused() =>
        AssertRefusedAsync(
            TestPhotos.Form(new[] { (TestPhotos.Jpeg, TestPhotos.Bytes(length: (int)ImageUploadRules.MaxBytes + 1)) }),
            ImageUploadRules.TooBigMessage);

    // -- Who may ------------------------------------------------------------------

    [Fact]
    public async Task Reading_needs_a_token()
    {
        var response = await Fixture.AnonymousClient.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(Reader.Calls);
    }
}
```

`tests/BillsMinimalApi.Tests/ReceiptReadLimitTests.cs`:

```csharp
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BillsMinimalApi.Dtos;
using Microsoft.AspNetCore.Mvc.Testing;

namespace BillsMinimalApi.Tests;

/// <summary>
/// The receipt-read budget, against a host of this class's own with a limit
/// small enough to reach — the arrangement <see cref="RateLimitTests"/> uses,
/// for the reason given there.
/// <para>
/// Unlike the limits tested there, this one is counted per signed-in user, so
/// the tests sign in: the two accounts the fixture registered live in the
/// database both hosts share, and this host mints tokens of its own for them.
/// </para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ReceiptReadLimitTests : IAsyncLifetime
{
    private const int ReadLimit = 2;

    private readonly PostgresApiFixture _fixture;

    private WebApplicationFactory<Program>? _factory;

    public ReceiptReadLimitTests(PostgresApiFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        // Per test, so each starts with a full budget — see RateLimitTests.
        Environment.SetEnvironmentVariable(
            "RateLimiting__ReceiptReads__PermitLimit", ReadLimit.ToString(CultureInfo.InvariantCulture));

        _fixture.ReceiptReader.Reset();
        _factory = PostgresApiFixture.WithReceiptReader(new WebApplicationFactory<Program>(), _fixture.ReceiptReader);

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        // Back to the fixture's value before the next class builds a host.
        Environment.SetEnvironmentVariable("RateLimiting__ReceiptReads__PermitLimit", "1000000");
    }

    private async Task<HttpClient> SignInAsync(string email)
    {
        var client = _factory!.CreateClient();

        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest
        {
            Email = email,
            Password = PostgresApiFixture.Password,
        });

        response.EnsureSuccessStatusCode();
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        return client;
    }

    private static Task<HttpResponseMessage> ReadAsync(HttpClient client) =>
        client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));

    [Fact]
    public async Task Reads_past_the_limit_are_refused_and_the_model_is_not_asked()
    {
        var client = await SignInAsync(PostgresApiFixture.UserEmail);

        for (var i = 0; i < ReadLimit; i++)
        {
            using var allowed = await ReadAsync(client);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var refused = await ReadAsync(client);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(ReadLimit, _fixture.ReceiptReader.Calls.Count);
    }

    [Fact]
    public async Task A_refusal_is_a_problem_document_that_says_how_long_to_wait()
    {
        var client = await SignInAsync(PostgresApiFixture.UserEmail);

        for (var i = 0; i < ReadLimit; i++)
        {
            using var allowed = await ReadAsync(client);
        }

        using var refused = await ReadAsync(client);

        Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(refused.Headers.RetryAfter?.Delta);
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 3600);
    }

    [Fact]
    public async Task One_users_reads_do_not_spend_anothers_budget()
    {
        var first = await SignInAsync(PostgresApiFixture.UserEmail);
        var second = await SignInAsync(PostgresApiFixture.OtherUserEmail);

        for (var i = 0; i < ReadLimit; i++)
        {
            using var allowed = await ReadAsync(first);
        }

        using var refused = await ReadAsync(first);
        using var stillAllowed = await ReadAsync(second);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, stillAllowed.StatusCode);
    }

    [Fact]
    public async Task The_limit_is_on_reading_only()
    {
        var client = await SignInAsync(PostgresApiFixture.UserEmail);

        for (var i = 0; i < ReadLimit + 1; i++)
        {
            using var read = await ReadAsync(client);
        }

        using var elsewhere = await client.GetAsync(Routes.Expenses);

        Assert.Equal(HttpStatusCode.OK, elsewhere.StatusCode);
    }
}
```

- [ ] **Step 3: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ReceiptRead"`
Expected: the build fails with `error CS0246: The type or namespace name 'IReceiptReader' could not be found` (and the same for `ReceiptImage` and `ReceiptReaderResult`).

- [ ] **Step 4: Write the reader seam and register the reader there is so far**

`BillsMinimalApi/Receipts/IReceiptReader.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Receipts;

/// <summary>One photo of a receipt, as it was uploaded.</summary>
/// <param name="ContentType"><c>image/jpeg</c>, <c>image/png</c> or
/// <c>image/webp</c> — already checked by <see cref="ImageUploadRules"/>.</param>
public sealed record ReceiptImage(string ContentType, byte[] Bytes);

/// <summary>
/// What a reader came back with: the model's raw reading, or the reason there
/// is none. The token counts and the model are for the log line only, and a
/// reader that has none leaves them null.
/// </summary>
public sealed record ReceiptReaderResult(
    RawReceiptReading? Reading,
    string? FailureReason,
    string? Model = null,
    long? InputTokens = null,
    long? OutputTokens = null)
{
    public static ReceiptReaderResult Read(
        RawReceiptReading reading,
        string? model = null,
        long? inputTokens = null,
        long? outputTokens = null) =>
        new(reading, null, model, inputTokens, outputTokens);

    public static ReceiptReaderResult Failed(
        string reason,
        string? model = null,
        long? inputTokens = null,
        long? outputTokens = null) =>
        new(null, reason, model, inputTokens, outputTokens);
}

/// <summary>
/// Reads the photos of one receipt. The seam between the read route and the
/// model: the route knows nothing about who does the reading, and the tests
/// put a fake here so none of them calls a model.
/// </summary>
public interface IReceiptReader
{
    /// <summary>
    /// Reads <paramref name="images"/> — one receipt, in order — and returns
    /// what was read or why nothing was. Failing is an answer, not an
    /// exception: a refusal, a timeout and an API error all come back as
    /// <see cref="ReceiptReaderResult.Failed"/>.
    /// </summary>
    Task<ReceiptReaderResult> ReadAsync(IReadOnlyList<ReceiptImage> images, CancellationToken cancellationToken);
}

/// <summary>
/// The reader when there is no API key: every reading fails, politely. The
/// rest of the feature still works — the form opens empty with the photos, and
/// they are stored with the expense.
/// </summary>
public sealed class UnconfiguredReceiptReader : IReceiptReader
{
    public Task<ReceiptReaderResult> ReadAsync(
        IReadOnlyList<ReceiptImage> images,
        CancellationToken cancellationToken) =>
        Task.FromResult(ReceiptReaderResult.Failed(ReceiptReadings.NotSetUp));
}
```

`BillsMinimalApi/Receipts/ReceiptSetup.cs`:

```csharp
namespace BillsMinimalApi.Receipts;

public static class ReceiptSetup
{
    /// <summary>Registers whatever reads receipts.</summary>
    public static IServiceCollection AddReceiptReading(this IServiceCollection services)
    {
        services.AddSingleton<IReceiptReader, UnconfiguredReceiptReader>();

        return services;
    }
}
```

- [ ] **Step 5: Write the per-user limiter**

`BillsMinimalApi/RateLimiting/RateLimitOptions.cs`:

```diff
--- a/BillsMinimalApi/RateLimiting/RateLimitOptions.cs
+++ b/BillsMinimalApi/RateLimiting/RateLimitOptions.cs
@@ -38,8 +38,17 @@ public sealed class RateLimitOptions
     /// </para>
     /// </summary>
     public WindowOptions Ready { get; set; } = new() { PermitLimit = 60, WindowSeconds = 60 };
 
+    /// <summary>
+    /// Receipt reads, per signed-in user rather than per IP: each one is a
+    /// paid call to a model. Thirty an hour is more receipts than anyone
+    /// collects in an hour and a ceiling of well under a dollar on what a
+    /// runaway client can spend. Enforced by <see cref="ReceiptReadLimiter"/>,
+    /// not by the middleware — see there for why.
+    /// </summary>
+    public WindowOptions ReceiptReads { get; set; } = new() { PermitLimit = 30, WindowSeconds = 3600 };
+
     public sealed class WindowOptions
     {
         public int PermitLimit { get; set; }
 
```

`BillsMinimalApi/RateLimiting/ReceiptReadLimiter.cs`:

```csharp
using System.Globalization;
using System.Threading.RateLimiting;
using BillsMinimalApi.Auth;

namespace BillsMinimalApi.RateLimiting;

/// <summary>
/// How many receipts one user may have read in an hour. Reading is the only
/// thing this API does that costs money per call, so it has a budget of its
/// own, counted per signed-in user.
/// <para>
/// Not one of the policies in <see cref="RateLimitSetup"/>, and it cannot be:
/// <c>UseRateLimiter</c> runs before authentication — deliberately, see
/// Program.cs — so a policy there cannot know who is asking and could only
/// count per IP. This one runs as an endpoint filter, after the token has been
/// checked, and counts against the user id.
/// </para>
/// </summary>
public sealed class ReceiptReadLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter;

    public ReceiptReadLimiter(IConfiguration configuration)
    {
        var limits = new RateLimitOptions();
        configuration.GetSection(RateLimitOptions.SectionName).Bind(limits);

        // A fixed window: this is a spending cap rather than a defence, so the
        // boundary burst a sliding window prevents does not matter, and a fixed
        // window is the shape that can say how long is left.
        _limiter = PartitionedRateLimiter.Create<string, string>(userId =>
            RateLimitPartition.GetFixedWindowLimiter(userId, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.ReceiptReads.PermitLimit,
                Window = limits.ReceiptReads.Window,
                QueueLimit = 0,
            }));
    }

    public RateLimitLease Acquire(string userId) => _limiter.AttemptAcquire(userId);

    public void Dispose() => _limiter.Dispose();
}

/// <summary>
/// Applies <see cref="ReceiptReadLimiter"/> to an endpoint: over the limit is a
/// 429 problem document with <c>Retry-After</c>, the same shape
/// <see cref="RateLimitSetup"/> answers with.
/// </summary>
public sealed class ReceiptReadLimitFilter : IEndpointFilter
{
    private readonly ReceiptReadLimiter _limiter;

    public ReceiptReadLimitFilter(ReceiptReadLimiter limiter) => _limiter = limiter;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;

        // Authorization has already run, so there is an id. The fallback keeps
        // the limiter fail-closed if that ever stops being true: everyone
        // without an id would share one budget rather than have none.
        var userId = http.RequestServices.GetRequiredService<ICurrentUser>().Id ?? "anonymous";

        using var lease = _limiter.Acquire(userId);

        if (lease.IsAcquired)
        {
            return await next(context);
        }

        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        return Results.Problem(
            title: "Too many requests.",
            detail: "You have read too many receipts in the last hour. Try again later.",
            statusCode: StatusCodes.Status429TooManyRequests);
    }
}
```

`BillsMinimalApi/appsettings.json`:

```diff
--- a/BillsMinimalApi/appsettings.json
+++ b/BillsMinimalApi/appsettings.json
@@ -63,8 +63,15 @@
     // the app costs and far below what scripting it does.
     "Global": {
       "PermitLimit": 300,
       "WindowSeconds": 60
+    },
+
+    // Receipt reads only, and the one limit counted per signed-in user rather
+    // than per IP: each read is a paid call to a model. Thirty an hour.
+    "ReceiptReads": {
+      "PermitLimit": 30,
+      "WindowSeconds": 3600
     }
   },
 
   "AllowedHosts": "*"
```

- [ ] **Step 6: Write the duplicates lookup and the read route, and wire them up**

`BillsMinimalApi/Queries/ExpenseQueryable.cs`:

```diff
--- a/BillsMinimalApi/Queries/ExpenseQueryable.cs
+++ b/BillsMinimalApi/Queries/ExpenseQueryable.cs
@@ -54,8 +54,45 @@ public static class ExpenseQueryable
             EF.Functions.ILike(e.Merchant, pattern, LikePattern.EscapeCharacter)
             || e.Items.Any(i => EF.Functions.ILike(i.Name, pattern, LikePattern.EscapeCharacter)));
     }
 
+    /// <summary>How many days either side of a receipt's date an expense with
+    /// the same total still looks like the same purchase.</summary>
+    public const int DuplicateWindowDays = 3;
+
+    public const int MaxDuplicates = 3;
+
+    /// <summary>
+    /// Expenses that may already record this receipt: the same total, dated
+    /// within three days either side, newest first, three at most. The total
+    /// has to match to the cent — a near miss is a different purchase — and
+    /// the store is not compared, because the model's spelling of it rarely
+    /// matches what was typed by hand.
+    /// </summary>
+    public static Task<List<ReceiptDuplicate>> PossibleDuplicatesOfAsync(
+        this IQueryable<Expense> expenses,
+        DateTime date,
+        decimal total,
+        CancellationToken cancellationToken = default)
+    {
+        var from = date.Date.AddDays(-DuplicateWindowDays);
+        var to = date.Date.AddDays(DuplicateWindowDays);
+
+        return expenses
+            .AsNoTracking()
+            .Where(e => e.Total == total && e.Date >= from && e.Date <= to)
+            .Newest()
+            .Take(MaxDuplicates)
+            .Select(e => new ReceiptDuplicate
+            {
+                Id = e.Id,
+                Merchant = e.Merchant,
+                Date = e.Date,
+                Total = e.Total,
+            })
+            .ToListAsync(cancellationToken);
+    }
+
     /// <summary>Newest first, with the id as a tiebreak so two purchases on one
     /// day always come back in the same order.</summary>
     public static IOrderedQueryable<Expense> Newest(this IQueryable<Expense> expenses) =>
         expenses.OrderByDescending(e => e.Date).ThenByDescending(e => e.Id);
```

`BillsMinimalApi/Endpoints/ReceiptEndpoints.cs`:

```csharp
using System.Diagnostics;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Queries;
using BillsMinimalApi.RateLimiting;
using BillsMinimalApi.Receipts;

namespace BillsMinimalApi.Endpoints;

public static class ReceiptEndpoints
{
    public const string ReadRoute = "/restapi/receipts/read";

    public static void MapReceiptEndpoints(this IEndpointRouteBuilder app)
    {
        // READ A RECEIPT
        //
        // Stores nothing. The photos go to the reader and are forgotten; what
        // comes back fills the add-expense form, and only saving that form
        // creates anything. So cancelling leaves nothing behind.
        //
        // Always 200 once the photos pass the upload rules: a model that is not
        // set up, timed out, declined or made no sense of the picture is an
        // answer the page handles (readable: false, with the reason), not an
        // error.
        //
        // DisableAntiforgery for the reason given on the photo upload route.
        app.MapPost(ReadRoute, async (
            IFormFileCollection files,
            IReceiptReader reader,
            AppDbContext db,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            var photos = files.GetFiles(ImageUploadRules.FieldName);

            if (ImageUploadRules.Check(photos) is { } problem)
                return Results.BadRequest(problem);

            var images = new List<ReceiptImage>(photos.Count);

            foreach (var photo in photos)
            {
                images.Add(new ReceiptImage(
                    ImageUploadRules.NormalizeType(photo.ContentType)!,
                    await ImageUploadRules.ReadAsync(photo, cancellationToken)));
            }

            var logger = loggers.CreateLogger("BillsMinimalApi.Receipts");
            var clock = Stopwatch.StartNew();
            ReceiptReaderResult result;

            try
            {
                result = await reader.ReadAsync(images, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // A reader is meant to return its failures. This is the net
                // under one that does not, so that reading can never be a 500.
                // The type only: an exception message could quote the receipt.
                logger.LogWarning("Receipt reader threw {ExceptionType}", ex.GetType().Name);
                result = ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead);
            }

            var reading = result.Reading is { } raw
                ? ReceiptReadings.FromRaw(raw)
                : ReceiptReadings.Unreadable(result.FailureReason);

            if (reading is { Readable: true, Date: { } date, Total: { } total })
            {
                reading.PossibleDuplicates = await db.Expenses.PossibleDuplicatesOfAsync(date, total, cancellationToken);
            }

            // Numbers about the call, never anything the receipt said.
            logger.LogInformation(
                "Receipt read: {Photos} photos, model {Model}, {InputTokens} input tokens, "
                + "{OutputTokens} output tokens, {DurationMs} ms, readable {Readable}",
                images.Count, result.Model, result.InputTokens, result.OutputTokens,
                clock.ElapsedMilliseconds, reading.Readable);

            return Results.Ok(reading);
        })
        .DisableAntiforgery()
        .AddEndpointFilter<ReceiptReadLimitFilter>()
        .WithTags("Receipts");
    }
}
```

`BillsMinimalApi/Program.cs`:

```diff
--- a/BillsMinimalApi/Program.cs
+++ b/BillsMinimalApi/Program.cs
@@ -5,8 +5,9 @@ using BillsMinimalApi.Data;
 using BillsMinimalApi.Endpoints;
 using BillsMinimalApi.Logging;
 using BillsMinimalApi.Models;
 using BillsMinimalApi.RateLimiting;
+using BillsMinimalApi.Receipts;
 using Microsoft.AspNetCore.Authentication.JwtBearer;
 using Microsoft.AspNetCore.Authorization;
 using Microsoft.AspNetCore.Identity;
 using Microsoft.EntityFrameworkCore;
@@ -58,8 +59,15 @@ builder.Services.AddAppHealthChecks();
 // A loose limit over everything, a tight one on sign-in, and one the readiness
 // probe keeps to itself. See RateLimitSetup.
 builder.Services.AddAppRateLimiter(builder.Configuration);
 
+// The receipt-read budget, counted per user. A singleton because it holds the
+// counters. See ReceiptReadLimiter for why it is not one of the policies above.
+builder.Services.AddSingleton<ReceiptReadLimiter>();
+
+// Whatever reads receipts. See ReceiptSetup.
+builder.Services.AddReceiptReading();
+
 // CORS for browser callers on another origin. The Blazor app in this repo is
 // not one of them — it is Blazor Server, so its HTTP calls originate inside the
 // container and never meet a preflight. This is here for the clients that are
 // not in this repo: a page on another host, a fetch() from a notebook, Swagger
@@ -280,8 +288,9 @@ app.MapHealthEndpoints();
 app.MapAuthEndpoints();
 app.MapBillEndpoints();
 app.MapExpenseEndpoints();
 app.MapReceiptPhotoEndpoints();
+app.MapReceiptEndpoints();
 
 app.Run();
 
 // Exposed so WebApplicationFactory<Program> in the test project can find the
```

- [ ] **Step 7: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ReceiptRead"`
Expected: `Passed!  - Failed: 0, Passed: 28` (24 in `ReceiptReadTests`, 4 in `ReceiptReadLimitTests`).

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: `Passed!  - Failed: 0, Passed: 293` (265 before, 28 new).

- [ ] **Step 8: Commit**

```bash
git add BillsMinimalApi/Receipts/IReceiptReader.cs BillsMinimalApi/Receipts/ReceiptSetup.cs BillsMinimalApi/RateLimiting/ReceiptReadLimiter.cs BillsMinimalApi/RateLimiting/RateLimitOptions.cs BillsMinimalApi/Endpoints/ReceiptEndpoints.cs BillsMinimalApi/Queries/ExpenseQueryable.cs BillsMinimalApi/appsettings.json BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/FakeReceiptReader.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/ReceiptReadTests.cs tests/BillsMinimalApi.Tests/ReceiptReadLimitTests.cs
git commit -m "Add the route that reads a receipt, warns of a likely duplicate, and caps reads at thirty an hour for each user" -- BillsMinimalApi/Receipts/IReceiptReader.cs BillsMinimalApi/Receipts/ReceiptSetup.cs BillsMinimalApi/RateLimiting/ReceiptReadLimiter.cs BillsMinimalApi/RateLimiting/RateLimitOptions.cs BillsMinimalApi/Endpoints/ReceiptEndpoints.cs BillsMinimalApi/Queries/ExpenseQueryable.cs BillsMinimalApi/appsettings.json BillsMinimalApi/Program.cs tests/BillsMinimalApi.Tests/FakeReceiptReader.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/ReceiptReadTests.cs tests/BillsMinimalApi.Tests/ReceiptReadLimitTests.cs
```

---

### Task 5: The reader that asks Claude

**Files:**
- Modify: `BillsMinimalApi/BillsMinimalApi.csproj` (the `Anthropic` package)
- Create: `BillsMinimalApi/Receipts/ReceiptOptions.cs`
- Create: `BillsMinimalApi/Receipts/ReceiptRequest.cs`
- Create: `BillsMinimalApi/Receipts/ClaudeReceiptReader.cs`
- Modify: `BillsMinimalApi/Receipts/ReceiptSetup.cs`
- Modify: `BillsMinimalApi/Program.cs`
- Modify: `BillsMinimalApi/appsettings.json`
- Modify: `docker-compose.yml`
- Test: `tests/BillsMinimalApi.UnitTests/ReceiptRequestTests.cs`

**Interfaces:**
- Consumes:
  - From Task 1 (`BillsMinimalApi.Contracts`): `RawReceiptReading { string? Merchant; string? Date; decimal? Total; string? Category; List<RawReceiptItem>? Items; string? Note }`, `RawReceiptItem { string? Name; decimal? Amount }`, `ReceiptReadings.CouldNotRead`, `ReceiptReadings.NotSetUp`; `SpendingCategory`, `SpendingCategories.All`.
  - From Task 4 (`BillsMinimalApi.Receipts`): `ReceiptImage(string ContentType, byte[] Bytes)`, `ReceiptReaderResult.Read(RawReceiptReading reading, string? model = null, long? inputTokens = null, long? outputTokens = null)`, `ReceiptReaderResult.Failed(string reason, string? model = null, long? inputTokens = null, long? outputTokens = null)`, `IReceiptReader.ReadAsync(IReadOnlyList<ReceiptImage> images, CancellationToken cancellationToken)`, `UnconfiguredReceiptReader`, and `ReceiptSetup.AddReceiptReading(this IServiceCollection services)`, which this task replaces.
- Produces, in `BillsMinimalApi.Receipts`:
  - `sealed class ReceiptOptions { const string SectionName = "Receipts"; const string ApiKeyVariable = "ANTHROPIC_API_KEY"; string Model = "claude-sonnet-5-5" }`.
  - `static class ReceiptRequest`: `const string FallbackBeta = "server-side-fallback-2026-07-01"`, `const int MaxTokens = 16000`, `const string Instructions`, `static IReadOnlyDictionary<string, JsonElement> Schema`, `static Anthropic.Models.Beta.Messages.MessageCreateParams Build(string model, IReadOnlyList<ReceiptImage> images)`, `static RawReceiptReading? Parse(string? json)`.
  - `sealed class ClaudeReceiptReader : IReceiptReader` with constructor `(AnthropicClient client, IOptions<ReceiptOptions> options, ILogger<ClaudeReceiptReader> logger)`, `static readonly TimeSpan Timeout` (60 s), `const string DeclinedMessage`, `const string TimedOutMessage`.
  - `ReceiptSetup.AddReceiptReading(this IServiceCollection services, IConfiguration configuration)`.

**Constraints that apply here:**
- The only new package is `Anthropic`, version `13.18.0`, in `BillsMinimalApi` only.
- **Never call the API from this task**: no key, no network call to Anthropic, no spending. The unit tests build the request and never send it. `ClaudeReceiptReader.ReadAsync` is exercised for the first time in Task 9, by the controller with the owner.
- Do not change the SDK calls below from memory. Every one of them was compiled against `Anthropic` 13.18.0, and the names are not guessable (`MediaType.ImageWebP`, `new Default()` for `fallbacks: "default"`, `MessageCreateParams` with no `Beta` prefix while the blocks have one). If the package version you get differs and something does not compile, stop and report rather than adapting it.
- The request the spec fixes: model from `Receipts:Model` (default `claude-sonnet-5-5`); the images in order as base64 image blocks, then the instructions; structured outputs with a JSON schema whose category is an enum of the 13 member names; effort `low`; `max_tokens` 16000; a 60-second timeout; `fallbacks: "default"` with beta `server-side-fallback-2026-07-01`. `stop_reason` is checked for `refusal` before the content is read. Thinking is left alone (on this model `disabled` is a 400), and there is no tool and no `tool_choice` (forced `tool_choice` is a 400).
- `ANTHROPIC_API_KEY` is read from the environment only and never appears in a committed file. A refusal, a timeout, an API error and a missing key all come back as a failed result with a sentence — never as an exception.
- Logged: nothing a receipt said. On a failure, the HTTP status and request id, or the exception's type name — never its message.

- [ ] **Step 1: Add the package**

Run: `dotnet add BillsMinimalApi/BillsMinimalApi.csproj package Anthropic --version 13.18.0`
Expected: `PackageReference for package 'Anthropic' version '13.18.0' added to file …/BillsMinimalApi.csproj`, and this line in the csproj's first `<ItemGroup>`:

```xml
    <PackageReference Include="Anthropic" Version="13.18.0" />
```

Run: `dotnet build BillsMinimalApi/BillsMinimalApi.sln`
Expected: `Build succeeded.` with `0 Warning(s)`. The unit test project reaches the package through its reference to the API project; nothing is added to it.

- [ ] **Step 2: Write the failing tests**

They check the request as the JSON that would go on the wire. The SDK's request types print themselves as that JSON (`ToString()`), which is what the tests parse.

`tests/BillsMinimalApi.UnitTests/ReceiptRequestTests.cs`:

```csharp
using System.Text.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Receipts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The request sent to the model, checked as the JSON that goes on the wire —
/// built here and never sent, so none of this needs a key or a network.
/// </summary>
public sealed class ReceiptRequestTests
{
    private static readonly ReceiptImage First = new("image/jpeg", new byte[] { 1, 2, 3 });

    private static readonly ReceiptImage Second = new("image/png", new byte[] { 4, 5, 6 });

    private static readonly ReceiptImage Third = new("image/webp", new byte[] { 7, 8, 9 });

    /// <summary>The user message's content blocks, as sent.</summary>
    private static List<JsonElement> ContentOf(params ReceiptImage[] images)
    {
        var request = ReceiptRequest.Build("claude-sonnet-5-5", images);
        var message = JsonDocument.Parse(Assert.Single(request.Messages).ToString()!).RootElement;

        Assert.Equal("user", message.GetProperty("role").GetString());

        return message.GetProperty("content").EnumerateArray().ToList();
    }

    private static JsonElement OutputConfig() =>
        JsonDocument.Parse(ReceiptRequest.Build("claude-sonnet-5-5", new[] { First }).OutputConfig!.ToString()!).RootElement;

    [Fact]
    public void The_images_come_first_in_the_order_given_and_the_instructions_last()
    {
        var content = ContentOf(First, Second, Third);

        Assert.Equal(new[] { "image", "image", "image", "text" }, content.Select(b => b.GetProperty("type").GetString()));

        var sources = content.Take(3).Select(b => b.GetProperty("source")).ToList();

        Assert.All(sources, source => Assert.Equal("base64", source.GetProperty("type").GetString()));
        Assert.Equal(
            new[] { "image/jpeg", "image/png", "image/webp" },
            sources.Select(source => source.GetProperty("media_type").GetString()));
        Assert.Equal(
            new[] { First, Second, Third }.Select(image => Convert.ToBase64String(image.Bytes)),
            sources.Select(source => source.GetProperty("data").GetString()));

        Assert.Equal(ReceiptRequest.Instructions, content[3].GetProperty("text").GetString());
    }

    [Fact]
    public void One_photo_is_one_image_and_the_instructions()
    {
        Assert.Equal(2, ContentOf(First).Count);
    }

    [Fact]
    public void The_model_is_the_one_asked_for()
    {
        var request = ReceiptRequest.Build("claude-some-other-model", new[] { First });

        Assert.Equal("claude-some-other-model", (string)request.Model);
    }

    [Fact]
    public void The_token_limit_is_16000()
    {
        Assert.Equal(16000, ReceiptRequest.Build("claude-sonnet-5-5", new[] { First }).MaxTokens);
    }

    [Fact]
    public void Effort_is_low()
    {
        Assert.Equal("low", OutputConfig().GetProperty("effort").GetString());
    }

    [Fact]
    public void Refusal_fallbacks_are_the_default_ones_behind_their_beta()
    {
        var request = ReceiptRequest.Build("claude-sonnet-5-5", new[] { First });

        Assert.Equal("\"default\"", request.Fallbacks!.ToString());
        Assert.Equal(new[] { "server-side-fallback-2026-07-01" }, request.Betas!.Select(beta => beta.Raw()));
    }

    [Fact]
    public void The_answer_is_held_to_a_json_schema()
    {
        var format = OutputConfig().GetProperty("format");

        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.Equal("object", format.GetProperty("schema").GetProperty("type").GetString());
    }

    [Fact]
    public void The_schemas_category_is_exactly_the_13_member_names()
    {
        var category = OutputConfig().GetProperty("format").GetProperty("schema")
            .GetProperty("properties").GetProperty("category");

        var allowed = category.GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).ToList();

        Assert.Equal("string", category.GetProperty("type").GetString());
        Assert.Equal(13, allowed.Count);
        Assert.Equal(Enum.GetNames<SpendingCategory>().Order(), allowed.Order());
    }

    [Fact]
    public void Every_object_in_the_schema_is_closed_and_requires_all_its_properties()
    {
        // Structured outputs refuses a schema that does not do both.
        var schema = OutputConfig().GetProperty("format").GetProperty("schema");
        var item = schema.GetProperty("properties").GetProperty("items").GetProperty("items");

        foreach (var obj in new[] { schema, item })
        {
            Assert.False(obj.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(
                obj.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(),
                obj.GetProperty("required").EnumerateArray().Select(r => r.GetString()!).Order());
        }

        Assert.Equal(
            new[] { "category", "date", "items", "merchant", "note", "total" },
            schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
    }

    [Fact]
    public void The_instructions_name_every_category_by_member_name()
    {
        foreach (var name in Enum.GetNames<SpendingCategory>())
        {
            Assert.Contains($"- {name}: ", ReceiptRequest.Instructions);
        }
    }

    [Fact]
    public void The_instructions_cover_what_the_spec_fixes()
    {
        Assert.Contains("YYYY-MM-DD", ReceiptRequest.Instructions);
        Assert.Contains("amount actually charged", ReceiptRequest.Instructions);
        Assert.Contains("negative amount", ReceiptRequest.Instructions);
        Assert.Contains("Never guess", ReceiptRequest.Instructions);
        Assert.Contains("parts of the same receipt, in order", ReceiptRequest.Instructions);
    }

    [Fact]
    public void An_answer_that_follows_the_schema_parses()
    {
        var reading = ReceiptRequest.Parse("""
            {
              "merchant": "Corner Grocery",
              "date": "2026-12-03",
              "total": 47.49,
              "category": "Groceries",
              "items": [
                { "name": "Bananas", "amount": 1.2 },
                { "name": "Smudged", "amount": null }
              ],
              "note": null
            }
            """);

        Assert.NotNull(reading);
        Assert.Equal("Corner Grocery", reading.Merchant);
        Assert.Equal("2026-12-03", reading.Date);
        Assert.Equal(47.49m, reading.Total);
        Assert.Equal("Groceries", reading.Category);
        Assert.Equal(2, reading.Items!.Count);
        Assert.Equal(1.2m, reading.Items[0].Amount);
        Assert.Null(reading.Items[1].Amount);
        Assert.Null(reading.Note);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("I can't read this.")]
    [InlineData("{ \"merchant\": \"Cut off at the token li")]
    public void An_answer_that_is_not_the_json_asked_for_is_no_reading(string? answer)
    {
        Assert.Null(ReceiptRequest.Parse(answer));
    }

    [Fact]
    public async Task With_no_key_reading_says_it_is_not_set_up()
    {
        var result = await new UnconfiguredReceiptReader().ReadAsync(new[] { First }, CancellationToken.None);

        Assert.Null(result.Reading);
        Assert.Equal("Receipt reading isn't set up on this server.", result.FailureReason);
    }
}
```

- [ ] **Step 3: Run them to see them fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: the build fails with `error CS0103: The name 'ReceiptRequest' does not exist in the current context`.

- [ ] **Step 4: Write the options and the request**

`BillsMinimalApi/Receipts/ReceiptOptions.cs`:

```csharp
namespace BillsMinimalApi.Receipts;

/// <summary>
/// The <c>Receipts</c> configuration section. The API key is not here on
/// purpose: it comes from the <c>ANTHROPIC_API_KEY</c> environment variable and
/// from nowhere else, so it cannot end up in a committed settings file.
/// </summary>
public sealed class ReceiptOptions
{
    public const string SectionName = "Receipts";

    public const string ApiKeyVariable = "ANTHROPIC_API_KEY";

    /// <summary>Which model reads. Changing it is a configuration change:
    /// <c>Receipts__Model</c> in the environment.</summary>
    public string Model { get; set; } = "claude-sonnet-5-5";
}
```

The instructions are the prompt, in full. They name each category by its `SpendingCategory` member name, with a one-line description written from its display name.

`BillsMinimalApi/Receipts/ReceiptRequest.cs`:

```csharp
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Receipts;

/// <summary>
/// The one request this app sends to the model, and how its answer is read
/// back. Separate from <see cref="ClaudeReceiptReader"/> so that everything
/// about the request can be tested without a key or a network.
/// </summary>
public static class ReceiptRequest
{
    /// <summary>Lets a request the model declines be re-served by the model
    /// Anthropic recommends for that kind of refusal, inside the same call.</summary>
    public const string FallbackBeta = "server-side-fallback-2026-07-01";

    /// <summary>Room for 200 items and the thinking before them.</summary>
    public const int MaxTokens = 16000;

    /// <summary>
    /// What the model is asked to do, sent after the photos. The categories
    /// are named by <see cref="SpendingCategory"/> member, because that is
    /// what <see cref="Schema"/> allows and what
    /// <see cref="SpendingCategories.TryParse"/> reads back.
    /// </summary>
    public const string Instructions = """
        These photos are one shop receipt. If there is more than one photo, they are parts of the same receipt, in order from top to bottom, and the parts may overlap: read them together and count a line that appears in two photos once.

        Read the receipt and fill in the fields below.

        merchant: The name of the store or business, as a person would say it ("Corner Grocery", not the legal entity or the branch number).

        date: The date of the purchase, written as YYYY-MM-DD. Read a numeric date as month/day/year unless the receipt makes another order clear, such as a named month or a first number above 12. A two-digit year is in the 2000s. If the receipt shows no year, leave date null.

        total: The amount actually charged, with tax and any tip included and discounts taken off. This is the final total, not the subtotal, and not the cash handed over or the change given. A plain number with no currency sign.

        items: Each line item as printed, in the order printed. "name" is the item's text from the receipt. "amount" is what that line cost in all, so a line of 3 at 1.50 is 4.50. A discount, coupon or refund line is an item with a negative amount. Do not include the subtotal, tax, tip, total, payment or change lines. If a line's price cannot be read, give its name with a null amount. If the receipt lists no items, give an empty list.

        category: The one category that best fits the purchase as a whole. Use exactly one of these names:
        - Groceries: food and drink to take home, from a supermarket, grocer, bakery or market.
        - Dining: restaurants, cafes, bars, takeaway and delivered meals.
        - GasTransport: gas and transport, meaning fuel, parking, tolls, public transport, taxis and car repairs.
        - Shopping: clothes, electronics, gifts and general retail.
        - Household: things for the home, such as cleaning supplies, furniture, hardware and garden.
        - Health: pharmacy, doctor, dentist, optician and other medical costs.
        - Entertainment: cinema, events, games, books, music and hobbies.
        - Travel: flights, hotels, car rental and other costs of a trip.
        - Housing: rent, mortgage and home repairs by a contractor.
        - Utilities: electricity, gas, water, internet and phone.
        - Subscriptions: streaming, software, memberships and anything else billed on a schedule.
        - Insurance: any insurance premium.
        - Other: anything that fits none of the above, or when you cannot tell.

        note: One short sentence, written for the person who will check your reading, when there is something they should know: a value you left empty and why, a part of the receipt that was cut off, blurred or faded, or a photo that does not seem to belong. Otherwise null.

        Never guess. If you cannot read a value with confidence, leave it null and say why in note. A wrong amount is worse than an empty one, because the person may save it without noticing. If the photos are not a receipt at all, leave merchant and total null, give an empty items list, and say so in note.
        """;

    /// <summary>
    /// The JSON schema the answer is held to (structured outputs), so it always
    /// parses into a <see cref="RawReceiptReading"/>. Every object closes with
    /// <c>additionalProperties: false</c> and lists every property as required,
    /// which structured outputs demands; "may be empty" is said with a null
    /// type instead.
    /// </summary>
    public static IReadOnlyDictionary<string, JsonElement> Schema { get; } = BuildSchema();

    /// <summary>
    /// The request for these photos: each as a base64 image block, in order,
    /// then the instructions; the answer constrained to <see cref="Schema"/>;
    /// effort low, because this is reading rather than reasoning.
    /// </summary>
    public static MessageCreateParams Build(string model, IReadOnlyList<ReceiptImage> images)
    {
        var content = new List<BetaContentBlockParam>(images.Count + 1);

        foreach (var image in images)
        {
            content.Add(new BetaImageBlockParam
            {
                Source = new BetaBase64ImageSource
                {
                    Data = Convert.ToBase64String(image.Bytes),
                    MediaType = MediaTypeOf(image.ContentType),
                },
            });
        }

        content.Add(new BetaTextBlockParam { Text = Instructions });

        return new MessageCreateParams
        {
            Model = model,
            MaxTokens = MaxTokens,
            Betas = [FallbackBeta],
            Fallbacks = new Default(),
            OutputConfig = new BetaOutputConfig
            {
                Effort = Effort.Low,
                Format = new BetaJsonOutputFormat { Schema = Schema },
            },
            Messages = [new BetaUserMessageParam { Content = content }],
        };
    }

    /// <summary>
    /// The model's answer text as a raw reading, or null when it is not the
    /// JSON asked for — which structured outputs rules out, except when the
    /// answer was cut off at the token limit.
    /// </summary>
    public static RawReceiptReading? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<RawReceiptReading>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static MediaType MediaTypeOf(string contentType) => contentType switch
    {
        "image/png" => MediaType.ImagePng,
        "image/webp" => MediaType.ImageWebP,
        _ => MediaType.ImageJpeg,
    };

    private static IReadOnlyDictionary<string, JsonElement> BuildSchema()
    {
        static object Nullable(string type) => new { anyOf = new object[] { new { type }, new { type = "null" } } };

        var schema = new
        {
            type = "object",
            properties = new
            {
                merchant = Nullable("string"),
                date = Nullable("string"),
                total = Nullable("number"),
                category = new
                {
                    type = "string",
                    @enum = SpendingCategories.All.Select(category => category.ToString()).ToArray(),
                },
                items = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        properties = new
                        {
                            name = new { type = "string" },
                            amount = Nullable("number"),
                        },
                        required = new[] { "name", "amount" },
                        additionalProperties = false,
                    },
                },
                note = Nullable("string"),
            },
            required = new[] { "merchant", "date", "total", "category", "items", "note" },
            additionalProperties = false,
        };

        return JsonSerializer.SerializeToElement(schema)
            .EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.Clone());
    }
}
```

- [ ] **Step 5: Write the reader**

`BillsMinimalApi/Receipts/ClaudeReceiptReader.cs`:

```csharp
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using BillsMinimalApi.Contracts;
using Microsoft.Extensions.Options;

namespace BillsMinimalApi.Receipts;

/// <summary>
/// Reads receipts with Claude: one Messages request per receipt, built by
/// <see cref="ReceiptRequest"/>. Everything that can go wrong on the way comes
/// back as a failed result with a sentence for the user, never as an exception.
/// </summary>
public sealed class ClaudeReceiptReader : IReceiptReader
{
    /// <summary>For the whole call, retries included. A phone on a patchy
    /// connection is already waiting; past a minute the form opens empty.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public const string DeclinedMessage = "The model declined to read this receipt.";

    public const string TimedOutMessage = "Reading the receipt took too long.";

    private readonly AnthropicClient _client;
    private readonly string _model;
    private readonly ILogger<ClaudeReceiptReader> _logger;

    public ClaudeReceiptReader(
        AnthropicClient client,
        IOptions<ReceiptOptions> options,
        ILogger<ClaudeReceiptReader> logger)
    {
        _client = client;
        _model = options.Value.Model;
        _logger = logger;
    }

    public async Task<ReceiptReaderResult> ReadAsync(
        IReadOnlyList<ReceiptImage> images,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Timeout);

        BetaMessage response;

        try
        {
            response = await _client.Beta.Messages.Create(ReceiptRequest.Build(_model, images), deadline.Token);
        }
        catch (Exception ex) when (ex is AnthropicException or HttpRequestException or OperationCanceledException)
        {
            // The caller went away: nobody is waiting for an answer.
            cancellationToken.ThrowIfCancellationRequested();

            // Asked of the deadline rather than of the exception's type,
            // because a cancelled request can surface as either a
            // cancellation or an I/O failure.
            if (deadline.IsCancellationRequested)
            {
                _logger.LogWarning("Receipt read timed out after {Seconds} s", Timeout.TotalSeconds);
                return ReceiptReaderResult.Failed(TimedOutMessage);
            }

            // The type, and for an API error the status and the request id,
            // say everything needed to look it up. The message is left out:
            // it can echo parts of the request.
            if (ex is AnthropicApiException api)
            {
                _logger.LogWarning(
                    "Receipt read failed: the API answered {StatusCode} (request {RequestId})",
                    (int)api.StatusCode, api.RequestID);
            }
            else
            {
                _logger.LogWarning("Receipt read failed: {ExceptionType}", ex.GetType().Name);
            }

            return ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead);
        }

        string model = response.Model;
        var inputTokens = response.Usage.InputTokens;
        var outputTokens = response.Usage.OutputTokens;

        // Before the content: a refusal that no fallback model took up has
        // nothing in it that follows the schema.
        if (response.StopReason == "refusal")
        {
            return ReceiptReaderResult.Failed(DeclinedMessage, model, inputTokens, outputTokens);
        }

        // By type, not by position: a thinking block can come first.
        string? json = null;

        foreach (var block in response.Content)
        {
            if (block.TryPickText(out var text))
            {
                json = text.Text;
            }
        }

        return ReceiptRequest.Parse(json) is { } reading
            ? ReceiptReaderResult.Read(reading, model, inputTokens, outputTokens)
            : ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead, model, inputTokens, outputTokens);
    }
}
```

- [ ] **Step 6: Register it, and configure it**

Replace the whole of `BillsMinimalApi/Receipts/ReceiptSetup.cs`:

`BillsMinimalApi/Receipts/ReceiptSetup.cs`:

```csharp
using Anthropic;

namespace BillsMinimalApi.Receipts;

public static class ReceiptSetup
{
    /// <summary>
    /// Registers whatever reads receipts: Claude when there is an API key in
    /// the environment, and otherwise a reader that says reading is not set
    /// up. No key is not a startup failure — everything but the reading still
    /// works, and a developer without a key should be able to run the app.
    /// </summary>
    public static IServiceCollection AddReceiptReading(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ReceiptOptions>(configuration.GetSection(ReceiptOptions.SectionName));

        // The environment and nowhere else — not IConfiguration, which would
        // also read it out of appsettings.json if somebody put it there.
        var apiKey = Environment.GetEnvironmentVariable(ReceiptOptions.ApiKeyVariable);

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            services.AddSingleton<IReceiptReader, UnconfiguredReceiptReader>();
            return services;
        }

        // One client for the process: it owns an HttpClient.
        services.AddSingleton(new AnthropicClient { ApiKey = apiKey.Trim() });
        services.AddSingleton<IReceiptReader, ClaudeReceiptReader>();

        return services;
    }
}
```

`BillsMinimalApi/Program.cs`:

```diff
--- a/BillsMinimalApi/Program.cs
+++ b/BillsMinimalApi/Program.cs
@@ -64,9 +64,9 @@ builder.Services.AddAppRateLimiter(builder.Configuration);
 // counters. See ReceiptReadLimiter for why it is not one of the policies above.
 builder.Services.AddSingleton<ReceiptReadLimiter>();
 
 // Whatever reads receipts. See ReceiptSetup.
-builder.Services.AddReceiptReading();
+builder.Services.AddReceiptReading(builder.Configuration);
 
 // CORS for browser callers on another origin. The Blazor app in this repo is
 // not one of them — it is Blazor Server, so its HTTP calls originate inside the
 // container and never meet a preflight. This is here for the clients that are
```

`BillsMinimalApi/appsettings.json`:

```diff
--- a/BillsMinimalApi/appsettings.json
+++ b/BillsMinimalApi/appsettings.json
@@ -73,6 +73,13 @@
       "WindowSeconds": 3600
     }
   },
 
+  // Receipt reading. The model is the only setting; the key is not one — it
+  // comes from the ANTHROPIC_API_KEY environment variable and nowhere else, and
+  // without it reading answers "isn't set up on this server".
+  "Receipts": {
+    "Model": "claude-sonnet-5-5"
+  },
+
   "AllowedHosts": "*"
 }
```

`docker-compose.yml`:

```diff
--- a/docker-compose.yml
+++ b/docker-compose.yml
@@ -43,8 +43,13 @@ services:
       # `docker compose restart`; pinning it here keeps a token valid across
       # restarts of the demo stack. It is in source control, so it is public —
       # anything real gets its key from the deployment environment instead.
       Jwt__SigningKey: "dev-only-signing-key-not-for-production-32b+"
+      # Passed through from the shell that runs `docker compose up`, and empty
+      # when that shell has none — in which case receipt reading answers
+      # "isn't set up on this server" and everything else works. Never written
+      # here: a key in this file is a key in source control.
+      ANTHROPIC_API_KEY: ${ANTHROPIC_API_KEY:-}
     ports:
       - "5131:8080"
     depends_on:
       db:
```

- [ ] **Step 7: Run the tests to see them pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~ReceiptRequestTests"`
Expected: `Passed!  - Failed: 0, Passed: 17`.

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: `Passed!  - Failed: 0, Passed: 373` (356 before, 17 new).

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: `Passed!  - Failed: 0, Passed: 293` — unchanged. The integration hosts replace whatever reader is registered with the fake, so this passes with or without `ANTHROPIC_API_KEY` in the shell and calls nothing.

- [ ] **Step 8: Check the key is nowhere in the repo**

Run: `git grep -n "sk-ant" -- . ; git grep -n "ANTHROPIC_API_KEY" -- .`
Expected: the only match for `sk-ant` is this command, in this plan. `ANTHROPIC_API_KEY` appears only as a name: in `ReceiptOptions.cs` (the constant and its comment), in a comment in `appsettings.json` and one in `PostgresApiFixture.cs`, in the spec and this plan, and in `docker-compose.yml` as `${ANTHROPIC_API_KEY:-}`.

- [ ] **Step 9: Commit**

```bash
git add BillsMinimalApi/BillsMinimalApi.csproj BillsMinimalApi/Receipts/ReceiptOptions.cs BillsMinimalApi/Receipts/ReceiptRequest.cs BillsMinimalApi/Receipts/ClaudeReceiptReader.cs BillsMinimalApi/Receipts/ReceiptSetup.cs BillsMinimalApi/Program.cs BillsMinimalApi/appsettings.json docker-compose.yml tests/BillsMinimalApi.UnitTests/ReceiptRequestTests.cs
git commit -m "Read receipts with Claude when an API key is set, and say reading is not set up when it is not" -- BillsMinimalApi/BillsMinimalApi.csproj BillsMinimalApi/Receipts/ReceiptOptions.cs BillsMinimalApi/Receipts/ReceiptRequest.cs BillsMinimalApi/Receipts/ClaudeReceiptReader.cs BillsMinimalApi/Receipts/ReceiptSetup.cs BillsMinimalApi/Program.cs BillsMinimalApi/appsettings.json docker-compose.yml tests/BillsMinimalApi.UnitTests/ReceiptRequestTests.cs
```

---

### Task 6: The Blazor side of reading, storing and showing photos

**Files:**
- Create: `bills-frontend/BillsFrontEndBlazor/Models/ScannedPhoto.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Models/Expense.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Services/ExpenseService.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Program.cs`

**Interfaces:**
- Consumes:
  - From Task 1 (`BillsMinimalApi.Contracts`, already referenced by the Blazor project): `ReceiptReading { bool Readable; string? Merchant; DateTime? Date; decimal? Total; SpendingCategory Category; List<ReceiptReadingItem> Items; string? Note; List<ReceiptDuplicate> PossibleDuplicates }`.
  - API routes from Tasks 2–4: `POST restapi/receipts/read` (multipart field `photos` → 200 `ReceiptReading`, 400, 429), `POST restapi/expenses/{id}/photos` (multipart field `photos` → 201), `GET restapi/receipt-photos/{id}` (bytes, `Content-Type`, `Cache-Control: private, max-age=86400`), `DELETE restapi/receipt-photos/{id}` (204); `photoIds` on every expense the API returns.
  - Already there: `ExpenseService` (its private `AuthorizeAsync()` and `SendAsync(Func<Task<HttpResponseMessage>> send, CancellationToken ct)`), `ApiTokenAccessor`, the `/reports/bills.csv` endpoint in `Program.cs` as the model for an endpoint that runs outside a circuit.
- Produces:
  - `sealed record ScannedPhoto(string ContentType, byte[] Bytes, string ThumbnailUrl)` and `sealed record ReceiptScan(IReadOnlyList<ScannedPhoto> Photos, ReceiptReading Reading)`, in `BillsFrontEndBlazor.Models`.
  - `Expense.PhotoIds` (`long[]`), copied by `Expense.Copy()`.
  - `ExpenseWriteResult(bool Success, HttpStatusCode? Status, long? CreatedId = null)`; `ExpenseService.CreateAsync` now fills `CreatedId`.
  - `sealed record ReceiptReadResult(ReceiptReading? Reading, HttpStatusCode? Status)` with `bool Success` and `string ToMessage()`.
  - `ExpenseService.ReadReceiptAsync(IReadOnlyList<ScannedPhoto> photos, CancellationToken ct = default) → Task<ReceiptReadResult>`, `UploadPhotosAsync(long expenseId, IReadOnlyList<ScannedPhoto> photos, CancellationToken ct = default) → Task<ExpenseWriteResult>`, `DeletePhotoAsync(long photoId, CancellationToken ct = default) → Task<ExpenseWriteResult>`, `OpenPhotoAsync(long photoId, CancellationToken ct = default) → Task<HttpResponseMessage?>`.
  - Blazor endpoint `GET /receipt-photo/{id}` behind the sign-in cookie.

**Constraints that apply here:** no new package, no JavaScript, no JS interop. The browser never holds the API token, so an `<img>` cannot point at the API: `/receipt-photo/{id}` fetches the photo with the signed-in user's token and streams it back with the same content type and cache header. It runs as a plain HTTP request with no circuit; `ApiTokenAccessor.GetTokenAsync()` already handles that — it looks at `HttpContext.User` first, which is how `/reports/bills.csv` gets its token — so `ExpenseService` works there unchanged. Write failures come back as results, not exceptions: an unhandled exception tears down a Blazor Server circuit. The 429 sentence is fixed by the spec: "Too many receipts read in the last hour — try again later."

There is no Blazor test project; this task's check is the build, and Task 8 exercises all of it in a browser.

- [ ] **Step 1: Add the photo types**

`bills-frontend/BillsFrontEndBlazor/Models/ScannedPhoto.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Models
{
    /// <summary>
    /// One photo of a receipt, held in the page's memory between choosing it
    /// and storing it with the expense: the shrunken image that is read and
    /// stored, and a much smaller one to show while it waits.
    /// </summary>
    /// <param name="ContentType">Always <c>image/jpeg</c>: the browser converts
    /// whatever was chosen — an iPhone's HEIC included — when it shrinks it.</param>
    /// <param name="Bytes">About 1,600px on the long side.</param>
    /// <param name="ThumbnailUrl">A <c>data:</c> URL of about 240px, so an
    /// <c>&lt;img&gt;</c> can show it without a request.</param>
    public sealed record ScannedPhoto(string ContentType, byte[] Bytes, string ThumbnailUrl);

    /// <summary>What the scan sheet hands the page: the photos, and what the
    /// API read from them (or why it read nothing).</summary>
    public sealed record ReceiptScan(IReadOnlyList<ScannedPhoto> Photos, ReceiptReading Reading);
}
```

`bills-frontend/BillsFrontEndBlazor/Models/Expense.cs`:

```diff
--- a/bills-frontend/BillsFrontEndBlazor/Models/Expense.cs
+++ b/bills-frontend/BillsFrontEndBlazor/Models/Expense.cs
@@ -31,8 +31,13 @@ namespace BillsFrontEndBlazor.Models
         public long? BillId { get; set; }
 
         public List<ExpenseItem> Items { get; set; } = new();
 
+        /// <summary>The expense's receipt photos, in receipt order. Each is
+        /// shown through this app's own <c>/receipt-photo/{id}</c>. Set by the
+        /// API; it ignores whatever is sent back.</summary>
+        public long[] PhotoIds { get; set; } = Array.Empty<long>();
+
         public int Version { get; set; }
 
         /// <summary>Recorded by paying a bill, so edited through the bill.</summary>
         [JsonIgnore]
@@ -51,8 +56,9 @@ namespace BillsFrontEndBlazor.Models
             Category = Category,
             Paid = Paid,
             BillId = BillId,
             Version = Version,
+            PhotoIds = PhotoIds.ToArray(),
             Items = Items.Select(i => new ExpenseItem { Name = i.Name, Amount = i.Amount }).ToList(),
         };
     }
 
```

- [ ] **Step 2: Add the service calls**

`bills-frontend/BillsFrontEndBlazor/Services/ExpenseService.cs`:

```diff
--- a/bills-frontend/BillsFrontEndBlazor/Services/ExpenseService.cs
+++ b/bills-frontend/BillsFrontEndBlazor/Services/ExpenseService.cs
@@ -7,9 +7,12 @@ using BillsMinimalApi.Contracts;
 namespace BillsFrontEndBlazor.Services
 {
     /// <summary>Outcome of one expense write — see <see cref="BillWriteResult"/>
     /// for why a bool is not enough.</summary>
-    public sealed record ExpenseWriteResult(bool Success, HttpStatusCode? Status)
+    /// <param name="CreatedId">The new expense's id, after a successful
+    /// <see cref="ExpenseService.CreateAsync"/> only — what its photos are then
+    /// stored against.</param>
+    public sealed record ExpenseWriteResult(bool Success, HttpStatusCode? Status, long? CreatedId = null)
     {
         public bool IsConflict => Status == HttpStatusCode.Conflict;
 
         public bool IsNotFound => Status == HttpStatusCode.NotFound;
@@ -41,8 +44,29 @@ namespace BillsFrontEndBlazor.Services
             _ => "Could not mark those as paid. Is the API running?",
         };
     }
 
+    /// <summary>Outcome of <c>POST /restapi/receipts/read</c>: the reading, or
+    /// the status it failed with. A receipt the model could not read is still
+    /// a success here — the reading says so itself.</summary>
+    public sealed record ReceiptReadResult(ReceiptReading? Reading, HttpStatusCode? Status)
+    {
+        public bool Success => Reading is not null;
+
+        public string ToMessage() => Status switch
+        {
+            HttpStatusCode.TooManyRequests =>
+                "Too many receipts read in the last hour — try again later.",
+            HttpStatusCode.BadRequest =>
+                "Those photos were not accepted. Use up to 4 JPEG, PNG or WebP images.",
+            HttpStatusCode.RequestEntityTooLarge =>
+                "Those photos are too large to send.",
+            HttpStatusCode.Unauthorized =>
+                "Your session has expired. Reload the page to sign in again.",
+            _ => "Could not read the receipt. Is the API running?",
+        };
+    }
+
     /// <summary>Outcome of a batch of expense deletes.</summary>
     public sealed record ExpenseBulkDeleteResult(BulkDeleteOutcome Outcome, HttpStatusCode? FirstFailure)
     {
         public bool Success => Outcome.AllSucceeded;
@@ -69,8 +93,12 @@ namespace BillsFrontEndBlazor.Services
     public class ExpenseService
     {
         private const string Route = "restapi/expenses";
 
+        private const string ReceiptReadRoute = "restapi/receipts/read";
+
+        private const string PhotoRoute = "restapi/receipt-photos";
+
         private readonly HttpClient _http;
         private readonly ApiTokenAccessor _tokens;
         private bool _tokenAttached;
 
@@ -134,10 +162,36 @@ namespace BillsFrontEndBlazor.Services
                 return null;
             }
         }
 
-        public Task<ExpenseWriteResult> CreateAsync(Expense expense, CancellationToken ct = default)
-            => SendAsync(() => _http.PostAsJsonAsync(Route, expense, ct), ct);
+        /// <summary>Creates the expense and, unlike the other writes, reads the
+        /// answer: the new id is what a scanned receipt's photos are stored
+        /// against.</summary>
+        public async Task<ExpenseWriteResult> CreateAsync(Expense expense, CancellationToken ct = default)
+        {
+            await AuthorizeAsync();
+
+            try
+            {
+                using var response = await _http.PostAsJsonAsync(Route, expense, ct);
+
+                if (!response.IsSuccessStatusCode)
+                {
+                    return new ExpenseWriteResult(false, response.StatusCode);
+                }
+
+                var created = await response.Content.ReadFromJsonAsync<Expense>(ct);
+                return new ExpenseWriteResult(true, response.StatusCode, created?.Id);
+            }
+            catch (HttpRequestException)
+            {
+                return new ExpenseWriteResult(false, null);
+            }
+            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
+            {
+                return new ExpenseWriteResult(false, null);
+            }
+        }
 
         public Task<ExpenseWriteResult> UpdateAsync(Expense expense, CancellationToken ct = default)
             => SendAsync(() => _http.PutAsJsonAsync($"{Route}/{expense.Id}", expense, ct), ct);
 
@@ -150,8 +204,97 @@ namespace BillsFrontEndBlazor.Services
 
         public Task<ExpenseWriteResult> DeleteAsync(long id, CancellationToken ct = default)
             => SendAsync(() => _http.DeleteAsync($"{Route}/{id}", ct), ct);
 
+        /// <summary>
+        /// Has the API read a receipt. Nothing is stored by this: the reading
+        /// fills the form, and only saving the form creates anything. Takes as
+        /// long as the model does — typically 5 to 15 seconds, at most a minute.
+        /// </summary>
+        public async Task<ReceiptReadResult> ReadReceiptAsync(
+            IReadOnlyList<ScannedPhoto> photos, CancellationToken ct = default)
+        {
+            await AuthorizeAsync();
+
+            try
+            {
+                using var form = PhotoForm(photos);
+                using var response = await _http.PostAsync(ReceiptReadRoute, form, ct);
+
+                if (!response.IsSuccessStatusCode)
+                {
+                    return new ReceiptReadResult(null, response.StatusCode);
+                }
+
+                var reading = await response.Content.ReadFromJsonAsync<ReceiptReading>(ct);
+                return new ReceiptReadResult(reading, response.StatusCode);
+            }
+            catch (HttpRequestException)
+            {
+                return new ReceiptReadResult(null, null);
+            }
+            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
+            {
+                return new ReceiptReadResult(null, null);
+            }
+        }
+
+        /// <summary>Stores a scanned receipt's photos on the expense just
+        /// created from it. All of them or none: the API saves them together.</summary>
+        public Task<ExpenseWriteResult> UploadPhotosAsync(
+            long expenseId, IReadOnlyList<ScannedPhoto> photos, CancellationToken ct = default)
+            => SendAsync(
+                async () =>
+                {
+                    using var form = PhotoForm(photos);
+                    return await _http.PostAsync($"{Route}/{expenseId}/photos", form, ct);
+                },
+                ct);
+
+        public Task<ExpenseWriteResult> DeletePhotoAsync(long photoId, CancellationToken ct = default)
+            => SendAsync(() => _http.DeleteAsync($"{PhotoRoute}/{photoId}", ct), ct);
+
+        /// <summary>
+        /// One stored photo, for this app's own <c>/receipt-photo/{id}</c> to
+        /// pass on to the browser — which never holds the API token, so cannot
+        /// ask the API itself. Headers only: the caller streams the body and
+        /// disposes the response. Null when the API cannot be reached.
+        /// </summary>
+        public async Task<HttpResponseMessage?> OpenPhotoAsync(long photoId, CancellationToken ct = default)
+        {
+            await AuthorizeAsync();
+
+            try
+            {
+                return await _http.GetAsync(
+                    $"{PhotoRoute}/{photoId}", HttpCompletionOption.ResponseHeadersRead, ct);
+            }
+            catch (HttpRequestException)
+            {
+                return null;
+            }
+            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
+            {
+                return null;
+            }
+        }
+
+        /// <summary>The multipart body both photo routes take: every photo
+        /// under the one field name, in order.</summary>
+        private static MultipartFormDataContent PhotoForm(IReadOnlyList<ScannedPhoto> photos)
+        {
+            var form = new MultipartFormDataContent();
+
+            for (var i = 0; i < photos.Count; i++)
+            {
+                var part = new ByteArrayContent(photos[i].Bytes);
+                part.Headers.ContentType = new MediaTypeHeaderValue(photos[i].ContentType);
+                form.Add(part, "photos", $"receipt-{i + 1}.jpg");
+            }
+
+            return form;
+        }
+
         public async Task<ExpensePaidResult> MarkPaidAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
         {
             await AuthorizeAsync();
 
```

- [ ] **Step 3: Add the photo endpoint**

It goes between the CSV endpoint and the fallback to `_Host`:

`bills-frontend/BillsFrontEndBlazor/Program.cs`:

```diff
--- a/bills-frontend/BillsFrontEndBlazor/Program.cs
+++ b/bills-frontend/BillsFrontEndBlazor/Program.cs
@@ -188,8 +188,56 @@ app.MapGet("/reports/bills.csv", async (
 // URL — and it would fail anyway, since with no cookie there is no token to pass
 // on to the API.
 .RequireAuthorization();
 
+// A stored receipt photo, for <img> and for the full-size view in a new tab.
+// The browser cannot ask the API for it — it never holds the API token — so it
+// asks here with its sign-in cookie, and this fetches the photo with that
+// user's token and streams it through. Like the CSV endpoint above, it runs
+// with no circuit: ApiTokenAccessor finds the token on the request's own user.
+//
+// The API's ownership filter is what keeps one user from reading another's
+// photo by guessing an id: for anyone else's photo it answers 404, and so does
+// this.
+app.MapGet("/receipt-photo/{id:long}", async (
+    long id,
+    ExpenseService expenses,
+    HttpContext http,
+    CancellationToken ct) =>
+{
+    using var response = await expenses.OpenPhotoAsync(id, ct);
+
+    if (response is null)
+    {
+        return Results.Problem(
+            "Could not reach the bills API.",
+            statusCode: StatusCodes.Status502BadGateway);
+    }
+
+    if (!response.IsSuccessStatusCode)
+    {
+        // Gone, never there, or someone else's — and an expired session is the
+        // one other answer worth passing on as itself.
+        return Results.StatusCode(response.StatusCode switch
+        {
+            System.Net.HttpStatusCode.NotFound => StatusCodes.Status404NotFound,
+            System.Net.HttpStatusCode.Unauthorized => StatusCodes.Status401Unauthorized,
+            _ => StatusCodes.Status502BadGateway,
+        });
+    }
+
+    // The same type and the same cache rule the API sent: private, because the
+    // photo is one user's, and a day, because a stored photo never changes.
+    http.Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
+    http.Response.Headers.CacheControl = response.Headers.CacheControl?.ToString() ?? "private, max-age=86400";
+
+    await response.Content.CopyToAsync(http.Response.Body, ct);
+
+    return Results.Empty;
+})
+// For the reason given on the CSV endpoint: not covered by _Host's [Authorize].
+.RequireAuthorization();
+
 // _Host carries [Authorize] itself, so both routes into it — "/" via
 // MapRazorPages and everything else via this fallback — are closed. Stated here
 // as well because a fallback that renders the entire app is the one route worth
 // being able to see the answer for without opening another file.
```

- [ ] **Step 4: Build**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: `Build succeeded.` with `0 Warning(s)` and `0 Error(s)`.

Run: `grep -c "<PackageReference" bills-frontend/BillsFrontEndBlazor/BillsFrontEndBlazor.csproj`
Expected: `0` — the Blazor project still has no packages.

- [ ] **Step 5: Commit**

```bash
git add bills-frontend/BillsFrontEndBlazor/Models/ScannedPhoto.cs bills-frontend/BillsFrontEndBlazor/Models/Expense.cs bills-frontend/BillsFrontEndBlazor/Services/ExpenseService.cs bills-frontend/BillsFrontEndBlazor/Program.cs
git commit -m "Give the Blazor app the calls that read a receipt and store its photos, and an endpoint that shows a stored photo to its owner" -- bills-frontend/BillsFrontEndBlazor/Models/ScannedPhoto.cs bills-frontend/BillsFrontEndBlazor/Models/Expense.cs bills-frontend/BillsFrontEndBlazor/Services/ExpenseService.cs bills-frontend/BillsFrontEndBlazor/Program.cs
```

---

### Task 7: The scan sheet

**Files:**
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/ReceiptScanSheet.razor`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/ReceiptScanSheet.razor.css`

**Interfaces:**
- Consumes:
  - From Task 6 (`BillsFrontEndBlazor.Models`): `ScannedPhoto(string ContentType, byte[] Bytes, string ThumbnailUrl)`, `ReceiptScan(IReadOnlyList<ScannedPhoto> Photos, ReceiptReading Reading)`.
  - From Task 6 (`BillsFrontEndBlazor.Services`): `ExpenseService.ReadReceiptAsync(IReadOnlyList<ScannedPhoto> photos, CancellationToken ct = default) → Task<ReceiptReadResult>`; `ReceiptReadResult.Success`, `.Reading`, `.ToMessage()`.
  - Already there: `ToastService.ShowError(string)`, `ToastService.ShowInfo(string)`; `<Icon Name="…" Size="…" />` with the icons `camera`, `plus`, `x`; Blazor's `InputFile`, `InputFileChangeEventArgs`, `IBrowserFile.RequestImageFileAsync(string format, int maxWidth, int maxHeight)`.
- Produces: the component `<ReceiptScanSheet @ref="…" OnScanned="…" />` with
  - `public const int MaxPhotos = 4`;
  - `[Parameter] public EventCallback<ReceiptScan> OnScanned`;
  - `public Task AddFilesAsync(InputFileChangeEventArgs e)` — the page calls this with what its own Scan receipt input chose; the sheet shows itself once it holds a photo, and renders nothing while it holds none.

**Constraints that apply here:** no JavaScript of ours and no JS interop — `InputFile` and `RequestImageFileAsync` are the framework's. Each chosen file is shrunk in the browser twice: a JPEG of at most 1600px on the long side (what is read and stored) and one of at most 240px (the thumbnail, shown as a `data:` URL). `RequestImageFileAsync` never completes for a file the browser cannot decode, so each conversion is given 30 seconds and a file that fails is skipped with a toast. At most 4 photos; extras are left out with a toast. **Read receipt** disables the sheet and shows "Reading your receipt…". A failed call (429, 401, API down) keeps the sheet open with its photos and shows `ReceiptReadResult.ToMessage()` as a toast; a reading that is not readable is still a success and is handed to `OnScanned`. Tokens only, outline accents, every control at least 44px tall; the base CSS is the phone (the dialog fills the screen) and `@container`/`@media (min-width)` gives the usual centred Bootstrap modal when there is room. The component must work when rendered outside `.spending`, because the page puts every dialog there.

There is no Blazor test project; this task's check is the build, and Task 8 exercises the sheet in a browser.

- [ ] **Step 1: Write the component**

`bills-frontend/BillsFrontEndBlazor/Shared/ReceiptScanSheet.razor`:

```razor
@using BillsFrontEndBlazor.Models
@inject ExpenseService Expenses
@inject ToastService Toasts

@* The sheet between choosing photos of a receipt and the filled-in form: the
   photos in order, room to add more or drop one, then Read receipt.

   It renders nothing until it holds a photo. The page's Scan receipt button is
   an InputFile of the page's own, and hands what was chosen to AddFilesAsync —
   the sheet cannot hold that button itself, because the button belongs in the
   page's column and a dialog must sit outside it (see Spending.razor.css).

   Photos are shrunk in the browser before they come here, by Blazor's own
   RequestImageFileAsync: about 1,600px for reading and storing, about 240px to
   show. That is the framework's script, not one of ours, and it also turns an
   iPhone's HEIC into a JPEG.

   Full screen on a phone, a centred dialog when there is room — the same
   Bootstrap classes, driven the same way, as ExpenseForm. *@
@if (_photos.Count > 0 || _loading)
{
    <div class="modal fade show d-block" tabindex="-1" role="dialog" aria-label="Scan receipt"
         style="background-color: var(--scrim);">
        <div class="modal-dialog modal-dialog-centered modal-dialog-scrollable modal-fullscreen-sm-down">
            <div class="modal-content">

                <div class="modal-header">
                    <h5 class="modal-title">Scan receipt</h5>
                    <button type="button" class="btn-close" aria-label="Close" disabled="@_reading" @onclick="Cancel"></button>
                </div>

                <div class="modal-body">

                    <ul class="photos">
                        @for (var i = 0; i < _photos.Count; i++)
                        {
                            var photo = _photos[i];
                            var number = i + 1;

                            <li @key="photo">
                                <img src="@photo.ThumbnailUrl" alt="Photo @number of the receipt" />
                                <button type="button" class="drop" aria-label="Remove photo @number"
                                        disabled="@Busy" @onclick="@(() => Remove(photo))">
                                    <Icon Name="x" Size="16" />
                                </button>
                            </li>
                        }

                        @if (_loading)
                        {
                            <li class="pending" role="status" aria-label="Preparing photo">
                                <span class="spinner-border spinner-border-sm"></span>
                            </li>
                        }
                    </ul>

                    @* Gone while reading, and once there are four. No capture
                       attribute on purpose: with it a phone goes straight to
                       the camera, without it the phone offers Take Photo or
                       Photo Library — and a screenshot of an e-receipt is in
                       the library. *@
                    @if (_photos.Count < MaxPhotos && !_reading)
                    {
                        <label class="another @(_loading ? "is-disabled" : null)">
                            <Icon Name="plus" Size="14" Class="me-1" />
                            Add another photo
                            <InputFile @key="_inputKey" class="visually-hidden" accept="image/*" multiple
                                       disabled="@_loading" OnChange="AddFilesAsync" />
                        </label>
                    }

                    @if (_reading)
                    {
                        <p class="status" role="status">
                            <span class="spinner-border spinner-border-sm me-2"></span>
                            Reading your receipt…
                        </p>
                    }
                    else
                    {
                        <p class="hint">
                            A long receipt can take up to @MaxPhotos photos. Keep them in order, top to bottom.
                        </p>
                    }

                </div>

                <div class="modal-footer">
                    <button type="button" class="btn btn-secondary" disabled="@_reading" @onclick="Cancel">
                        Cancel
                    </button>
                    <button type="button" class="btn btn-primary" disabled="@(Busy || _photos.Count == 0)"
                            @onclick="ReadReceiptAsync">
                        Read receipt
                    </button>
                </div>

            </div>
        </div>
    </div>
}

@code {
    /// <summary>As many photos as one receipt may have — the API's limit.</summary>
    public const int MaxPhotos = 4;

    /// <summary>The long side of the image that is read and stored. Enough for
    /// small print, and a JPEG of a few hundred kilobytes.</summary>
    private const int UploadEdge = 1600;

    private const int ThumbnailEdge = 240;

    /// <summary>The API's limit per photo. A 1,600px JPEG is nowhere near it.</summary>
    private const long MaxUploadBytes = 5 * 1024 * 1024;

    private const long MaxThumbnailBytes = 512 * 1024;

    /// <summary>
    /// How long the browser gets to shrink one photo. RequestImageFileAsync
    /// never answers at all for a file the browser cannot decode, so without
    /// this a bad file would leave the sheet preparing it for ever.
    /// </summary>
    private static readonly TimeSpan ShrinkTimeout = TimeSpan.FromSeconds(30);

    private readonly List<ScannedPhoto> _photos = new();

    /// <summary>Chosen files are being shrunk and brought over.</summary>
    private bool _loading;

    /// <summary>The API has the photos and the model is reading them.</summary>
    private bool _reading;

    /// <summary>Changing it replaces the file input, which is the only way to
    /// empty one: otherwise choosing the same photo twice fires no change.</summary>
    private int _inputKey;

    private bool Busy => _loading || _reading;

    /// <summary>The photos and what was read from them — or, when the receipt
    /// could not be read, a reading that says so. The sheet has already closed
    /// itself when this fires.</summary>
    [Parameter]
    public EventCallback<ReceiptScan> OnScanned { get; set; }

    /// <summary>
    /// Takes the files of an InputFile's change event: the page's Scan receipt
    /// button calls this, and so does Add another photo. Photos past the
    /// fourth are left out, with a toast saying so.
    /// </summary>
    public async Task AddFilesAsync(InputFileChangeEventArgs e)
    {
        if (Busy || e.FileCount == 0)
        {
            return;
        }

        var room = MaxPhotos - _photos.Count;

        // GetMultipleFiles throws when more files were chosen than it is told
        // to expect, so it is told to expect them all and the extra are skipped.
        var files = e.GetMultipleFiles(e.FileCount);

        _loading = true;
        StateHasChanged();

        var failed = 0;

        try
        {
            foreach (var file in files.Take(room))
            {
                if (await LoadAsync(file) is { } photo)
                {
                    _photos.Add(photo);
                    StateHasChanged();
                }
                else
                {
                    failed++;
                }
            }
        }
        finally
        {
            _loading = false;
            _inputKey++;
            StateHasChanged();
        }

        if (failed > 0)
        {
            Toasts.ShowError(failed == 1
                ? "One photo could not be opened. Try a JPEG or PNG."
                : $"{failed} photos could not be opened. Try JPEG or PNG.");
        }

        if (files.Count > room)
        {
            Toasts.ShowInfo($"A receipt can have up to {MaxPhotos} photos — the extra ones were left out.");
        }
    }

    /// <summary>One chosen file as a photo ready to send, or null when the
    /// browser could not make an image of it.</summary>
    private static async Task<ScannedPhoto?> LoadAsync(IBrowserFile file)
    {
        try
        {
            var upload = await file.RequestImageFileAsync("image/jpeg", UploadEdge, UploadEdge)
                .AsTask().WaitAsync(ShrinkTimeout);
            var thumbnail = await file.RequestImageFileAsync("image/jpeg", ThumbnailEdge, ThumbnailEdge)
                .AsTask().WaitAsync(ShrinkTimeout);

            var bytes = await ReadBytesAsync(upload, MaxUploadBytes);
            var thumbnailBytes = await ReadBytesAsync(thumbnail, MaxThumbnailBytes);

            if (bytes.Length == 0 || thumbnailBytes.Length == 0)
            {
                return null;
            }

            return new ScannedPhoto(
                "image/jpeg",
                bytes,
                "data:image/jpeg;base64," + Convert.ToBase64String(thumbnailBytes));
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or JSException or OperationCanceledException)
        {
            // Not an image the browser can decode, larger than the limit even
            // after shrinking, or the connection dropped mid-transfer.
            return null;
        }
    }

    private static async Task<byte[]> ReadBytesAsync(IBrowserFile file, long maxBytes)
    {
        await using var stream = file.OpenReadStream(maxBytes);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        return buffer.ToArray();
    }

    // A void method rather than an inline List.Remove: Remove returns bool, and
    // a bool-returning lambda leaves @onclick's delegate overloads ambiguous.
    private void Remove(ScannedPhoto photo)
    {
        if (!Busy)
        {
            _photos.Remove(photo);
        }
    }

    /// <summary>Nothing was sent anywhere, so there is nothing to undo.</summary>
    private void Cancel()
    {
        if (!_reading)
        {
            _photos.Clear();
        }
    }

    private async Task ReadReceiptAsync()
    {
        if (Busy || _photos.Count == 0)
        {
            return;
        }

        _reading = true;

        ReceiptReadResult result;

        try
        {
            result = await Expenses.ReadReceiptAsync(_photos.ToList());
        }
        finally
        {
            _reading = false;
        }

        // Over the hourly limit, or the API could not be reached: the sheet
        // stays open with its photos, so trying again is one tap.
        if (result.Reading is not { } reading)
        {
            Toasts.ShowError(result.ToMessage());
            return;
        }

        var scan = new ReceiptScan(_photos.ToList(), reading);
        _photos.Clear();

        await OnScanned.InvokeAsync(scan);
    }
}
```

- [ ] **Step 2: Style it**

`bills-frontend/BillsFrontEndBlazor/Shared/ReceiptScanSheet.razor.css`:

```css
/* Phone first, like ExpenseForm: on a phone the dialog is the whole screen, so
   the base rules are that layout and the container query below is the wider
   one. The body is the container, because it is what the thumbnails share. */
.modal-body {
    container-type: inline-size;
}

/* Two across on a phone, so each thumbnail is big enough to tell a blurred
   photo from a sharp one. */
.photos {
    display: grid;
    gap: .6rem;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    list-style: none;
    margin: 0 0 .75rem;
    padding: 0;
}

.photos li {
    aspect-ratio: 3 / 4;
    background: var(--sunken);
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius);
    overflow: hidden;
    position: relative;
}

.photos img {
    display: block;
    height: 100%;
    object-fit: cover;
    width: 100%;
}

.pending {
    align-items: center;
    color: var(--muted);
    display: flex;
    justify-content: center;
}

/* A 44px square in the corner of the photo. The surface behind the glyph keeps
   it readable over any picture. */
.drop {
    align-items: center;
    background: var(--surface);
    border: var(--border-width) solid var(--border);
    border-radius: var(--radius);
    color: var(--text);
    cursor: pointer;
    display: inline-flex;
    height: 2.75rem;
    justify-content: center;
    position: absolute;
    right: .3rem;
    top: .3rem;
    width: 2.75rem;
}

.drop:hover:not(:disabled) {
    border-color: var(--late);
    color: var(--late);
}

.drop:disabled {
    cursor: default;
    opacity: .5;
}

/* A label around a hidden file input, drawn like ExpenseForm's Add item. */
.another {
    align-items: center;
    border: var(--border-width) dashed var(--border);
    border-radius: var(--radius);
    color: var(--accent-text);
    cursor: pointer;
    display: flex;
    justify-content: center;
    min-height: 2.75rem;
    width: 100%;
}

.another:focus-within {
    border-color: var(--accent);
    outline: 2px solid var(--accent);
    outline-offset: 2px;
}

.another.is-disabled {
    cursor: default;
    opacity: .5;
}

.hint,
.status {
    color: var(--muted);
    font-size: .82rem;
    margin: .75rem 0 0;
}

.status {
    align-items: center;
    color: var(--text);
    display: flex;
    font-size: 1rem;
}

/* Footer buttons and the close button at thumb size, as in ExpenseForm. */
.modal-footer .btn {
    min-height: 2.75rem;
}

.modal-header .btn-close {
    box-sizing: border-box;
    min-height: 2.75rem;
    min-width: 2.75rem;
}

/* The centred dialog: all four photos in one row. */
@container (min-width: 26rem) {
    .photos {
        grid-template-columns: repeat(4, minmax(0, 1fr));
    }
}
```

- [ ] **Step 3: Build**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: `Build succeeded.` with `0 Warning(s)` and `0 Error(s)`.

Run: `grep -n "#[0-9a-fA-F]\{3,6\}\b\|rgb(" bills-frontend/BillsFrontEndBlazor/Shared/ReceiptScanSheet.razor.css`
Expected: no output — every colour is a token.

- [ ] **Step 4: Commit**

```bash
git add bills-frontend/BillsFrontEndBlazor/Shared/ReceiptScanSheet.razor bills-frontend/BillsFrontEndBlazor/Shared/ReceiptScanSheet.razor.css
git commit -m "Add the sheet that collects up to four receipt photos, shrinks them in the browser and sends them to be read" -- bills-frontend/BillsFrontEndBlazor/Shared/ReceiptScanSheet.razor bills-frontend/BillsFrontEndBlazor/Shared/ReceiptScanSheet.razor.css
```

---

### Task 8: Scan from the Spending page, review in the form, and show stored photos

**Files:**
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor.css`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor.css`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css`
- Create: `docs/screenshots/receipt-photos-phone.png`

**Interfaces:**
- Consumes:
  - From Task 1: `ReceiptReading { bool Readable; string? Merchant; DateTime? Date; decimal? Total; SpendingCategory Category; List<ReceiptReadingItem> Items; string? Note; List<ReceiptDuplicate> PossibleDuplicates }`, `ReceiptReadingItem { string Name; decimal Amount }`, `ReceiptDuplicate { long Id; string Merchant; DateTime Date; decimal Total }`.
  - From Task 6: `ScannedPhoto`, `ReceiptScan(Photos, Reading)`, `Expense.PhotoIds` (`long[]`), `ExpenseWriteResult.CreatedId` (`long?`), `ExpenseService.UploadPhotosAsync(long expenseId, IReadOnlyList<ScannedPhoto> photos, CancellationToken ct = default) → Task<ExpenseWriteResult>`, `ExpenseService.DeletePhotoAsync(long photoId, CancellationToken ct = default) → Task<ExpenseWriteResult>`, the endpoint `GET /receipt-photo/{id}`.
  - From Task 7: `<ReceiptScanSheet @ref OnScanned />`, `ReceiptScanSheet.AddFilesAsync(InputFileChangeEventArgs e)`.
  - Already there: `Spending.razor.cs` (`OpenNew`, `SaveFormAsync`, `CloseForm`, `_formModel`, `_isSaving`, `Toasts`), `ExpenseForm` (`Model`, `IsNew`, `Saving`, `FromBill`, `OnSave`, `OnCancel`, `OnDelete`), `ExpenseGroup`, the icons `camera`, `receipt`, `trash`, `warning`.
- Produces:
  - `ExpenseForm` parameters `IReadOnlyList<ScannedPhoto>? ScannedPhotos`, `ReceiptReading? Reading`, `EventCallback<long> OnDeletePhoto`.
  - On the page: the **Scan receipt** / **Add expense** pair, the stored-later notice with **Try again** and **Discard**, and the receipt icon on a row whose expense has photos.

**Constraints that apply here:**
- Keep the existing visual design. The two buttons are the existing `.add` outline style, side by side, each at least 44px tall. Nothing else on the page is restyled.
- Every dialog is rendered outside `.spending` (it is a CSS container, which would trap a fixed-position dialog), so `<ReceiptScanSheet>` goes at the foot of the page with the other dialogs and the Scan receipt label stays inside.
- A scanned form opens exactly as Add expense does, with Paid ticked; a value the reading lacks is left as a new expense has it (date today, category Other). An unreadable reading opens the same form empty, with the photos and the reason.
- Save creates the expense and then uploads the photos. The photos stay in memory until stored: if the upload fails the expense is kept, the toast says "Saved, but the photos couldn't be stored", and a notice holds **Try again** (the upload only — never a second create) and **Discard**.
- The page uploads photos only straight after saving a scanned expense and for Try again; it offers no way to add photos to an existing expense.
- Phone-first CSS, `@container (min-width)` to widen, tokens only, `<Icon>` only, no JavaScript of ours.

- [ ] **Step 1: Mark the rows that have photos**

`bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor`:

```diff
--- a/bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor
+++ b/bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor
@@ -59,8 +59,18 @@
                     {
                         <span class="tag">from bill</span>
                     }
 
+                    @* Says only that there is a receipt to look at. The photos
+                       themselves are in the form the row opens. *@
+                    @if (expense.PhotoIds.Length > 0)
+                    {
+                        <span class="has-receipt" title="Has a receipt photo">
+                            <Icon Name="receipt" Size="14" />
+                            <span class="visually-hidden">Has a receipt photo</span>
+                        </span>
+                    }
+
                     @if (expense.Items.Count > 0)
                     {
                         <button type="button"
                                 class="items-toggle"
```

`bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor.css`:

```diff
--- a/bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor.css
+++ b/bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor.css
@@ -146,8 +146,16 @@ .tag {
     font-size: .72rem;
     padding: 0 .5rem;
 }
 
+/* Not a control: it sits under the row's stretched button, so tapping it opens
+   the expense like the rest of the row. */
+.has-receipt {
+    align-items: center;
+    color: var(--accent-text);
+    display: inline-flex;
+}
+
 /* Small to look at, 44px to hit: the ::before pads the target out without
    moving anything. Above the stretched button. */
 .items-toggle,
 .status {
```

- [ ] **Step 2: Teach the form about photos and readings**

`bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor`:

```diff
--- a/bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor
+++ b/bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor
@@ -51,8 +51,91 @@
                         </div>
                     }
                     else
                     {
+                        @* A receipt that was just scanned: its photos, straight
+                           from memory, and what to make of the reading. *@
+                        @if (ScannedPhotos is { Count: > 0 } scanned)
+                        {
+                            <ul class="receipt-photos">
+                                @for (var i = 0; i < scanned.Count; i++)
+                                {
+                                    var number = i + 1;
+
+                                    <li @key="scanned[i]">
+                                        <img src="@scanned[i].ThumbnailUrl" alt="Photo @number of the receipt" />
+                                    </li>
+                                }
+                            </ul>
+                        }
+
+                        @if (Reading is { } reading)
+                        {
+                            @if (reading.Readable)
+                            {
+                                <p class="scan-lead">Read from your receipt — check it before saving.</p>
+
+                                @if (!string.IsNullOrWhiteSpace(reading.Note))
+                                {
+                                    <p class="scan-note">@reading.Note</p>
+                                }
+                            }
+                            else
+                            {
+                                <p class="scan-lead">@(reading.Note ?? ReceiptReadings.CouldNotRead)</p>
+                                <p class="scan-note">Type it in below — the photos are kept with the expense.</p>
+                            }
+
+                            @* A warning, not a block: two shops on one day can
+                               come to the same total. Names the newest match. *@
+                            @if (reading.PossibleDuplicates.FirstOrDefault() is { } duplicate)
+                            {
+                                <p class="scan-warning" role="status">
+                                    <Icon Name="warning" Size="16" Class="me-1" />
+                                    You may already have this: @duplicate.Merchant, @duplicate.Date.ToString("MMM d"), @duplicate.Total.ToString("C").
+                                </p>
+                            }
+                        }
+
+                        @* A saved expense's photos, through this app's own
+                           /receipt-photo endpoint. Tapping one opens it full
+                           size in a new tab; the bin asks before it deletes. *@
+                        @if (!IsNew && Model.PhotoIds.Length > 0)
+                        {
+                            <ul class="receipt-photos">
+                                @for (var i = 0; i < Model.PhotoIds.Length; i++)
+                                {
+                                    var photoId = Model.PhotoIds[i];
+                                    var number = i + 1;
+
+                                    <li @key="photoId">
+                                        <a href="receipt-photo/@photoId" target="_blank" rel="noopener"
+                                           title="Open photo @number full size">
+                                            <img src="receipt-photo/@photoId" alt="Photo @number of the receipt" loading="lazy" />
+                                        </a>
+                                        <button type="button" class="drop" aria-label="Delete photo @number"
+                                                disabled="@Saving" @onclick="@(() => _confirmingPhotoId = photoId)">
+                                            <Icon Name="trash" Size="16" />
+                                        </button>
+                                    </li>
+                                }
+                            </ul>
+
+                            @if (_confirmingPhotoId is { } doomed && Model.PhotoIds.Contains(doomed))
+                            {
+                                <div class="photo-confirm">
+                                    <span>Delete photo @(Array.IndexOf(Model.PhotoIds, doomed) + 1)?</span>
+                                    <button type="button" class="btn btn-secondary" @onclick="@(() => _confirmingPhotoId = null)">
+                                        Keep it
+                                    </button>
+                                    <button type="button" class="btn btn-danger" disabled="@Saving"
+                                            @onclick="@(() => DeletePhotoAsync(doomed))">
+                                        Delete
+                                    </button>
+                                </div>
+                            }
+                        }
+
                         <div class="mb-3">
                             <label class="form-label" for="expense-merchant">Store</label>
                             <InputText id="expense-merchant" class="form-control" autocomplete="off"
                                        @bind-Value="Model.Merchant" />
@@ -203,18 +286,43 @@
 
     [Parameter]
     public EventCallback OnDelete { get; set; }
 
+    /// <summary>The photos of a receipt that was just scanned, shown above
+    /// the fields. Null for an expense typed in by hand, and when editing.</summary>
+    [Parameter]
+    public IReadOnlyList<ScannedPhoto>? ScannedPhotos { get; set; }
+
+    /// <summary>What was read from <see cref="ScannedPhotos"/>: the form says
+    /// it was filled from a receipt, passes on the model's note, and warns of
+    /// a possible duplicate. Null when nothing was scanned.</summary>
+    [Parameter]
+    public ReceiptReading? Reading { get; set; }
+
+    /// <summary>Delete one of a saved expense's photos, by id. The page does
+    /// it and takes the id out of <c>Model.PhotoIds</c>.</summary>
+    [Parameter]
+    public EventCallback<long> OnDeletePhoto { get; set; }
+
     private bool _confirmingDelete;
 
+    /// <summary>The saved photo whose bin was tapped, while the form asks.</summary>
+    private long? _confirmingPhotoId;
+
     private string? _itemsError;
 
     private void AddItem() => Model.Items.Add(new ExpenseItem());
 
     // A void method rather than an inline Items.Remove: Remove returns bool, and
     // a bool-returning lambda leaves @onclick's delegate overloads ambiguous.
     private void RemoveItem(ExpenseItem item) => Model.Items.Remove(item);
 
+    private Task DeletePhotoAsync(long photoId)
+    {
+        _confirmingPhotoId = null;
+        return OnDeletePhoto.InvokeAsync(photoId);
+    }
+
     /// <summary>
     /// DataAnnotationsValidator checks the top-level fields only, so the items
     /// are checked here. A row left empty after "Add item" is dropped; a row
     /// with a price and no name is a mistake worth stopping for.
```

`bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor.css`:

```diff
--- a/bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor.css
+++ b/bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor.css
@@ -116,8 +116,115 @@ .form-check-label::before {
     inset: 0;
     position: absolute;
 }
 
+/* The receipt behind the expense: a strip of small photos above the fields,
+   four across at any width — at 390px each is about 80px wide. */
+.receipt-photos {
+    display: grid;
+    gap: .5rem;
+    grid-template-columns: repeat(4, minmax(0, 1fr));
+    list-style: none;
+    margin: 0 0 .75rem;
+    padding: 0;
+}
+
+.receipt-photos li {
+    background: var(--sunken);
+    border: var(--border-width) solid var(--border);
+    border-radius: var(--radius);
+    display: flex;
+    flex-direction: column;
+    overflow: hidden;
+}
+
+.receipt-photos a {
+    display: block;
+}
+
+.receipt-photos a:focus-visible {
+    outline: 2px solid var(--accent);
+    outline-offset: -2px;
+}
+
+.receipt-photos img {
+    aspect-ratio: 3 / 4;
+    display: block;
+    object-fit: cover;
+    width: 100%;
+}
+
+/* The bin, under its photo and as wide as it: 44px tall, and nothing of the
+   photo — which is the link that opens it — is covered. */
+.receipt-photos .drop {
+    align-items: center;
+    background: var(--surface);
+    border: 0;
+    border-top: var(--border-width) solid var(--border);
+    color: var(--muted);
+    cursor: pointer;
+    display: flex;
+    height: 2.75rem;
+    justify-content: center;
+    width: 100%;
+}
+
+.receipt-photos .drop:hover:not(:disabled) {
+    color: var(--late);
+}
+
+.receipt-photos .drop:disabled {
+    cursor: default;
+    opacity: .5;
+}
+
+.photo-confirm {
+    align-items: center;
+    display: flex;
+    flex-wrap: wrap;
+    gap: .5rem;
+    margin: 0 0 .75rem;
+}
+
+.photo-confirm span {
+    color: var(--text);
+    margin-right: auto;
+}
+
+.photo-confirm .btn {
+    min-height: 2.75rem;
+}
+
+/* What the form says about a scanned receipt. The lead is the one line that
+   must be read; the note under it is the model's own. */
+.scan-lead {
+    color: var(--text);
+    font-weight: 600;
+    margin: 0 0 .75rem;
+}
+
+.scan-note {
+    color: var(--muted);
+    font-size: .9rem;
+    margin: 0 0 .75rem;
+}
+
+/* The note belongs to the lead above it. */
+.scan-lead + .scan-note {
+    margin-top: -.4rem;
+}
+
+/* Outline, not a flood fill — the palette's accent rule. */
+.scan-warning {
+    border: var(--border-width) solid var(--late);
+    border-radius: var(--radius);
+    color: var(--late);
+    font-size: .9rem;
+    margin: 0 0 .75rem;
+    overflow-wrap: anywhere;
+    padding: .55rem .7rem;
+}
+
 /* An expense a bill recorded: what follows the bill is shown as plain text,
    so only the date looks like something to change. */
 .from-bill-note {
     color: var(--muted);
```

- [ ] **Step 3: Wire the page**

`bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor`:

```diff
--- a/bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor
+++ b/bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor
@@ -31,12 +31,46 @@
             </button>
         </div>
     }
 
-    <button type="button" class="add" @onclick="OpenNew">
-        <Icon Name="plus" Size="16" Class="me-1" />
-        Add expense
-    </button>
+    @* A scanned receipt whose expense was saved but whose photos were not
+       stored. The photos are still in memory here, so Try again sends only
+       them — the expense exists once, whatever happens. *@
+    @foreach (var pending in _pendingUploads)
+    {
+        <div @key="pending" class="upload-notice" role="alert">
+            <Icon Name="warning" Size="18" />
+            <span class="upload-text">
+                @pending.Merchant was saved, but its @(pending.Photos.Count == 1 ? "photo" : "photos") couldn't be stored.
+            </span>
+            <button type="button" class="ghost" disabled="@_isRetryingUpload"
+                    @onclick="@(() => RetryUploadAsync(pending))">
+                Try again
+            </button>
+            <button type="button" class="ghost" disabled="@_isRetryingUpload"
+                    @onclick="@(() => DiscardUpload(pending))">
+                Discard
+            </button>
+        </div>
+    }
+
+    @* The page's two verbs, side by side. Scan receipt is a label around a
+       file input, so tapping it opens the phone's own chooser — Take Photo or
+       Photo Library — with no script of ours. What is chosen goes to the scan
+       sheet at the foot of this file. *@
+    <div class="actions">
+        <label class="add scan">
+            <Icon Name="camera" Size="16" Class="me-1" />
+            Scan receipt
+            <InputFile @key="_scanInputKey" class="visually-hidden" accept="image/*" multiple
+                       OnChange="OnScanFilesChosenAsync" />
+        </label>
+
+        <button type="button" class="add" @onclick="OpenNew">
+            <Icon Name="plus" Size="16" Class="me-1" />
+            Add expense
+        </button>
+    </div>
 
     <div class="search">
         <Icon Name="magnifying-glass" Size="16" Class="search-icon" />
         @* One-way plus @oninput, debounced — see the Bills page's search. *@
@@ -173,12 +207,19 @@
                  IsNew="@_formIsNew"
                  Saving="@_isSaving"
                  FromBill="@_formFromBill"
                  OnSave="@SaveFormAsync"
+                 ScannedPhotos="@_formPhotos"
+                 Reading="@_formReading"
                  OnCancel="@CloseForm"
-                 OnDelete="@DeleteFormExpenseAsync" />
+                 OnDelete="@DeleteFormExpenseAsync"
+                 OnDeletePhoto="@DeleteFormPhotoAsync" />
 }
 
+@* Always here, and renders nothing until it holds a photo. Outside .spending
+   for the reason the other dialogs are. *@
+<ReceiptScanSheet @ref="_scanSheet" OnScanned="@OpenScanned" />
+
 @* The Bills page's bulk-delete dialog, about expenses. Guarded on the count as
    well, for the reason given there. *@
 @if (_isConfirmingBulkDelete && SelectedCount > 0)
 {
```

`bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs`:

```diff
--- a/bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs
+++ b/bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs
@@ -1,9 +1,11 @@
 using System.Globalization;
 using BillsFrontEndBlazor.Models;
 using BillsFrontEndBlazor.Services;
 using BillsMinimalApi.Contracts;
+using BillsFrontEndBlazor.Shared;
 using Microsoft.AspNetCore.Components;
+using Microsoft.AspNetCore.Components.Forms;
 
 namespace BillsFrontEndBlazor.Pages
 {
     /// <summary>
@@ -55,8 +57,31 @@ namespace BillsFrontEndBlazor.Pages
         /// <summary>The form is for an expense a bill recorded: date only.</summary>
         private bool _formFromBill;
         private bool _isSaving;
 
+        /// <summary>The scan sheet. Always rendered, so never null once the
+        /// page is on screen.</summary>
+        private ReceiptScanSheet? _scanSheet;
+
+        /// <summary>Changing it replaces the Scan receipt file input, which is
+        /// the only way to empty one — see ReceiptScanSheet.</summary>
+        private int _scanInputKey;
+
+        /// <summary>The photos behind the form, when it was filled from a
+        /// scan. They are stored once the expense has an id to store them on.</summary>
+        private IReadOnlyList<ScannedPhoto>? _formPhotos;
+
+        /// <summary>What was read from <see cref="_formPhotos"/>.</summary>
+        private ReceiptReading? _formReading;
+
+        /// <summary>Scanned receipts whose expense was saved but whose photos
+        /// were not stored, kept until they are or until they are discarded.</summary>
+        private readonly List<PendingUpload> _pendingUploads = new();
+
+        private bool _isRetryingUpload;
+
+        private sealed record PendingUpload(long ExpenseId, string Merchant, IReadOnlyList<ScannedPhoto> Photos);
+
         private sealed record ExpenseSection(DateTime Month, string Title, List<Expense> Expenses, decimal Total);
 
         private bool IsSearching => !string.IsNullOrWhiteSpace(_searchText);
 
@@ -395,16 +420,168 @@ namespace BillsFrontEndBlazor.Pages
             // yesterday. See Bills.razor.cs's OpenCreateModal.
             _form = new Expense { Date = _today, Paid = true };
             _formIsNew = true;
             _formFromBill = false;
+            _formPhotos = null;
+            _formReading = null;
+        }
+
+        // -- Scanning -----------------------------------------------------------------
+
+        private async Task OnScanFilesChosenAsync(InputFileChangeEventArgs e)
+        {
+            DisarmPaid();
+
+            if (_scanSheet is not null)
+            {
+                await _scanSheet.AddFilesAsync(e);
+            }
+
+            _scanInputKey++;
+        }
+
+        /// <summary>
+        /// The add-expense form, filled from a reading. A value the model could
+        /// not read is left as a new expense has it — today, no store, no
+        /// total, Other — and when nothing was read at all the form is simply
+        /// empty, with the photos and the reason above it. Paid is ticked: a
+        /// receipt in hand is money already gone.
+        /// </summary>
+        private void OpenScanned(ReceiptScan scan)
+        {
+            DisarmPaid();
+
+            var reading = scan.Reading;
+
+            _form = new Expense
+            {
+                Merchant = reading.Merchant ?? string.Empty,
+                Date = reading.Date ?? _today,
+                Total = reading.Total ?? 0m,
+                Category = reading.Category,
+                Paid = true,
+                Items = reading.Items
+                    .Select(i => new ExpenseItem { Name = i.Name, Amount = i.Amount })
+                    .ToList(),
+            };
+
+            _formIsNew = true;
+            _formFromBill = false;
+            _formPhotos = scan.Photos;
+            _formReading = reading;
+        }
+
+        /// <summary>
+        /// Stores a scanned receipt's photos on the expense just created from
+        /// it. On failure the expense stays and the photos stay in memory, in
+        /// a notice with Try again. Returns whether they were stored.
+        /// </summary>
+        private async Task<bool> StorePhotosAsync(long? expenseId, string merchant, IReadOnlyList<ScannedPhoto> photos)
+        {
+            if (expenseId is { } id)
+            {
+                var result = await Expenses.UploadPhotosAsync(id, photos);
+
+                if (result.Success)
+                {
+                    return true;
+                }
+
+                _pendingUploads.Add(new PendingUpload(id, merchant, photos));
+            }
+
+            Toasts.ShowError("Saved, but the photos couldn't be stored");
+            return false;
+        }
+
+        /// <summary>The upload only: the expense is already saved.</summary>
+        private async Task RetryUploadAsync(PendingUpload pending)
+        {
+            if (_isRetryingUpload)
+            {
+                return;
+            }
+
+            _isRetryingUpload = true;
+
+            try
+            {
+                var result = await Expenses.UploadPhotosAsync(pending.ExpenseId, pending.Photos);
+
+                if (result.Success)
+                {
+                    _pendingUploads.Remove(pending);
+                    Toasts.ShowSuccess($"Photos stored with {pending.Merchant}");
+                    await LoadAsync();
+                }
+                else if (result.IsNotFound)
+                {
+                    // Deleted since. There is nothing left to put them on.
+                    _pendingUploads.Remove(pending);
+                    Toasts.ShowError("That expense no longer exists, so its photos were dropped.");
+                }
+                else
+                {
+                    Toasts.ShowError("The photos still couldn't be stored. Is the API running?");
+                }
+            }
+            finally
+            {
+                _isRetryingUpload = false;
+            }
+        }
+
+        // A void method rather than an inline List.Remove — see ExpenseForm's RemoveItem.
+        private void DiscardUpload(PendingUpload pending) => _pendingUploads.Remove(pending);
+
+        private async Task DeleteFormPhotoAsync(long photoId)
+        {
+            if (_form is not { } form || _isSaving)
+            {
+                return;
+            }
+
+            _isSaving = true;
+
+            try
+            {
+                var result = await Expenses.DeletePhotoAsync(photoId);
+
+                // Already gone is the state the tap asked for.
+                if (result.Success || result.IsNotFound)
+                {
+                    form.PhotoIds = form.PhotoIds.Where(id => id != photoId).ToArray();
+
+                    // The row behind the form, so its receipt icon is right
+                    // without a reload. Deleting a photo does not touch the
+                    // expense's version, so the form can still be saved.
+                    if (_list.Items.FirstOrDefault(e => e.Id == form.Id) is { } row)
+                    {
+                        row.PhotoIds = form.PhotoIds.ToArray();
+                    }
+
+                    Toasts.ShowSuccess("Photo deleted");
+                    return;
+                }
+
+                Toasts.ShowError(result.Status == System.Net.HttpStatusCode.Unauthorized
+                    ? "Your session has expired. Reload the page to sign in again."
+                    : "Could not delete the photo. Is the API running?");
+            }
+            finally
+            {
+                _isSaving = false;
+            }
         }
 
         private void OpenEdit(Expense expense)
         {
             DisarmPaid();
 
             _form = expense.Copy();
             _formIsNew = false;
+            _formPhotos = null;
+            _formReading = null;
 
             // A bill's expense follows the bill: the form offers its date only.
             _formFromBill = expense.IsFromBill;
         }
@@ -412,8 +589,10 @@ namespace BillsFrontEndBlazor.Pages
         private void CloseForm()
         {
             _form = null;
             _formFromBill = false;
+            _formPhotos = null;
+            _formReading = null;
             _isSaving = false;
         }
 
         private async Task SaveFormAsync()
@@ -447,13 +626,25 @@ namespace BillsFrontEndBlazor.Pages
                     }
 
                     var monthName = movedTo?.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
 
-                    Toasts.ShowSuccess(_formIsNew
-                        ? monthName is null ? $"Added {form.Merchant}" : $"Added {form.Merchant} to {monthName}"
-                        : fromBill
-                            ? monthName is null ? "Date changed" : $"Date changed — now in {monthName}"
-                            : monthName is null ? "Expense updated" : $"Expense moved to {monthName}");
+                    // Save, then upload: the photos need the expense's id. If
+                    // they cannot be stored the expense is kept — it exists
+                    // once — and StorePhotosAsync has said so in place of the
+                    // toast below.
+                    var photosStored = !_formIsNew
+                        || _formPhotos is not { Count: > 0 } photos
+                        || await StorePhotosAsync(result.CreatedId, form.Merchant, photos);
+
+                    if (photosStored)
+                    {
+                        Toasts.ShowSuccess(_formIsNew
+                            ? monthName is null ? $"Added {form.Merchant}" : $"Added {form.Merchant} to {monthName}"
+                            : fromBill
+                                ? monthName is null ? "Date changed" : $"Date changed — now in {monthName}"
+                                : monthName is null ? "Expense updated" : $"Expense moved to {monthName}");
+                    }
+
                     CloseForm();
                     await LoadAsync();
                     return;
                 }
```

`bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css`:

```diff
--- a/bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css
+++ b/bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css
@@ -78,8 +78,46 @@ .add {
     padding: .5rem 1rem;
     width: 100%;
 }
 
+/* Scan receipt and Add expense, side by side at every width. Equal halves on
+   a phone, so each is a full thumb wide. */
+.actions {
+    display: grid;
+    gap: .5rem;
+    grid-template-columns: repeat(2, minmax(0, 1fr));
+}
+
+/* Scan receipt is a label, not a button: the file input inside it is what a
+   tap reaches. The input is visually hidden but still takes focus, so the
+   focus ring is drawn on the label. */
+.scan {
+    margin: 0;
+}
+
+.scan:focus-within {
+    outline: 2px solid var(--accent);
+    outline-offset: 2px;
+}
+
+/* A saved expense whose photos still need storing. Outline, not a flood fill. */
+.upload-notice {
+    align-items: center;
+    border: var(--border-width) solid var(--late);
+    border-radius: var(--radius);
+    color: var(--text);
+    display: flex;
+    flex-wrap: wrap;
+    gap: .5rem;
+    padding: .6rem .75rem;
+}
+
+.upload-text {
+    flex: 1 1 12rem;
+    min-width: 0;
+    overflow-wrap: anywhere;
+}
+
 .search {
     align-items: center;
     display: flex;
     gap: .5rem;
@@ -278,10 +316,14 @@ @container (min-width: 48rem) {
         flex-direction: row;
         justify-content: space-between;
     }
 
+    /* As wide as their labels, at the left, rather than half the page each. */
+    .actions {
+        display: flex;
+    }
+
     .add {
-        align-self: flex-start;
         width: auto;
     }
 
     .search input {
```

- [ ] **Step 4: Build, and run every test**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: `Build succeeded.` with `0 Warning(s)` and `0 Error(s)`.

Run: `dotnet test BillsMinimalApi/BillsMinimalApi.sln`
Expected: two `Passed!` lines — `Passed: 373` for `BillsMinimalApi.UnitTests` and `Passed: 293` for `BillsMinimalApi.Tests`.

- [ ] **Step 5: Check it in a browser, with no API key**

No key is used in this task, and none is needed: without one the API answers every read with "Receipt reading isn't set up on this server.", which is the spec's unreadable path — the form opens empty with the photos. Start the stack with the variable forced empty, so that a key in your shell cannot be picked up and nothing can be spent:

```bash
ANTHROPIC_API_KEY= docker compose up --build -d
```

Wait until `docker compose ps` shows `api` as `healthy`. The repo's own screenshots stand in for receipt photos: `docs/screenshots/spending-phone.png`, `docs/screenshots/bills-phone.png`, `docs/screenshots/reports-phone.png`, `docs/screenshots/login.png`, `docs/screenshots/bills.png` (give `browser_file_upload` their absolute paths).

With the Playwright MCP tools, `browser_resize` to **390×844**, `browser_navigate` to `http://localhost:5254/Account/Login`, sign in as `demo@billsapp.dev` / `Demo12345`, open the menu and tap **Spending**. Take a screenshot at each check.

1. **The two buttons.** Scan receipt (camera icon) and Add expense sit side by side in the outline style, each at least 44px tall: `browser_evaluate` `() => [...document.querySelectorAll('.spending .actions .add')].map(e => e.getBoundingClientRect().height)` returns two numbers, both ≥ 44.
2. **The sheet.** Click **Scan receipt**; in the file chooser upload `spending-phone.png` and `bills-phone.png`. The sheet opens full-screen with two thumbnails in that order, each with an ×, then **Add another photo**, **Cancel** and **Read receipt**. Drop the second with its ×; one thumbnail is left.
3. **The cap.** Click **Add another photo** and upload four files at once. The sheet holds four thumbnails, **Add another photo** is gone, and a toast says "A receipt can have up to 4 photos — the extra ones were left out."
4. **Cancel leaves nothing.** Click **Cancel**. The sheet closes and the list is unchanged. Click **Scan receipt** again and upload `spending-phone.png` and `bills-phone.png`: the sheet opens with only those two.
5. **Reading.** Click **Read receipt**. The sheet is disabled and says "Reading your receipt…", then closes and the add-expense form opens: the two thumbnails above the fields, "Receipt reading isn't set up on this server.", every field as for a new expense (store empty, date today, category Other), Paid ticked. There is no "Read from your receipt" line, because nothing was read.
6. **Save stores the photos.** Type store `Test receipt` and total `12.34`, and Save. A toast says the expense was added; no "couldn't be stored" toast or notice appears; the new row shows the receipt icon in its meta line.
7. **The saved photos.** Tap the row. The edit form shows two thumbnails above the fields, each a link with `target="_blank"` to `receipt-photo/{id}`, and a delete button under each. `browser_evaluate` `() => fetch(document.querySelector('a[href^="receipt-photo/"]').href).then(r => [r.status, r.headers.get('content-type'), r.headers.get('cache-control')])` returns `[200, "image/jpeg", "private, max-age=86400"]`. Take the screenshot for the docs here, with `browser_take_screenshot` saved as `docs/screenshots/receipt-photos-phone.png`.
8. **Deleting one.** Tap the delete button under the first thumbnail; a confirmation appears in the form, under the photos, and nothing is deleted yet; confirm it. A toast says "Photo deleted" and one thumbnail is left. Delete that one too, close the form: the row's receipt icon is gone.
9. **Signed out, no photo.** Sign out with the menu's **Sign out**, then `browser_navigate` to `http://localhost:5254/receipt-photo/1`: the browser lands on the sign-in page (`/Account/Login?ReturnUrl=…`) and no image is served. Sign in again and go back to **Spending**.
10. **Deleting the expense.** Scan one photo again, save it as `Test receipt 2`, open it and delete the expense. It leaves the list; nothing else to check here — the cascade is covered by the integration tests.

Then at **320×700**, repeat checks 1, 2 and 5: nothing overflows horizontally (`browser_evaluate` `() => document.documentElement.scrollWidth <= 320` is `true`, with the sheet open and again with the form open). Then at **1280×800**: the two buttons are still a pair, the sheet and the form are centred dialogs rather than full-screen, and a row with photos shows its icon on the one line. Then switch to light mode with the Light/Dark switch and repeat checks 1, 2, 5 and 7 at 390px.

Not checked here, and why: the filled form, the model's note and the duplicate warning need a real reading, so the controller checks them in Task 9. **Try again** needs the upload to fail after the create succeeds, which cannot be arranged from a browser without stopping the API between two requests of one click; its code path is the same `UploadPhotosAsync` call check 6 exercises, and the notice's markup is in Step 3. Say so in your report rather than claiming it was seen.

If any check fails, fix it and re-run that check before going on. When done, delete the test expenses that are left and stop the stack:

```bash
docker compose down
```

- [ ] **Step 6: Commit**

```bash
git add bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor.css bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor.css bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css docs/screenshots/receipt-photos-phone.png
git commit -m "Scan a receipt from the Spending page, check the reading in the expense form, and keep its photos with the expense" -- bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor bills-frontend/BillsFrontEndBlazor/Shared/ExpenseGroup.razor.css bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor bills-frontend/BillsFrontEndBlazor/Shared/ExpenseForm.razor.css bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.cs bills-frontend/BillsFrontEndBlazor/Pages/Spending.razor.css docs/screenshots/receipt-photos-phone.png
```

---

### Task 9: Read real receipts with the owner, then the docs

**Steps 1–5 are done by the controller, with the owner present — not by an implementer subagent.** They are the only place in this plan where the model is called and money is spent (a few cents), with the owner's own key. Steps 6–9 can be handed to an implementer afterwards; give it the "Live read results" section the controller wrote.

**Files:**
- Modify: `docs/superpowers/plans/2026-12-09-receipt-scanning.md` (this file: a "Live read results" section at its end)
- Create: `docs/screenshots/receipt-scan-phone.png`
- Modify: `README.md`
- Modify: `BillsMinimalApi/README.md`
- Modify: `bills-frontend/BillsFrontEndBlazor/README.md`

**Interfaces:**
- Consumes: everything Tasks 1–8 built, running under `docker compose`; `docs/screenshots/receipt-photos-phone.png` from Task 8.
- Produces: the record of what the model got right and wrong, the screenshot of a filled form, and the three READMEs brought up to date.

**Constraints that apply here:** the key is exported in the owner's own shell and nowhere else — never typed into a file, a commit, this plan, a chat message or a screenshot. Receipt contents are never logged, and this task checks that. The screenshot that goes in the README is of a receipt the owner is happy to publish. Test counts are 373 unit and 293 integration, 666 in all.

- [ ] **Step 1: Run everything**

Run: `dotnet test BillsMinimalApi/BillsMinimalApi.sln`
Expected: `Passed: 373` for `BillsMinimalApi.UnitTests` and `Passed: 293` for `BillsMinimalApi.Tests`, no failures.

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: `Build succeeded.` with `0 Warning(s)`.

- [ ] **Step 2 (controller, with the owner): start the stack with the owner's key**

Ask the owner to run this in their own terminal, with their key already exported there (`export ANTHROPIC_API_KEY=…` typed by them, not by you, and not shown to you):

```bash
docker compose up --build -d
```

Then check the API picked it up without printing it:

```bash
docker compose exec api sh -c 'test -n "$ANTHROPIC_API_KEY" && echo "key present" || echo "key missing"'
```

Expected: `key present`. If the owner has no key yet, stop here: the spec makes the live read a condition of calling this done, so report that the branch is waiting on it rather than skipping ahead.

- [ ] **Step 3 (controller, with the owner): read three to five real receipts**

On the owner's phone, or in a browser at 390px with photos of their receipts, sign in, open **Spending**, and scan each of these with **Scan receipt**:

1. a long receipt, in two to four photos taken top to bottom;
2. a faded or crumpled one;
3. a screenshot of an e-receipt;
4. and, if the owner has them to hand, one with a discount or coupon line and one in a category that is not Groceries.

For each, compare the filled form with the paper and write down: was it readable; store, date, total, category — right or wrong, and what it said instead; how many items against how many printed, and any wrong price; whether discounts came out negative; the note it gave; how long the read took. Save at least one, then scan the same receipt a second time: the form must show "You may already have this: …" naming the one just saved, and must still allow saving.

For a receipt that reads well and that the owner is happy to publish, take the README's screenshot with the form filled in, at 390×844: `docs/screenshots/receipt-scan-phone.png`.

If a read comes back as "Couldn't read this receipt." for every receipt, the request is being refused rather than the receipts being hard. Run `docker compose logs api | grep "Receipt read"`: a line `Receipt read failed: the API answered 400 (request req_…)` means the API rejected the request's shape (the likeliest causes are the schema's nullable fields or the `fallbacks` setting, neither of which could be tried while planning). Stop, and report the status and the request id; do not change the request by guesswork.

- [ ] **Step 4 (controller): check nothing a receipt said was logged**

Run: `docker compose logs api | grep "Receipt read"`
Expected: one line per read of the form `Receipt read: 2 photos, model claude-sonnet-5-5, 3184 input tokens, 412 output tokens, 7421 ms, readable True` — counts, the model, a duration and readable or not.

Run: `docker compose logs api | grep -i -c "<a store name from one of the receipts just read>"` with a real store name from Step 3 in place of the angle-bracketed text.
Expected: `0`.

Then `docker compose down`.

- [ ] **Step 5 (controller): record the results in this plan**

Append a section `## Live read results` to the end of this file: the date, the model, one row per receipt with what Step 3 wrote down (kind of receipt, photos, readable, what was wrong, seconds, input and output tokens from the log line), and one closing paragraph on anything the instructions in `ReceiptRequest.Instructions` should say differently. Name no card numbers and nothing else from a receipt beyond the store and the fields compared. If the instructions need changing, that is a new task with its own test in `ReceiptRequestTests`, agreed with the owner — not an edit made here.

- [ ] **Step 6: Root `README.md`**

In `### Spending`, after the paragraph that ends "because everything else follows the bill.", add:

```markdown
**Scan receipt** takes a purchase from a photo instead of from typing. Choose up
to four photos — the phone offers its camera or its library, and a long receipt
can be taken top to bottom in several — and Claude reads the store, the date,
the total, a category and the line items. Nothing is saved at that point: the
reading opens in the same form as **Add expense**, marked as read from a
receipt, for you to check and correct. A receipt that looks like one you already
have — the same total within three days — says so, and lets you save anyway.

<img src="docs/screenshots/receipt-scan-phone.png" width="300" alt="The add-expense form on a phone, filled in from a photographed receipt, with the photo above the fields">

Saving keeps the photos with the expense. Its row shows a receipt icon, the
edit form shows the photos and opens one full size when tapped, and deleting the
expense deletes them. A receipt that cannot be read still opens the form, empty,
with the photos attached, so it can be typed in and kept.
```

In `## Run with Docker`, after the paragraph that ends "which is correct but makes for a duller first look.", add:

````markdown
Reading receipts needs an Anthropic API key, which the stack takes from your
shell and from nowhere else:

```bash
export ANTHROPIC_API_KEY=...   # yours; it is never written to a file here
docker compose up --build
```

Without one everything else works, and **Scan receipt** opens an empty form with
your photos and "Receipt reading isn't set up on this server."
````

(The `bash` block inside is part of what is added.)

In `## Tests`: change `545 tests in two projects` to `666 tests in two projects`; change `**227 integration tests**` to `**293 integration tests**`, and in that sentence add `, receipt photos and their four-photo cap, reading a receipt through a stand-in for the model, the per-user read limit` after `the expense routes`; change `**318 unit tests**` to `**373 unit tests**`, and add `, what turns a model's reading of a receipt into something safe to put in a form, the request sent to the model` after `the demo purchases`.

- [ ] **Step 7: `BillsMinimalApi/README.md`**

In `### Rate limiting`, change "Three limits, because sign-in, the readiness probe and everything else are not the same problem:" to "Four limits, because sign-in, the readiness probe, reading a receipt and everything else are not the same problem:", add this row to the end of the table:

```markdown
| `RateLimiting:ReceiptReads` | `POST /restapi/receipts/read` | 30 / hour **per user** | fixed window |
```

and add this paragraph after the one that ends "faster than one a second.":

```markdown
Reading a receipt is the one request here that costs money — a few cents to the
model each time — so it is counted per signed-in user rather than per address,
and by the hour. It is also the one limit that is not a rate-limiter policy. The
limiter middleware runs before authentication, so that a flood is refused before
any token is validated, which means it cannot know who is asking;
`ReceiptReadLimitFilter` is an endpoint filter that runs after authorization and
asks `ReceiptReadLimiter` for a permit under the user's id. The answer over the
limit is the same 429 problem document, and the general limit still applies on
top.
```

In `## Endpoints`, add these rows to the table after the `DELETE /restapi/BillDtos/{id}` row:

```markdown
| `POST` | `/restapi/receipts/read` | 200 + a reading | 400, **429** |
| `POST` | `/restapi/expenses/{id}/photos` | 201 + photo ids | 400, 404, **409** |
| `GET` | `/restapi/receipt-photos/{id}` | 200 + the image | 404 |
| `DELETE` | `/restapi/receipt-photos/{id}` | 204 | 404 |
```

After the `### Expenses` section's **Validation** paragraph and before `#### Categories`, add:

````markdown
#### Receipts

A receipt becomes an ordinary purchase, in two steps that do not depend on each
other: **read** the photos, then — once the expense has been saved the usual
way — **store** them on it.

| Method | Route | What it does |
|---|---|---|
| `POST` | `/restapi/receipts/read` | Multipart, field `photos`, 1–4 images. Asks the model to read them as one receipt. Stores nothing. 200 with a reading |
| `POST` | `/restapi/expenses/{id}/photos` | Multipart, field `photos`, 1–4 images. Stores them on the expense; 201 with all of the expense's photo ids |
| `GET` | `/restapi/receipt-photos/{id}` | The image, with its content type and `Cache-Control: private, max-age=86400` |
| `DELETE` | `/restapi/receipt-photos/{id}` | 204 |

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
`date` is UTC midnight, `total` is rounded to cents and null below 0.01,
`category` is `Other` when it was not one of the thirteen, and `items` are capped
at 200 with unnamed lines dropped and discounts negative.
`possibleDuplicates` is up to three of your expenses with the same total dated
within three days either side, newest first, and is empty unless both a date and
a total were read. It is a warning for the client to show; nothing is refused.

**The model** sits behind `IReceiptReader`. `ClaudeReceiptReader` sends one
Messages request through Anthropic's C# SDK — the photos in order, then the
instructions — with the answer constrained by a JSON schema whose category is an
enum of the thirteen names, so the reply always parses. It runs at low effort
with a 60-second deadline over the whole call. A refusal, a timeout, an API error
and a missing key all come back as `readable: false`. `ReceiptReadings.FromRaw`,
in `BillsMinimalApi.Contracts`, is what turns the model's answer into the reading
above, and it is unit tested there. The log line for a read has the photo count,
the model, the token counts, the duration and readable or not — never anything
the receipt said.

**Configuration.**

| Setting | Where | Default |
|---|---|---|
| `ANTHROPIC_API_KEY` | the environment only — never `appsettings.json` | none: reading answers "isn't set up" |
| `Receipts:Model` | `appsettings.json` | `claude-sonnet-5-5` |
| `RateLimiting:ReceiptReads` | `appsettings.json` | 30 per 3600 seconds, per user |

`docker-compose.yml` passes `ANTHROPIC_API_KEY` through from your shell.

**Storage.** `ReceiptPhotos` holds the bytes (`bytea`), the content type, a
position from 1 to 4 that is unique within the expense, and the owner, stamped
and filtered exactly as an expense's is. It is its own entity rather than part
of `Expense`, so reading expenses never loads an image, and it is deleted with
its expense.
````

(The `json` block inside is part of what is added.)

In `#### Migrations`, change "Two migrations add the ledger:" to "Three migrations add the ledger and its receipts:" and add this item after the `AddExpenses` one:

```markdown
- **`AddReceiptPhotos`** creates the `ReceiptPhotos` table and touches no
  existing row.
```

In `### Automated tests`: change `545 tests across two projects` to `666 tests across two projects`, the unit row's `318` to `373`, the integration row's `227` to `293`; and under `#### Integration tests` change `227 tests in` to `293 tests in`.

Run: `grep -n "545\|227\|318" README.md BillsMinimalApi/README.md`
Expected: no line that is a test count (a match inside an unrelated number, if any, is left alone).

- [ ] **Step 8: `bills-frontend/BillsFrontEndBlazor/README.md`**

In `### 🛍️ Spending (`/spending`)`, after the paragraph that ends "tall." and before the desktop screenshot, add:

```markdown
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
`GET /receipt-photo/{id}` is an endpoint of this app, behind its sign-in cookie:
it fetches the photo from the API with the signed-in user's token and streams it
back with the same content type and `Cache-Control: private, max-age=86400`. It
is the `/reports/bills.csv` pattern again — a plain request with no circuit,
whose token comes from `HttpContext.User`.
```

In `### 🏗️ Backend API`, after the last paragraph of the section, add:

```markdown
Receipts go through `ExpenseService` too: `ReadReceiptAsync` returns a
`ReceiptReadResult` whose message for a **429** is "Too many receipts read in the
last hour — try again later.", and `UploadPhotosAsync` and `DeletePhotoAsync`
return the same `ExpenseWriteResult` as every other write.
```

- [ ] **Step 9: Commit the docs**

Before committing, open `docs/screenshots/receipt-scan-phone.png` and confirm it shows no card number and nothing the owner has not agreed to publish.

```bash
git add README.md BillsMinimalApi/README.md bills-frontend/BillsFrontEndBlazor/README.md docs/screenshots/receipt-scan-phone.png docs/superpowers/plans/2026-12-09-receipt-scanning.md
git commit -m "Document receipt scanning, its key and its limit, and record how the model read real receipts" -- README.md BillsMinimalApi/README.md bills-frontend/BillsFrontEndBlazor/README.md docs/screenshots/receipt-scan-phone.png docs/superpowers/plans/2026-12-09-receipt-scanning.md
```

Run: `git status --short`
Expected: exactly the two lines that were there before this plan started — `D  docs/mobile-layout-follow-up.md` and `?? overview.png` — and nothing else.

- [ ] **Step 10: Finish the branch**

Use superpowers:finishing-a-development-branch.

---

## Spec coverage

| Spec section | Task |
|---|---|
| Spending page: two buttons | 8 |
| Scan sheet: thumbnails, ×, Add another photo, Read receipt, Cancel, shrinking, "Reading your receipt…" | 7 |
| Review: thumbnails, "Read from your receipt", note, duplicate warning, Paid ticked, unreadable opens empty | 8 (markup and wiring), 9 (seen with a real reading) |
| Save, then upload; photos kept in memory; Try again | 6 (`CreatedId`, `UploadPhotosAsync`), 8 |
| Rows with photos, thumbnails in the edit form, full size in a new tab, delete asks first | 8 |
| `POST /restapi/receipts/read` | 4 |
| `POST /restapi/expenses/{id}/photos`, `GET` and `DELETE /restapi/receipt-photos/{id}` | 3 |
| `photoIds` on every read, ignored on write | 2 |
| Checks on uploaded images; 409 for a bill's expense; 404 for another user's | 3 (and 4 for the read route) |
| `ReceiptReading` and its rules | 1 |
| Possible duplicates | 4 |
| `IReceiptReader`, `ClaudeReceiptReader`, the request settings, failures as `readable: false`, logging | 4 (seam, route, log line), 5 (Claude) |
| Storage: `ReceiptPhoto`, migration `AddReceiptPhotos`, seeder adds none | 2 |
| Rate limit | 4 |
| Configuration: key, `Receipts:Model`, docker-compose | 5 |
| Showing photos in the browser: `/receipt-photo/{id}` | 6 |
| Errors table | 3, 4, 6, 7, 8 |
| Testing: integration | 2, 3, 4 |
| Testing: unit | 1, 5 |
| Testing: manual, with a real key | 9 |
| Testing: browser at 390, 320, 1280, light and dark | 8, 9 |
| Docs | 9 |

## Live read results

Run on 2026-12-09 with `claude-sonnet-5-5` (effort low, structured output), through the app in a browser at 390×844 on the owner's Mac, signed in as the demo user. The owner had no receipt photos, so the four receipts are made-up Canadian ones, generated as photos (wood-table background, light gradient, grain, a slight tilt): every store, address and number on them is invented. Real crumpled paper, a real phone camera and the phone's own HEIC-to-JPEG conversion are still unseen. The phone could not be used. Over the owner's home Wi-Fi, the iPhone (Safari and Brave alike) loses the Blazor connection whenever it carries nothing for about 7.5 s ("Rejoin failed" over and over). The same address from the Mac holds steady. The owner deferred that ("folder for now").

| # | Receipt | Photos | Readable | Wrong | Seconds | Input tokens | Output tokens |
|---|---|---|---|---|---|---|---|
| 1 | Long grocery receipt (Maple Grove Market, ON, 30 lines + an instant saving), ambiguous date `12/08/26` | 3, overlapping | yes | nothing: store, 2026-12-08, $176.26, Groceries, all 31 lines once each, saving −1.00 | 9.5 | 9,251 | 826 |
| 2 | Faded restaurant slip with a tip (Queen West Noodle Bar, ON) | 1 | yes | nothing: store, 2026-12-05, $83.60 with the tip, Dining, 6 items. Note: "Receipt text is faded; total of 83.60 includes 11.00 tip added to 72.60 amount." | 2.3 | 4,257 | 226 |
| 3 | E-receipt screenshot of an order email (Northline Outfitters, BC, GST + PST, promo code) | 1 | yes | nothing: store, 2026-12-03, $191.35, Shopping, 3 items, promo −30.15. Note: "This is an emailed order confirmation, not a printed receipt; the total is in CAD." | 2.0 | 3,329 | 211 |
| 4 | Bilingual pharmacy receipt (Pharmacie Rivière-Bleue, QC, GST + QST, member price and coupon), ambiguous date `03/12/26` | 1 | yes | nothing: store, 2026-12-03, $59.14, Health, 8 lines, −3.00 and −1.80. Note: "Date 03/12/26 read as day/month/year (French-language receipt), giving 2026-12-03." | 2.4 | 4,257 | 296 |
| 5 | Receipt 1 again, after saving it | 3 | yes | **date**: 2026-08-12 instead of 2026-12-08. Note: "Date 12/08/26 is ambiguous; read as day/month/year (2026-08-12) since December 8 2026 is also before today, so Aug 12 is not nearest — please verify." So no duplicate warning (its window is ±3 days) | 8.4 | 9,251 | 887 |
| 6 | Receipt 3 again, then saved | 1 | yes | nothing | 1.6 | 3,329 | 145 |
| 7 | Receipt 3 a third time, after saving it | 1 | yes | nothing. The form showed "You may already have this: Northline Outfitters, Dec 3, $191.35." and Save stayed enabled | 2.2 | 3,329 | 211 |

Every read logged one line of counts, model, duration and readable; nothing else. `grep -i -c` for each store name, an item name, a promo code and two totals came back 0 in both the API's and the web app's logs. The seven reads cost about $0.10 at $2 / $10 per million tokens. The README screenshot `docs/screenshots/receipt-scan-phone.png` is read 1's filled form. The "Try again / Discard" notice (photo upload failing after a save) was not triggered. In the form, amounts appear exactly as the model wrote them, so the same receipt can show `83.6`, `18.0` or `-3.0` one time and `38.00` another.

On `ReceiptRequest.Instructions`: everything but one date came back right. The one date the model got wrong is the case the rule exists for. The same photos of `12/08/26` gave 8 December once and 12 August once. The second time, the model's own note shows the "nearest on or before today" comparison done wrongly, at effort low. Writing more instructions is unlikely to make that comparison reliable. Better to take it away from the model: it reports the date as printed and whether the receipt's own clues settle the order, and the server picks the reading nearest on or before today. That is a new task with its own tests, for the owner to agree to.

The owner agreed to three changes after this read. The server now chooses between day/month and month/day, nearest on or before today (`dateOrderClear` from the model), and the request no longer carries today's date. Every amount in a reading carries two decimal places. Stored photos are sent with `Cache-Control: private, no-cache`. All three were done as Task 10 (9c0d448, edfe565, a5d29b2), outside this plan's numbered tasks.
