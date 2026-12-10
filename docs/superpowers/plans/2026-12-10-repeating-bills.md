# Repeating Bills Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Bills that come back on a schedule. A series makes its next bill when the app is used. A
series can pay itself (autopay). A bill can be charged to a card, and then its spending stays
pending.

**Architecture:**
- **Shared rules.** Pure schedule arithmetic, preview wording and the API's messages live in
  `BillsMinimalApi.Contracts`, shared by the API and the Blazor app.
- **Data.** The API gains a `BillSeries` table. `Bill` gains `SeriesId` and `ChargedToCard`.
- **Catch-up.** An endpoint filter runs before every GET on the bills and expenses routes. It runs
  inside one transaction, under a per-user Postgres advisory lock.
- **Blazor.**
  - A `RepeatPicker` select: a chip in the add box, and a field in the forms;
  - a ↻ button on each row that opens a `RepeatSheet`;
  - three new fields in the New bill form.

**Tech Stack:**
- .NET 10 Minimal API, EF Core 10 with Npgsql, PostgreSQL 16;
- Blazor Server;
- xUnit, with Testcontainers for the integration tests.

**Spec:** `docs/superpowers/specs/2026-12-10-repeating-bills-design.md`. Read it for the *why*; this
plan is the *how*.

## Global Constraints

**Code rules**
- `BillsMinimalApi.Contracts` stays dependency-free:
  - only plain types and arithmetic: no EF, no ASP.NET, no serializer attributes;
  - it formats with `CultureInfo.InvariantCulture`;
  - dates are UTC midnight (`DateTimeKind.Utc`).
- New code reads "today" with `UtcDateTime.TodayFrom(TimeProvider)` (Task 3). Older routes keep
  `UtcDateTime.Today`. Integration tests move the API's clock with `Fixture.Clock` (Task 3).
- A schedule is every 1–4 weeks or every 1–12 months. A year is 12 months.
- `RepeatSchedule.Choices`, in this order: 1 week, 2 weeks, 1 month, 2 months, 3 months, 6 months,
  12 months.
- A series never reaches back more than a year: a date before `today.AddYears(-1)` is too old.

**Wording**
- These messages are used verbatim. They live in `BillMessages` (Task 1):
  - `Changed` = "The data has changed since your last read."
  - `InvalidSchedule` = "Choose how often it repeats: every 1 to 4 weeks, or every 1 to 12 months."
  - `TooOld` = "A repeating bill can't go back more than a year."
  - `BothCardFlags` = "A credit card payment can't also be charged to a card."
  - `DateTaken` = "This series already has a bill on that date."
- The UI copy is used verbatim:
  - field and button labels: "Doesn't repeat", "Repeats", "Pays itself" with "— marked paid on its
    due date", "Charged to a card" with "— its spending stays pending until you pay the card",
    "Stop repeating";
  - the confirmation "Stop repeating? Its unpaid bills due after today are removed; paid and late
    ones stay.", with the buttons "Stop" and "Keep";
  - the preview lines "Next bill: …", "Adds 1 bill: …", "Adds N bills: …", "Adds N bills, … to …"
    and "Next new bill: …", with dates formatted `d MMM yyyy`.

**Look and privacy**
- Keep the existing visual design: the existing modal markup, colour tokens and Phosphor icons. A
  restyle is out of scope.
- Design at 390px first.
- No test calls the model. Never read, print, set or export `ANTHROPIC_API_KEY`.
- No log line contains a payee or an amount.

