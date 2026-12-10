# Receipt scanning — design

**Date:** 2026-12-09
**Branch:** `receipt-scanning`
**Build targets:** `BillsMinimalApi`, `BillsMinimalApi.Contracts`, `bills-frontend/BillsFrontEndBlazor`

## Goal

Photograph a receipt on the phone and get an expense out of it. A model reads the store, date, total,
category and line items; you check the reading in the add-expense form; saving stores the expense
with its photos, so the receipt can be looked at again later.

## Where this sits

Project 2 of 5 (see the spending ledger spec, `2026-12-08-spending-ledger-design.md`). It builds on
the ledger as merged: `Expense` with optional items, the fixed list of 13 categories, the Spending
page and its add/edit form. It changes none of the ledger's rules: a receipt becomes an ordinary
purchase.

## Decisions taken before design

| Question | Answer | Consequence |
|---|---|---|
| What happens to the photo after reading? | Kept with the expense | A `ReceiptPhotos` table; photos viewable from the expense; deleted with it. |
| Long receipts | Up to 4 photos per receipt, read together as one | The read route and the photo route both take 1–4 images; the model sees them in order. |
| Where photos come from | Camera or photo library | A file input without `capture`, so the phone offers Take Photo / Photo Library; screenshots of e-receipts work the same way. No PDFs. |
| Which model reads | Claude Sonnet 5.5 (`claude-sonnet-5-5`), set in configuration | About 2–3¢ per receipt. Changing model is a config change. |
| Shape of the flow | Read first, then save everything together | Reading stores nothing. Cancelling leaves nothing behind. No draft or "needs review" state in the ledger. |
| Paid or pending? | Paid, as the ledger spec decided for receipts | The form opens with Paid ticked; the user can untick it. |

## Screens

### Spending page

The full-width **Add expense** button becomes two buttons side by side: **Scan receipt** (camera icon)
and **Add expense**. Both at least 44px tall, in the existing outline style.

### Scan sheet (new)

**Scan receipt** is a styled `InputFile` (`accept="image/*"`, `multiple`), so tapping it opens the
phone's own chooser. Once at least one photo is chosen, a sheet opens — full-screen on a phone, the
usual Bootstrap modal when there is room — showing:

- the photos as thumbnails, in order, each with an **×** to drop it;
- **Add another photo** while there are fewer than 4;
- **Read receipt** (primary) and **Cancel**.

Photos are shrunk in the browser before they leave the phone, using Blazor's built-in
`IBrowserFile.RequestImageFileAsync`: a JPEG of about 1,600px on the long side for reading and
storing, and a small one (about 240px) for the thumbnails. This is the framework's own script, not
JavaScript of ours. The browser's conversion also turns an iPhone's HEIC photo into a JPEG.

**Read receipt** disables the sheet and shows "Reading your receipt…" until the reading returns
(typically 5–15 seconds).

### Review: the add-expense form, filled in

The existing `ExpenseForm` opens as for **Add expense**, with additions above the fields:

- the photo thumbnails;
- "**Read from your receipt — check it before saving.**";
- the model's note when it gave one (e.g. "Two item prices were unreadable.");
- when the reading found possible duplicates, a warning naming the first: "You may already have
  this: Corner Grocery, Dec 3, $47.49." It does not block saving.

Store, date, total, category and items are filled from the reading; Paid is ticked. A value the
model could not read is left empty (date: today, as for a new expense; category: Other).

When the reading failed (`readable: false`), the same form opens empty, with the photos and the
reason ("Couldn't read this receipt." / "Receipt reading isn't set up on this server."), so the user
can type it in and still keep the receipt.

**Save** creates the expense, then uploads its photos (see API). The photos stay in the page's memory
until the upload succeeds. If the upload fails, the expense is kept and a toast says "Saved, but the
photos couldn't be stored" with **Try again**, which retries the upload only.

### Expenses that have photos

- The row shows a small receipt icon (`<Icon>`), in the meta line.
- The edit form shows the thumbnails above the fields. Tapping one opens the full-size photo in a new
  tab. Each has a delete button (asks first).
- The page offers no way to add photos to an existing expense in this project. It calls the photo
  upload route only straight after saving a scanned expense, and for **Try again**.

All new controls follow the ledger's rules: phone-first CSS at 390px widened with `min-width`
container queries, tokens only, outline accents, every tap target at least 44px.

## API

| Route | Does |
|---|---|
| `POST /restapi/receipts/read` | Multipart, field `photos`, 1–4 images. Calls the model. Stores nothing. 200 with a `ReceiptReading`. |
| `POST /restapi/expenses/{id}/photos` | Multipart, field `photos`, 1–4 images. Stores them on the expense, after any it already has. 201 with the expense's photo ids. |
| `GET /restapi/receipt-photos/{id}` | The image bytes, its content type, `Cache-Control: private, max-age=86400`. |
| `DELETE /restapi/receipt-photos/{id}` | 204. |

