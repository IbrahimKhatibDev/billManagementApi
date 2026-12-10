# Repeating bills — design

**Date:** 2026-12-10
**Branch:** `repeating-bills` (from `main` after receipt scanning merged, e459f93)
**Build targets:** `BillsMinimalApi`, `BillsMinimalApi.Contracts`, `bills-frontend/BillsFrontEndBlazor`

## Goal

Set up rent, the phone, internet, subscriptions and insurance once, and have each one come back on its
schedule. A bill that the bank pays on its own is marked paid and recorded as spending on its due date
with no tap. A bill you pay yourself shows up unpaid, and you tick it off as now.

## Where this sits

This is Project 3 of 5. Ledger and receipt scanning are merged; bank CSV import and Hosting come
next. Repeating bills build on the bill and spending rules as merged:
- a bill has an expense exactly when it is paid and is not a credit card payment (`BillSpending`);
- an expense a bill made can only have its date changed on the Spending page;
- pending expenses ("on credit") are cleared with `POST /restapi/expenses/paid`.

A repeating bill is an ordinary bill. Every place that already shows or counts bills keeps working
unchanged: the Bills page, the dashboard, Reports and the CSV export.

## Decisions taken before design

| Question | Answer | Consequence |
|---|---|---|
| What happens each period? | Each bill chooses | A series either **pays itself** (autopay) or is **I pay it** (the next bill appears unpaid). |
| Which schedules? | Monthly, every 2 or 3 months, yearly, weekly, every 2 weeks | Every N weeks or every N months; a year is 12 months. |
| What amount does the next bill have? | The last bill's amount; you correct it | The next bill copies the series' most recent bill, so corrections carry forward. |
| Bills paid with a credit card | Per bill: "Charged to a card" | That bill's expense is Pending until marked paid, like a card purchase. |
| How do the bills get made? | Catch up on use | Before any read of bills or spending, the API brings the user's series up to date. No background job. |
| Where to build | `main` after merging PR #1 | Merged with a merge commit; the branch starts at e459f93. |

## How a repeating bill works

### A series and its bills

A **series** (`BillSeries`) holds the schedule and how it is paid. Its bills are ordinary `Bill` rows
pointing at it through `SeriesId`. A bill belongs to at most one series.

When the series makes its next bill, the bill copies five fields from the series' **most recent
bill**, the one with the latest due date: `PayeeName`, `PaymentDue`, `Category`, `IsCardPayment` and
`ChargedToCard`. A rent increase or a different hydro amount is therefore just an edit to the
latest bill.

### Dates

- **Weeks:** the next date is the previous one plus 7 × N days.
- **Months:** the next date is N months on, on the series' **anchor day**, clamped to the length of
  the month. A bill anchored on the 31st falls on 31 Jan, 28 Feb (29 in a leap year), then 31 Mar.
  A yearly bill anchored on 29 Feb falls on 28 Feb in other years.
- **Anchor day:** the day of the month of the bill the series started from, or of the date you last
  moved the latest bill to (see "Changing a series").
- All dates are UTC midnight, like every other date in the API. "Today" is the UTC date; the Hosting
  project sets the time zone.

### Catch-up

Before answering any GET on the bills or expenses routes, the API brings the signed-in user's series
up to date. For each series that is not stopped:

1. **Autopay** (series that pay themselves only). Each unpaid bill in the series with
   `AutoPaidThrough < DueDate ≤ today` is marked paid. Its expense is dated on its **due date**. Then
   `AutoPaidThrough` becomes today.
2. **Create.** While the series' `LastDueDate` is on or before today, the next date is worked out and
   a bill is created on it, copying the most recent bill. `LastDueDate` moves to that date each time.
   The loop ends after making the first bill due after today, so the next upcoming bill always
   exists. A bill created for a date that has already come, in a series that pays itself, is created
   paid, with its expense dated on its due date. If the series already has a bill on a date, because
   you moved one there, no bill is created for that date, and `LastDueDate` still moves past it.