**Commits**
- Messages are one plain sentence saying what changed and why, with no `feat:` prefix.
- Name the paths twice: `git add <paths>`, then `git commit -m "<message>" -- <the same paths>`.
- Never `git add -A`, never `git commit -a`, never a bare `git commit -m`.
- Never stage `docs/mobile-layout-follow-up.md` (the owner's staged deletion) or `overview.png`
  (untracked). After every commit, `git status --short` shows exactly these two lines:
  - `D  docs/mobile-layout-follow-up.md`
  - `?? overview.png`
- Branch: `repeating-bills`.

**Commands and baseline**
- Run from the repo root:
  - `dotnet test tests/BillsMinimalApi.UnitTests`
  - `dotnet test tests/BillsMinimalApi.Tests` (Docker must be running)
  - `dotnet build bills-frontend/BillsFrontEndBlazor` (0 warnings)
- Counts at the start: 432 unit tests and 296 integration tests, all passing.

## File map

| File | Task | Responsibility |
|---|---|---|
| `BillsMinimalApi.Contracts/RepeatSchedule.cs` (new) | 1 | `RepeatUnit`, `RepeatSchedule`: date arithmetic, wording, the choices, the one-year limit |
| `BillsMinimalApi.Contracts/BillMessages.cs` (new) | 1 | The API refusals the web app shows word for word |
| `BillsMinimalApi.Contracts/BillRepeat.cs` (new) | 1 | `BillRepeat` (on a bill) and `RepeatRequest` (body of `PUT /{id}/repeat`) |
| `BillsMinimalApi.Contracts/RepeatPreview.cs` (new) | 1 | The sheet's preview line |
| `BillsMinimalApi.Contracts/ParsedBill.cs` | 1 | Gains `Repeat` |
| `BillsMinimalApi/Parsing/BillTextParser.cs` | 2 | Schedule words, day ordinals |
| `BillsMinimalApi/Models/BillSeries.cs` (new) | 3 | The series entity |
| `BillsMinimalApi/Models/bill.cs` | 3 | `SeriesId`, `Series`, `ChargedToCard` |
| `BillsMinimalApi/Data/AppDbContext.cs`, `Migrations/*AddRepeatingBills*` | 3 | Model and migration |
| `BillsMinimalApi/Data/UtcDateTime.cs`, `Program.cs` | 3 | `TodayFrom(TimeProvider)`; `TimeProvider` registered |
| `BillsMinimalApi/Dtos/BillDto.cs`, `Mappers/BillMappers.cs` | 3 | `ChargedToCard`, `Repeat` on the wire |
| `BillsMinimalApi/Spending/BillSpending.cs` | 3 | Pending for card-charged bills |
| `BillsMinimalApi/Repeating/RepeatingBills.cs` (new) | 4, 5 | Start/Change rules (4); catch-up (5) |
| `BillsMinimalApi/Repeating/CatchUpFilter.cs` (new) | 5 | Runs catch-up before GETs |
| `BillsMinimalApi/Endpoints/BillEndPoints.cs` | 3, 4, 5 | Routes |
| `BillsMinimalApi/Endpoints/ExpenseEndpoints.cs` | 5 | Filter on the group |
| `tests/BillsMinimalApi.Tests/TestClock.cs` (new), `PostgresApiFixture.cs` | 3, 4 | A clock tests can set; series helpers |
| `bills-frontend/BillsFrontEndBlazor/Models/Bill.cs`, `Models/RepeatChoice.cs` (new) | 6, 7 | Client model |
| `bills-frontend/BillsFrontEndBlazor/Services/BillService.cs` | 6 | Server messages, repeat calls |
| `bills-frontend/BillsFrontEndBlazor/Shared/RepeatPicker.razor` (+ `.css`) (new) | 6 | The schedule select |
| `bills-frontend/BillsFrontEndBlazor/Shared/QuickAddBill.razor` | 6 | Repeats chip |
| `bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor` (+ `.css`) | 6, 7 | " · pays itself"; category clears the card flag (6); ↻ button (7) |
| `bills-frontend/BillsFrontEndBlazor/Shared/RepeatSheet.razor` (new) | 7 | The sheet |
| `bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor` (+ `.cs`) | 6, 7 | Wiring, New bill form |
| READMEs, spec addendum, screenshot | 8 | Docs and the live check |

---

### Task 1: Shared schedule rules in Contracts

**Files:**
- Create: `BillsMinimalApi.Contracts/RepeatSchedule.cs`
- Create: `BillsMinimalApi.Contracts/BillMessages.cs`
- Create: `BillsMinimalApi.Contracts/BillRepeat.cs`
- Create: `BillsMinimalApi.Contracts/RepeatPreview.cs`
- Modify: `BillsMinimalApi.Contracts/ParsedBill.cs`
- Test: `tests/BillsMinimalApi.UnitTests/RepeatScheduleTests.cs`
- Test: `tests/BillsMinimalApi.UnitTests/RepeatPreviewTests.cs`

**Interfaces:**
- Consumes: nothing.
- Produces (namespace `BillsMinimalApi.Contracts`):
  - `enum RepeatUnit { Week = 0, Month = 1 }`
  - `sealed record RepeatSchedule(RepeatUnit Unit, int Every)`, with these members:
    - `const int MaxWeeks = 4`, `const int MaxMonths = 12`;
    - `static IReadOnlyList<RepeatSchedule> Choices`;
    - `bool IsValid()`;
    - `DateTime After(DateTime due, int anchorDay)`;
    - `IReadOnlyList<DateTime> DatesToCreate(DateTime lastDueDate, int anchorDay, DateTime today)`;
    - `string Describe()`;
    - `static DateTime OldestStart(DateTime today)`;
    - `static bool IsTooOld(DateTime dueDate, DateTime today)`.
  - `static class BillMessages`, with the constants `Changed`, `InvalidSchedule`, `TooOld`,
    `BothCardFlags` and `DateTaken`.
  - `sealed class BillRepeat`: `Unit`, `Every`, `PaysItself`, `NextDueDate`, `Version`, and
    `RepeatSchedule Schedule()`.
  - `sealed class RepeatRequest`: `Unit`, `Every`, `PaysItself`, `int? Version`.
  - `static class RepeatPreview`:
    - `string Starting(RepeatSchedule schedule, DateTime dueDate, DateTime today)`;
    - `string Existing(DateTime nextDueDate)`;
    - `string Format(DateTime date)`;
    - `const string DateFormat = "d MMM yyyy"`.
  - `ParsedBill.Repeat` (`RepeatSchedule?`).

- [ ] **Step 1: Write the failing tests**

`tests/BillsMinimalApi.UnitTests/RepeatScheduleTests.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The date arithmetic behind repeating bills. The API makes bills with it and
/// the web app previews them with it, so every case here is a date both of
/// them will agree on.
/// </summary>
public sealed class RepeatScheduleTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static readonly RepeatSchedule Monthly = new(RepeatUnit.Month, 1);

    [Fact]
    public void A_week_is_seven_days_on() =>
        Assert.Equal(D(2026, 12, 17), new RepeatSchedule(RepeatUnit.Week, 1).After(D(2026, 12, 10), 10));

    [Fact]
    public void Every_two_weeks_is_fourteen_days_on() =>
        Assert.Equal(D(2026, 12, 24), new RepeatSchedule(RepeatUnit.Week, 2).After(D(2026, 12, 10), 10));

    [Fact]
    public void Every_three_months_keeps_the_day() =>
        Assert.Equal(D(2027, 3, 15), new RepeatSchedule(RepeatUnit.Month, 3).After(D(2026, 12, 15), 15));

    [Fact]
    public void A_month_crosses_into_the_next_year() =>
        Assert.Equal(D(2027, 1, 1), Monthly.After(D(2026, 12, 1), 1));

    [Theory]
    [InlineData(2027, 1, 31, 2027, 2, 28)]
    [InlineData(2028, 1, 31, 2028, 2, 29)]
    [InlineData(2027, 2, 28, 2027, 3, 31)]
    [InlineData(2027, 3, 31, 2027, 4, 30)]
    [InlineData(2027, 4, 30, 2027, 5, 31)]
    public void The_31st_is_clamped_in_short_months_and_comes_back(
        int year, int month, int day, int nextYear, int nextMonth, int nextDay) =>
        Assert.Equal(D(nextYear, nextMonth, nextDay), Monthly.After(D(year, month, day), 31));

    [Fact]
    public void A_yearly_bill_on_29_february_falls_on_the_28th_until_a_leap_year()
    {
        var yearly = new RepeatSchedule(RepeatUnit.Month, 12);

        Assert.Equal(D(2029, 2, 28), yearly.After(D(2028, 2, 29), 29));
        Assert.Equal(D(2032, 2, 29), yearly.After(D(2031, 2, 28), 29));
    }

    [Fact]
    public void Nothing_is_created_while_the_series_is_ahead_of_today() =>
        Assert.Empty(Monthly.DatesToCreate(D(2027, 1, 1), 1, D(2026, 12, 10)));

    [Fact]
    public void A_series_that_has_reached_today_makes_the_next_one() =>
        Assert.Equal(new[] { D(2027, 1, 10) }, Monthly.DatesToCreate(D(2026, 12, 10), 10, D(2026, 12, 10)));

    [Fact]
    public void Every_missed_date_is_made_then_the_next_upcoming_one() =>
        Assert.Equal(
            new[] { D(2026, 10, 23), D(2026, 11, 23), D(2026, 12, 23) },
            Monthly.DatesToCreate(D(2026, 9, 23), 23, D(2026, 12, 10)));

    [Fact]
    public void Dates_come_back_as_utc() =>
        Assert.All(
            new RepeatSchedule(RepeatUnit.Week, 1).DatesToCreate(D(2026, 11, 1), 1, D(2026, 12, 10)),
            date => Assert.Equal(DateTimeKind.Utc, date.Kind));

    [Theory]
    [InlineData(RepeatUnit.Week, 1, "every week")]
    [InlineData(RepeatUnit.Week, 2, "every 2 weeks")]
    [InlineData(RepeatUnit.Week, 4, "every 4 weeks")]
    [InlineData(RepeatUnit.Month, 1, "every month")]
    [InlineData(RepeatUnit.Month, 2, "every 2 months")]
    [InlineData(RepeatUnit.Month, 3, "every 3 months")]
    [InlineData(RepeatUnit.Month, 6, "every 6 months")]
    [InlineData(RepeatUnit.Month, 12, "every year")]
    public void Describe_says_it_in_words(RepeatUnit unit, int every, string expected) =>
        Assert.Equal(expected, new RepeatSchedule(unit, every).Describe());

    [Theory]
    [InlineData(RepeatUnit.Week, 0, false)]
    [InlineData(RepeatUnit.Week, 1, true)]
    [InlineData(RepeatUnit.Week, 4, true)]
    [InlineData(RepeatUnit.Week, 5, false)]
    [InlineData(RepeatUnit.Month, 0, false)]
    [InlineData(RepeatUnit.Month, 1, true)]
    [InlineData(RepeatUnit.Month, 12, true)]
    [InlineData(RepeatUnit.Month, 13, false)]
    [InlineData((RepeatUnit)7, 1, false)]
    public void IsValid_holds_the_ranges(RepeatUnit unit, int every, bool expected) =>
        Assert.Equal(expected, new RepeatSchedule(unit, every).IsValid());

    [Fact]
    public void The_choices_are_in_order_and_all_valid()
    {
        Assert.Equal(
            new[]
            {
                new RepeatSchedule(RepeatUnit.Week, 1),
                new RepeatSchedule(RepeatUnit.Week, 2),
                new RepeatSchedule(RepeatUnit.Month, 1),
                new RepeatSchedule(RepeatUnit.Month, 2),
                new RepeatSchedule(RepeatUnit.Month, 3),
                new RepeatSchedule(RepeatUnit.Month, 6),
                new RepeatSchedule(RepeatUnit.Month, 12),
            },
            RepeatSchedule.Choices);

        Assert.All(RepeatSchedule.Choices, choice => Assert.True(choice.IsValid()));
    }

    [Fact]
    public void A_series_reaches_back_a_year_and_no_further()
    {
        Assert.Equal(D(2025, 12, 10), RepeatSchedule.OldestStart(D(2026, 12, 10)));
        Assert.False(RepeatSchedule.IsTooOld(D(2025, 12, 10), D(2026, 12, 10)));
        Assert.True(RepeatSchedule.IsTooOld(D(2025, 12, 9), D(2026, 12, 10)));
    }

    [Fact]
    public void A_year_back_from_the_longest_list_stays_bounded()
    {
        // Weekly from a year back is the most a catch-up can ever make.
        var dates = new RepeatSchedule(RepeatUnit.Week, 1)
            .DatesToCreate(RepeatSchedule.OldestStart(D(2026, 12, 10)), 10, D(2026, 12, 10));

        Assert.InRange(dates.Count, 52, 54);
    }
}
```

`tests/BillsMinimalApi.UnitTests/RepeatPreviewTests.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>The repeat sheet's line about what a schedule will add.</summary>
public sealed class RepeatPreviewTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Today = D(2026, 12, 10);

    private static readonly RepeatSchedule Monthly = new(RepeatUnit.Month, 1);

    [Fact]
    public void A_bill_still_ahead_names_the_one_after_it() =>
        Assert.Equal("Next bill: 1 Feb 2027", RepeatPreview.Starting(Monthly, D(2027, 1, 1), Today));

    [Fact]
    public void A_bill_due_today_adds_the_next_one() =>
        Assert.Equal("Adds 1 bill: 10 Jan 2027", RepeatPreview.Starting(Monthly, D(2026, 12, 10), Today));

    [Fact]
    public void Up_to_four_bills_are_listed() =>
        Assert.Equal(
            "Adds 3 bills: 23 Oct 2026, 23 Nov 2026, 23 Dec 2026",
            RepeatPreview.Starting(Monthly, D(2026, 9, 23), Today));

    [Fact]
    public void Four_bills_are_still_listed() =>
        Assert.Equal(
            "Adds 4 bills: 23 Sep 2026, 23 Oct 2026, 23 Nov 2026, 23 Dec 2026",
            RepeatPreview.Starting(Monthly, D(2026, 8, 23), Today));

    [Fact]
    public void More_than_four_bills_are_given_as_a_range() =>
        Assert.Equal(
            "Adds 11 bills, 23 Feb 2026 to 23 Dec 2026",
            RepeatPreview.Starting(Monthly, D(2026, 1, 23), Today));

    [Fact]
    public void A_bill_more_than_a_year_back_gets_the_refusal() =>
        Assert.Equal(BillMessages.TooOld, RepeatPreview.Starting(Monthly, D(2025, 12, 9), Today));

    [Fact]
    public void An_existing_series_names_its_next_new_bill() =>
        Assert.Equal("Next new bill: 1 Feb 2027", RepeatPreview.Existing(D(2027, 2, 1)));
}
```

- [ ] **Step 2: Run the tests to check they fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~RepeatScheduleTests|FullyQualifiedName~RepeatPreviewTests"`
Expected: the build fails. `RepeatSchedule`, `RepeatUnit`, `RepeatPreview` and `BillMessages` do not
exist yet.

- [ ] **Step 3: Write the Contracts types**

`BillsMinimalApi.Contracts/RepeatSchedule.cs`:

```csharp
using System.Globalization;

namespace BillsMinimalApi.Contracts;

/// <summary>What a repeating bill's schedule counts in.</summary>
public enum RepeatUnit
{
    Week = 0,
    Month = 1,
}

/// <summary>
/// Every <see cref="Every"/> weeks or months; a year is 12 months. Pure date
/// arithmetic, shared by the API, which makes the bills, and the web app, which
/// previews them — so the two can never disagree about a date.
/// <para>
/// The computed answers are methods rather than properties so that none of them
/// crosses the wire: this record travels inside <see cref="ParsedBill"/>, and a
/// property would be serialised with it.
/// </para>
/// </summary>
public sealed record RepeatSchedule(RepeatUnit Unit, int Every)
{
    public const int MaxWeeks = 4;

    public const int MaxMonths = 12;

    /// <summary>What the pickers offer, in this order.</summary>
    public static IReadOnlyList<RepeatSchedule> Choices { get; } = new[]
    {
        new RepeatSchedule(RepeatUnit.Week, 1),
        new RepeatSchedule(RepeatUnit.Week, 2),
        new RepeatSchedule(RepeatUnit.Month, 1),
        new RepeatSchedule(RepeatUnit.Month, 2),
        new RepeatSchedule(RepeatUnit.Month, 3),
        new RepeatSchedule(RepeatUnit.Month, 6),
        new RepeatSchedule(RepeatUnit.Month, 12),
    };

    public bool IsValid() => Unit switch
    {
        RepeatUnit.Week => Every is >= 1 and <= MaxWeeks,
        RepeatUnit.Month => Every is >= 1 and <= MaxMonths,
        _ => false,
    };

    /// <summary>
    /// The due date after <paramref name="due"/>. Weeks add 7 × N days. Months
    /// land on <paramref name="anchorDay"/>, or on the month's last day when the
    /// month is shorter — so a bill anchored on the 31st falls on 28 February and
    /// on 31 March again after it.
    /// </summary>
    public DateTime After(DateTime due, int anchorDay)
    {
        if (Unit == RepeatUnit.Week)
        {
            return Utc(due.Date.AddDays(7 * Every));
        }

        var month = new DateTime(due.Year, due.Month, 1).AddMonths(Every);
        var day = Math.Min(anchorDay, DateTime.DaysInMonth(month.Year, month.Month));

        return new DateTime(month.Year, month.Month, day, 0, 0, 0, DateTimeKind.Utc);
    }

    /// <summary>
    /// The dates a catch-up makes bills for, when the series has reached
    /// <paramref name="lastDueDate"/>: the next date for as long as the one
    /// before it is on or before <paramref name="today"/> — every date that has
    /// come, then the first one after today. Empty while the series is still
    /// ahead of today. Always ends, because every date is after the last.
    /// </summary>
    public IReadOnlyList<DateTime> DatesToCreate(DateTime lastDueDate, int anchorDay, DateTime today)
    {
        var dates = new List<DateTime>();
        var last = lastDueDate.Date;

        while (last <= today.Date)
        {
            last = After(last, anchorDay);
            dates.Add(last);
        }

        return dates;
    }

    /// <summary>"every week", "every 2 weeks", "every month", "every 3 months",
    /// "every year". Lower case: the UI capitalises it where a sentence
    /// begins.</summary>
    public string Describe() => (Unit, Every) switch
    {
        (RepeatUnit.Month, 12) => "every year",
        (RepeatUnit.Week, 1) => "every week",
        (RepeatUnit.Month, 1) => "every month",
        (RepeatUnit.Week, var weeks) => string.Create(CultureInfo.InvariantCulture, $"every {weeks} weeks"),
        (_, var months) => string.Create(CultureInfo.InvariantCulture, $"every {months} months"),
    };

    /// <summary>The earliest date a series may reach back to: a year before
    /// today. Without a limit, a typo of a year could make hundreds of
    /// bills.</summary>
    public static DateTime OldestStart(DateTime today) => Utc(today.Date.AddYears(-1));

    public static bool IsTooOld(DateTime dueDate, DateTime today) => dueDate.Date < OldestStart(today);

    private static DateTime Utc(DateTime date) => DateTime.SpecifyKind(date, DateTimeKind.Utc);
}
```

`BillsMinimalApi.Contracts/BillMessages.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

/// <summary>
/// The API's refusals that the web app shows word for word. Here rather than in
/// the API so the client can recognise one — a date clash is a 409 like a stale
/// version, but it needs its own sentence.
/// </summary>
public static class BillMessages
{
    public const string Changed = "The data has changed since your last read.";

    public const string InvalidSchedule =
        "Choose how often it repeats: every 1 to 4 weeks, or every 1 to 12 months.";

    public const string TooOld = "A repeating bill can't go back more than a year.";

    public const string BothCardFlags = "A credit card payment can't also be charged to a card.";

    public const string DateTaken = "This series already has a bill on that date.";
}
```

`BillsMinimalApi.Contracts/BillRepeat.cs`:

```csharp
namespace BillsMinimalApi.Contracts;

/// <summary>
/// How a bill repeats, as the API reports it on every bill read — null when the
/// bill doesn't repeat — and as <c>POST /restapi/BillDtos</c> takes it to start
/// a series with the bill.
/// </summary>
public sealed class BillRepeat
{
    public RepeatUnit Unit { get; set; }

    public int Every { get; set; }

    public bool PaysItself { get; set; }

    /// <summary>Read-only: the date of the next bill the series will make.
    /// Ignored on POST.</summary>
    public DateTime NextDueDate { get; set; }

    /// <summary>The series' version, which <c>PUT /{id}/repeat</c> checks.
    /// Ignored on POST.</summary>
    public int Version { get; set; }

    public RepeatSchedule Schedule() => new(Unit, Every);
}

/// <summary>Body of <c>PUT /restapi/BillDtos/{id}/repeat</c>.</summary>
public sealed class RepeatRequest
{
    public RepeatUnit Unit { get; set; }

    public int Every { get; set; }

    public bool PaysItself { get; set; }

    /// <summary>The series' version when the bill already repeats; null when
    /// this starts a series.</summary>
    public int? Version { get; set; }
}
```

`BillsMinimalApi.Contracts/RepeatPreview.cs`:

```csharp
using System.Globalization;

namespace BillsMinimalApi.Contracts;

/// <summary>
/// The repeat sheet's line about what a schedule will do. Pure, so it is tested
/// here rather than in a browser, and built on the same
/// <see cref="RepeatSchedule.DatesToCreate"/> the API's catch-up uses.
/// </summary>
public static class RepeatPreview
{
    public const string DateFormat = "d MMM yyyy";

    private const int MaxListed = 4;

    /// <summary>What making a bill due <paramref name="dueDate"/> repeat on
    /// <paramref name="schedule"/> adds.</summary>
    public static string Starting(RepeatSchedule schedule, DateTime dueDate, DateTime today)
    {
        if (RepeatSchedule.IsTooOld(dueDate, today))
        {
            return BillMessages.TooOld;
        }

        var dates = schedule.DatesToCreate(dueDate, dueDate.Day, today);

        return dates.Count switch
        {
            // Still ahead: nothing is made until it falls due, so name the one after it.
            0 => $"Next bill: {Format(schedule.After(dueDate, dueDate.Day))}",
            1 => $"Adds 1 bill: {Format(dates[0])}",
            <= MaxListed => string.Create(
                CultureInfo.InvariantCulture,
                $"Adds {dates.Count} bills: {string.Join(", ", dates.Select(Format))}"),
            _ => string.Create(
                CultureInfo.InvariantCulture,
                $"Adds {dates.Count} bills, {Format(dates[0])} to {Format(dates[^1])}"),
        };
    }

    /// <summary>The line for a bill whose series already exists.</summary>
    public static string Existing(DateTime nextDueDate) => $"Next new bill: {Format(nextDueDate)}";

    public static string Format(DateTime date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);
}
```

`BillsMinimalApi.Contracts/ParsedBill.cs`: add this property to `ParsedBill`, after `DueDate`:

```csharp
    /// <summary>
    /// A schedule read from the end of the line ("monthly", "every 2 weeks"), or
    /// null. Not part of <see cref="Confidence"/>, which is about payee, amount
    /// and date only.
    /// </summary>
    public RepeatSchedule? Repeat { get; set; }
```

- [ ] **Step 4: Run the tests to check they pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~RepeatScheduleTests|FullyQualifiedName~RepeatPreviewTests"`
Expected: all pass.

Then run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: all pass (432 + the new ones).

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi.Contracts/RepeatSchedule.cs BillsMinimalApi.Contracts/BillMessages.cs BillsMinimalApi.Contracts/BillRepeat.cs BillsMinimalApi.Contracts/RepeatPreview.cs BillsMinimalApi.Contracts/ParsedBill.cs tests/BillsMinimalApi.UnitTests/RepeatScheduleTests.cs tests/BillsMinimalApi.UnitTests/RepeatPreviewTests.cs
git commit -m "Add the shared rules for repeating bills: schedule dates with month-end clamping, the one-year limit, the preview line and the API's refusal messages" -- BillsMinimalApi.Contracts/RepeatSchedule.cs BillsMinimalApi.Contracts/BillMessages.cs BillsMinimalApi.Contracts/BillRepeat.cs BillsMinimalApi.Contracts/RepeatPreview.cs BillsMinimalApi.Contracts/ParsedBill.cs tests/BillsMinimalApi.UnitTests/RepeatScheduleTests.cs tests/BillsMinimalApi.UnitTests/RepeatPreviewTests.cs
git status --short
```

---

### Task 2: The add box reads schedules and day ordinals

**Files:**
- Modify: `BillsMinimalApi/Parsing/BillTextParser.cs`
- Test: `tests/BillsMinimalApi.UnitTests/BillTextParserTests.cs` (add tests)
- Test: `tests/BillsMinimalApi.Tests/ParseBillTests.cs` (add one test)

**Interfaces:**
- Consumes: `RepeatSchedule`, `RepeatUnit` and `ParsedBill.Repeat` from Task 1.
- Produces: `BillTextParser.Parse(text, today)` sets `ParsedBill.Repeat`. A trailing schedule phrase
  is removed before the date is read. The date grammar gains day ordinals.

The grammar so far: the payee is everything up to the first number, the amount is that number, and
the date is whatever follows it. This task changes the part after the amount:
- a schedule phrase at its very end is read and removed;
- what is left goes through the date grammar, which now also reads day ordinals.

**The schedule phrases** (any case; trailing `. , ; : -` allowed):

| Phrase | Schedule |
|---|---|
| `weekly`, `every week` | 1 week |
| `biweekly`, `fortnightly`, `every other week`, `every 2 weeks` | 2 weeks |
| `every N weeks`, N from 1 to 4 | N weeks |
| `monthly`, `every month` | 1 month |
| `every other month`, `every 2 months` | 2 months |
| `quarterly`, `every 3 months` | 3 months |
| `every N months`, N from 1 to 12 | N months |
| `yearly`, `annually`, `every year`, `every 12 months` | 12 months |

- **Not schedules.** An N out of range, such as `every 5 weeks`, is not a schedule, and neither is
  `every other year`. In both cases `Repeat` stays null and the text is left as it was.
- **Ordinals.** `1st`, `2nd`, `3rd`, `4th` … `31st`, optionally after `the`, read as the next date
  with that day, today included. A month that lacks the day is skipped. Month-name dates accept the
  same suffixes, in either order: `dec 1st`, `1st dec`.

- [ ] **Step 1: Write the failing tests**

Add to `tests/BillsMinimalApi.UnitTests/BillTextParserTests.cs`, inside the class. The class already
has `Today` = Wednesday 2026-08-19.

```csharp
    private static DateTime Utc(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("weekly", RepeatUnit.Week, 1)]
    [InlineData("every week", RepeatUnit.Week, 1)]
    [InlineData("biweekly", RepeatUnit.Week, 2)]
    [InlineData("fortnightly", RepeatUnit.Week, 2)]
    [InlineData("every other week", RepeatUnit.Week, 2)]
    [InlineData("every 2 weeks", RepeatUnit.Week, 2)]
    [InlineData("every 4 weeks", RepeatUnit.Week, 4)]
    [InlineData("every 1 week", RepeatUnit.Week, 1)]
    [InlineData("monthly", RepeatUnit.Month, 1)]
    [InlineData("every month", RepeatUnit.Month, 1)]
    [InlineData("every other month", RepeatUnit.Month, 2)]
    [InlineData("every 2 months", RepeatUnit.Month, 2)]
    [InlineData("quarterly", RepeatUnit.Month, 3)]
    [InlineData("every 3 months", RepeatUnit.Month, 3)]
    [InlineData("every 6 months", RepeatUnit.Month, 6)]
    [InlineData("yearly", RepeatUnit.Month, 12)]
    [InlineData("annually", RepeatUnit.Month, 12)]
    [InlineData("every year", RepeatUnit.Month, 12)]
    [InlineData("every 12 months", RepeatUnit.Month, 12)]
    [InlineData("MONTHLY", RepeatUnit.Month, 1)]
    [InlineData("monthly.", RepeatUnit.Month, 1)]
    public void A_schedule_at_the_end_is_read_and_the_date_still_comes_out(string phrase, RepeatUnit unit, int every)
    {
        var parsed = BillTextParser.Parse($"Rent 1850 aug 21 {phrase}", Today);

        Assert.Equal(new RepeatSchedule(unit, every), parsed.Repeat);
        Assert.Equal(Utc(2026, 8, 21), parsed.DueDate);
        Assert.Equal("Rent", parsed.Payee);
        Assert.Equal(1850m, parsed.Amount);
        Assert.Equal(ParseConfidence.High, parsed.Confidence);
    }

    [Theory]
    [InlineData("Gym 25 fri every 5 weeks")]
    [InlineData("Gym 25 fri every 13 months")]
    [InlineData("Gym 25 fri every 0 months")]
    [InlineData("Gym 25 fri every other year")]
    public void A_schedule_out_of_range_is_not_taken_and_the_line_is_not_cut(string line)
    {
        var parsed = BillTextParser.Parse(line, Today);

        Assert.Null(parsed.Repeat);
        Assert.Null(parsed.DueDate);
        Assert.Equal(ParseConfidence.Low, parsed.Confidence);
    }

    [Fact]
    public void A_schedule_with_no_date_leaves_the_date_for_you()
    {
        var parsed = BillTextParser.Parse("Netflix 16.99 monthly", Today);

        Assert.Equal(new RepeatSchedule(RepeatUnit.Month, 1), parsed.Repeat);
        Assert.Equal("Netflix", parsed.Payee);
        Assert.Equal(16.99m, parsed.Amount);
        Assert.Null(parsed.DueDate);
        Assert.Equal(ParseConfidence.Low, parsed.Confidence);
    }

    [Fact]
    public void A_weekday_and_a_schedule_read_together()
    {
        var parsed = BillTextParser.Parse("Gym 25 fri every 2 weeks", Today);

        Assert.Equal(new RepeatSchedule(RepeatUnit.Week, 2), parsed.Repeat);
        Assert.Equal(Utc(2026, 8, 21), parsed.DueDate);
        Assert.Equal(25m, parsed.Amount);
    }

    [Fact]
    public void A_line_without_a_schedule_has_none()
    {
        Assert.Null(BillTextParser.Parse("Verizon 89.20 fri", Today).Repeat);
    }

    [Theory]
    [InlineData("Rent 1850 1st", 2026, 9, 1)]
    [InlineData("Rent 1850 19th", 2026, 8, 19)]
    [InlineData("Rent 1850 20th", 2026, 8, 20)]
    [InlineData("Rent 1850 on the 31st", 2026, 8, 31)]
    [InlineData("Rent 1850 due the 2nd", 2026, 9, 2)]
    [InlineData("Rent 1850 3RD", 2026, 9, 3)]
    [InlineData("Rent 1850 dec 1st", 2026, 12, 1)]
    [InlineData("Rent 1850 1st dec", 2026, 12, 1)]
    [InlineData("Rent 1850 aug 22nd", 2026, 8, 22)]
    public void A_day_ordinal_is_the_next_date_with_that_day(string line, int year, int month, int day)
    {
        Assert.Equal(Utc(year, month, day), BillTextParser.Parse(line, Today).DueDate);
    }

    [Fact]
    public void A_day_the_month_lacks_moves_to_the_next_month_that_has_it()
    {
        var november = Utc(2026, 11, 10);

        Assert.Equal(Utc(2026, 12, 31), BillTextParser.Parse("Rent 1850 31st", november).DueDate);
    }

    [Theory]
    [InlineData("Rent 1850 0th")]
    [InlineData("Rent 1850 32nd")]
    public void An_ordinal_that_is_no_day_gives_no_date(string line)
    {
        Assert.Null(BillTextParser.Parse(line, Today).DueDate);
    }

    [Fact]
    public void An_ordinal_and_a_schedule_read_together()
    {
        var parsed = BillTextParser.Parse("Rent 1850 1st monthly", Today);

        Assert.Equal(Utc(2026, 9, 1), parsed.DueDate);
        Assert.Equal(new RepeatSchedule(RepeatUnit.Month, 1), parsed.Repeat);
        Assert.Equal(ParseConfidence.High, parsed.Confidence);
    }
```

Add to `tests/BillsMinimalApi.Tests/ParseBillTests.cs`, inside the class:

```csharp
    [Fact]
    public async Task The_reading_carries_a_schedule()
    {
        var response = await Client.PostAsJsonAsync(
            Routes.Parse, new ParseBillRequest { Text = "Rent 1850 1st monthly" });

        response.EnsureSuccessStatusCode();
        var parsed = (await response.Content.ReadFromJsonAsync<ParsedBill>())!;

        Assert.Equal(new RepeatSchedule(RepeatUnit.Month, 1), parsed.Repeat);
        Assert.Equal(1, parsed.DueDate!.Value.Day);
    }
```

- [ ] **Step 2: Run the tests to check they fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~BillTextParserTests"`
Expected: the new tests fail, because `Repeat` is always null and the ordinals give no date. The
existing tests still pass.

- [ ] **Step 3: Implement**

In `BillsMinimalApi/Parsing/BillTextParser.cs`:

1. Add three generated regexes beside the existing ones:

```csharp
    // A schedule at the very end of what follows the amount. Each phrase is
    // spelled out rather than built from parts, and "every other year" — not a
    // schedule this app offers — is refused in ReadSchedule rather than half-read.
    [GeneratedRegex(
        @"(?:^|\s)(?:(?<word>weekly|biweekly|fortnightly|monthly|quarterly|yearly|annually)|every\s+(?<other>other\s+)?(?<unit>week|month|year)|every\s+(?<n>\d{1,2})\s+(?<units>weeks?|months?))[\s.,;:\-]*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex SchedulePattern();

    // "1st", "the 15th": a day of the month on its own.
    [GeneratedRegex(@"^(?:the\s+)?(?<day>\d{1,2})(?:st|nd|rd|th)$", RegexOptions.IgnoreCase)]
    private static partial Regex OrdinalDayPattern();
```

2. Let the two month-name patterns take an ordinal suffix after the day. Replace them with:

```csharp
    [GeneratedRegex(@"^(?<name>[A-Za-z]+)\.?\s+(?<day>\d{1,2})(?i:st|nd|rd|th)?,?(?:\s+(?<year>\d{2}|\d{4}))?$")]
    private static partial Regex MonthFirstPattern();

    [GeneratedRegex(@"^(?<day>\d{1,2})(?i:st|nd|rd|th)?\s+(?<name>[A-Za-z]+)\.?,?(?:\s+(?<year>\d{2}|\d{4}))?$")]
    private static partial Regex DayFirstPattern();
```

Keep the comments above them, and add one line to the first: "An ordinal suffix ("dec 1st") is
allowed after the day."

3. In `Parse`, replace the block that resolves the date with:

```csharp
        // Everything after the amount. A schedule at its end is read and cut
        // off first, so "1st monthly" leaves "1st" for the date grammar.
        var rest = input[(amount.Index + amount.Length)..];

        var schedule = SchedulePattern().Match(rest);
        if (schedule.Success && ReadSchedule(schedule) is { } repeat)
        {
            parsed.Repeat = repeat;
            rest = rest[..schedule.Index];
        }

        if (TryResolveDate(rest, today, out var due))
        {
            parsed.DueDate = due;
        }
```

4. In `TryResolveDate`, after the weekday block and before the numeric date pattern, add:

```csharp
        var ordinal = OrdinalDayPattern().Match(cleaned);
        if (ordinal.Success)
        {
            return TryNextDayOfMonth(
                int.Parse(ordinal.Groups["day"].Value, CultureInfo.InvariantCulture),
                today,
                out due);
        }
```

5. Add these two private methods:

```csharp
    /// <summary>
    /// The schedule a <see cref="SchedulePattern"/> match names, or null when it
    /// names none this app offers — "every other year", or a count out of range.
    /// Null leaves the text uncut, so the date grammar sees it whole and the
    /// reading comes back incomplete rather than quietly wrong.
    /// </summary>
    private static RepeatSchedule? ReadSchedule(Match match)
    {
        if (match.Groups["word"].Success)
        {
            return match.Groups["word"].Value.ToLowerInvariant() switch
            {
                "weekly" => new RepeatSchedule(RepeatUnit.Week, 1),
                "biweekly" or "fortnightly" => new RepeatSchedule(RepeatUnit.Week, 2),
                "monthly" => new RepeatSchedule(RepeatUnit.Month, 1),
                "quarterly" => new RepeatSchedule(RepeatUnit.Month, 3),
                _ => new RepeatSchedule(RepeatUnit.Month, 12),
            };
        }

        if (match.Groups["unit"].Success)
        {
            var other = match.Groups["other"].Success;

            return match.Groups["unit"].Value.ToLowerInvariant() switch
            {
                "week" => new RepeatSchedule(RepeatUnit.Week, other ? 2 : 1),
                "month" => new RepeatSchedule(RepeatUnit.Month, other ? 2 : 1),
                _ => other ? null : new RepeatSchedule(RepeatUnit.Month, 12),
            };
        }

        var unit = match.Groups["units"].Value.StartsWith("week", StringComparison.OrdinalIgnoreCase)
            ? RepeatUnit.Week
            : RepeatUnit.Month;

        var counted = new RepeatSchedule(unit, int.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture));

        return counted.IsValid() ? counted : null;
    }

    /// <summary>
    /// The next date on <paramref name="day"/> of a month, today included. A
    /// month without that day is skipped. Three months always suffice: any two
    /// months in a row include one with 31 days.
    /// </summary>
    private static bool TryNextDayOfMonth(int day, DateTime today, out DateTime due)
    {
        due = default;

        if (day is < 1 or > 31)
        {
            return false;
        }

        var month = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        for (var i = 0; i < 3; i++, month = month.AddMonths(1))
        {
            if (day > DateTime.DaysInMonth(month.Year, month.Month))
            {
                continue;
            }

            var candidate = month.AddDays(day - 1);

            if (candidate >= today.Date)
            {
                due = candidate;
                return true;
            }
        }

        return false;
    }
```

6. Update the class summary's grammar paragraph. Add this sentence after "…the date is whatever
   follows it.": "A schedule ("monthly", "every 2 weeks") may end the line; it is read and removed
   before the date is."

- [ ] **Step 4: Run the tests to check they pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~BillTextParserTests"`
Expected: all pass, the old tests included.

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~ParseBillTests"`
Expected: all pass.

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi/Parsing/BillTextParser.cs tests/BillsMinimalApi.UnitTests/BillTextParserTests.cs tests/BillsMinimalApi.Tests/ParseBillTests.cs
git commit -m "Let the add box read a schedule at the end of the line and day ordinals like 1st, so Rent 1850 1st monthly reads as a monthly bill" -- BillsMinimalApi/Parsing/BillTextParser.cs tests/BillsMinimalApi.UnitTests/BillTextParserTests.cs tests/BillsMinimalApi.Tests/ParseBillTests.cs
git status --short
```

---

### Task 3: The data model, and bills charged to a card

**Files:**
- Create: `BillsMinimalApi/Models/BillSeries.cs`
- Modify: `BillsMinimalApi/Models/bill.cs`
- Modify: `BillsMinimalApi/Data/AppDbContext.cs`
- Create: `BillsMinimalApi/Migrations/<timestamp>_AddRepeatingBills.cs` and `.Designer.cs` (generated)
- Modify: `BillsMinimalApi/Migrations/AppDbContextModelSnapshot.cs` (generated)
- Modify: `BillsMinimalApi/Data/UtcDateTime.cs`
- Modify: `BillsMinimalApi/Program.cs`
- Modify: `BillsMinimalApi/Dtos/BillDto.cs`
- Modify: `BillsMinimalApi/Mappers/BillMappers.cs`
- Modify: `BillsMinimalApi/Spending/BillSpending.cs`
- Modify: `BillsMinimalApi/Endpoints/BillEndPoints.cs`
- Create: `tests/BillsMinimalApi.Tests/TestClock.cs`
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`
- Test: `tests/BillsMinimalApi.UnitTests/BillSpendingTests.cs` (add tests)
- Test: `tests/BillsMinimalApi.Tests/ChargedToCardTests.cs` (new)

**Interfaces:**
- Consumes: `RepeatUnit`, `RepeatSchedule`, `BillRepeat` and `BillMessages` from Task 1.
- Produces:
  - `BillSeries` entity:
    - `Id`, `OwnerId`, `Unit`, `Every`, `AnchorDay`;
    - `LastDueDate`, `PaysItself`, `AutoPaidThrough`, `Stopped`;
    - `Version`, `CreateTime`, `UpdateTime`;
    - `RepeatSchedule Schedule()`.
  - `Bill.SeriesId` (`long?`), `Bill.Series` (`BillSeries?`), `Bill.ChargedToCard` (`bool`).
  - `AppDbContext.BillSeries` (`DbSet<BillSeries>`).
  - `UtcDateTime.TodayFrom(TimeProvider time)` returns a `DateTime`: UTC midnight.
  - `BillDto.ChargedToCard` and `BillDto.Repeat` (`BillRepeat?`).
  - `BillMapper.ToRepeat(BillSeries?)` returns `BillRepeat?`.
  - Test fixture:
    - `Fixture.Clock` (`TestClock`), with `Set(DateTime day)` and `Reset()`;
    - the table `"BillSeries"` is truncated on reset.
  - The unique index is named `IX_Bills_SeriesId_DueDate`.

- [ ] **Step 1: Write the failing tests**

Add to `tests/BillsMinimalApi.UnitTests/BillSpendingTests.cs`, inside the class:

```csharp
    [Fact]
    public void A_new_expense_from_a_bill_charged_to_a_card_is_pending()
    {
        var bill = NewBill(paid: true);
        bill.ChargedToCard = true;

        Assert.False(BillSpending.NewExpense(bill, bill.DueDate).Paid);
    }

    [Fact]
    public void Mirror_leaves_whether_the_expense_is_paid_alone()
    {
        // Once a bill has made it, clearing a pending expense is the Spending
        // page's business; an edit to the bill's amount must not undo it.
        var expense = new Expense { Paid = false };

        BillSpending.Mirror(NewBill(paid: true), expense);

        Assert.False(expense.Paid);
    }
```

Create `tests/BillsMinimalApi.Tests/ChargedToCardTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// A bill charged to a card is spending on credit: its expense stays Pending
/// until it is marked paid on the Spending page, like a card purchase.
/// </summary>
public sealed class ChargedToCardTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private async Task<BillDto> CreateAsync(bool paid, bool chargedToCard = true)
    {
        var response = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Netflix",
            DueDate = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc),
            PaymentDue = 16.99m,
            Paid = paid,
            ChargedToCard = chargedToCard,
        });

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BillDto>())!;
    }

    private async Task<BillDto> PutAsync(BillDto bill)
    {
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BillDto>())!;
    }

    [Fact]
    public async Task A_paid_bill_charged_to_a_card_records_a_pending_expense()
    {
        var bill = await CreateAsync(paid: true);

        var expense = await Fixture.ReadExpenseForBillAsync(bill.Id);

        Assert.NotNull(expense);
        Assert.False(expense!.Paid);
    }

    [Fact]
    public async Task Marking_a_charged_bill_paid_records_it_pending()
    {
        var bill = await CreateAsync(paid: false);
        bill.Paid = true;

        await PutAsync(bill);

        Assert.False((await Fixture.ReadExpenseForBillAsync(bill.Id))!.Paid);
    }

    [Fact]
    public async Task Turning_the_flag_off_makes_the_expense_paid_and_on_makes_it_pending()
    {
        var bill = await CreateAsync(paid: true);

        bill.ChargedToCard = false;
        bill = await PutAsync(bill);
        Assert.True((await Fixture.ReadExpenseForBillAsync(bill.Id))!.Paid);

        bill.ChargedToCard = true;
        await PutAsync(bill);
        Assert.False((await Fixture.ReadExpenseForBillAsync(bill.Id))!.Paid);
    }

    [Fact]
    public async Task Clearing_the_expense_survives_later_edits_to_the_bill()
    {
        var bill = await CreateAsync(paid: true);
        var expense = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;

        var cleared = await Client.PostAsJsonAsync(Routes.ExpensesPaid, new MarkPaidRequest { Ids = { expense.Id } });
        cleared.EnsureSuccessStatusCode();

        bill.PaymentDue = 18.99m;
        await PutAsync(bill);

        var after = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.True(after.Paid);
        Assert.Equal(18.99m, after.Total);
    }

    [Fact]
    public async Task Both_card_flags_together_are_refused()
    {
        var created = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Visa",
            DueDate = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc),
            PaymentDue = 500m,
            IsCardPayment = true,
            ChargedToCard = true,
        });

        Assert.Equal(HttpStatusCode.BadRequest, created.StatusCode);
        Assert.Equal(BillMessages.BothCardFlags, await created.Content.ReadFromJsonAsync<string>());

        var bill = await CreateAsync(paid: false);
        bill.IsCardPayment = true;

        var updated = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);

        Assert.Equal(HttpStatusCode.BadRequest, updated.StatusCode);
        Assert.Equal(BillMessages.BothCardFlags, await updated.Content.ReadFromJsonAsync<string>());
    }

    [Fact]
    public async Task Reads_carry_the_flag_and_no_schedule()
    {
        var bill = await CreateAsync(paid: false);

        var read = (await Client.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{bill.Id}"))!;
        var page = await Fixture.GetPageAsync();

        Assert.True(read.ChargedToCard);
        Assert.Null(read.Repeat);
        Assert.True(Assert.Single(page.Items).ChargedToCard);
    }
}
```

- [ ] **Step 2: Run the tests to check they fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~BillSpendingTests"`
Expected: the build fails, because `Bill.ChargedToCard` does not exist.

- [ ] **Step 3: Write the model**

`BillsMinimalApi/Models/BillSeries.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Models;

/// <summary>
/// A bill that comes back: its schedule and how it is paid. Its bills are
/// ordinary <see cref="Bill"/> rows pointing here through
/// <see cref="Bill.SeriesId"/>, and each new one copies the most recent. See
/// <c>Repeating/RepeatingBills.cs</c> for how they are made. Never deleted by
/// the app — only stopped.
/// </summary>
public class BillSeries : IAuditedRecord
{
    public long Id { get; set; }

    /// <summary>Server-owned, as on <see cref="Bill"/>.</summary>
    public string OwnerId { get; set; } = string.Empty;

    public RepeatUnit Unit { get; set; }

    public int Every { get; set; }

    /// <summary>The day of the month the bills fall on (1–31), clamped in
    /// shorter months. Unused for weeks.</summary>
    public int AnchorDay { get; set; }

    /// <summary>The furthest due date the series has reached. Catch-up makes the
    /// next bill after it — which is why a deleted bill never comes
    /// back.</summary>
    public DateTime LastDueDate { get; set; }

    public bool PaysItself { get; set; }

    /// <summary>The last day autopay has handled. A bill due on or before it is
    /// never paid by autopay again, so one you un-paid stays unpaid. Used only
    /// while <see cref="PaysItself"/>.</summary>
    public DateTime AutoPaidThrough { get; set; }

    public bool Stopped { get; set; }

    /// <summary>Bumped by changes the user makes. Catch-up's bookkeeping
    /// (<see cref="LastDueDate"/>, <see cref="AutoPaidThrough"/>) does not bump
    /// it, so a sheet left open across a catch-up still saves.</summary>
    public int Version { get; set; }

    public DateTime CreateTime { get; set; }

    public DateTime? UpdateTime { get; set; }

    public RepeatSchedule Schedule() => new(Unit, Every);
}
```

`BillsMinimalApi/Models/bill.cs`: add after `IsCardPayment`:

```csharp
        /// <summary>
        /// The series this bill belongs to, or null for a one-off. See
        /// <see cref="BillSeries"/>.
        /// </summary>
        public long? SeriesId { get; set; }

        public BillSeries? Series { get; set; }

        /// <summary>
        /// Paid with a credit card. Its expense is Pending — spending on credit —
        /// until it is marked paid on the Spending page. Never together with
        /// <see cref="IsCardPayment"/>, which marks a bill that pays a card off.
        /// </summary>
        public bool ChargedToCard { get; set; }
```

`BillsMinimalApi/Data/AppDbContext.cs`:

1. Add the set, after `Bills`:

```csharp
    public DbSet<BillSeries> BillSeries => Set<BillSeries>();
```

2. At the end of the bill configuration, after the `Category` property, and before
   `var expense = …`, add:

```csharp
        // A bill's series. SetNull rather than Restrict: the app never deletes
        // a series, but deleting a user cascades to both tables in one
        // statement, and an immediate RESTRICT check could refuse that partway.
        bill.HasOne(b => b.Series)
            .WithMany()
            .HasForeignKey(b => b.SeriesId)
            .OnDelete(DeleteBehavior.SetNull);

        // One bill per series per date: the backstop that makes two catch-ups at
        // once harmless. NULLs are distinct in a Postgres unique index, so
        // one-off bills are unaffected. The name is what PUT matches to answer a
        // date clash with its own 409.
        bill.HasIndex(b => new { b.SeriesId, b.DueDate })
            .IsUnique()
            .HasDatabaseName("IX_Bills_SeriesId_DueDate");

        var series = modelBuilder.Entity<BillSeries>();

        series.Property(s => s.OwnerId)
            .IsRequired()
            .HasMaxLength(450);

        // The constraint and the cascade, with no navigation — as for Bill.
        series.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(s => s.OwnerId)
            .OnDelete(DeleteBehavior.Cascade);

        // The name, not the number, as for categories.
        series.Property(s => s.Unit)
            .HasConversion<string>()
            .HasMaxLength(8);

        series.Property(s => s.Version)
            .IsConcurrencyToken();

        series.Property(s => s.CreateTime)
            .IsRequired()
            .HasConversion(UtcConverter);

        series.Property(s => s.UpdateTime).HasConversion(NullableUtcConverter);
        series.Property(s => s.LastDueDate).HasConversion(UtcConverter);
        series.Property(s => s.AutoPaidThrough).HasConversion(UtcConverter);

        // Catch-up's first question on every read: "any series of mine not stopped?"
        series.HasIndex(s => new { s.OwnerId, s.Stopped });

        series.ToTable(table =>
        {
            table.HasCheckConstraint(
                "CK_BillSeries_Every",
                "(\"Unit\" = 'Week' AND \"Every\" BETWEEN 1 AND 4) OR (\"Unit\" = 'Month' AND \"Every\" BETWEEN 1 AND 12)");
            table.HasCheckConstraint("CK_BillSeries_AnchorDay", "\"AnchorDay\" BETWEEN 1 AND 31");
        });

        // The same fail-closed ownership rule as Bills — see the comment there.
        series.HasQueryFilter(s => s.OwnerId == _currentUser.Id);
```

3. In `StampAuditFields`, change the comment "IOwnedRecord rather than Bill: expenses and receipt
   photos carry…" to read "IOwnedRecord rather than Bill: expenses, series and receipt photos
   carry…".

`BillsMinimalApi/Data/UtcDateTime.cs`: add, beside `Today`:

```csharp
    /// <summary>
    /// Today's UTC date by <paramref name="time"/> — the clock tests can move.
    /// Repeating bills read today this way; the older routes still use
    /// <see cref="Today"/>.
    /// </summary>
    public static DateTime TodayFrom(TimeProvider time) => time.GetUtcNow().UtcDateTime.Date;
```

`BillsMinimalApi/Program.cs`:

1. Add `using Microsoft.Extensions.DependencyInjection.Extensions;` to the usings.
2. Add, just before `builder.Services.AddReceiptReading(builder.Configuration);`:

```csharp
// The clock for "today" in repeating bills, and the one integration tests
// replace. TryAdd, as ReceiptSetup does, so the order of the two never matters.
builder.Services.TryAddSingleton(TimeProvider.System);
```

- [ ] **Step 4: Generate the migration and inspect it**

Run: `dotnet ef migrations add AddRepeatingBills --project BillsMinimalApi --context AppDbContext`

Open the generated `*_AddRepeatingBills.cs` and check that it has all of these. If anything differs,
fix the model, delete the migration with `dotnet ef migrations remove --project BillsMinimalApi`, and
generate it again:
- **The table:** `CreateTable("BillSeries")` with:
  - columns `Id`, `OwnerId` (450), `Unit` (8), `Every`, `AnchorDay`, `LastDueDate`, `PaysItself`,
    `AutoPaidThrough`, `Stopped`, `Version`, `CreateTime`, `UpdateTime`;
  - the two check constraints;
  - a foreign key to `AspNetUsers` with `Cascade`.
- **Two columns on `Bills`:** `SeriesId` (`bigint`, nullable), and `ChargedToCard` (`boolean`, not
  null, `defaultValue: false`).
- **Indexes:** `IX_Bills_SeriesId_DueDate` (unique) and `IX_BillSeries_OwnerId_Stopped`.
- **The bills foreign key:** `FK_Bills_BillSeries_SeriesId`, with `onDelete: ReferentialAction.SetNull`.

- [ ] **Step 5: Put the fields on the wire, and the Pending rule into spending**

`BillsMinimalApi/Dtos/BillDto.cs`:
1. Add `using BillsMinimalApi.Contracts;` if it is not there; it already is.
2. Add these properties after `IsCardPayment`:

```csharp
        /// <summary>Paid with a credit card, so its expense stays Pending until
        /// the card is paid. Never together with <see cref="IsCardPayment"/>.</summary>
        public bool ChargedToCard { get; set; }

        /// <summary>
        /// How the bill repeats, or null. Reported on every read. Honoured on
        /// POST, which starts a series with the bill; ignored on PUT, where
        /// <c>PUT /{id}/repeat</c> is the way to change it.
        /// </summary>
        public BillRepeat? Repeat { get; set; }
```

`BillsMinimalApi/Mappers/BillMappers.cs`:
- In `ToDto`, add `ChargedToCard = entity.ChargedToCard,` and `Repeat = ToRepeat(entity.Series),`
  before `Version`.
- In `ApplyEditableFields`, add `entity.ChargedToCard = dto.ChargedToCard;`.
- Add this method:

```csharp
    /// <summary>
    /// How a bill repeats, or null when it is in no series or its series has
    /// stopped. Needs the series loaded — every read that maps a bill includes
    /// it.
    /// </summary>
    public static BillRepeat? ToRepeat(BillSeries? series) =>
        series is null || series.Stopped
            ? null
            : new BillRepeat
            {
                Unit = series.Unit,
                Every = series.Every,
                PaysItself = series.PaysItself,
                NextDueDate = series.Schedule().After(series.LastDueDate, series.AnchorDay),
                Version = series.Version,
            };
```

Add `using BillsMinimalApi.Contracts;` to the mapper.

`BillsMinimalApi/Spending/BillSpending.cs`:
- Update the class summary's rule sentence. After "A bill should have an expense exactly when it is
  paid and is not a credit card payment." add: "Its expense is Pending while the bill is charged to
  a card."
- Replace `NewExpense` and `Mirror` with:

```csharp
    /// <param name="date">
    /// The day it counts as spent: today for a bill being paid now, the due date
    /// for a bill that paid itself or that the seeder creates already paid.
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

            // On a card, it is spending on credit until the card is paid.
            Paid = !bill.ChargedToCard,
        };

        Mirror(bill, expense);
        return expense;
    }

    /// <summary>
    /// Copies what the expense shows from the bill. Not the date: an edit to a
    /// paid bill's amount does not move when it was paid. Not whether it is
    /// paid either: once the bill has made it, clearing a pending expense is the
    /// Spending page's to do, and an edit to the bill must not undo it.
    /// </summary>
    public static void Mirror(Bill bill, Expense expense)
    {
        expense.Merchant = bill.PayeeName;
        expense.Total = bill.PaymentDue;
        expense.Category = bill.Category;
    }
```

- In `ReconcileAsync`, replace the `case SpendingChange.Update:` arm with:

```csharp
            case SpendingChange.Update:
                Mirror(bill, existing!);

                // Turning the card flag on or off is the one bill edit that
                // changes whether its spending is on credit.
                var charged = db.Entry(bill).Property(b => b.ChargedToCard);
                if (charged.OriginalValue != charged.CurrentValue)
                {
                    existing!.Paid = !bill.ChargedToCard;
                }

                break;
```

`BillsMinimalApi/Endpoints/BillEndPoints.cs`:
1. **GET /.** Include the series, so `Repeat` can be mapped. Change
   `var filtered = db.Bills.AsNoTracking().ApplyFilters(query, today);` to:

```csharp
                var filtered = db.Bills
                    .AsNoTracking()
                    .Include(b => b.Series)
                    .ApplyFilters(query, today);
```

2. **GET /{id}.** Replace its body with:

```csharp
                var bill = await db.Bills
                    .Include(b => b.Series)
                    .SingleOrDefaultAsync(b => b.Id == id);

                return bill is null ? Results.NotFound() : Results.Ok(BillMapper.ToDto(bill));
```

3. **POST /.** Make this the first statement:

```csharp
                if (dto.IsCardPayment && dto.ChargedToCard)
                    return Results.BadRequest(BillMessages.BothCardFlags);
```

4. **PUT /{id}.** Make three changes:
   - Add the same both-flags check after the `id != dto.Id` check.
   - Load the bill with its series:
     `var existing = await db.Bills.Include(b => b.Series).SingleOrDefaultAsync(b => b.Id == id);`
     in place of `FindAsync`.
   - Replace the literal `"The data has changed since your last read."` with `BillMessages.Changed`.

- [ ] **Step 6: Give the tests a clock, and empty the new table between tests**

Create `tests/BillsMinimalApi.Tests/TestClock.cs`:

```csharp
namespace BillsMinimalApi.Tests;

/// <summary>
/// The API's clock in the shared test host. Real time until a test sets a day;
/// <see cref="PostgresApiFixture.ResetAsync"/> puts it back, so a test that
/// never touches it sees no difference.
/// </summary>
public sealed class TestClock : TimeProvider
{
    private DateTimeOffset? _now;

    /// <summary>Noon UTC on <paramref name="day"/>, so no test sits on a
    /// midnight.</summary>
    public void Set(DateTime day) =>
        _now = new DateTimeOffset(day.Year, day.Month, day.Day, 12, 0, 0, TimeSpan.Zero);

    public void Reset() => _now = null;

    public override DateTimeOffset GetUtcNow() => _now ?? base.GetUtcNow();
}
```

`tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`:
1. Add the property, beside `ReceiptReader`:

```csharp
    /// <summary>
    /// The clock the API reads "today" from for repeating bills. Set it to put
    /// the app on a given day; <see cref="ResetAsync"/> returns it to real time.
    /// </summary>
    public TestClock Clock { get; } = new();
```

2. In `InitializeAsync`, replace
   `_factory = WithReceiptReader(new WebApplicationFactory<Program>(), ReceiptReader);` with:

```csharp
        _factory = WithReceiptReader(new WebApplicationFactory<Program>(), ReceiptReader)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(Clock);
            }));
```

3. In `ResetAsync`, add `Clock.Reset();` after `ReceiptReader.Reset();`. Then change the TRUNCATE to:

```csharp
            "TRUNCATE \"Bills\", \"BillSeries\", \"Expenses\", \"ExpenseItems\", \"ReceiptPhotos\" RESTART IDENTITY CASCADE");
```

   Change the comment above it to read "All five named rather than left to CASCADE". Keep the
   rest of the comment.

- [ ] **Step 7: Run the tests to check they pass**

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: all pass.

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: all pass, the new `ChargedToCardTests` included. Booting the host runs the new
migration.

- [ ] **Step 8: Commit**

Commit the generated migration files by their actual names:

```bash
git add BillsMinimalApi/Models/BillSeries.cs BillsMinimalApi/Models/bill.cs BillsMinimalApi/Data/AppDbContext.cs BillsMinimalApi/Data/UtcDateTime.cs BillsMinimalApi/Program.cs BillsMinimalApi/Dtos/BillDto.cs BillsMinimalApi/Mappers/BillMappers.cs BillsMinimalApi/Spending/BillSpending.cs BillsMinimalApi/Endpoints/BillEndPoints.cs BillsMinimalApi/Migrations/<timestamp>_AddRepeatingBills.cs BillsMinimalApi/Migrations/<timestamp>_AddRepeatingBills.Designer.cs BillsMinimalApi/Migrations/AppDbContextModelSnapshot.cs tests/BillsMinimalApi.Tests/TestClock.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/ChargedToCardTests.cs tests/BillsMinimalApi.UnitTests/BillSpendingTests.cs
git commit -m "Add bill series to the schema and let a bill be charged to a card, which keeps its spending pending until the card is paid" -- <the same paths>
git status --short
```

---

### Task 4: Starting, changing and stopping a series

**Files:**
- Create: `BillsMinimalApi/Repeating/RepeatingBills.cs`
- Modify: `BillsMinimalApi/Endpoints/BillEndPoints.cs`
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs` (helpers)
- Test: `tests/BillsMinimalApi.UnitTests/RepeatingBillsRulesTests.cs` (new)
- Test: `tests/BillsMinimalApi.Tests/RepeatRoutesTests.cs` (new)

**Interfaces:**
- Consumes:
  - from Task 1: `RepeatSchedule`, `BillRepeat`, `RepeatRequest`, `BillMessages`;
  - from Task 3: `BillSeries`, `Bill.Series`, `UtcDateTime.TodayFrom`, `BillMapper.ToDto` (maps
    `Repeat`) and `Fixture.Clock`.
- Produces:
  - `RepeatingBills.Start(Bill bill, RepeatSchedule schedule, bool paysItself, DateTime today)`
    returns a `BillSeries`;
  - `RepeatingBills.Change(BillSeries series, RepeatSchedule schedule, bool paysItself, DateTime today)`;
  - the routes `PUT /restapi/BillDtos/{id}/repeat` and `DELETE /restapi/BillDtos/{id}/repeat`;
  - `POST /` honours `Repeat`;
  - `PUT /{id}` moves the series and answers a date clash with 409;
  - `DELETE /{id}` stops an emptied series;
  - test helpers:
    - `Routes.Repeat(long billId)`;
    - `Fixture.CreateRepeatingBillAsync(...)`;
    - `Fixture.ReadSeriesOfAsync(long billId)`;
    - `Fixture.ReadSeriesBillsAsync(long seriesId)`;
    - `Fixture.AddToSeriesAsync(long billId, long seriesId)`;
    - `Fixture.SetLastDueDateAsync(long seriesId, DateTime date)`.

**Catch-up does not exist yet.** It arrives in Task 5 and runs before every GET. The tests below
are written so that it has nothing to do when they run:
- they pin the clock to 2026-12-10;
- they use series whose `LastDueDate` is after that date, or that are stopped;
- they read through the fixture's database helpers rather than GET.

- [ ] **Step 1: Write the failing unit tests**

`tests/BillsMinimalApi.UnitTests/RepeatingBillsRulesTests.cs`:

```csharp
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;
using BillsMinimalApi.Repeating;

namespace BillsMinimalApi.UnitTests;

/// <summary>How a series starts and how a change to it lands.</summary>
public sealed class RepeatingBillsRulesTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Today = D(2026, 12, 10);

    [Fact]
    public void A_series_starts_from_its_bill()
    {
        var bill = new Bill { DueDate = D(2027, 1, 31) };

        var series = RepeatingBills.Start(bill, new RepeatSchedule(RepeatUnit.Month, 1), paysItself: true, Today);

        Assert.Equal(RepeatUnit.Month, series.Unit);
        Assert.Equal(1, series.Every);
        Assert.Equal(31, series.AnchorDay);
        Assert.Equal(D(2027, 1, 31), series.LastDueDate);
        Assert.True(series.PaysItself);
        Assert.Equal(D(2026, 12, 9), series.AutoPaidThrough);
        Assert.False(series.Stopped);
    }

    [Fact]
    public void Moving_from_weeks_to_months_takes_the_day_the_series_reached()
    {
        var series = new BillSeries { Unit = RepeatUnit.Week, Every = 2, AnchorDay = 3, LastDueDate = D(2027, 1, 14) };

        RepeatingBills.Change(series, new RepeatSchedule(RepeatUnit.Month, 1), paysItself: false, Today);

        Assert.Equal(RepeatUnit.Month, series.Unit);
        Assert.Equal(1, series.Every);
        Assert.Equal(14, series.AnchorDay);
    }

    [Fact]
    public void Changing_how_many_months_keeps_the_anchor_day()
    {
        var series = new BillSeries { Unit = RepeatUnit.Month, Every = 1, AnchorDay = 31, LastDueDate = D(2027, 2, 28) };

        RepeatingBills.Change(series, new RepeatSchedule(RepeatUnit.Month, 2), paysItself: false, Today);

        Assert.Equal(2, series.Every);
        Assert.Equal(31, series.AnchorDay);
    }

    [Fact]
    public void Turning_pays_itself_on_covers_bills_from_today()
    {
        var series = new BillSeries { Unit = RepeatUnit.Month, Every = 1, PaysItself = false, AutoPaidThrough = D(2026, 1, 1) };

        RepeatingBills.Change(series, new RepeatSchedule(RepeatUnit.Month, 1), paysItself: true, Today);

        Assert.True(series.PaysItself);
        Assert.Equal(D(2026, 12, 9), series.AutoPaidThrough);
    }

    [Fact]
    public void Leaving_pays_itself_on_keeps_what_autopay_has_handled()
    {
        var series = new BillSeries { Unit = RepeatUnit.Month, Every = 1, PaysItself = true, AutoPaidThrough = D(2026, 12, 1) };

        RepeatingBills.Change(series, new RepeatSchedule(RepeatUnit.Month, 3), paysItself: true, Today);

        Assert.Equal(D(2026, 12, 1), series.AutoPaidThrough);
        Assert.Equal(3, series.Every);
    }

    [Fact]
    public void Pays_itself_can_be_turned_off()
    {
        var series = new BillSeries { Unit = RepeatUnit.Month, Every = 1, PaysItself = true };

        RepeatingBills.Change(series, new RepeatSchedule(RepeatUnit.Month, 1), paysItself: false, Today);

        Assert.False(series.PaysItself);
    }
}
```

- [ ] **Step 2: Run them to check they fail**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~RepeatingBillsRulesTests"`
Expected: the build fails, because `RepeatingBills` does not exist.

