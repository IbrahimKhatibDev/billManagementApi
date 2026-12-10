# Bank CSV import — design

**Date:** 2026-12-10
**Branch:** `bank-csv-import` (from `main` after repeating bills merged, 55197c4)
**Build targets:** `BillsMinimalApi`, `BillsMinimalApi.Contracts`, `bills-frontend/BillsFrontEndBlazor`

## Goal

Bring a month of spending in from the bank instead of typing it. You download a CSV export from a
chequing account or a credit card, pick it on the Spending page, check a preview, and tap Import.
Purchases you hadn't recorded are added. A charge you already recorded (a scanned receipt, a paid
bill, one you typed in) is joined to the bank row rather than added twice. A row that pays one of
your unpaid bills marks that bill paid. Pay, transfers and card payments are left out.

## Where this sits

This is Project 4 of 5. The spending ledger, receipt scanning and repeating bills are merged; Hosting
comes next. The ledger spec left room for this project:
- one `Expense` table, so the import has one table to match against;
- every expense is **paid** or **pending** (on a card not yet paid off); debit rows import as paid
  and credit card rows as pending;
- `POST /restapi/expenses/paid` marks many expenses paid in one call, for clearing a card;
- refunds (negative totals) were left for this project to decide.

Bills keep their rules as merged: a bill has an expense exactly when it is paid and is not a credit
card payment, and a bill **charged to a card** keeps its expense pending (`BillSpending`).

## Decisions taken before design

| Question | Answer | Consequence |
|---|---|---|
| Which banks? | RBC, TD, Scotiabank, BMO or CIBC | No single layout to build for; the import recognises the columns of any bank's CSV. |
| Which accounts? | Chequing and credit cards | Chequing rows arrive paid, card rows pending. Chequing needs rules for leaving out pay, transfers and card payments. |
| How much checking before saving? | A preview, then one Import | Reading stores nothing. The preview sorts rows into New, Already recorded and Left out; you untick or fix rows, then save them all at once. |
| Categories for new rows | Learn from my history | A store imported or recorded before gets the category (and name) it has now; anything else is Other. Nothing is sent to a model. |
| Refunds | Recorded as refunds | A negative total is a refund and lowers its category's spending. |
| Which account is a file from? | Picked from my accounts | You name each account once and say whether it is chequing or a card. It remembers the file's layout and which rows it imported. |
| A row matches something recorded | Joined; a card makes it pending | Your entry keeps its name, category, items and photos. From a card file a paid entry turns pending. |
| A row pays an unpaid bill | Offered in the preview | Importing marks the bill paid through the bill's own rules, so its spending is recorded once. |
| How files are read | Recognise the columns, confirm once per account | Values and header names decide; the first import for an account (or a changed header) shows the reading to confirm. |
| Where to build | `main` after merging PR #2 | The branch starts at 55197c4. |

## How an import works

### Accounts

A **bank account** (`BankAccount`) is a name you choose, such as "TD Visa", and a kind:
**Chequing** or **Credit card**. It also holds the **layout** it learned from your files (below).
The name is 1–60 characters after trimming and unique among your accounts, ignoring case. Changing
an account's kind affects later imports only. Deleting an account deletes its imported-row records;
the expenses they created, and the bills they paid, stay.

### Imported rows

Every row you decide on is stored as a **bank row** (`BankRow`): its account, date, amount,
description, fingerprint, what happened to it, and the expense or bill it became. What happened is
one of **Added**, **Joined**, **Paid bill** or **Skipped**. Storing skipped rows means a row you
decided isn't spending does not come back as new in the next file that covers the same dates.
Deleting an imported expense leaves its bank row, so that row stays imported and does not come back
either.

**Fingerprint.** SHA-256, as lowercase hex, of
`{date:yyyy-MM-dd}|{amount:0.00, invariant}|{description}|{occurrence}`, where the description is
upper-cased with runs of whitespace collapsed to one space, and `occurrence` is 1 for the first row
in the file with that date, amount and description, 2 for the second, and so on. Two identical
$4.35 coffees on one day stay two purchases, and an overlapping file still recognises both. The
fingerprint is unique per account.

### Amounts