3. If the series has no bills left to copy from, it is stopped and nothing is created.

Every bill whose date has come is created, so an *I pay it* bill you have missed shows as late, beside
the next one. Nothing is hidden.

Only the next upcoming bill exists ahead of time. Views that look forward, such as the cash-flow
timeline, show each series once.

### Pays itself

- Each bill is paid by autopay **at most once**: on the first catch-up on or after its due date.
  `AutoPaidThrough` records the last day autopay has handled. If you un-pay an autopaid bill to
  correct it, it stays unpaid.
- Turning Pays itself on, when the series is made or later, sets `AutoPaidThrough` to yesterday. It
  covers bills due from that day on. Bills that are already late stay for you to tick off.
- Moving an unpaid bill's date to a day autopay has already handled leaves it for you to tick off.

### Charged to a card

`ChargedToCard` is a new flag on any bill. A paid bill with it set has an expense that is **Pending**,
like a card purchase, until you mark the expense paid on the Spending page.

It is a separate flag from `IsCardPayment` ("Credit card payment"). That flag marks a bill that *pays
off* a card, and such a bill records no spending at all. A bill cannot have both flags.

### Changing a series

- Editing a bill changes that bill. Because the next bill copies the most recent one, a fix to the
  most recent bill carries forward.
- **Moving the latest bill moves the series.** The latest bill is the one whose due date equals the
  series' `LastDueDate`. When its date changes, `LastDueDate` and `AnchorDay` follow it: move the
  upcoming rent to the 5th, and the rent after it is due on the 5th too. A one-off move carries
  forward as well, so you move the following bill back yourself. Moving any other bill moves only
  that bill.
- A new schedule or a change to Pays itself applies from the next bill created. A bill that already
  exists keeps its date.
- When the unit changes from weeks to months, `AnchorDay` becomes the day of `LastDueDate`. Any
  other schedule change leaves `AnchorDay` alone.

### Stopping and deleting

- **Stop repeating** stops the series. Its paid bills and late bills stay. Its unpaid bills due
  after today are removed, since the series was cancelled.
- A bill from a stopped series can be made to repeat again. That starts a new series from it.
- **Deleting a bill** deletes only that bill, and catch-up never brings it back, because
  `LastDueDate` has already passed it. Deleting the upcoming bill skips it: the following one
  appears once the deleted one's date has passed.
- Deleting the last bill a series has left stops the series.

### A year at most

A series never reaches back more than a year. Without this limit, a typo such as 2016 could create
hundreds of bills. The limit applies in two places:
- A series can't start from a bill due more than a year before today.
- The latest bill of a series can't be moved to more than a year before today.

Either one is a 400. Because of this limit, and because dates only move forward, catch-up always
finishes and creates at most about 54 bills for one series.

## Screens

Everything below uses the existing look: the page's modal markup, the native `<select>` style of
`CategoryPicker`, existing colour tokens and Phosphor icons. Designed at 390px first.

### Bills page: the add box

`QuickAddBill` understands a schedule at the end of the line, after the date or in place of it:

| Words (any case) | Schedule |
|---|---|
| `weekly`, `every week` | 1 week |
| `biweekly`, `fortnightly`, `every other week`, `every 2 weeks` | 2 weeks |
| `every N weeks` (N from 1 to 4) | N weeks |
| `monthly`, `every month` | 1 month |
| `every other month`, `every 2 months` | 2 months |
| `quarterly`, `every 3 months` | 3 months |
| `every N months` (N from 1 to 12) | N months |
| `yearly`, `annually`, `every year`, `every 12 months` | 12 months |

Examples: "Rent 1850 1st monthly", "Gym 25 fri every 2 weeks", "Insurance 640 15 mar yearly",
"Netflix 16.99 monthly" (no date; the date chip is left for you to fill in).

A number of weeks or months out of range (for example `every 5 weeks`) is not taken as a schedule.