- [ ] **Step 3: Write the rules**

`BillsMinimalApi/Repeating/RepeatingBills.cs`:

```csharp
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;

namespace BillsMinimalApi.Repeating;

/// <summary>
/// How a bill series starts, changes and — through catch-up — makes its bills.
/// The two rules here are pure, so they are unit tested; the routes apply them.
/// </summary>
public static class RepeatingBills
{
    /// <summary>
    /// A new series starting from <paramref name="bill"/>: anchored on its day,
    /// having reached its date. Autopay covers bills due from today on — a bill
    /// already late when the series starts stays for you to tick off.
    /// </summary>
    public static BillSeries Start(Bill bill, RepeatSchedule schedule, bool paysItself, DateTime today) => new()
    {
        Unit = schedule.Unit,
        Every = schedule.Every,
        AnchorDay = bill.DueDate.Day,
        LastDueDate = bill.DueDate.Date,
        PaysItself = paysItself,
        AutoPaidThrough = today.Date.AddDays(-1),
    };

    /// <summary>
    /// Applies a new schedule and Pays itself to <paramref name="series"/>. Both
    /// take effect from the next bill made; a bill that exists keeps its date.
    /// </summary>
    public static void Change(BillSeries series, RepeatSchedule schedule, bool paysItself, DateTime today)
    {
        // Weeks have no day of the month, so a series moving to months takes
        // the day it has reached. Any other change keeps the day it had.
        if (series.Unit == RepeatUnit.Week && schedule.Unit == RepeatUnit.Month)
        {
            series.AnchorDay = series.LastDueDate.Day;
        }

        series.Unit = schedule.Unit;
        series.Every = schedule.Every;

        // Switched on now, it covers bills due from today on; bills already
        // late stay for you to tick off.
        if (paysItself && !series.PaysItself)
        {
            series.AutoPaidThrough = today.Date.AddDays(-1);
        }

        series.PaysItself = paysItself;
    }
}
```

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~RepeatingBillsRulesTests"`
Expected: all pass.