`ExpenseDto` gains `photoIds` (`long[]`, read-only: ignored on POST and PUT), filled on every read
including the month list and search.

### Checks on uploaded images (both upload routes)

- 1–4 files in a request; for `/photos`, no more than 4 on the expense in total.
- Each `image/jpeg`, `image/png` or `image/webp`, at most 5 MB.
- Otherwise 400 with a sentence saying which rule failed.
- `/photos` on an expense a bill recorded: 409 ("Photos go on purchases, not on expenses a bill
  recorded."). Another user's expense or photo: 404, as everywhere.

### `ReceiptReading` (in `BillsMinimalApi.Contracts`)

| Field | Type | Notes |
|---|---|---|
| `readable` | bool | False when the model could not be used or read nothing useful. |
| `merchant` | string? | Trimmed, at most 255 characters. |
| `date` | DateTime? | UTC midnight. |
| `total` | decimal? | Rounded to cents; null unless at least 0.01. |
| `category` | `SpendingCategory` | Other when unread or not one of the 13. |
| `items` | list of `{ name, amount }` | At most 200, as an expense allows. Unnamed lines dropped. Amounts rounded to cents; discounts negative. |
| `note` | string? | The model's short note, or the reason reading failed. |
| `possibleDuplicates` | list of `{ id, merchant, date, total }` | Up to 3 of the user's expenses with the same total dated within 3 days either side; newest first. Empty unless both date and total were read. |

### Reading with the model

- `IReceiptReader.ReadAsync(images, ct)` returns the model's raw reading or a failure with a reason.
  The route turns it into a `ReceiptReading` and adds the duplicates. The production implementation
  is `ClaudeReceiptReader`, using Anthropic's official C# SDK (NuGet `Anthropic`, API project only).
- One Messages request: the images in order as base64 image blocks, then the instructions. These
  cover:
  - the amount actually charged, tax included, is the total;
  - dates as `YYYY-MM-DD`;
  - each line item as printed, with discounts as negative amounts;
  - one category, chosen from the 13 by member name, each with a short description;
  - never guess: leave a value empty and say why in `note`.
- The response is constrained by structured outputs (`output_config.format` with a JSON schema whose
  category is an enum of the 13 member names), so it always parses.
- The request settings are:
  - effort `low`;
  - `max_tokens` 16000;
  - a 60-second timeout;
  - server-side refusal fallbacks (`fallbacks: "default"`, beta `server-side-fallback-2026-07-01`).
- A refusal after fallback, a timeout, an API error, or a missing key all become
  `readable: false` with a note. None of them is an HTTP error from our route.
- Logged: model, input and output token counts, duration, readable or not. Never the receipt's
  contents.

### Storage

`ReceiptPhoto`:
- `Id` (long);
- `ExpenseId` (FK to `Expenses`, cascade delete);
- `OwnerId` (stamped and filtered exactly as `Expense.OwnerId`);
- `Position` (1–4; unique with `ExpenseId`);
- `ContentType` (max 32);
- `Bytes` (`bytea`);
- `CreateTime`.

It is a separate entity, not owned by `Expense`, so reading expenses never loads image bytes.
Migration `AddReceiptPhotos` adds the table and touches no existing rows. The demo seeder adds no
photos.

### Rate limit

A new policy for `/restapi/receipts/read` only: 30 requests an hour, partitioned by the signed-in
user. It is configured as `RateLimiting:ReceiptReads` beside the existing policies; going over it
returns 429.

### Configuration

- `ANTHROPIC_API_KEY` (environment only; never in a committed file). Absent: reading returns
  `readable: false`, "Receipt reading isn't set up on this server."
- `Receipts:Model` in `appsettings.json`, default `claude-sonnet-5-5`.
- `docker-compose.yml` passes `ANTHROPIC_API_KEY: ${ANTHROPIC_API_KEY:-}` to the `api` service.

### Showing photos in the browser

The browser never holds the API token, so an `<img>` cannot point at the API. The Blazor app maps one
endpoint of its own, `GET /receipt-photo/{id}`, behind its sign-in cookie. It fetches the photo from
the API with the signed-in user's token and streams it back with the same content type and cache
header. Thumbnails of saved photos and the full-size view both use it.

## Errors

| Situation | Behaviour |
|---|---|
| Wrong type, a 5th photo, or over 5 MB | The picker only offers images and stops at 4; the API answers 400. |
| Model unreadable / not set up / timed out / declined | 200 with `readable: false` and the reason; the form opens empty with the photos. |
| Read limit reached | 429; the sheet stays open; toast "Too many receipts read in the last hour — try again later." |
| Photo upload fails after the expense saved | Toast with **Try again**; the expense exists once; photos stay in memory until stored. |
| Photo of another user's expense, or a deleted one | 404. |
| API unreachable | The same handling `ExpenseService` already has. |

## Testing

- **Integration** (Testcontainers; the fixture registers a fake `IReceiptReader`, so no test calls
  the model):
  - the read route maps a reading, including an unknown category to Other and rounding;
  - the read route returns `readable: false` when the reader fails;
  - duplicates: same total within ±3 days are found, and nothing outside that;
  - count, type and size rules on both upload routes;
  - the 4-photo cap across uploads;
  - 409 for a bill-made expense;
  - ownership 404s;
  - delete;
  - cascade when the expense is deleted;
  - `photoIds` on list and single reads;
  - 401 without a token;
  - the read rate limit.
- **Unit:** turning the model's JSON into a reading (trimming, rounding, caps, dropped lines, category
  parsing), and the request the Claude reader builds (images in order, schema enum = the 13 names).