The date grammar also gains **day ordinals**. On their own, they read as the next date with that day,
today included:
- `1st`, `2nd`, `3rd`, `4th` … `31st`, optionally after `the` ("on the 1st", "due the 15th");
- a day the current month lacks, such as the 31st in November, means the next month that has it.

Month-name dates accept the same suffix: "dec 1st", "1st dec".

"Reads as" gets a fourth chip, **Repeats**:
- a `RepeatPicker`, the same native select as the category chip;
- set from the parser, or "Doesn't repeat";
- you can change or clear it like the other chips.

Adding the bill posts it with its schedule. Pays itself is off; you switch it on from ↻.

### Bills page: rows

- Each row gets a **↻ button** (Phosphor `repeat`) in its actions cell, before the bin. On the phone
  it is on the second line beside the bin.
- On a repeating bill it is lit with the accent colour. Its label and title read "Repeats every
  month — Rent". On any other bill they read "Make Rent repeat".
- An unpaid bill in a series that pays itself, not yet overdue, adds " · pays itself" to its
  relative date: "in 3 days · pays itself", "today · pays itself". (Superseded: "pays itself" now
  shows only on a bill still ahead, so a bill due today reads just "due today". See "Decisions made
  while building", "The wording on rows".)
- Repeating bills sit in the usual sections (Late, Later and Paid) and filters, with nothing else
  different.
- Choosing "Credit card payment" in a row's category picker also clears Charged to a card, in the
  same write, so the edit never runs into the rule that a bill can't have both.

### The repeat sheet (new, `RepeatSheet`)

The ↻ button opens it. It uses the page's existing modal, which is full width on a phone, and its
title is the payee. It contains:

- **Repeats**, a `RepeatPicker`:
  - on a bill that doesn't repeat: "Doesn't repeat" (selected), then Every week, Every 2 weeks, Every
    month, Every 2 months, Every 3 months, Every 6 months, Every year;
  - on a repeating bill: the same list without "Doesn't repeat", since stopping is its own button;
  - a series on a schedule outside the list (for example every 4 weeks, typed in the add box) shows
    its own schedule as an extra choice.
- **Pays itself**, shown once Repeats is not "Doesn't repeat". Its hint: "— marked paid on its due
  date".
- **Charged to a card**, hidden on a Credit card payment bill. Its hint: "— its spending stays
  pending until you pay the card".
- **A preview line:**
  - Starting a series from a bill due after today. Nothing is created yet, so the line gives the
    bill that follows it: "Next bill: 1 Feb 2027" (`After(due date, its day)`).
  - Starting a series from a bill due today or earlier. The line lists what catch-up will create at
    once, worked out with `DatesToCreate`, the same Contracts function the server uses:
    - one bill: "Adds 1 bill: 1 Jan 2027";
    - up to 4 bills: "Adds 3 bills: 23 Oct 2026, 23 Nov 2026, 23 Dec 2026";
    - more than 4 bills: "Adds 12 bills, 23 Jan 2026 to 23 Dec 2026".
  - A bill due more than a year back. The line shows the error message instead, and Save is
    disabled.
  - A series that already exists: "Next new bill: 1 Feb 2027", from the server.
- **Save** and **Cancel**, plus **Stop repeating** (outlined, in the danger colour) on a repeating
  bill.

**Stop repeating** first asks, inside the sheet: "Stop repeating? Its unpaid bills due after today
are removed; paid and late ones stay." Its buttons are **Stop** and **Keep**.

**Save** makes up to two writes:
1. `PUT /{id}`, only if Charged to a card changed;
2. then `PUT /{id}/repeat`, only if the schedule or Pays itself changed.

The page then reloads and shows a toast, for example "Rent repeats every month." If a write is
refused, the toast shows the server's message. A first write that succeeded stays.

### Bills page: the New bill form

The form gets the same three fields under the existing checkboxes:
- **Repeats**;
- **Pays itself**, shown when the bill repeats;
- **Charged to a card**, disabled while Credit card payment is ticked.

It saves with one `POST /`.

### Spending page

There are no changes. A card-charged bill's expense shows **Pending** and counts in "Pending · all
months". The existing Pending → "Paid?" pill clears it through `/paid`; it already works on expenses
a bill made.

### Dashboard and Reports

There are no changes. They read through the bills and expenses routes, so catch-up runs before they
answer.

## API

### Data (migration `AddRepeatingBills`)

**`BillSeries`** (new), `IAuditedRecord`: owner stamped from the token, a query filter on the owner,
and audit times. Its columns:

| Column | Type | Meaning |
|---|---|---|
| `Id` | `long` | |
| `OwnerId` | `string` | As on bills. |
| `Unit` | `RepeatUnit` | `Week` or `Month`. |
| `Every` | `int` | 1–4 for weeks, 1–12 for months. |
| `AnchorDay` | `int` | 1–31. Used for months. |
| `LastDueDate` | `DateTime` | The furthest due date the series has reached. |
| `PaysItself` | `bool` | |
| `AutoPaidThrough` | `DateTime` | The last day autopay has handled. Used only while `PaysItself`. |
| `Stopped` | `bool` | |
| `Version` | `int` | Concurrency token, bumped by user changes to the series. Catch-up does not bump it. |
| `CreateTime`, `UpdateTime` | | As on bills. |

There is an index on (`OwnerId`, `Stopped`). Series are never deleted, only stopped.

**`Bill`** gains:
- `SeriesId` (`long?`), a foreign key to `BillSeries` with `Restrict`;
- `ChargedToCard` (`bool`, default false).

A **unique index** on (`SeriesId`, `DueDate`) means a series never has two bills on one date. Rows
with a null `SeriesId` are not affected.

### Contracts (pure, shared by the API and Blazor, unit tested)

`RepeatSchedule.cs`:

- `enum RepeatUnit { Week, Month }`. It crosses the wire as a number, like `SpendingCategory`.
- `sealed record RepeatSchedule(RepeatUnit Unit, int Every)`, with these members:
  - `MaxWeeks = 4`, `MaxMonths = 12`;
  - `IsValid`;
  - `After(DateTime due, int anchorDay)`, the next date;
  - `DatesToCreate(DateTime lastDueDate, int anchorDay, DateTime today)`: each date after the one
    before it, while the one before is on or before today. It is empty when `lastDueDate` is after
    today;
  - `Describe()`: "every week", "every 2 weeks", "every month", "every 3 months", "every year" (for
    12 months). The UI capitalises it where a sentence begins;
  - `Choices`: 1 week, 2 weeks, 1 month, 2 months, 3 months, 6 months, 12 months, in that order;
  - `OldestStart(DateTime today)`, which is `today` minus one year.

`ParsedBill` gains `Repeat` (`RepeatSchedule?`).

### Parser (`BillsMinimalApi/Parsing/BillTextParser.cs`)

- A schedule phrase at the end of the text after the amount is recognised, using the table under
  "the add box", and removed. What is left goes through the existing date grammar.
- `Confidence` is still about payee, amount and date only.
- Day ordinals and the `the` word are added, as described under "the add box".

### Catch-up (`BillsMinimalApi/Repeating/RepeatingBills.cs`)

- `RepeatingBills.CatchUpAsync(AppDbContext db, DateTime today, CancellationToken)` follows the
  rules in "Catch-up" above.
- **The filter.** `CatchUpFilter`, an endpoint filter, runs it before every GET in the bills group
  (`/restapi/BillDtos`) and the expenses group (`/restapi/expenses`).
- **Today.** Catch-up and the new repeat rules read today from `TimeProvider`, which is registered
  with `TryAddSingleton(TimeProvider.System)` independently of receipt setup. Integration tests use
  a fake clock through it.
- **Skipping work.** A single query first checks for a series that isn't stopped and has either
  `LastDueDate ≤ today` or (`PaysItself` and `AutoPaidThrough < today`). If there is none, catch-up
  returns at once.
- **Locking.** The work runs in one transaction that first takes
  `pg_advisory_xact_lock(hashtext(ownerId))`. The dashboard sends several reads at once; the first
  does the work and the rest find nothing left to do. The unique index is the backstop.
- **When it fails.** Catch-up rolls back, clears the change tracker and logs the error with the
  series id, never a payee or amount. The read still answers, and the next read tries again.
- **After success.** The change tracker is cleared, so the endpoint reads fresh rows.

### Spending (`BillSpending`)

- `NewExpense` sets `Paid = !bill.ChargedToCard`.
- `Mirror` copies the merchant, total and category, and **no longer sets `Paid`**.
- `ReconcileAsync`, on an update where `ChargedToCard` changed, sets the expense to Pending when the
  flag is turned on and to Paid when it is turned off.
- Autopay and paid backfill go through the same rules, with the expense date set to the bill's due
  date.

### Routes (under `/restapi/BillDtos`)

**`BillDto`** gains:
- `ChargedToCard` (`bool`, editable);
- `Repeat` (`BillRepeatDto?`), null unless the bill is in a series that is not stopped. On `PUT /{id}`
  it is read-only and ignored. On `POST /` it is honoured.

**`BillRepeatDto`:**
- `Unit` and `Every`;
- `PaysItself`;
- `NextDueDate`, read-only: `After(LastDueDate, AnchorDay)`;
- `Version`, the series' version.

**`POST /`.** When `Repeat` is set:
- the schedule must be valid, and the bill's date must not be before `OldestStart(today)`;
- the series is created in the same SaveChanges as the bill, with `AnchorDay` = the due date's day,
  `LastDueDate` = the due date, and `AutoPaidThrough` = yesterday;
- `ChargedToCard` together with `IsCardPayment` is a 400.

**`PUT /{id}/repeat`** (new). The body is `RepeatRequest { Unit, Every, PaysItself, Version? }`.
- An unknown bill is a 404, and an invalid schedule is a 400.
- **The bill is in a series that isn't stopped.** `Version` must match the series version, or the
  answer is a 409. Then the schedule and Pays itself are applied by the rules in "Changing a series"
  and "Pays itself", and the series version is bumped.
- **The bill is in no series, or its series is stopped.** The one-year rule applies, and a series is
  started from the bill as in `POST /`. The bill's `SeriesId` is set and its `Version` bumped.
- The answer is 200 with the bill's `BillDto`.

**`DELETE /{id}/repeat`** (new).
- An unknown bill is a 404.
- If the bill's series is not stopped, it is stopped. Its unpaid bills due after today are removed,
  and its version is bumped.
- The answer is 204, also when there was nothing to stop.

**`PUT /{id}`** (changed):
- `ChargedToCard` is editable. `ChargedToCard` together with `IsCardPayment` is a 400.
- When the bill is the latest of a series that isn't stopped, and its date changes:
  - the new date must not be before `OldestStart(today)` (400);
  - `LastDueDate` and `AnchorDay` follow the new date.
- A date that clashes with another bill of the same series is a 409.

**`DELETE /{id}`** (changed): when it deletes the last bill left in a series, the series is stopped in
the same SaveChanges.

**`POST /parse`**: the reading now includes `repeat`.

## Errors

| Case | Answer |
|---|---|
| Schedule outside 1–4 weeks or 1–12 months | 400 "Choose how often it repeats: every 1 to 4 weeks, or every 1 to 12 months." |
| Starting a series from, or moving the latest bill to, a date more than a year back | 400 "A repeating bill can't go back more than a year." |
| Credit card payment and Charged to a card together | 400 "A credit card payment can't also be charged to a card." |
| Two bills of one series on one date | 409 "This series already has a bill on that date." |
| The series changed since the sheet was opened | 409 "The data has changed since your last read." (the existing message) |
| Catch-up fails | Logged, without payees or amounts; the read still answers |
| Autopay paid a bill you have open | Your next edit of it gets the existing 409 |

The Blazor side shows each message in the existing toast. In the sheet, the one-year message appears
before saving, worked out with `RepeatSchedule.OldestStart`.

## Testing

No test calls the model.

**Unit tests (`tests/BillsMinimalApi.UnitTests`):**
- `RepeatSchedule`:
  - weeks; every N months;
  - anchor 31 through February (both leap and common years) and back to 31;
  - 29 Feb yearly;
  - `DatesToCreate` with nothing to do, with one bill ahead, and with several missed;
  - `Describe` for every choice;
  - `IsValid` at the edges (0, 4 and 5 weeks; 0, 12 and 13 months);
  - `OldestStart`.
- `BillTextParser`:
  - every schedule phrase in the table;
  - out-of-range N;
  - a schedule with no date;
  - day ordinals, including "the", today counting, and a day the month lacks;
  - "dec 1st";
  - lines without a schedule read as before.
- `BillSpending`:
  - a new expense is Pending when the bill is charged to a card;
  - `Mirror` leaves `Paid` alone;
  - turning the flag on or off sets Pending or Paid.

**Integration tests (`tests/BillsMinimalApi.Tests`, Testcontainers, with a fake clock).** Each case
below is a test:
- catch-up creates the missed bills and the next one;
- catch-up skips a date that already has a bill moved onto it, and still moves on;
- autopay pays on the due date with the expense dated then, and an un-paid bill stays unpaid;
- backfill with Pays itself creates paid bills;
- turning Pays itself on later leaves late bills alone;
- a deleted bill doesn't come back;
- Stop removes the upcoming unpaid bills and keeps paid and late ones;
- deleting a series' last bill stops it;
- moving the latest bill moves the series, and moving an older bill doesn't;
- the date clash is a 409;
- the one-year rule, on start and on move;
- a version mismatch on `PUT /{id}/repeat` is a 409;
- parallel GETs create each bill once;
- one user's series never touches another user's bills;
- a card-charged bill's expense stays Pending until `/paid`;
- both card flags together is a 400;
- `POST /parse` returns `repeat`;
- the existing bill and expense tests still pass.

**Blazor:**
- the build has 0 warnings;
- a Playwright pass at 390px covers:
  - the Repeats chip in the add box;
  - the ↻ sheet, both starting a series and changing one;
  - Stop repeating;
  - "pays itself" on a row;
  - the Pending pill on Spending for a card-charged bill;
- a screenshot of the sheet for the README, made up and with nothing personal in it.

## Docs

- **Root `README.md`, Bills section:** repeating bills, Pays itself, Charged to a card and the add
  box words.
- **`BillsMinimalApi/README.md`:** the new routes and fields, catch-up and the test counts.
- **Blazor README:** the ↻ button, the sheet and the Repeats chip.

## Not in this project

- Creating more than the next bill ahead of time, or a forecast of later ones.
- End dates or "stop after N times".
- Schedules like "last business day" or "first Monday".
- Reminders or notifications.
- Matching autopaid bills against bank transactions: that may come with bank CSV import.
- The time zone used for "today": the Hosting project.

## Decisions made while building (2026-12-10)

Building the plan settled some things the spec left open and corrected others. These override the
sections above where they differ.

- **`SetNull`, not `Restrict`.** The foreign key from bills to series is `SetNull`. Deleting a user
  cascades to both tables in one statement, and `ON DELETE RESTRICT` is checked at once, so it could
  refuse that. The app never deletes a series itself, so `SetNull` changes nothing in normal use.
- **The catch-up log carries no series id.** The failure is caught around the whole catch-up, and the
  message is fixed: it logs that text with the exception. No payee or amount is logged, which is the
  spec's actual rule.
- **The wording on rows** (changed by the owner in the final review). The " · pays itself" suffix
  joins the row's existing relative text, so it reads "in 3 days · pays itself", and "pays itself"
  alone more than a week out, but only on a bill still ahead (`days > 0`). A bill that pays itself
  is paid the moment it is read on or after its date, so an unpaid one due today is one you un-paid,
  and it will not pay itself again: it reads just "due today".
- **The preview says when added bills arrive paid** (owner's decision, final review).
  `RepeatPreview.Starting` takes a required `paysItself`. When it is true and some added dates are on
  or before today, a second sentence follows: "The one already due is marked paid." or "The N already
  due are marked paid." — after the long form too. The sheet passes its Pays itself state, so ticking
  it changes the line at once. No such sentence for "Next bill: …", the refusals, or when Pays itself
  is off.
- **The preview for a series that already exists** shows the server's `nextDueDate`, which is the
  schedule as saved. A change made in the sheet shows after Save.
- **The type's name.** The spec's `BillRepeatDto` is `BillRepeat` in Contracts, so the web app reads
  and sends the same class. The API's DTOs are the only ones named `…Dto`.
- **The messages.** The refusals live in `BillMessages` in Contracts, so the web app can tell a date
  clash from a stale version: both are a 409, but reloading fixes only the second.
- **Invalid schedules are refused in code, not only by validation** (owner's decision). A schedule
  with `every` of 0 or less would never move the date forward, so `RepeatSchedule.DatesToCreate`
  would loop forever. It now throws `InvalidOperationException` for an invalid schedule, and the
  preview (`RepeatPreview.Starting`) answers `BillMessages.InvalidSchedule` first. The routes still
  check `IsValid()` and answer 400.
- **The parallel catch-up test can see a missing lock** (owner's decision). The catch-up filter hides
  failures from the response, so the test could not tell. It now captures the API's logs
  (`tests/BillsMinimalApi.Tests/CapturedLogs.cs` wraps the host's `ILoggerFactory`, because Serilog
  ignores `AddProvider`) and asserts that no catch-up failure was logged. The same change added tests
  for a 409 on a stale save after autopay, for a failing catch-up that still answers the read, and
  for catch-up running again in the un-paid test, and the request's cancellation token now reaches
  `ExecuteAsync`. Without the lock the test fails on a cold run; it can pass on a warm one, so it is
  a strong signal rather than a proof.
- **A gap in the plan, fixed in Task 6.** The web app's `BillService.MarkManyPaidAsync` copied bills
  field by field without `ChargedToCard`, so marking several bills paid at once would have cleared
  the flag and recorded the spending as Paid. It now carries the flag.
- **The Repeats chip** (owner's decision during the live check). In the add box it wears the same
  outlined pill as the payee, amount and date chips. It still drops to its own line at 390px, because
  a native select is as wide as its longest option.
- **A schedule whose next date cannot exist is refused** (decided in the final review). A series
  reaching past 31 December 9999 made `ToRepeat` throw after the row was saved, which broke every
  later read of the bills. POST with `repeat`, `PUT /{id}/repeat` and a PUT that moves a series'
  latest bill now answer 400 `TooFarAhead` before saving, using `RepeatSchedule.CanFollow`, and
  `ToRepeat` never throws: it reports 31 December 9999 for a row written some other way. Catch-up
  itself still fails on such a series, caught and logged, only when the clock reaches December 9999;
  the integration test that needs a far-future bill uses November 9999. An upper bound on other
  dates belongs with the amount caps in the Hosting project.
- **The card flag is rolled back when its save fails** (final review). `SaveRepeatAsync` restores
  `ChargedToCard` on the list's bill when the PUT is refused, as the inline edits do.
- **Left for later (final review).**
  1. A PUT that moves a series' latest bill can overwrite a catch-up's `LastDueDate` committed in the
     same moment, as Stop can, because catch-up does not bump the series' version; taking the
     advisory lock in the series-touching writes would close both.
  2. Bills of a stopped series keep their `SeriesId`, so moving one onto another's date answers 409
     `DateTaken` though the app shows it as not repeating.
  3. The latest-bill check compares `DateTime`s exactly, so a client that sends a due date with a time
     of day makes a bill never recognised as latest (the web app always sends midnight).
  4. Catch-up loads a series' whole history each time it has work.