- [ ] **Step 4: Add the test helpers**

In `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`:
1. Add `using BillsMinimalApi.Contracts;`; it is already there.
2. Add to `Routes`:

```csharp
    public static string Repeat(long billId) => $"{Bills}/{billId}/repeat";
```

3. Add these methods to `PostgresApiFixture`:

```csharp
    /// <summary>Arranges one repeating bill through POST, which starts its
    /// series in the same write.</summary>
    public async Task<BillDto> CreateRepeatingBillAsync(
        string payeeName,
        DateTime dueDate,
        RepeatUnit unit = RepeatUnit.Month,
        int every = 1,
        bool paysItself = false,
        decimal paymentDue = 100.00m,
        bool paid = false,
        bool chargedToCard = false,
        HttpClient? client = null)
    {
        var response = await (client ?? Client).PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = payeeName,
            DueDate = dueDate,
            PaymentDue = paymentDue,
            Paid = paid,
            ChargedToCard = chargedToCard,
            Repeat = new BillRepeat { Unit = unit, Every = every, PaysItself = paysItself },
        });

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BillDto>())!;
    }

    /// <summary>The series a bill belongs to, read past the ownership filter
    /// (there is no request here).</summary>
    public async Task<BillSeries> ReadSeriesOfAsync(long billId)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var seriesId = await db.Bills
            .IgnoreQueryFilters()
            .Where(b => b.Id == billId)
            .Select(b => b.SeriesId)
            .SingleAsync();

        return await db.BillSeries
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(s => s.Id == seriesId);
    }

    /// <summary>A series' bills, earliest first.</summary>
    public async Task<List<Bill>> ReadSeriesBillsAsync(long seriesId)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        return await db.Bills
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(b => b.SeriesId == seriesId)
            .OrderBy(b => b.DueDate)
            .ToListAsync();
    }

    /// <summary>Puts an existing bill into a series — for arranging a series'
    /// history without waiting for catch-up to make it.</summary>
    public Task AddToSeriesAsync(long billId, long seriesId) =>
        ExecuteSqlAsync($"UPDATE \"Bills\" SET \"SeriesId\" = {seriesId} WHERE \"Id\" = {billId}");

    public Task SetLastDueDateAsync(long seriesId, DateTime date) =>
        ExecuteSqlAsync(
            $"UPDATE \"BillSeries\" SET \"LastDueDate\" = '{date:yyyy-MM-dd}T00:00:00Z' WHERE \"Id\" = {seriesId}");
```

- [ ] **Step 5: Write the failing integration tests**