- **Manual, once, before calling it done:** read 3–5 real receipts with a real key (a long one in
  several photos, a faded one, an e-receipt screenshot), and note what it got wrong in the plan's
  report.
- **Browser:** the scan sheet, the filled form, and an expense with photos, at 390px and 320px, light
  and dark, then 1280px.

## Docs

- Root `README.md`: scanning in the Spending section, with a phone screenshot of the filled form; the
  `ANTHROPIC_API_KEY` note in how to run it; test counts.
- `BillsMinimalApi/README.md`: the four routes, the reading shape, the rate limit, the configuration.
- Frontend README: the scan flow and the `/receipt-photo/{id}` endpoint.

## Not in this project

PDF receipts. Adding photos to an existing expense. Scanning now and reviewing later. Telling paid
from pending by the card printed on the receipt. Cropping or straightening photos. Repeating bills
(project 3), bank CSV import (project 4) and hosting (project 5, which sets the real API key).

## Decisions made while building (2026-12-09)

The owner settled these during the build. Where one differs from a section above, this section is the one that holds.

- **Upload races.** Storing photos answers 409 ("The expense changed while its photos were being stored — try again.") only for the two failures a race causes: a unique-key collision on a photo's position, and the expense being deleted meanwhile. Any other database failure is logged and is a 500.
- **Long names.** Store and item names cut at 255 characters never end on half of a two-part character such as an emoji; the cut moves one character earlier.
- **No upper limit on amounts yet.** The upper bound on a reading's total and item amounts waits for the Hosting project, which sets one limit for every amount in the app.
- **The reader is tested against a stand-in server.** `ClaudeReceiptReader` has unit tests that send its request to a stub HTTP handler, covering a good answer, a refusal, a timeout, a cut-off answer, an API error and a body that is not JSON. No test calls the model.
- **Canadian dates.** Receipts here write numeric dates as month/day/year, day/month/year or year/month/day. The model reports the date it read and whether the receipt itself settles the order (a named month, a number above 12, a four-digit year first, a French-language receipt). When it does not, the server takes whichever reading is on or before today and nearest to it. "Today" is the UTC date, which is never behind a Canadian local date. At first the model made that choice itself. In the live read it chose differently for the same photos, so the choice moved into code. When both readings are on or before today the choice is still a guess, so the server adds a sentence to the note naming the other one: 'The date could also be 2 Jan 2026 — check it.'
- **Two decimals.** Every amount in a reading carries exactly two decimal places, so the form shows 83.60, never 83.6.
- **Photos are not cached.** `GET /restapi/receipt-photos/{id}` and the web app's `/receipt-photo/{id}` send `Cache-Control: private, no-cache` instead of a day's cache, so a deleted photo stops showing at once, even on a phone that had it open.
- **The live read used sample receipts.** The owner had no receipt photos at hand. The live read ran on four made-up Canadian receipts, photographed in a browser at phone size. Real paper and a phone camera are still to be tried. The results are at the end of the plan.
- **The phone over home Wi-Fi is deferred.** On the owner's iPhone, over home Wi-Fi, the app's live connection is cut whenever it is quiet for about 7.5 seconds. From the Mac it holds. The owner left this for later. Before the phone is relied on, either the cause is found or the app is made to signal more often than every 15 seconds.
- **Spending and storage on a hosted key are not bounded yet.** Registration is open, and the read limit is per user, so on a public server anyone could create accounts and spend the owner's Anthropic credit 30 reads an hour at a time, or fill the database with photos. Harmless on the owner's machine. The Hosting project closes it before the key goes on a public server: registration off or by invitation, an overall daily cap on reads, and a photo quota per user.