Inside the import, an amount is signed the way an expense total is: **money out is positive, money
in is negative.** A purchase of $84.12 is `84.12`; a refund or deposit of $42.99 is `-42.99`.

### Reading a file

**What is accepted.** One file of at most 1 MB (1,048,576 bytes) holding at most 5,000 table rows.
- Text is UTF-8, with or without a byte-order mark. If the bytes are not valid UTF-8, they are read
  as Windows-1252, which is how French accents often arrive.
- The separator is a comma, semicolon or tab: whichever gives the table lines the same number of
  fields. Fields may be quoted (RFC 4180, with `""` for a quote inside a field).
- Lines a bank puts above the table (BMO does) are skipped: the table starts at the first line from
  which every following line has the same number of fields. Blank lines are ignored.

**Header.** If the first table line has no value that reads as a date and none that reads as an
amount, it is a header. Otherwise the file has no header (as TD and CIBC exports don't), and the
columns are recognised from their values alone.

**Date formats.** `2026-12-03`, `2026/12/03`, `12/03/2026`, `3/12/2026`, `12-03-2026`, `20261203`,
`Dec 3, 2026`, `03 Dec 2026`, `3-Dec-2026`, and the same with two-digit years (20xx). Month names in
English or French, full or three letters.

**Recognising the columns.** Values decide first; header names break ties.
- **Date:** a column where at least 90% of the table rows hold a date. If two columns qualify
  (transaction and posted dates), the one whose header contains "Transaction" (or "Opération") wins;
  otherwise the first.
- **Amount:** either one money column holding signed amounts, or a **pair** of money columns where
  each row fills at most one side. A pair is named like Debit/Credit, Withdrawal/Deposit,
  Withdrawals/Deposits, or Retrait/Dépôt; with no names, two money columns that are never both
  filled, and each filled on some row, are a pair, the left one money out. Money values may carry `$`, thousands separators,
  parentheses for negatives, or a trailing minus.
- **Ignored**, before the amount is decided:
  - a column empty on every row (RBC's USD$ on a Canadian-dollar account);
  - a column whose header names another currency (USD);
  - a running balance (named Balance, Solde or Running Balance, or a money column where each value
    equals the previous one plus that row's amount);
  - a column holding the same value on every row (RBC's Account Type and Account Number);
  - a column of values made only of digits, `*`, `X` and dashes (account, card and cheque numbers);
  - a column whose header contains Account, Type, Card or Cheque (or Compte, Carte, Chèque).
- **Description:** every remaining text column, joined with one space, in order. RBC's
  "Description 1" and "Description 2" become one line.

**Date order.** Applies to numeric dates in which day and month could swap:
- if any date in the date column has a first part above 12, the order is day/month/year;
- if any has a second part above 12, it is month/day/year;
- otherwise the account's saved order is used, and on an account's first import the default is
  month/day/year, shown in the confirm step to change.
Year-first dates are always year/month/day.

**Money out or money in.** With a pair, the column says. With one signed column, the sign used by
more rows is money out, since most rows are purchases; on a tie, negative is money out. This covers
cards that show purchases as positive and chequing exports that show them as negative.

**Layout.** The result is stored on the account as its layout: separator, lines to skip, whether
there is a header, the date column, the description columns, the amount column or the pair, the
date order, which sign is money out, and a **signature**: the header line as read (trimmed, case
kept), or `no header, N columns`. A later file whose signature matches uses the saved layout
without asking. A file whose signature differs is read afresh and shown for confirming.

**Rows that can't be read.** A row whose date or amount does not read, or whose amount is zero, is
listed in the preview by its line number under *Couldn't read* and is not imported. It does not stop
the rest.

### Sorting the rows

Each row is checked in this order; the first rule that fits decides its group.

1. **Already imported.** Its fingerprint is already stored for this account. It is counted, not
   listed, and never saved again.
2. **Money in.**
   - On a **credit card**: if the description contains a payment word (PAYMENT, PAIEMENT,
     THANK YOU, MERCI) it is *Left out · card payment*. Otherwise it is a **refund**, and carries on
     to rule 4 (a refund can match a refund you recorded) and then rule 6.
   - On **chequing**: *Left out · money in* (pay, transfers in, e-transfers received). Ticked, it is
     imported as a refund.
3. **Pays an unpaid bill** (money out only). An unpaid bill with the same amount, whose due date is
   within 7 days of the row's date either way (inclusive), that no earlier row in this file has
   claimed. If several fit: the nearest due date, then a word shared between the payee and the
   description, then the lowest bill id. It is *Already recorded · pays {Payee} (due {MMM d})*.
   A credit card payment bill is matched the same way: this is how the Visa payment in a chequing
   file finds your Visa bill.
4. **Matches something recorded.** An expense with the same total, dated from 4 days before the row
   to 1 day after (inclusive), that no bank row points at (none added it or joined it) and no earlier
   row in this file has claimed. If several fit: one whose store name shares a word with the description, then the
   nearest date, then the lowest id. It is *Already recorded · joined to {Merchant}*.
5. **Left out by its words** (chequing money out only):
   - TRANSFER, TFR or VIREMENT: *Left out · transfer*;
   - a card brand (VISA, MASTERCARD, AMEX, AMERICAN EXPRESS) together with PAYMENT, PMT or PAIEMENT:
     *Left out · card payment*;
   - ATM, WITHDRAWAL or RETRAIT: *Left out · cash withdrawal* (cash is spent untracked, or recorded
     from receipts, so counting the withdrawal would count it twice).
   Bill payments such as "BILL PAYMENT ROGERS" stay spending.
6. **New.**

Words match whole words, ignoring case and accents. "Shares a word" means a word of at least three
letters, digits removed, appears in both.

**Store name for a new row.** The description with every word that is only digits, or `#` followed
by digits, removed, a trailing Canadian province or territory code removed (AB, BC, MB, NB, NL, NS,
NT, NU, ON, PE, QC, SK, YT), spaces collapsed, and each word capitalised with the rest lower case.
Cut at 255 characters. "LOBLAWS 1029 TORONTO ON" becomes "Loblaws Toronto".

**Learning from history.** A row's **key** is its description upper-cased, digits removed, and cut
to its first two words: "TIM HORTONS #1234 TORONTO ON" has the key "TIM HORTONS".
- If a bank row with the same key was **Added** before (any account) and its expense still exists,
  the new row takes the store name and category that expense has **now**, from the most recently
  imported such row. Your corrections carry forward.
- Otherwise, if an expense's store name has the same key (computed the same way), the row takes the
  category of the most recent such expense, and keeps its cleaned store name.
- Otherwise the category is **Other**.

**Paid or pending.** A new row from chequing is paid; from a credit card, pending. This includes
refunds.

### What the preview shows on each row

| Group | Reason shown | Effect of Import |
|---|---|---|
| New | `refund` when the amount is negative | Adds an expense. |
| Already recorded | `joined to {Merchant}` | Joins; nothing changes on your entry. |
| Already recorded | `joined to {Merchant} · becomes pending` (card file, paid expense not made by a bill) | Joins; the expense turns pending. |
| Already recorded | `joined to {Payee} · bill becomes charged to a card` (card file, paid expense made by a bill not already charged to a card) | Joins; the bill is set to Charged to a card, which turns its expense pending. |
| Already recorded | `pays {Payee} (due {MMM d})`, with ` · charged to a card` from a card file unless the bill is a credit card payment | Marks the bill paid (and charged to a card, when shown). |
| Left out | `card payment`, `money in`, `transfer` or `cash withdrawal` | Stores the row as skipped. |

**Ticks.** Every listed row has a tick. New and Already recorded rows start ticked; Left out rows
start unticked.
- Unticking a **New** row skips it (stored as Skipped).
- Unticking an **Already recorded** row means "not the same charge": the row moves to New, ticked,
  with its suggested store name and category.
- Ticking a **Left out** row moves it to New, ticked (money in becomes a refund).
- In New rows, the store name and category can be changed where they sit.

## Screens

Built inside the existing look, from existing pieces: the card groups of the Bills page,
`InlineEdit`, `CategoryPicker`, the toasts and the modal. Designed at 390px, checked at 320px, and
widened for desktop.

### Spending page

- An **Import** button beside **Scan receipt**, in the same style.
- A refund shows its total as **−$42.99** with a small *refund* tag.
- The expense edit form accepts a negative total; its label reads "Total (negative for a refund)".
  The add form is unchanged apart from accepting the same.

### The import sheet (new, `ImportSheet`)

Full-screen on a phone, a centred dialog on desktop, like the scan sheet.

1. **From and File.**
   - **From:** a select of your accounts, ending with **+ New account…**, which shows a name field
     and a Chequing / Credit card choice in place, with **Add**.
   - A **⋯** button beside the select opens **Rename** and **Delete** for the chosen account. Delete
     asks: "Delete {Name}? The expenses it imported stay." with **Keep** and **Delete**.
   - **File:** a file picker for `.csv`. Choosing a file reads it at once.
2. **Is this right?** Shown when the reading says the layout needs confirming. The first five rows
   as read (date, description, amount). Below them, each column of the file with its first value and
   a role select (Date, Description, Amount, Money out, Money in, Ignore); then the date order
   (month/day/year, day/month/year, year/month/day) and, for a single amount column, "Money out shows
   as" (negative / positive). Changing any of them reads the
   file again with that layout. **Looks right** goes on to the preview; the layout is saved with the
   import.
3. **Preview.**
   - A heading: `{Account} · {first date} – {last date} · {n} rows`, then
     `{n} already imported · {n} couldn't be read` when either is not zero.
   - Three groups, **New**, **Already recorded** and **Left out**, each with its count and the total
     of its ticked rows. New starts open; the other two start closed. *Couldn't read* lists line
     numbers when there are any.
   - Each row: tick, date, store name (description for Left out rows), category (New rows), amount,
     reason.
   - A footer that stays in view: **Cancel** and **Import {n}**, where n counts ticked New and
     Already recorded rows. Disabled at 0.

**After Import:** the sheet closes, a toast says "Imported {added} · joined {joined} · {n} bill(s)
paid" (parts that are 0 are left out), and the Spending page reloads. A refusal shows the API's own
sentence inside the sheet, which stays open with everything as you set it.

## API

### Data (migration `AddBankImport`)

**`BankAccounts`:** `Id` (bigint identity), `OwnerId`, `Name` (varchar 60), `Kind` (int:
0 Chequing, 1 CreditCard), `Layout` (jsonb, null until the first import), `Version`, `CreateTime`,
`UpdateTime`. Names are unique per owner, ignoring case. Query filter
`OwnerId == currentUser.Id`, stamped like bills.

**`BankRows`:** `Id`, `OwnerId`, `AccountId` (FK to `BankAccounts`, cascade), `Date`, `Amount`
(numeric 12,2), `Description` (varchar 500, cut), `Key` (varchar 60), `Fingerprint` (char 64),
`Outcome` (int: 0 Added, 1 Joined, 2 PaidBill, 3 Skipped), `ExpenseId` (FK, set null), `BillId`
(FK, set null), `CreateTime`. Unique index on (`AccountId`, `Fingerprint`). Indexes on (`OwnerId`,
`Key`) and on `ExpenseId`. Query filter as above.

**`Expenses`:** no new column. The DTO's "must be positive" range becomes "not zero": the message is
"The total can't be zero." Negative totals are refunds.

### Contracts (pure, shared by the API and Blazor, unit tested)

- `AccountKind` (Chequing, CreditCard); `BankRowOutcome`; `ImportGroup` (New, Recorded, LeftOut);
  `ImportDecision` (Add, Join, PayBill, Skip); `DateOrder` (MonthDayYear, DayMonthYear,
  YearMonthDay).
- `ImportLayout`: the layout above.
- `CsvTable`: reads bytes into lines of fields (encoding, separator, quoting, lines to skip).
- `LayoutGuess`: recognises the layout from a table, or applies a given one.
- `BankRowReader`: turns a table and a layout into rows (date, amount, description, occurrence,
  line) and the lines it could not read.
- `ImportSorting`: the pure part of the sorting rules (money in, the word rules, store-name cleaning,
  the key, the fingerprint, the match windows and tie-breaks), given the candidate bills, expenses and
  history the API loaded.
- `ImportMessages`: the refusals, verbatim (see Errors).
- DTOs: `BankAccountDto`, `ImportReading`, `ImportRowDto`, `ImportRequest`, `ImportRowDecision`,
  `ImportOutcome`.

### Routes

**Accounts, under `/restapi/bank-accounts`:**
- `GET /` — your accounts, by name: id, name, kind, whether it has a layout, version.
- `POST /` `{ name, kind }` — 201 with the account; 400 for a bad name or kind; 409 `NameTaken`.
- `PUT /{id}` `{ name, kind, version }` — 200; 400; 404; 409 `NameTaken`, or 409
  `BillMessages.Changed` for a stale version.
- `DELETE /{id}` — 204; 404.

**Imports, under `/restapi/imports`:**
- `POST /read` — multipart: `file`, `accountId`, and optionally `layout` (JSON). Runs catch-up first
  (as reads of bills and spending do), so autopaid bills are in place to match. Stores nothing.
  Answers 200 with `ImportReading`: the layout used, `needsConfirming`, the first five rows as read,
  every new row (line, date, amount, description, occurrence, group, reason, suggested decision,
  store name, category, paid, and the matched expense or bill with its version), the count already
  imported, and the line numbers it could not read. 400 `TooLarge` or `NoTable`; 404 for an account
  that isn't yours.
- `POST /` — JSON `ImportRequest`: `accountId`, `layout`, and for each row its date, amount,
  description, occurrence, decision, store name, category, and the expense or bill id and version for
  Join and PayBill. At most 5,000 rows. One transaction under the per-user advisory lock that
  catch-up takes (`pg_advisory_xact_lock(hashtext(ownerId))`), inside EF's retrying strategy with
  the change tracker cleared on each attempt.
  - The layout is saved to the account.
  - Each row's fingerprint is computed on the server; a row whose fingerprint is already stored is
    counted as already imported and otherwise ignored.
  - **Add:** creates the expense (store name, date, total = amount, category, paid on chequing,
    pending on a card).
  - **Join:** the expense must be yours, at the version sent, and not joined to a bank row. From a
    card: a paid expense not made by a bill turns pending (version bumped); a paid expense made by a
    bill sets that bill's Charged to a card, through the bill's spending rules.
  - **PayBill:** the bill must be yours, at the version sent, and unpaid. It is marked paid through
    the same rules as `PUT /restapi/BillDtos/{id}`, so its expense is recorded as today. From a card,
    it is also set to Charged to a card, unless it is a credit card payment bill.
  - **Skip:** nothing beyond the bank row.
  - Every row then gets its `BankRow`, with its key and outcome.
  - Any version mismatch, a joined expense already joined, or a bill already paid: 409 `Changed`,
    nothing saved. A unique-index clash on the fingerprint (two imports of one file at once): the
    same 409.
  - Answers 200 with `ImportOutcome { added, joined, billsPaid, skipped, alreadyImported }`.
  - 400 for a row with a bad date, a zero amount, a store name outside 1–255 characters, an unknown
    category, or a Join/PayBill without its id and version; 404 for an account that isn't yours.

**Expenses:** `POST` and `PUT /restapi/expenses/{id}` accept negative totals.

**Logging:** counts (rows read, each group, each outcome) and durations. Never a description, store
name, amount or file name.

## Errors

`ImportMessages`, shown word for word:

| Constant | Text | When |
|---|---|---|
| `TooLarge` | That file is too large. Export a shorter date range. | Over 1 MB or over 5,000 rows (400). |
| `NoTable` | Couldn't find dates and amounts in this file. Is it your bank's CSV export? | Empty, not text, or no date and amount columns (400). |
| `Changed` | Something changed while you were checking. Read the file again. | Import found a stale or claimed match (409). |
| `NameTaken` | You already have an account with that name. | Creating or renaming an account (409). |

## Testing

**Unit (Contracts):**
- `CsvTable`: comma, semicolon and tab; quoted fields with separators, quotes and line breaks
  inside; a BOM; Windows-1252 accents; info lines above the table; blank lines.
- `LayoutGuess` and `BankRowReader`: with and without a header; every date format; date order from
  a day above 12, from a month above 12, and undecidable (saved order, then month/day/year); money
  with `$`, thousands separators, parentheses and trailing minus; one signed column either way round
  and the tie; Debit/Credit pairs, named and unnamed; balance columns by name and by running sum;
  masked card numbers; two date columns; descriptions joined; unreadable rows by line number; a
  matching signature reuses the layout and a different one does not.
- Made-up sample files shaped like RBC, TD, Scotiabank, BMO and CIBC exports, and one with French
  headers, each read end to end. Their shapes come from what these exports are generally known to
  look like; the live check confirms them against real files.
- `ImportSorting`: each rule in order; the bill window at 7 and 8 days; the expense window at −4,
  −5, +1 and +2 days; every tie-break; a bill or expense claimed once per file; money in on each kind
  of account; every word rule, including "BILL PAYMENT" staying spending; store-name cleaning; the
  key; the fingerprint and occurrences.

**Integration (`tests/BillsMinimalApi.Tests`, Postgres):**
- Accounts: create, rename, kind change, delete keeps expenses and paid bills; name taken; another
  user's account is 404 everywhere.
- Read stores nothing, runs catch-up, and sorts a file into the right groups against real bills,
  expenses and history.
- Import adds, joins, pays bills and skips; a card join turns a paid expense pending; a card join to
  a bill's expense sets the bill to Charged to a card and its expense pending; paying a credit card
  payment bill records no spending; refunds are stored negative and lower the spending totals.
- An overlapping second file adds nothing twice and lists the overlap as already imported; skipped
  rows don't come back as new.
- Learning: a row imported, then renamed and recategorised, gives its name and category to the next
  file's matching row.
- Two imports of one file at once: one succeeds, the other answers 409 and saves nothing.
- A stale expense or bill version, or a bill paid meanwhile: 409, nothing saved.
- Another user's expenses and bills are never matched, and ids of theirs sent in a request answer
  409 or 404 without effect.
- Logs from a read and an import contain no descriptions, store names or amounts.

**Live check (390×844, then 320 and desktop):** with made-up files of each shape, on a throwaway
account: create accounts, confirm a layout, see each group, untick and tick, rename and recategorise
a row, import, re-import an overlapping file, a refund on Spending, a bill paid by a row. A phone
screenshot of the preview for the README. Then the owner imports one real export from each account
on their own machine; real files are never committed, pasted into chat, or screenshotted.

## Docs

- Root `README.md`: importing in the Spending section, with the phone screenshot; the test counts.
- `BillsMinimalApi/README.md`: the account and import routes, the reading and sorting rules, the
  messages, refunds on the expense routes, the test counts.
- Frontend README: the Import button and sheet, refunds on Spending.

## Not in this project

- PDF, OFX and QFX files.
- Live connections to banks.
- Scheduled or automatic imports.
- Undoing a whole import.
- Editing the Left out word lists, or other rules.
- Splitting one row across categories.
- Pairing a transfer out of one account with the transfer into another.
- Foreign currency: amounts are taken as CAD, and a separate USD column (RBC's USD$) is ignored.
- Refund totals on Overview or Reports (spending is not shown there yet).

## Addendum: as built

Where the build and the spec differ, the build wins. Each difference:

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
- **Rule 4 is wider.** An expense is not a match when a bank row paid the bill that made it, as well as when a bank row added or joined it. Without this, the spending a paid bill made was offered to the next same-amount row as "joined to {Payee}". The owner chose this after the final review. The row still points at the bill only.
- **A bill paid by an import takes the bank row's date.** Its spending is dated the day of the row that paid it, not the day of the import. The owner chose this after the final review, so a file imported after month end puts the spending in the right month.
- **What Read again keeps.** After a refusal, Read again keeps the store names and categories you set on rows that come back. Ticks and moves between groups are read afresh. The spec's "everything as you set it" says more than the build does.
- **Lines with another number of fields.** The table's width is the field count of the longest run of consecutive lines with the same count, of at least two fields. The table starts at the first line of that width; lines above it are ignored. A later line with another count, such as a footer or a line cut short, is set aside and listed under "Couldn't read" by its line number, and the rest of the file is still read. The owner chose this during the build, because reading only the last run of equal-width lines dropped rows.