`tests/BillsMinimalApi.Tests/RepeatRoutesTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Starting, changing and stopping a series through the routes. Every test puts
/// the app on 10 December 2026 and keeps its series ahead of that day or
/// stopped, so catch-up — which runs before any GET — has nothing to do.
/// </summary>
public sealed class RepeatRoutesTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Today = D(2026, 12, 10);

    private async Task<BillDto> GetAsync(long id) =>
        (await Client.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{id}"))!;

    private Task<HttpResponseMessage> PutRepeatAsync(long id, RepeatUnit unit, int every, bool paysItself = false, int? version = null) =>
        Client.PutAsJsonAsync(Routes.Repeat(id), new RepeatRequest
        {
            Unit = unit,
            Every = every,
            PaysItself = paysItself,
            Version = version,
        });

    [Fact]
    public async Task Posting_a_bill_with_a_schedule_starts_a_series()
    {
        Fixture.Clock.Set(Today);

        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1), paysItself: true);

        Assert.NotNull(bill.Repeat);
        Assert.Equal(RepeatUnit.Month, bill.Repeat!.Unit);
        Assert.Equal(1, bill.Repeat.Every);
        Assert.True(bill.Repeat.PaysItself);
        Assert.Equal(D(2027, 2, 1), bill.Repeat.NextDueDate);
        Assert.Equal(1, bill.Repeat.Version);

        var series = await Fixture.ReadSeriesOfAsync(bill.Id);
        Assert.Equal(1, series.AnchorDay);
        Assert.Equal(D(2027, 1, 1), series.LastDueDate);
        Assert.Equal(D(2026, 12, 9), series.AutoPaidThrough);
        Assert.Equal(Fixture.OwnerId, series.OwnerId);
    }

    [Fact]
    public async Task An_invalid_schedule_is_refused()
    {
        Fixture.Clock.Set(Today);

        var posted = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Gym",
            DueDate = D(2027, 1, 1),
            PaymentDue = 25m,
            Repeat = new BillRepeat { Unit = RepeatUnit.Week, Every = 5 },
        });

        Assert.Equal(HttpStatusCode.BadRequest, posted.StatusCode);
        Assert.Equal(BillMessages.InvalidSchedule, await posted.Content.ReadFromJsonAsync<string>());

        var plain = await Fixture.CreateBillAsync("Gym", dueDate: D(2027, 1, 1));
        var put = await PutRepeatAsync(plain.Id, RepeatUnit.Month, 13);

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Equal(BillMessages.InvalidSchedule, await put.Content.ReadFromJsonAsync<string>());
    }

    [Fact]
    public async Task A_series_cannot_start_more_than_a_year_back()
    {
        Fixture.Clock.Set(Today);

        var tooOld = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Rent",
            DueDate = D(2025, 12, 9),
            PaymentDue = 1850m,
            Repeat = new BillRepeat { Unit = RepeatUnit.Month, Every = 1 },
        });

        Assert.Equal(HttpStatusCode.BadRequest, tooOld.StatusCode);
        Assert.Equal(BillMessages.TooOld, await tooOld.Content.ReadFromJsonAsync<string>());

        var plain = await Fixture.CreateBillAsync("Rent", dueDate: D(2025, 12, 9));
        var put = await PutRepeatAsync(plain.Id, RepeatUnit.Month, 1);

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Equal(BillMessages.TooOld, await put.Content.ReadFromJsonAsync<string>());

        var justInTime = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Rent",
            DueDate = D(2025, 12, 10),
            PaymentDue = 1850m,
            Repeat = new BillRepeat { Unit = RepeatUnit.Month, Every = 1 },
        });

        Assert.Equal(HttpStatusCode.Created, justInTime.StatusCode);
    }

    [Fact]
    public async Task Putting_a_schedule_on_a_bill_starts_a_series()
    {
        Fixture.Clock.Set(Today);
        var plain = await Fixture.CreateBillAsync("Gym", dueDate: D(2027, 1, 15));

        var response = await PutRepeatAsync(plain.Id, RepeatUnit.Week, 2);

        response.EnsureSuccessStatusCode();
        var bill = (await response.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(RepeatUnit.Week, bill.Repeat!.Unit);
        Assert.Equal(2, bill.Repeat.Every);
        Assert.Equal(D(2027, 1, 29), bill.Repeat.NextDueDate);
        Assert.Equal(plain.Version + 1, bill.Version);
    }

    [Fact]
    public async Task Changing_a_series_needs_its_current_version()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));

        var stale = await PutRepeatAsync(bill.Id, RepeatUnit.Month, 3, version: 999);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(BillMessages.Changed, await stale.Content.ReadFromJsonAsync<string>());

        var missing = await PutRepeatAsync(bill.Id, RepeatUnit.Month, 3, version: null);
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);

        var current = await PutRepeatAsync(bill.Id, RepeatUnit.Month, 3, paysItself: true, version: bill.Repeat!.Version);
        current.EnsureSuccessStatusCode();

        var changed = (await current.Content.ReadFromJsonAsync<BillDto>())!.Repeat!;
        Assert.Equal(3, changed.Every);
        Assert.True(changed.PaysItself);
        Assert.Equal(D(2027, 4, 1), changed.NextDueDate);
        Assert.Equal(bill.Repeat.Version + 1, changed.Version);
    }

    [Fact]
    public async Task Stopping_removes_the_unpaid_bills_ahead_and_keeps_the_rest()
    {
        Fixture.Clock.Set(Today);
        var paid = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 11, 1), paid: true);
        var seriesId = (await Fixture.ReadSeriesOfAsync(paid.Id)).Id;

        var late = await Fixture.CreateBillAsync("Rent", dueDate: D(2026, 12, 1));
        var ahead = await Fixture.CreateBillAsync("Rent", dueDate: D(2027, 1, 1));
        await Fixture.AddToSeriesAsync(late.Id, seriesId);
        await Fixture.AddToSeriesAsync(ahead.Id, seriesId);
        await Fixture.SetLastDueDateAsync(seriesId, D(2027, 1, 1));

        var response = await Client.DeleteAsync(Routes.Repeat(late.Id));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True((await Fixture.ReadSeriesOfAsync(paid.Id)).Stopped);
        Assert.Equal(
            new[] { paid.Id, late.Id },
            (await Fixture.ReadSeriesBillsAsync(seriesId)).Select(b => b.Id));
        Assert.Null((await GetAsync(paid.Id)).Repeat);
    }

    [Fact]
    public async Task Stopping_twice_is_fine()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1), paid: true);

        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync(Routes.Repeat(bill.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync(Routes.Repeat(bill.Id))).StatusCode);
    }

    [Fact]
    public async Task A_bill_from_a_stopped_series_can_repeat_again()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1), paid: true);
        var first = await Fixture.ReadSeriesOfAsync(bill.Id);
        await Client.DeleteAsync(Routes.Repeat(bill.Id));

        var response = await PutRepeatAsync(bill.Id, RepeatUnit.Month, 1);

        response.EnsureSuccessStatusCode();
        Assert.NotNull((await response.Content.ReadFromJsonAsync<BillDto>())!.Repeat);
        Assert.NotEqual(first.Id, (await Fixture.ReadSeriesOfAsync(bill.Id)).Id);
    }

    [Fact]
    public async Task Moving_the_latest_bill_moves_the_series()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));

        bill.DueDate = D(2027, 1, 5);
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);

        response.EnsureSuccessStatusCode();
        var series = await Fixture.ReadSeriesOfAsync(bill.Id);
        Assert.Equal(D(2027, 1, 5), series.LastDueDate);
        Assert.Equal(5, series.AnchorDay);
        Assert.Equal(D(2027, 2, 5), (await GetAsync(bill.Id)).Repeat!.NextDueDate);
    }

    [Fact]
    public async Task Moving_an_older_bill_moves_only_that_bill()
    {
        Fixture.Clock.Set(Today);
        var latest = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));
        var seriesId = (await Fixture.ReadSeriesOfAsync(latest.Id)).Id;
        var older = await Fixture.CreateBillAsync("Rent", dueDate: D(2026, 12, 20));
        await Fixture.AddToSeriesAsync(older.Id, seriesId);

        older.DueDate = D(2026, 12, 22);
        (await Client.PutAsJsonAsync($"{Routes.Bills}/{older.Id}", older)).EnsureSuccessStatusCode();

        var series = await Fixture.ReadSeriesOfAsync(latest.Id);
        Assert.Equal(D(2027, 1, 1), series.LastDueDate);
        Assert.Equal(1, series.AnchorDay);
    }

    [Fact]
    public async Task Two_bills_of_a_series_cannot_share_a_date()
    {
        Fixture.Clock.Set(Today);
        var latest = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));
        var seriesId = (await Fixture.ReadSeriesOfAsync(latest.Id)).Id;
        var older = await Fixture.CreateBillAsync("Rent", dueDate: D(2026, 12, 20));
        await Fixture.AddToSeriesAsync(older.Id, seriesId);

        older.DueDate = D(2027, 1, 1);
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{older.Id}", older);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(BillMessages.DateTaken, await response.Content.ReadFromJsonAsync<string>());
    }

    [Fact]
    public async Task Moving_the_latest_bill_more_than_a_year_back_is_refused()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));

        bill.DueDate = D(2025, 12, 9);
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(BillMessages.TooOld, await response.Content.ReadFromJsonAsync<string>());
    }

    [Fact]
    public async Task Deleting_the_last_bill_of_a_series_stops_it()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));
        var seriesId = (await Fixture.ReadSeriesOfAsync(bill.Id)).Id;

        (await Client.DeleteAsync($"{Routes.Bills}/{bill.Id}")).EnsureSuccessStatusCode();

        var stopped = await Fixture.QueryScalarAsync<bool>(
            $"SELECT \"Stopped\" AS \"Value\" FROM \"BillSeries\" WHERE \"Id\" = {seriesId}");
        Assert.True(stopped);
    }

    [Fact]
    public async Task Deleting_one_of_several_bills_keeps_the_series()
    {
        Fixture.Clock.Set(Today);
        var latest = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));
        var seriesId = (await Fixture.ReadSeriesOfAsync(latest.Id)).Id;
        var older = await Fixture.CreateBillAsync("Rent", dueDate: D(2026, 12, 20));
        await Fixture.AddToSeriesAsync(older.Id, seriesId);

        (await Client.DeleteAsync($"{Routes.Bills}/{older.Id}")).EnsureSuccessStatusCode();

        Assert.False((await Fixture.ReadSeriesOfAsync(latest.Id)).Stopped);
    }

    [Fact]
    public async Task Someone_elses_bill_cannot_be_made_to_repeat_or_stopped()
    {
        Fixture.Clock.Set(Today);
        var theirs = await Fixture.CreateBillAsync("Theirs", dueDate: D(2027, 1, 1), client: Fixture.OtherClient);

        Assert.Equal(HttpStatusCode.NotFound, (await PutRepeatAsync(theirs.Id, RepeatUnit.Month, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.DeleteAsync(Routes.Repeat(theirs.Id))).StatusCode);
    }
}
```

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~RepeatRoutesTests"`
Expected: they fail, because the routes and the POST handling don't exist yet.

- [ ] **Step 6: Implement the routes**

In `BillsMinimalApi/Endpoints/BillEndPoints.cs`:
1. Add the usings `using BillsMinimalApi.Repeating;` and `using Npgsql;`.
2. Add, inside the class:

```csharp
        /// <summary>The unique index on (SeriesId, DueDate) — see AppDbContext.</summary>
        private const string SeriesDateIndex = "IX_Bills_SeriesId_DueDate";

        private static bool IsSeriesDateTaken(DbUpdateException ex) =>
            ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: SeriesDateIndex,
            };
```

3. Replace the **POST** handler with:

```csharp
            // POST
            group.MapPost("/", async (BillDto dto, AppDbContext db, TimeProvider time) =>
            {
                if (dto.IsCardPayment && dto.ChargedToCard)
                    return Results.BadRequest(BillMessages.BothCardFlags);

                // ToNewEntity, not ToEntity: a client-supplied Id must never
                // reach the identity column. See BillMapper for why.
                var entity = BillMapper.ToNewEntity(dto);

                // A schedule starts a series with the bill, in the same write.
                if (dto.Repeat is { } repeat)
                {
                    var schedule = repeat.Schedule();
                    if (!schedule.IsValid())
                        return Results.BadRequest(BillMessages.InvalidSchedule);

                    var today = UtcDateTime.TodayFrom(time);
                    if (RepeatSchedule.IsTooOld(entity.DueDate, today))
                        return Results.BadRequest(BillMessages.TooOld);

                    // The navigation, not SeriesId: neither row has an id yet,
                    // and EF fills the key in when both are saved.
                    entity.Series = RepeatingBills.Start(entity, schedule, repeat.PaysItself, today);
                }

                db.Bills.Add(entity);

                // A bill can be created already paid, and then it is spending
                // from the start. Same SaveChanges, so both rows or neither.
                await BillSpending.ReconcileAsync(db, entity, UtcDateTime.Today);

                await db.SaveChangesAsync();

                return Results.Created($"/restapi/BillDtos/{entity.Id}", BillMapper.ToDto(entity));
            });
```

4. Replace the **PUT** handler with the version below. It keeps the existing comments on optimistic
   concurrency and on reconciling spending, word for word.

```csharp
            // PUT
            group.MapPut("/{id:long}", async (long id, BillDto dto, AppDbContext db, TimeProvider time) =>
            {
                if (id != dto.Id)
                    return Results.BadRequest("ID mismatch");

                if (dto.IsCardPayment && dto.ChargedToCard)
                    return Results.BadRequest(BillMessages.BothCardFlags);

                var existing = await db.Bills
                    .Include(b => b.Series)
                    .SingleOrDefaultAsync(b => b.Id == id);

                if (existing is null)
                    return Results.NotFound();

                var dueBefore = existing.DueDate;

                BillMapper.ApplyEditableFields(dto, existing);

                // Moving the series' latest bill moves the series: the next bill
                // is made one step after wherever this one now is, on its day.
                // Moving any other bill moves only that bill.
                if (existing.Series is { Stopped: false } series
                    && dueBefore == series.LastDueDate
                    && existing.DueDate != dueBefore)
                {
                    if (RepeatSchedule.IsTooOld(existing.DueDate, UtcDateTime.TodayFrom(time)))
                        return Results.BadRequest(BillMessages.TooOld);

                    series.LastDueDate = existing.DueDate;
                    series.AnchorDay = existing.DueDate.Day;
                }

                // (existing comment on optimistic concurrency, unchanged)
                db.Entry(existing).Property(b => b.Version).OriginalValue = dto.Version;
                existing.Version = dto.Version + 1;

                // (existing comment on reconciling spending, unchanged)
                await BillSpending.ReconcileAsync(db, existing, UtcDateTime.Today);

                try
                {
                    await db.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    return Results.Conflict(BillMessages.Changed);
                }
                catch (DbUpdateException ex) when (IsSeriesDateTaken(ex))
                {
                    return Results.Conflict(BillMessages.DateTaken);
                }

                return Results.Ok(BillMapper.ToDto(existing));
            });
```

5. Replace the **DELETE** handler with:

```csharp
            // DELETE
            group.MapDelete("/{id:long}", async (long id, AppDbContext db) =>
            {
                var existing = await db.Bills.FindAsync(id);
                if (existing is null) return Results.NotFound();

                db.Bills.Remove(existing);

                // A series with no bill left has nothing to copy the next one
                // from, so it has ended.
                if (existing.SeriesId is { } seriesId
                    && !await db.Bills.AnyAsync(b => b.SeriesId == seriesId && b.Id != id))
                {
                    var series = await db.BillSeries.FindAsync(seriesId);
                    if (series is not null)
                        series.Stopped = true;
                }

                await db.SaveChangesAsync();

                return Results.NoContent();
            });
```

6. Add the two repeat routes after DELETE:

```csharp
            // MAKE A BILL REPEAT, OR CHANGE HOW ITS SERIES REPEATS
            //
            // A bill in no series — or in one that has stopped — starts a new
            // series from itself. A bill in a running series changes that
            // series, checked against the version the sheet was opened with.
            group.MapPut("/{id:long}/repeat", async (long id, RepeatRequest request, AppDbContext db, TimeProvider time) =>
            {
                var bill = await db.Bills
                    .Include(b => b.Series)
                    .SingleOrDefaultAsync(b => b.Id == id);

                if (bill is null)
                    return Results.NotFound();

                var schedule = new RepeatSchedule(request.Unit, request.Every);
                if (!schedule.IsValid())
                    return Results.BadRequest(BillMessages.InvalidSchedule);

                var today = UtcDateTime.TodayFrom(time);

                if (bill.Series is { Stopped: false } series)
                {
                    if (request.Version != series.Version)
                        return Results.Conflict(BillMessages.Changed);

                    // EF checks the loaded version in the UPDATE's WHERE, which
                    // catches a change that lands between this read and the save.
                    series.Version++;
                    RepeatingBills.Change(series, schedule, request.PaysItself, today);
                }
                else
                {
                    if (RepeatSchedule.IsTooOld(bill.DueDate, today))
                        return Results.BadRequest(BillMessages.TooOld);

                    bill.Series = RepeatingBills.Start(bill, schedule, request.PaysItself, today);
                    bill.Version++;
                }

                try
                {
                    await db.SaveChangesAsync();
                }
                catch (DbUpdateConcurrencyException)
                {
                    return Results.Conflict(BillMessages.Changed);
                }

                return Results.Ok(BillMapper.ToDto(bill));
            });

            // STOP REPEATING
            //
            // The series is cancelled, so the bills it made ahead of time go too.
            // Paid and late ones are history and stay. An unpaid bill has no
            // expense, so nothing of the ledger changes. Stopping a bill that
            // doesn't repeat is not an error: there is simply nothing to stop.
            group.MapDelete("/{id:long}/repeat", async (long id, AppDbContext db, TimeProvider time) =>
            {
                var bill = await db.Bills
                    .Include(b => b.Series)
                    .SingleOrDefaultAsync(b => b.Id == id);

                if (bill is null)
                    return Results.NotFound();

                if (bill.Series is { Stopped: false } series)
                {
                    var today = UtcDateTime.TodayFrom(time);

                    series.Stopped = true;
                    series.Version++;

                    var ahead = await db.Bills
                        .Where(b => b.SeriesId == series.Id && !b.Paid && b.DueDate > today)
                        .ToListAsync();

                    db.Bills.RemoveRange(ahead);

                    try
                    {
                        await db.SaveChangesAsync();
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        return Results.Conflict(BillMessages.Changed);
                    }
                }

                return Results.NoContent();
            });
```

- [ ] **Step 7: Run the tests to check they pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~RepeatRoutesTests"`
Expected: all pass.

Run: `dotnet test tests/BillsMinimalApi.UnitTests` and `dotnet test tests/BillsMinimalApi.Tests`
Expected: all pass.

- [ ] **Step 8: Commit**

```bash
git add BillsMinimalApi/Repeating/RepeatingBills.cs BillsMinimalApi/Endpoints/BillEndPoints.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.UnitTests/RepeatingBillsRulesTests.cs tests/BillsMinimalApi.Tests/RepeatRoutesTests.cs
git commit -m "Let a bill start, change and stop a repeating series, move the series with its latest bill, and refuse a second bill on one date" -- BillsMinimalApi/Repeating/RepeatingBills.cs BillsMinimalApi/Endpoints/BillEndPoints.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.UnitTests/RepeatingBillsRulesTests.cs tests/BillsMinimalApi.Tests/RepeatRoutesTests.cs
git status --short
```

---

### Task 5: Catch-up before every read

**Files:**
- Modify: `BillsMinimalApi/Repeating/RepeatingBills.cs`
- Create: `BillsMinimalApi/Repeating/CatchUpFilter.cs`
- Modify: `BillsMinimalApi/Endpoints/BillEndPoints.cs` (the group)
- Modify: `BillsMinimalApi/Endpoints/ExpenseEndpoints.cs` (the group)
- Test: `tests/BillsMinimalApi.Tests/CatchUpTests.cs` (new)

**Interfaces:**
- Consumes:
  - from Task 1: `RepeatSchedule.DatesToCreate`;
  - from Task 3: `BillSeries`, `BillSpending.ReconcileAsync(db, bill, date, ct)`,
    `UtcDateTime.TodayFrom` and `Fixture.Clock`;
  - from Task 4: `RepeatingBills` and the fixture's series helpers.
- Produces:
  - `RepeatingBills.CatchUpAsync(AppDbContext db, string ownerId, DateTime today, CancellationToken cancellationToken = default)`;
  - `CatchUpFilter : IEndpointFilter`.

**The rules** (spec, "Catch-up"). For each series that is not stopped:
1. **Autopay.** For a series that pays itself, each unpaid bill with
   `AutoPaidThrough < DueDate ≤ today` is marked paid, with its expense dated on its due date. Then
   `AutoPaidThrough = today`.
2. **Create.** Use `DatesToCreate(LastDueDate, AnchorDay, today)`. For each date:
   - `LastDueDate` moves to it;
   - a date that already has a bill in the series is skipped;
   - otherwise a bill is made, copying the most recent existing bill's `PayeeName`, `PaymentDue`,
     `Category`, `IsCardPayment` and `ChargedToCard`;
   - the new bill is paid when the series pays itself and the date is on or before today. Its
     expense is then dated on its due date.
3. **Nothing to copy.** A series with no bills left is stopped.

**Retries.** The DbContext has `EnableRetryOnFailure` on. A transaction the code starts must then
run inside `db.Database.CreateExecutionStrategy().ExecuteAsync(...)`, which replays the whole
delegate on a transient failure. Each attempt therefore starts with `db.ChangeTracker.Clear()`.

- [ ] **Step 1: Write the failing tests**

`tests/BillsMinimalApi.Tests/CatchUpTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Catch-up: any GET on bills or spending first brings the user's series up to
/// date. The clock is set per test, so "today" is a day each test names.
/// </summary>
public sealed class CatchUpTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private async Task<long> SeriesIdOfAsync(long billId) => (await Fixture.ReadSeriesOfAsync(billId)).Id;

    /// <summary>Any read catches up; the bill list is the one used here.</summary>
    private Task ReadAsync(HttpClient? client = null) => Fixture.GetPageAsync(client: client);

    private async Task<BillDto> GetAsync(long id) =>
        (await Client.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{id}"))!;

    [Fact]
    public async Task Missed_bills_and_the_next_one_are_made_on_the_next_read()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 9, 23), paymentDue: 1850m);
        var seriesId = await SeriesIdOfAsync(first.Id);

        await ReadAsync();

        var bills = await Fixture.ReadSeriesBillsAsync(seriesId);
        Assert.Equal(
            new[] { D(2026, 9, 23), D(2026, 10, 23), D(2026, 11, 23), D(2026, 12, 23) },
            bills.Select(b => b.DueDate));
        Assert.All(bills, b =>
        {
            Assert.Equal("Rent", b.PayeeName);
            Assert.Equal(1850m, b.PaymentDue);
            Assert.False(b.Paid);
        });
        Assert.Equal(D(2026, 12, 23), (await Fixture.ReadSeriesOfAsync(first.Id)).LastDueDate);
    }

    [Fact]
    public async Task A_second_read_makes_nothing_more()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 9, 23));

        await ReadAsync();
        await ReadAsync();

        Assert.Equal(4, (await Fixture.ReadSeriesBillsAsync(await SeriesIdOfAsync(first.Id))).Count);
    }

    [Fact]
    public async Task The_next_bill_appears_when_the_upcoming_one_falls_due()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Phone", D(2026, 12, 20));
        var seriesId = await SeriesIdOfAsync(first.Id);

        await ReadAsync();
        Assert.Single(await Fixture.ReadSeriesBillsAsync(seriesId));

        Fixture.Clock.Set(D(2026, 12, 20));
        await ReadAsync();

        Assert.Equal(
            new[] { D(2026, 12, 20), D(2027, 1, 20) },
            (await Fixture.ReadSeriesBillsAsync(seriesId)).Select(b => b.DueDate));
    }

    [Fact]
    public async Task A_bill_that_pays_itself_is_paid_on_its_due_date_with_spending_dated_then()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var bill = await Fixture.CreateRepeatingBillAsync("Internet", D(2026, 12, 15), paysItself: true, paymentDue: 75m);
        var seriesId = await SeriesIdOfAsync(bill.Id);

        Fixture.Clock.Set(D(2026, 12, 18));
        await ReadAsync();

        var bills = await Fixture.ReadSeriesBillsAsync(seriesId);
        Assert.True(bills[0].Paid);
        Assert.False(bills[1].Paid);
        Assert.Equal(D(2027, 1, 15), bills[1].DueDate);

        var expense = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.Equal(D(2026, 12, 15), expense.Date);
        Assert.True(expense.Paid);
        Assert.Equal(75m, expense.Total);
    }

    [Fact]
    public async Task An_autopaid_bill_you_unpay_stays_unpaid()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var bill = await Fixture.CreateRepeatingBillAsync("Internet", D(2026, 12, 15), paysItself: true);
        Fixture.Clock.Set(D(2026, 12, 18));
        await ReadAsync();

        var paid = await GetAsync(bill.Id);
        paid.Paid = false;
        (await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", paid)).EnsureSuccessStatusCode();
        await ReadAsync();

        Assert.False((await Fixture.ReadEntityAsync(bill.Id))!.Paid);
    }

    [Fact]
    public async Task Backfill_in_a_series_that_pays_itself_creates_paid_bills_and_leaves_the_late_start_alone()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Netflix", D(2026, 9, 23), paysItself: true, paymentDue: 16.99m);
        var seriesId = await SeriesIdOfAsync(first.Id);

        await ReadAsync();

        var bills = await Fixture.ReadSeriesBillsAsync(seriesId);
        Assert.Equal(new[] { false, true, true, false }, bills.Select(b => b.Paid));
        Assert.Equal(D(2026, 10, 23), (await Fixture.ReadExpenseForBillAsync(bills[1].Id))!.Date);
        Assert.Equal(D(2026, 11, 23), (await Fixture.ReadExpenseForBillAsync(bills[2].Id))!.Date);
        Assert.Null(await Fixture.ReadExpenseForBillAsync(bills[0].Id));
    }

    [Fact]
    public async Task Turning_pays_itself_on_later_leaves_late_bills_alone()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Hydro", D(2026, 9, 23));
        var seriesId = await SeriesIdOfAsync(first.Id);
        await ReadAsync();

        var current = await GetAsync(first.Id);
        var turnedOn = await Client.PutAsJsonAsync(Routes.Repeat(first.Id), new RepeatRequest
        {
            Unit = RepeatUnit.Month,
            Every = 1,
            PaysItself = true,
            Version = current.Repeat!.Version,
        });
        turnedOn.EnsureSuccessStatusCode();

        Fixture.Clock.Set(D(2026, 12, 23));
        await ReadAsync();

        var bills = await Fixture.ReadSeriesBillsAsync(seriesId);
        Assert.Equal(
            new[] { D(2026, 9, 23), D(2026, 10, 23), D(2026, 11, 23), D(2026, 12, 23), D(2027, 1, 23) },
            bills.Select(b => b.DueDate));
        Assert.Equal(new[] { false, false, false, true, false }, bills.Select(b => b.Paid));
    }

    [Fact]
    public async Task A_deleted_bill_does_not_come_back()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Gym", D(2026, 11, 20));
        var seriesId = await SeriesIdOfAsync(first.Id);
        await ReadAsync();

        var december = (await Fixture.ReadSeriesBillsAsync(seriesId)).Single(b => b.DueDate == D(2026, 12, 20));
        (await Client.DeleteAsync($"{Routes.Bills}/{december.Id}")).EnsureSuccessStatusCode();

        Fixture.Clock.Set(D(2026, 12, 21));
        await ReadAsync();

        Assert.Equal(
            new[] { D(2026, 11, 20), D(2027, 1, 20) },
            (await Fixture.ReadSeriesBillsAsync(seriesId)).Select(b => b.DueDate));
    }

    [Fact]
    public async Task New_bills_copy_the_most_recent_one()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 11, 20), paymentDue: 1850m);
        var seriesId = await SeriesIdOfAsync(first.Id);
        await ReadAsync();

        var december = (await Fixture.ReadSeriesBillsAsync(seriesId)).Single(b => b.DueDate == D(2026, 12, 20));
        var dto = await GetAsync(december.Id);
        dto.PayeeName = "Rent (new lease)";
        dto.PaymentDue = 1925m;
        dto.Category = SpendingCategory.Housing;
        (await Client.PutAsJsonAsync($"{Routes.Bills}/{dto.Id}", dto)).EnsureSuccessStatusCode();

        Fixture.Clock.Set(D(2026, 12, 21));
        await ReadAsync();

        var january = (await Fixture.ReadSeriesBillsAsync(seriesId)).Single(b => b.DueDate == D(2027, 1, 20));
        Assert.Equal("Rent (new lease)", january.PayeeName);
        Assert.Equal(1925m, january.PaymentDue);
        Assert.Equal(SpendingCategory.Housing, january.Category);
    }

    [Fact]
    public async Task A_date_already_holding_a_moved_bill_is_skipped()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 11, 20));
        var seriesId = await SeriesIdOfAsync(first.Id);
        await ReadAsync();

        // November is not the latest bill, so moving it onto 20 January moves
        // only it — and 20 January is the series' next date.
        var november = await GetAsync(first.Id);
        november.DueDate = D(2027, 1, 20);
        (await Client.PutAsJsonAsync($"{Routes.Bills}/{november.Id}", november)).EnsureSuccessStatusCode();

        Fixture.Clock.Set(D(2026, 12, 21));
        await ReadAsync();

        Assert.Equal(
            new[] { D(2026, 12, 20), D(2027, 1, 20) },
            (await Fixture.ReadSeriesBillsAsync(seriesId)).Select(b => b.DueDate));
        Assert.Equal(D(2027, 1, 20), (await Fixture.ReadSeriesOfAsync(first.Id)).LastDueDate);

        Fixture.Clock.Set(D(2027, 1, 21));
        await ReadAsync();

        Assert.Contains(D(2027, 2, 20), (await Fixture.ReadSeriesBillsAsync(seriesId)).Select(b => b.DueDate));
    }

    [Fact]
    public async Task Parallel_reads_make_each_bill_once()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 9, 23));

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Client.GetAsync(Routes.Bills)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(4, (await Fixture.ReadSeriesBillsAsync(await SeriesIdOfAsync(first.Id))).Count);
    }

    [Fact]
    public async Task One_users_read_never_touches_another_users_series()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var theirs = await Fixture.CreateRepeatingBillAsync("Theirs", D(2026, 9, 23), client: Fixture.OtherClient);
        var seriesId = await SeriesIdOfAsync(theirs.Id);

        await ReadAsync();
        Assert.Single(await Fixture.ReadSeriesBillsAsync(seriesId));

        await ReadAsync(Fixture.OtherClient);
        Assert.Equal(4, (await Fixture.ReadSeriesBillsAsync(seriesId)).Count);
    }

    [Fact]
    public async Task A_card_charged_bill_that_pays_itself_stays_pending_until_cleared()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var bill = await Fixture.CreateRepeatingBillAsync("Spotify", D(2026, 12, 15), paysItself: true, chargedToCard: true);

        Fixture.Clock.Set(D(2026, 12, 16));
        await ReadAsync();

        var expense = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.False(expense.Paid);

        var cleared = await Client.PostAsJsonAsync(Routes.ExpensesPaid, new MarkPaidRequest { Ids = { expense.Id } });
        cleared.EnsureSuccessStatusCode();
        await ReadAsync();

        Assert.True((await Fixture.ReadExpenseForBillAsync(bill.Id))!.Paid);
    }

    [Fact]
    public async Task Reading_spending_catches_up_too()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 9, 23));

        await Fixture.GetExpensesAsync();

        Assert.Equal(4, (await Fixture.ReadSeriesBillsAsync(await SeriesIdOfAsync(first.Id))).Count);
    }

    [Fact]
    public async Task A_stopped_series_makes_nothing()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 9, 23));
        (await Client.DeleteAsync(Routes.Repeat(first.Id))).EnsureSuccessStatusCode();

        await ReadAsync();

        Assert.Single(await Fixture.ReadSeriesBillsAsync(await SeriesIdOfAsync(first.Id)));
    }

    [Fact]
    public async Task A_series_with_no_bills_left_is_stopped()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 9, 23));
        var seriesId = await SeriesIdOfAsync(first.Id);
        await Fixture.ExecuteSqlAsync($"DELETE FROM \"Bills\" WHERE \"SeriesId\" = {seriesId}");

        await ReadAsync();

        var stopped = await Fixture.QueryScalarAsync<bool>(
            $"SELECT \"Stopped\" AS \"Value\" FROM \"BillSeries\" WHERE \"Id\" = {seriesId}");
        Assert.True(stopped);
        Assert.Empty(await Fixture.ReadSeriesBillsAsync(seriesId));
    }
}
```

- [ ] **Step 2: Run them to check they fail**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~CatchUpTests"`
Expected: most fail, because nothing makes the bills yet.

- [ ] **Step 3: Implement catch-up**

Add these usings to `BillsMinimalApi/Repeating/RepeatingBills.cs`:

```csharp
using System.Linq.Expressions;
using BillsMinimalApi.Data;
using BillsMinimalApi.Spending;
using Microsoft.EntityFrameworkCore;
```

Then add these members to `RepeatingBills`:

```csharp
    /// <summary>
    /// Brings every series of <paramref name="ownerId"/> up to date for
    /// <paramref name="today"/>: autopay first, then every bill whose date has
    /// come and the next one after today. Saves its own work, in one
    /// transaction under a per-user lock, and leaves the change tracker empty.
    /// </summary>
    public static async Task CatchUpAsync(
        AppDbContext db,
        string ownerId,
        DateTime today,
        CancellationToken cancellationToken = default)
    {
        today = today.Date;

        // Most reads find nothing to do, and this one query is all they cost.
        if (!await db.BillSeries.AnyAsync(NeedsCatchUp(today), cancellationToken))
        {
            return;
        }

        // The configured retrying strategy refuses a transaction it did not
        // start. Running the whole unit through it means a transient failure
        // replays it from the top — hence the clear at the start of each try.
        var strategy = db.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

            // One catch-up per user at a time. The dashboard sends several reads
            // at once: the first does the work, and the rest wait here and then
            // find nothing left. Released when the transaction ends.
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtext({ownerId}))",
                cancellationToken);

            var due = await db.BillSeries
                .Where(NeedsCatchUp(today))
                .ToListAsync(cancellationToken);

            foreach (var series in due)
            {
                await CatchUpSeriesAsync(db, series, today, cancellationToken);
            }

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });

        db.ChangeTracker.Clear();
    }

    private static Expression<Func<BillSeries, bool>> NeedsCatchUp(DateTime today) =>
        s => !s.Stopped && (s.LastDueDate <= today || (s.PaysItself && s.AutoPaidThrough < today));

    private static async Task CatchUpSeriesAsync(
        AppDbContext db,
        BillSeries series,
        DateTime today,
        CancellationToken cancellationToken)
    {
        var bills = await db.Bills
            .Where(b => b.SeriesId == series.Id)
            .ToListAsync(cancellationToken);

        if (series.PaysItself)
        {
            // Each bill at most once: the first catch-up on or after its date.
            // AutoPaidThrough is what keeps a bill you un-paid unpaid.
            foreach (var bill in bills.Where(b => !b.Paid && b.DueDate > series.AutoPaidThrough && b.DueDate <= today))
            {
                bill.Paid = true;
                bill.Version++;

                // Spent on the day the bank paid it, not the day the app was opened.
                await BillSpending.ReconcileAsync(db, bill, bill.DueDate, cancellationToken);
            }

            series.AutoPaidThrough = today;
        }

        // The next bill copies the most recent one. With none left there is
        // nothing to copy, so the series has ended.
        var latest = bills.MaxBy(b => b.DueDate);
        if (latest is null)
        {
            series.Stopped = true;
            return;
        }

        var taken = bills.Select(b => b.DueDate.Date).ToHashSet();

        foreach (var date in series.Schedule().DatesToCreate(series.LastDueDate, series.AnchorDay, today))
        {
            series.LastDueDate = date;

            // A bill you moved onto this date already stands for it.
            if (!taken.Add(date))
            {
                continue;
            }

            var bill = new Bill
            {
                OwnerId = series.OwnerId,
                Series = series,
                PayeeName = latest.PayeeName,
                PaymentDue = latest.PaymentDue,
                Category = latest.Category,
                IsCardPayment = latest.IsCardPayment,
                ChargedToCard = latest.ChargedToCard,
                DueDate = date,

                // A date that has already come, in a series that pays itself,
                // is one the bank paid on that day.
                Paid = series.PaysItself && date <= today,
            };

            db.Bills.Add(bill);

            // Records the spending of a bill made paid, dated on its due date.
            await BillSpending.ReconcileAsync(db, bill, date, cancellationToken);
        }
    }
```

Create `BillsMinimalApi/Repeating/CatchUpFilter.cs`:

```csharp
using BillsMinimalApi.Auth;
using BillsMinimalApi.Data;

namespace BillsMinimalApi.Repeating;

/// <summary>
/// Runs <see cref="RepeatingBills.CatchUpAsync"/> before every GET on the
/// routes it is added to, so whatever reads bills or spending — the Bills page,
/// the dashboard, Reports — sees repeating bills up to date. There is no
/// background job: using the app is what makes the bills.
/// </summary>
public sealed class CatchUpFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;

        if (HttpMethods.IsGet(http.Request.Method)
            && http.RequestServices.GetRequiredService<ICurrentUser>().Id is { } ownerId)
        {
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

        return await next(context);
    }
}
```

**Wire the filter onto the two groups.**
- `BillsMinimalApi/Endpoints/BillEndPoints.cs`: change the group to:

```csharp
            // Every GET here first brings the user's repeating bills up to date.
            var group = app.MapGroup("/restapi/BillDtos")
                       .WithTags("Bills")
                       .AddEndpointFilter<CatchUpFilter>();
```

- `BillsMinimalApi/Endpoints/ExpenseEndpoints.cs`: add `using BillsMinimalApi.Repeating;` and change
  the group to:

```csharp
        // Every GET here first brings the user's repeating bills up to date, so
        // the spending they record is there before it is listed or summed.
        var group = app.MapGroup(Route)
                       .WithTags("Expenses")
                       .AddEndpointFilter<CatchUpFilter>();
```

- [ ] **Step 4: Run the tests to check they pass**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter "FullyQualifiedName~CatchUpTests|FullyQualifiedName~RepeatRoutesTests"`
Expected: all pass.

Run the whole integration suite: `dotnet test tests/BillsMinimalApi.Tests`
Expected: all pass. Every existing GET now runs the cheap check first, and finds no series.

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi/Repeating/RepeatingBills.cs BillsMinimalApi/Repeating/CatchUpFilter.cs BillsMinimalApi/Endpoints/BillEndPoints.cs BillsMinimalApi/Endpoints/ExpenseEndpoints.cs tests/BillsMinimalApi.Tests/CatchUpTests.cs
git commit -m "Bring repeating bills up to date before every read of bills or spending, paying the ones that pay themselves on their due dates, under a per-user lock" -- BillsMinimalApi/Repeating/RepeatingBills.cs BillsMinimalApi/Repeating/CatchUpFilter.cs BillsMinimalApi/Endpoints/BillEndPoints.cs BillsMinimalApi/Endpoints/ExpenseEndpoints.cs tests/BillsMinimalApi.Tests/CatchUpTests.cs
git status --short
```

---

### Task 6: Blazor — the model, the service, the Repeats chip and the row text

**Files:**
- Modify: `bills-frontend/BillsFrontEndBlazor/Models/Bill.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Services/BillService.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/RepeatPicker.razor`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/RepeatPicker.razor.css`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/QuickAddBill.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor.cs`

**Interfaces:**
- Consumes:
  - from Task 1: `RepeatSchedule`, `BillRepeat`, `RepeatRequest`, `BillMessages`;
  - the API from Tasks 3–5.
- Produces:
  - `Bill.ChargedToCard` and `Bill.Repeat` (`BillRepeat?`);
  - `BillWriteResult.Message` (`string?`);
  - `BillService.SetRepeatAsync(long id, RepeatRequest request, CancellationToken ct = default)`;
  - `BillService.StopRepeatAsync(long id, CancellationToken ct = default)`;
  - the `RepeatPicker` component, with these parameters:
    - `Value` (`RepeatSchedule?`), `Label`, `Id`;
    - `Class` (default `"picker"`), `OffersNone` (default true), `Disabled`;
    - `Changed` (`EventCallback<RepeatSchedule?>`).

This task has no automated UI tests; the Blazor project has none. The logic it calls is already
tested in Contracts. The check here is a build with 0 warnings. Task 8 checks it in a real browser.

- [ ] **Step 1: The model**

`Models/Bill.cs`: add after `IsCardPayment`:

```csharp
        /// <summary>Paid with a credit card; its spending stays pending until
        /// the card is paid.</summary>
        public bool ChargedToCard { get; set; }

        /// <summary>How the bill repeats, or null. Sent on create, which starts a
        /// series; the API ignores it on update.</summary>
        public BillRepeat? Repeat { get; set; }
```

- [ ] **Step 2: The service**

In `Services/BillService.cs`:

1. Add `using System.Text.Json;`.
2. Replace the `BillWriteResult` record with the version below. It keeps the existing comment on
   the 401 arm.

```csharp
    /// <summary>
    /// Outcome of a write. A plain bool cannot distinguish "you lost a race,
    /// reload" (409, which the API returns when the concurrency token is stale)
    /// from "bad input" (400) or "it's gone" (404), and the UI needs to say
    /// something different for each. <see cref="Message"/> is the API's own
    /// sentence when it sent one.
    /// </summary>
    public sealed record BillWriteResult(bool Success, HttpStatusCode? Status, string? Message = null)
    {
        public bool IsConflict => Status == HttpStatusCode.Conflict;

        public bool IsNotFound => Status == HttpStatusCode.NotFound;

        public string ToMessage(string action) => this switch
        {
            // The API's own words where it has them: the repeat rules and the
            // card flags each say what to change.
            { Status: HttpStatusCode.BadRequest, Message: { } message } => message,

            // A date clash is a 409 like a stale version, but reloading won't
            // fix it, so it keeps its own sentence.
            { Status: HttpStatusCode.Conflict, Message: BillMessages.DateTaken } => BillMessages.DateTaken,

            { Status: HttpStatusCode.Conflict } =>
                "This bill was changed by someone else. Reload and try again.",
            { Status: HttpStatusCode.NotFound } =>
                "That bill no longer exists. Reload to see the current list.",
            { Status: HttpStatusCode.BadRequest } =>
                $"Could not {action} the bill: the server rejected the details.",

            // (existing comment on the 401, unchanged)
            { Status: HttpStatusCode.Unauthorized } =>
                "Your session has expired. Reload the page to sign in again.",

            _ => $"Could not {action} the bill. Is the API running?",
        };
    }
```

3. In `SendAsync`, replace the two lines inside the `try` with:

```csharp
                using var response = await send();

                // A refusal carries its sentence as a JSON string; read it so the
                // toast can say what to change.
                var message = response.IsSuccessStatusCode ? null : await ReadMessageAsync(response, ct);

                return new BillWriteResult(response.IsSuccessStatusCode, response.StatusCode, message);
```

4. Add after `SendAsync`:

```csharp
        /// <summary>
        /// The sentence in a refusal whose body is a JSON string — what
        /// <c>Results.BadRequest("…")</c> sends. A validation problem or an empty
        /// body has no sentence to show, and gives null.
        /// </summary>
        private static async Task<string?> ReadMessageAsync(HttpResponseMessage response, CancellationToken ct)
        {
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!body.StartsWith('"'))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<string>(body);
            }
            catch (JsonException)
            {
                return null;
            }
        }
```

5. Add after `DeleteBillAsync`:

```csharp
        /// <summary>Makes a bill repeat, or changes how its series repeats.</summary>
        public Task<BillWriteResult> SetRepeatAsync(long id, RepeatRequest request, CancellationToken ct = default)
            => SendAsync(() => _http.PutAsJsonAsync($"{Route}/{id}/repeat", request, ct), ct);

        /// <summary>Stops a bill's series; its unpaid bills due after today go
        /// with it.</summary>
        public Task<BillWriteResult> StopRepeatAsync(long id, CancellationToken ct = default)
            => SendAsync(() => _http.DeleteAsync($"{Route}/{id}/repeat", ct), ct);
```

- [ ] **Step 3: The picker**

`Shared/RepeatPicker.razor`:

```razor
@using BillsMinimalApi.Contracts

@* How often a bill repeats, as a native <select>: on a phone it opens the
   system picker in one tap, as CategoryPicker does. A chip in the add box
   (class "picker", styled in RepeatPicker.razor.css) and a form field in the
   New bill form and the repeat sheet (class "form-select"). One-way value
   plus a callback: whoever holds the value owns it. *@
<select id="@Id"
        class="@Class"
        aria-label="@Label"
        title="@Label"
        disabled="@Disabled"
        value="@KeyOf(Value)"
        @onchange="OnChangeAsync">
    @if (OffersNone)
    {
        <option value="@NoneKey">Doesn't repeat</option>
    }
    @foreach (var choice in Options)
    {
        <option value="@KeyOf(choice)">@Capitalise(choice.Describe())</option>
    }
</select>

@code {
    private const string NoneKey = "none";

    [Parameter]
    public RepeatSchedule? Value { get; set; }

    /// <summary>"repeats", or "Repeats" in a form.</summary>
    [Parameter, EditorRequired]
    public string Label { get; set; } = string.Empty;

    /// <summary>For a form's &lt;label for&gt;.</summary>
    [Parameter]
    public string? Id { get; set; }

    [Parameter]
    public string Class { get; set; } = "picker";

    /// <summary>Offers "Doesn't repeat". Off on a bill that already repeats,
    /// where stopping is its own button.</summary>
    [Parameter]
    public bool OffersNone { get; set; } = true;

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public EventCallback<RepeatSchedule?> Changed { get; set; }

    /// <summary>The fixed choices, plus the current schedule when it is not one
    /// of them — every 4 weeks, typed in the add box.</summary>
    private IEnumerable<RepeatSchedule> Options =>
        Value is { } current && !RepeatSchedule.Choices.Contains(current)
            ? RepeatSchedule.Choices.Append(current)
            : RepeatSchedule.Choices;

    private static string KeyOf(RepeatSchedule? schedule) =>
        schedule is null ? NoneKey : $"{(int)schedule.Unit}-{schedule.Every}";

    private static string Capitalise(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private Task OnChangeAsync(ChangeEventArgs e)
    {
        var raw = e.Value?.ToString();

        RepeatSchedule? chosen = null;

        if (raw != NoneKey)
        {
            chosen = Options.FirstOrDefault(option => KeyOf(option) == raw);

            if (chosen is null)
            {
                return Task.CompletedTask;
            }
        }

        // Nothing to say when the choice is what it already was.
        return chosen == Value ? Task.CompletedTask : Changed.InvokeAsync(chosen);
    }
}
```

`Shared/RepeatPicker.razor.css`, the same look as `CategoryPicker`'s chip. Scoped CSS cannot be
shared between components, so the rules are repeated:

```css
/* The same chip as CategoryPicker's .picker, repeated because scoped CSS
   cannot be shared between components: reads as text until you reach for
   it, and shows its border on hover and focus. Only "picker" is styled here;
   in a form the component wears Bootstrap's form-select instead. */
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

.picker option {
    background: var(--surface);
    color: var(--text);
}
```

- [ ] **Step 4: The Repeats chip in the add box**

In `Shared/QuickAddBill.razor`:
1. Change the comment above the component, "the three chips are editable", to "the chips are
   editable".
2. Add after the due-date `InlineEdit` inside `<div class="reading">`:

```razor
            <RepeatPicker Value="@_reading.Repeat"
                          Label="repeats"
                          Changed="SetRepeat" />
```

3. Add after `SetDueDate`:

```csharp
    private void SetRepeat(RepeatSchedule? value)
    {
        if (_reading is not null)
        {
            _reading.Repeat = value;
        }
    }
```

4. In `CommitAsync`, add to the `new Bill { … }` initialiser, after `Paid = false,`:

```csharp
                // A schedule starts a series with the bill. Pays itself starts
                // off; the row's ↻ sheet turns it on.
                Repeat = _reading.Repeat is { } schedule
                    ? new BillRepeat { Unit = schedule.Unit, Every = schedule.Every }
                    : null,
```

- [ ] **Step 5: The row text, and the category picker clearing the card flag**

In `Shared/BillGroup.razor`:
1. In the category picker's `Changed` lambda, add after `b.IsCardPayment = choice.IsCardPayment;`:

```csharp
                                            // A card payment can't also be charged to a
                                            // card, and the API refuses the two together.
                                            if (choice.IsCardPayment)
                                            {
                                                b.ChargedToCard = false;
                                            }
```

2. Replace `DueRelativeText` with:

```csharp
    /// <summary>How far off the due date is, in plain words. Only for unpaid
    /// bills — once something is paid, how late it was is history. An unpaid
    /// bill that pays itself, not yet late, says so: it will move to Paid by
    /// itself on its date.</summary>
    private static string? DueRelativeText(Bill bill, DateTime today)
    {
        if (bill.Paid || bill.DueDate is not { } due)
        {
            return null;
        }

        var days = (due.Date - today.Date).Days;

        var when = days switch
        {
            0 => "due today",
            1 => "due tomorrow",
            < 0 and > -2 => "1 day late",
            < 0 => $"{-days} days late",
            <= 7 => $"in {days} days",
            _ => null,
        };

        if (days >= 0 && bill.Repeat is { PaysItself: true })
        {
            return when is null ? "pays itself" : $"{when} · pays itself";
        }

        return when;
    }
```

In `Pages/Bills.razor.cs`, `SaveEditAsync`:
- add `var chargedToCard = bill.ChargedToCard;` beside the other saved fields;
- add `bill.ChargedToCard = chargedToCard;` to the restore block.

- [ ] **Step 6: Build**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: the build succeeds with 0 warnings.

- [ ] **Step 7: Commit**

```bash
git add bills-frontend/BillsFrontEndBlazor/Models/Bill.cs bills-frontend/BillsFrontEndBlazor/Services/BillService.cs bills-frontend/BillsFrontEndBlazor/Shared/RepeatPicker.razor bills-frontend/BillsFrontEndBlazor/Shared/RepeatPicker.razor.css bills-frontend/BillsFrontEndBlazor/Shared/QuickAddBill.razor bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor.cs
git commit -m "Give the add box a Repeats chip, say pays itself on rows that will, and show the API's own message when it refuses a bill" -- bills-frontend/BillsFrontEndBlazor/Models/Bill.cs bills-frontend/BillsFrontEndBlazor/Services/BillService.cs bills-frontend/BillsFrontEndBlazor/Shared/RepeatPicker.razor bills-frontend/BillsFrontEndBlazor/Shared/RepeatPicker.razor.css bills-frontend/BillsFrontEndBlazor/Shared/QuickAddBill.razor bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor.cs
git status --short
```

---

### Task 7: Blazor — the ↻ button, the repeat sheet, and the New bill form

**Files:**
- Create: `bills-frontend/BillsFrontEndBlazor/Models/RepeatChoice.cs`
- Create: `bills-frontend/BillsFrontEndBlazor/Shared/RepeatSheet.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor.css`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor`
- Modify: `bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor.cs`

**Interfaces:**
- Consumes:
  - from Task 1: `RepeatPreview`, `RepeatSchedule`, `RepeatRequest`;
  - from Task 6: `RepeatPicker`, `Bill.Repeat`, `Bill.ChargedToCard`,
    `BillService.SetRepeatAsync`, `BillService.StopRepeatAsync`, `BillWriteResult.ToMessage`.
- Produces:
  - `RepeatChoice(RepeatSchedule? Schedule, bool PaysItself, bool ChargedToCard)`;
  - the `RepeatSheet` component, with these parameters:
    - `Bill`, `Today`, `Busy`;
    - `OnSave` (`EventCallback<RepeatChoice>`), `OnStop`, `OnClose`;
  - the `BillGroup.OnRepeat` parameter (`EventCallback<Bill>`).

- [ ] **Step 1: The choice type**

`Models/RepeatChoice.cs`:

```csharp
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Models
{
    /// <summary>
    /// What the repeat sheet's Save hands the page: the schedule (null: doesn't
    /// repeat), whether it pays itself, and whether it is charged to a card.
    /// </summary>
    public readonly record struct RepeatChoice(RepeatSchedule? Schedule, bool PaysItself, bool ChargedToCard);
}
```

- [ ] **Step 2: The sheet**

`Shared/RepeatSheet.razor`:

```razor
@using BillsFrontEndBlazor.Models
@using BillsMinimalApi.Contracts

@* The ↻ button's sheet: how a bill repeats and how it is paid. The page's own
   modal markup, so it reads like the New bill form, and Bootstrap makes it
   all but full width on a phone. It holds the choices until Save; the page
   does the writes, as it does for every other control on this page. *@
<div class="modal fade show d-block" tabindex="-1" role="dialog"
     style="background-color: var(--scrim);">
    <div class="modal-dialog modal-dialog-centered">
        <div class="modal-content">

            <div class="modal-header">
                <h5 class="modal-title">
                    <Icon Name="repeat" Size="18" Class="me-2" />
                    @Bill.PayeeName
                </h5>
                <button type="button" class="btn-close" aria-label="Close"
                        disabled="@Busy" @onclick="OnClose"></button>
            </div>

            @if (_confirmingStop)
            {
                <div class="modal-body">
                    <p class="mb-0">Stop repeating? Its unpaid bills due after today are removed; paid and late ones stay.</p>
                </div>

                <div class="modal-footer">
                    <button type="button" class="btn btn-secondary" disabled="@Busy"
                            @onclick="() => _confirmingStop = false">
                        Keep
                    </button>
                    <button type="button" class="btn btn-danger" disabled="@Busy" @onclick="OnStop">
                        @if (Busy)
                        {
                            <span class="spinner-border spinner-border-sm me-1" role="status"></span>
                        }
                        Stop
                    </button>
                </div>
            }
            else
            {
                <div class="modal-body">
                    <div class="mb-3">
                        <label class="form-label" for="repeat-schedule">Repeats</label>
                        <RepeatPicker Id="repeat-schedule"
                                      Class="form-select"
                                      Label="Repeats"
                                      Value="@_schedule"
                                      OffersNone="@(Bill.Repeat is null)"
                                      Disabled="@Busy"
                                      Changed="@(value => _schedule = value)" />
                    </div>

                    @if (_schedule is not null)
                    {
                        <div class="form-check mb-2">
                            <input class="form-check-input" type="checkbox" id="repeat-pays-itself"
                                   disabled="@Busy" @bind="_paysItself" />
                            <label class="form-check-label" for="repeat-pays-itself">
                                Pays itself
                                <span class="text-body-secondary small">— marked paid on its due date</span>
                            </label>
                        </div>
                    }

                    @* Hidden on a card payment: paying a card off records no
                       spending, so there is nothing to keep pending. *@
                    @if (!Bill.IsCardPayment)
                    {
                        <div class="form-check mb-2">
                            <input class="form-check-input" type="checkbox" id="repeat-card"
                                   disabled="@Busy" @bind="_chargedToCard" />
                            <label class="form-check-label" for="repeat-card">
                                Charged to a card
                                <span class="text-body-secondary small">— its spending stays pending until you pay the card</span>
                            </label>
                        </div>
                    }

                    @if (PreviewText is { } preview)
                    {
                        <p class="small mt-3 mb-0 @(IsTooOld ? "text-danger" : "text-body-secondary")">@preview</p>
                    }
                </div>

                <div class="modal-footer">
                    @if (Bill.Repeat is not null)
                    {
                        <button type="button" class="btn btn-outline-danger me-auto" disabled="@Busy"
                                @onclick="() => _confirmingStop = true">
                            Stop repeating
                        </button>
                    }
                    <button type="button" class="btn btn-secondary" disabled="@Busy" @onclick="OnClose">
                        Cancel
                    </button>
                    <button type="button" class="btn btn-primary" disabled="@(Busy || IsTooOld)" @onclick="SaveAsync">
                        @if (Busy)
                        {
                            <span class="spinner-border spinner-border-sm me-1" role="status"></span>
                        }
                        Save
                    </button>
                </div>
            }

        </div>
    </div>
</div>

@code {
    [Parameter, EditorRequired]
    public Bill Bill { get; set; } = default!;

    /// <summary>Midnight UTC — the page's own today, the same one it cuts its
    /// sections on.</summary>
    [Parameter, EditorRequired]
    public DateTime Today { get; set; }

    [Parameter]
    public bool Busy { get; set; }

    [Parameter]
    public EventCallback<RepeatChoice> OnSave { get; set; }

    [Parameter]
    public EventCallback OnStop { get; set; }

    [Parameter]
    public EventCallback OnClose { get; set; }

    private RepeatSchedule? _schedule;
    private bool _paysItself;
    private bool _chargedToCard;
    private bool _confirmingStop;

    protected override void OnInitialized()
    {
        _schedule = Bill.Repeat?.Schedule();
        _paysItself = Bill.Repeat?.PaysItself ?? false;
        _chargedToCard = Bill.ChargedToCard;
    }

    /// <summary>The API refuses to start a series more than a year back; say so
    /// before Save, not after.</summary>
    private bool IsTooOld =>
        Bill.Repeat is null
        && _schedule is not null
        && Bill.DueDate is { } due
        && RepeatSchedule.IsTooOld(due, Today);

    private string? PreviewText => (Bill.Repeat, _schedule, Bill.DueDate) switch
    {
        ({ } repeat, _, _) => RepeatPreview.Existing(repeat.NextDueDate),
        (null, { } schedule, { } due) => RepeatPreview.Starting(schedule, due, Today),
        _ => null,
    };

    private Task SaveAsync() =>
        OnSave.InvokeAsync(new RepeatChoice(_schedule, _schedule is not null && _paysItself, _chargedToCard));
}
```

- [ ] **Step 3: The ↻ button**

In `Shared/BillGroup.razor`, replace the `actions` span with:

```razor
                <span class="actions">
                    @* ↻: how the bill repeats and how it is paid. Lit while it
                       repeats, so a series shows in the list without a column of
                       its own. *@
                    <button type="button"
                            class="icon-button @(bill.Repeat is not null ? "is-on" : null)"
                            title="@RepeatLabel(bill)"
                            aria-label="@RepeatLabel(bill)"
                            disabled="@BusyIds.Contains(bill.Id)"
                            @onclick="@(() => OnRepeat.InvokeAsync(bill))">
                        <Icon Name="repeat" Size="16" />
                    </button>

                    <button type="button" class="icon-button danger" title="Delete"
                            aria-label="Delete @bill.PayeeName"
                            @onclick="@(() => OnDelete.InvokeAsync(bill))">
                        <Icon Name="trash" Size="16" />
                    </button>
                </span>
```

Add to `@code`, after `OnDelete`:

```csharp
    /// <summary>Raised by a row's ↻ button. The page opens the repeat sheet.</summary>
    [Parameter]
    public EventCallback<Bill> OnRepeat { get; set; }

    /// <summary>"Repeats every month — Rent", or "Make Rent repeat".</summary>
    private static string RepeatLabel(Bill bill) => bill.Repeat is { } repeat
        ? $"Repeats {repeat.Schedule().Describe()} — {bill.PayeeName}"
        : $"Make {bill.PayeeName} repeat";
```

In `Shared/BillGroup.razor.css`, add after `.icon-button.danger:hover`:

```css
/* Lit while the bill repeats. */
.icon-button.is-on {
    border-color: var(--accent);
    color: var(--accent-text);
}
```

- [ ] **Step 4: Wire the sheet into the page**

In `Pages/Bills.razor`:
1. Add `OnRepeat="@OpenRepeat"` to `<BillGroup …>`, after `OnDelete`.
2. Add the sheet after the delete modal's closing `}`:

```razor
<!-- REPEAT SHEET -->
@if (_repeatTarget is { } repeatBill)
{
    <RepeatSheet Bill="@repeatBill"
                 Today="@_today"
                 Busy="@_isSaving"
                 OnSave="@SaveRepeatAsync"
                 OnStop="@StopRepeatAsync"
                 OnClose="@CloseRepeat" />
}
```

3. In the create modal, add after the "Already paid" `form-check` div:

```razor
                        <div class="mt-3 mb-2">
                            <label class="form-label" for="form-repeat">Repeats</label>
                            <RepeatPicker Id="form-repeat"
                                          Class="form-select"
                                          Label="Repeats"
                                          Value="@_formRepeat"
                                          Changed="@(value => _formRepeat = value)" />
                        </div>

                        @if (_formRepeat is not null)
                        {
                            <div class="form-check mb-2">
                                <input class="form-check-input" type="checkbox" id="form-pays-itself"
                                       @bind="_formPaysItself" />
                                <label class="form-check-label" for="form-pays-itself">
                                    Pays itself
                                    <span class="text-body-secondary small">— marked paid on its due date</span>
                                </label>
                            </div>
                        }

                        <div class="form-check">
                            <input class="form-check-input" type="checkbox" id="form-charged"
                                   @bind="_formBill.ChargedToCard"
                                   disabled="@_formBill.IsCardPayment" />
                            <label class="form-check-label" for="form-charged">
                                Charged to a card
                                <span class="text-body-secondary small">— its spending stays pending until you pay the card</span>
                            </label>
                        </div>
```

In `Pages/Bills.razor.cs`:
1. Add the fields beside `_formBill`:

```csharp
        private RepeatSchedule? _formRepeat;
        private bool _formPaysItself;
        private Bill? _repeatTarget;
```

2. In `ResetCategoryForCardPayment`, add `_formBill.ChargedToCard = false;` inside the `if`. Then
   extend its summary: "…and a card payment can't also be charged to a card."
3. In `OpenCreateModal`, add `_formRepeat = null;` and `_formPaysItself = false;` before
   `_isCreating = true;`.
4. In `SaveFormAsync`, add before `var result = await BillService.CreateBillAsync(_formBill);`:

```csharp
                // A schedule starts a series with the bill, in the same write.
                _formBill.Repeat = _formRepeat is { } schedule
                    ? new BillRepeat { Unit = schedule.Unit, Every = schedule.Every, PaysItself = _formPaysItself }
                    : null;
```

5. Add these methods after `ConfirmDeleteAsync`:

```csharp
        private void OpenRepeat(Bill bill) => _repeatTarget = bill;

        private void CloseRepeat()
        {
            _repeatTarget = null;
            _isSaving = false;
        }

        /// <summary>
        /// Saves the repeat sheet in up to two writes: the card flag through the
        /// bill's own PUT, then the schedule through PUT /{id}/repeat — one is
        /// the bill's and the other its series'. A first write that landed stays
        /// if the second is refused, and the toast says why. Either way the sheet
        /// closes and the list reloads, so nothing on screen is stale.
        /// </summary>
        private async Task SaveRepeatAsync(RepeatChoice choice)
        {
            if (_repeatTarget is not { } bill || _isSaving)
            {
                return;
            }

            _isSaving = true;

            try
            {
                if (choice.ChargedToCard != bill.ChargedToCard)
                {
                    bill.ChargedToCard = choice.ChargedToCard;

                    var flagged = await BillService.UpdateBillAsync(bill);

                    if (!flagged.Success)
                    {
                        Toasts.ShowError(flagged.ToMessage("update"));
                        return;
                    }
                }

                if (choice.Schedule is { } schedule && RepeatChanged(bill.Repeat, schedule, choice.PaysItself))
                {
                    var repeated = await BillService.SetRepeatAsync(bill.Id, new RepeatRequest
                    {
                        Unit = schedule.Unit,
                        Every = schedule.Every,
                        PaysItself = choice.PaysItself,
                        Version = bill.Repeat?.Version,
                    });

                    if (!repeated.Success)
                    {
                        Toasts.ShowError(repeated.ToMessage("save"));
                        return;
                    }

                    Toasts.ShowSuccess($"{bill.PayeeName} repeats {schedule.Describe()}.");
                }
                else
                {
                    Toasts.ShowSuccess("Bill updated");
                }
            }
            finally
            {
                CloseRepeat();
                AfterWrite();
            }
        }

        private static bool RepeatChanged(BillRepeat? current, RepeatSchedule schedule, bool paysItself) =>
            current is null || current.Schedule() != schedule || current.PaysItself != paysItself;

        private async Task StopRepeatAsync()
        {
            if (_repeatTarget is not { } bill || _isSaving)
            {
                return;
            }

            _isSaving = true;

            try
            {
                var result = await BillService.StopRepeatAsync(bill.Id);

                if (result.Success)
                {
                    Toasts.ShowSuccess($"{bill.PayeeName} no longer repeats.");
                }
                else
                {
                    Toasts.ShowError(result.ToMessage("update"));
                }
            }
            finally
            {
                CloseRepeat();
                AfterWrite();
            }
        }
```

`Bills.razor.cs` already imports `BillsMinimalApi.Contracts`; check, and add the using if it is
missing.

- [ ] **Step 5: Build**

Run: `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: the build succeeds with 0 warnings.

- [ ] **Step 6: Commit**

```bash
git add bills-frontend/BillsFrontEndBlazor/Models/RepeatChoice.cs bills-frontend/BillsFrontEndBlazor/Shared/RepeatSheet.razor bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor.css bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor.cs
git commit -m "Add a repeat button to every bill row that opens a sheet for its schedule, autopay and card, and the same fields to the New bill form" -- bills-frontend/BillsFrontEndBlazor/Models/RepeatChoice.cs bills-frontend/BillsFrontEndBlazor/Shared/RepeatSheet.razor bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor bills-frontend/BillsFrontEndBlazor/Shared/BillGroup.razor.css bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor bills-frontend/BillsFrontEndBlazor/Pages/Bills.razor.cs
git status --short
```

---

### Task 8: Live check at 390px, then the docs

The **controller** runs Steps 1–3 with Playwright. Steps 4–6 go to a docs subagent.

- [ ] **Step 1: Run the app**

```bash
docker compose up --build -d
```

Open `http://localhost:8080` at **390×844**. Register a throwaway account,
`repeat-check@example.test`, so the owner's data is never touched.

- [ ] **Step 2: Walk through each piece**

Note each result in the ledger. Check that:
1. **The Repeats chip.** "Rent 1850 1st monthly" in the add box shows a **Repeats: Every month**
   chip. Add it. The row shows a lit ↻.
2. **Starting a series from an old bill.** In the New bill form, make "Netflix", 16.99, due three
   months ago, **Repeats: Every month**, **Pays itself**. After saving:
   - the list shows the missed months as **Paid**, and the upcoming one reads "… · pays itself";
   - the Spending page has their expenses, each on its own date.
3. **The sheet on a plain bill.** On a plain bill dated two months ago, tap ↻. The preview reads
   "Adds 3 bills: …" (or the right count). Save with Every month. The missed bills show as **Late**.
   Then **change the series**: tap ↻ on one of its bills. The list has no "Doesn't repeat", and the
   preview reads "Next new bill: …". Choose Every 2 months and save. The toast reads "… repeats
   every 2 months.", and the ↻ title now says "Repeats every 2 months — …".
4. **Charged to a card.** Tick Charged to a card on a paid bill in the sheet. On Spending, its
   expense shows **Pending**. Tap Pending, then "Paid?"; the expense turns Paid.
5. **Stop repeating.** Stop on the Rent series. The upcoming Rent is gone, and the ↻ is unlit.
6. **Layout.** At 390px, the row's second line fits the date, the pill, ↻ and the bin without
   wrapping. If it doesn't, record it and stop; ask the owner before any change to the layout.
7. **No errors.** The API log has no exceptions:
   `docker compose logs api | grep -i "exception\|fail"` prints nothing new.

- [ ] **Step 3: The screenshot**

Open the sheet on a made-up bill, such as "Maple Grove Hydro", 84.20, every month, Pays itself.
Save the screenshot at 390×844 to `docs/screenshots/repeat-sheet-phone.png`. Nothing personal may
appear in it. Then run `docker compose down`.

- [ ] **Step 4: Docs (subagent)**

1. **`README.md`, `### Bills`.** After the paragraph about the add box ("…The modal survives only for
   a bill you are entering from scratch."), add:

   ```markdown
   **Repeating bills.** End the line with how often it comes back — `Rent 1850 1st monthly`,
   `Gym 25 fri every 2 weeks`, `Insurance 640 15 mar yearly` — or tap a row's ↻ button. A
   repeating bill makes its next one the next time the app is used, copying the latest bill's
   payee, amount and category, so a rent increase is one edit. A bill that **pays itself** is
   marked paid on its due date, with its spending dated that day; one you pay yourself shows up
   unpaid as before. **Charged to a card** keeps a bill's spending pending until you pay the card.
   Stopping a series removes the bills it made ahead of time and keeps the rest.

   <img src="docs/screenshots/repeat-sheet-phone.png" width="300" alt="The repeat sheet on a phone: Repeats every month, Pays itself ticked, and the date of the next bill">
   ```

2. **`BillsMinimalApi/README.md`**, in five places:
   - **The endpoint table.** Add two rows after the `DELETE /restapi/BillDtos/{id}` row:
     - `` | `PUT` | `/restapi/BillDtos/{id}/repeat` | 200 | 400, 404, **409** | ``
     - `` | `DELETE` | `/restapi/BillDtos/{id}/repeat` | 204 | 404 | ``
   - **The 404 sentence.** In the sentence under the table, change "the three `{id}` routes answer
     **404** for a bill belonging to somebody else" to "every `{id}` route answers **404** for a
     bill belonging to somebody else".
   - **The spending table.** Under "How a bill becomes spending", add this row:
     - `` | Charged to a card (`chargedToCard`) | The expense is Pending (`paid: false`) until it is marked paid with `POST /restapi/expenses/paid`; turning the flag off makes it Paid, turning it on makes it Pending again, and other edits leave it alone | ``
   - **A new section.** Add `#### Repeating bills` before `#### Migrations`. It covers, in plain
     sentences:
     - the `repeat` object on a bill: `unit` (0 weeks, 1 months), `every`, `paysItself`,
       `nextDueDate`, `version`;
     - `POST` with `repeat`;
     - `PUT /{id}/repeat`, with `RepeatRequest`, and its version check;
     - `DELETE /{id}/repeat`;
     - catch-up, which runs before every GET under `/restapi/BillDtos` and `/restapi/expenses`, in
       one transaction under `pg_advisory_xact_lock`;
     - the autopay rules (`autoPaidThrough`, spending dated on the due date);
     - moving the latest bill;
     - the one-year limit;
     - the five messages from `BillMessages`, verbatim;
     - that "today" is the UTC date, until the Hosting project sets a time zone.
   - **Test counts.** Update them (Step 5).
3. **`bills-frontend/BillsFrontEndBlazor/README.md`, `### 📄 Bills (/bills)`.** Add a short
   paragraph covering:
   - the Repeats chip in the add box;
   - the ↻ button, which is lit while a bill repeats;
   - the sheet: Repeats, Pays itself, Charged to a card, the preview line, and Stop repeating with
     its confirmation;
   - " · pays itself" on rows;
   - the three new fields in the New bill form;
   - the toasts that show the API's own sentence for a refusal.

- [ ] **Step 5: Test counts (subagent)**

Run `dotnet test tests/BillsMinimalApi.UnitTests` and `dotnet test tests/BillsMinimalApi.Tests`.
Then update every count:
- `README.md`: "… tests in two projects", "**… integration tests**", "**… unit tests**";
- `BillsMinimalApi/README.md`: "… tests across two projects", the unit and integration rows of the
  table, and "… tests in `../tests/BillsMinimalApi.Tests/`".

Then run `grep -n "728\|432\|296" README.md BillsMinimalApi/README.md`. No stale count may remain.
Port numbers such as 5432 are not counts.

- [ ] **Step 6: The spec addendum and the plan's results (subagent)**

1. Append `## Decisions made while building (2026-12-10)` to
   `docs/superpowers/specs/2026-12-10-repeating-bills-design.md`. List:
   - **SetNull, not Restrict.** The foreign key from bills to series is `SetNull`, because a user's
     deletion cascades to both tables in one statement;
   - **Catch-up's log line.** It names no series id; it logs a fixed message with the exception;
   - **The wording on rows.** The " · pays itself" suffix joins the row's existing text, which gives
     "due today · pays itself" and "in 3 days · pays itself", and "pays itself" alone more than a
     week out;
   - **The type's name.** The spec's `BillRepeatDto` is `BillRepeat` in Contracts, shared with the
     web app;
   - **The messages.** The refusals live in `BillMessages` in Contracts, so the web app can tell a
     date clash from a stale version;
   - anything the controller recorded in the ledger during the build.
2. Append `## Live check results` to this plan. It gives the Step 2 results, one line each, and the
   screenshot path.

Commit the docs, with the screenshot, in one commit:

```bash
git add README.md BillsMinimalApi/README.md bills-frontend/BillsFrontEndBlazor/README.md docs/screenshots/repeat-sheet-phone.png docs/superpowers/specs/2026-12-10-repeating-bills-design.md docs/superpowers/plans/2026-12-10-repeating-bills.md
git commit -m "Document repeating bills, their routes and rules, record the decisions made while building them, and add a phone screenshot of the repeat sheet" -- README.md BillsMinimalApi/README.md bills-frontend/BillsFrontEndBlazor/README.md docs/screenshots/repeat-sheet-phone.png docs/superpowers/specs/2026-12-10-repeating-bills-design.md docs/superpowers/plans/2026-12-10-repeating-bills.md
git status --short
```

---

## Notes on the spec

These are where the plan settles something the spec left open, or corrects it. Each one goes into
the spec's addendum in Task 8.
- **Foreign key `SetNull`, not `Restrict`** (Task 3). Deleting a user cascades to both bills and
  series in one statement, and `ON DELETE RESTRICT` is checked at once, so it could refuse that.
  The app never deletes a series itself, so `SetNull` changes nothing in normal use.
- **The catch-up log carries no series id** (Task 5). The failure is caught around the whole
  catch-up, and the message is fixed. No payee or amount is logged, which is the spec's actual rule.
- **The " · pays itself" wording** (Task 6). It joins the row's existing relative text, so it reads
  "due today · pays itself", not "today · pays itself".
- **The preview for a series that already exists** (Task 7) shows the server's `nextDueDate`, which
  is the schedule as saved. A change made in the sheet shows after Save.
- **`BillRepeat`, not `BillRepeatDto`** (Task 1). The type lives in Contracts, so the web app
  reads and sends the same class. The API's DTOs are the only ones named `…Dto`.

## Live check results

Run at 390×844 against `docker compose up --build -d`, with the web app at http://localhost:5254 (the
stack serves that port, not 8080), on a throwaway account. All seven checks passed.

1. **The Repeats chip.** "Rent 1850 1st monthly" added Rent, $1,850.00, due 1 Jan 2027, Every month; the row's ↻ is lit.
2. **Starting a series from an old bill.** Netflix 16.99 due 10 Sep 2026, every month, Pays itself: September is Late, October, November and December are Paid, and 10 Jan 2027 reads "pays itself"; Spending has the October, November and December expenses, "from bill", each in its own month.
3. **The sheet on a plain bill.** Phone 65 due 10 Oct 2026: the preview read "Adds 3 bills: 10 Nov 2026, 10 Dec 2026, 10 Jan 2027" and the toast "Phone repeats every month."; changing it to every 2 months gave the toast "Phone repeats every 2 months." and the preview "Next new bill: 10 Feb 2027".
4. **Charged to a card.** Ticked on the paid Netflix bill, October's expense turned Pending ($16.99, 1 on credit); "Paid?" cleared it.
5. **Stop repeating.** The confirmation text matched verbatim; the upcoming Rent was gone, and Phone kept its October and November (Late) and 10 Dec (today) bills, all with ↻ unlit.
6. **Layout.** The row's second line (date, pill, ↻ and bin) fits at 390px without wrapping.
7. **No errors.** `docker compose logs api` had no line matching `exception` or `fail`.

Screenshot: `docs/screenshots/repeat-sheet-phone.png` (the repeat sheet for "Maple Grove Hydro", 84.20,
every month, Pays itself; it saved as "Maple Grove Hydro repeats every month."). The stack was then
taken down with `docker compose down`.

During the check the owner asked for the add box's Repeats chip to match the other chips; that is
commit e14cbd7.
