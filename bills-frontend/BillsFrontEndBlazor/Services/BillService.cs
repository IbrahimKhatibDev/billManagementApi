using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BillsFrontEndBlazor.Models;
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Services
{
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
            // The API's own words where it has them: the repeat rules, card
            // flags, and space move permissions each say what to change.
            { Status: HttpStatusCode.BadRequest or HttpStatusCode.Forbidden, Message: { } message } => message,

            // A date clash or departed-member lock is a 409 like a stale
            // version, but reloading won't fix either, so they keep their own
            // sentences.
            { Status: HttpStatusCode.Conflict, Message: BillMessages.DateTaken } => BillMessages.DateTaken,
            { Status: HttpStatusCode.Conflict, Message: SpaceMessages.LockedByFormerMember } =>
                SpaceMessages.LockedByFormerMember,

            { Status: HttpStatusCode.Conflict } =>
                "This bill was changed by someone else. Reload and try again.",
            { Status: HttpStatusCode.NotFound } =>
                "That bill no longer exists. Reload to see the current list.",
            { Status: HttpStatusCode.BadRequest } =>
                $"Could not {action} the bill: the server rejected the details.",
            { Status: HttpStatusCode.Forbidden } =>
                "You don't have permission to make that change.",

            // The sign-in cookie is given the token's own expiry, so these two
            // die together and a 401 means the session ran out mid-page rather
            // than anything being wrong. Reloading is the fix: the cookie is gone
            // too, so the request lands on the login page.
            { Status: HttpStatusCode.Unauthorized } =>
                "Your session has expired. Reload the page to sign in again.",

            _ => $"Could not {action} the bill. Is the API running?",
        };
    }

    /// <summary>
    /// Outcome of a batch of writes: the counts, plus the status of the first
    /// one that failed — enough to say why without claiming every failure had
    /// the same cause.
    /// </summary>
    public sealed record BulkPaidResult(BulkPaidOutcome Outcome, HttpStatusCode? FirstFailure)
    {
        public bool Success => Outcome.AllSucceeded;

        public string ToMessage() => Outcome.Describe(Reason);

        private string? Reason => Outcome.AllSucceeded
            ? null
            : FirstFailure switch
            {
                // The list is reloaded after every batch, so the fix is already
                // done by the time this is read — saying so stops the reflex to
                // hit refresh and try the whole thing again.
                HttpStatusCode.Conflict =>
                    "Another change landed first — the list has been refreshed.",
                HttpStatusCode.NotFound =>
                    "They were already gone — the list has been refreshed.",
                HttpStatusCode.Unauthorized =>
                    "Your session has expired. Reload the page to sign in again.",
                _ => "Is the API running?",
            };
    }

    /// <summary>
    /// Outcome of a batch of deletes: the counts, plus the status of the first
    /// one that failed.
    /// </summary>
    public sealed record BulkDeleteResult(BulkDeleteOutcome Outcome, HttpStatusCode? FirstFailure)
    {
        public bool Success => Outcome.AllSucceeded;

        public string ToMessage() => Outcome.Describe(Reason);

        private string? Reason => Outcome.AllSucceeded
            ? null
            : FirstFailure switch
            {
                // Not really a failure so much as an overlap: the row is gone,
                // which is the state the click was asking for. Said plainly so
                // it does not read as data left behind.
                HttpStatusCode.NotFound =>
                    "They were already gone — the list has been refreshed.",
                HttpStatusCode.Conflict =>
                    "Some bills are locked because a member left the space — the list has been refreshed.",
                HttpStatusCode.Unauthorized =>
                    "Your session has expired. Reload the page to sign in again.",
                _ => "Is the API running?",
            };
    }

    /// <summary>
    /// Every bill matching a query — up to a cap — together with how many there
    /// really are.
    /// <para>
    /// <see cref="TotalCount"/> is the server's answer, not
    /// <c>Bills.Count</c>. Keeping both is what lets the page say "showing the
    /// first 500 of 1,240" instead of quietly presenting 500 as the whole book.
    /// </para>
    /// </summary>
    public sealed record BillBook(List<Bill> Bills, int TotalCount)
    {
        public static BillBook Empty { get; } = new(new List<Bill>(), 0);

        public bool IsCapped => Bills.Count < TotalCount;
    }

    /// <summary>
    /// Outcome of <c>GET /restapi/BillDtos/export</c>, distinguishing a Pro
    /// plan gate (<c>402 Payment Required</c>) from success and connectivity or
    /// authorization failures.
    /// </summary>
    public sealed record BillExportResult(
        bool Success,
        List<Bill>? Bills,
        HttpStatusCode? Status,
        QuotaError? Quota = null,
        string? Message = null)
    {
        public bool IsPaymentRequired => Status == HttpStatusCode.PaymentRequired;
    }

    public class BillService
    {
        private readonly HttpClient _http;
        private readonly ApiTokenAccessor _tokens;
        private readonly SpaceState _spaces;
        private bool _tokenAttached;

        // Relative on purpose — the base address is configured once in
        // Program.cs from BillsApi:BaseUrl, which differs between a local
        // `dotnet run` and Docker Compose.
        private const string Route = "restapi/BillDtos";

        public BillService(HttpClient http, ApiTokenAccessor tokens, SpaceState spaces)
        {
            _http = http;
            _tokens = tokens;
            _spaces = spaces;
        }

        private HttpRequestMessage CreateRequest(HttpMethod method, string uri, long? spaceId = null)
        {
            var request = new HttpRequestMessage(method, uri);
            var effectiveSpaceId = spaceId ?? _spaces.ActiveSpaceId;

            if (effectiveSpaceId is { } id)
            {
                request.Headers.Add(SpaceHeaders.HeaderName, id.ToString(CultureInfo.InvariantCulture));
            }

            return request;
        }

        private async Task<HttpResponseMessage> SendJsonAsync<T>(
            HttpMethod method,
            string uri,
            T body,
            CancellationToken ct)
        {
            using var request = CreateRequest(method, uri);
            request.Content = JsonContent.Create(body);
            return await _http.SendAsync(request, ct);
        }

        private async Task<HttpResponseMessage> SendWithoutBodyAsync(
            HttpMethod method,
            string uri,
            CancellationToken ct)
        {
            using var request = CreateRequest(method, uri);
            return await _http.SendAsync(request, ct);
        }

        /// <summary>
        /// Puts the caller's bearer token on the client, once.
        /// <para>
        /// Every public method below starts here, because the API is closed by
        /// default — an unauthenticated request gets a 401 from the fallback
        /// policy before it reaches an endpoint.
        /// </para>
        /// <para>
        /// Mutating <c>DefaultRequestHeaders</c> is safe despite the shared-state
        /// look of it: <c>AddHttpClient&lt;BillService&gt;</c> registers this
        /// class as transient and hands each instance its own
        /// <see cref="HttpClient"/> (only the underlying handler is pooled), so
        /// the header is never seen by another user's requests. Two concurrent
        /// calls on one instance can both pass the flag, but they write the same
        /// token, so the race has no losing side.
        /// </para>
        /// </summary>
        private async Task AuthorizeAsync()
        {
            if (_tokenAttached)
            {
                return;
            }

            if (await _tokens.GetTokenAsync() is { Length: > 0 } token)
            {
                _http.DefaultRequestHeaders.Authorization =
                    new AuthenticationHeaderValue("Bearer", token);
            }

            // Set even when no token was found. The alternative is asking again
            // on every call for a user who is not signed in — the answer will not
            // have changed, and the request is going to 401 either way.
            _tokenAttached = true;
        }

        /// <summary>
        /// One page of bills, filtered, searched and sorted by the database.
        /// <para>
        /// The read-only helpers on <see cref="PagedResult{T}"/> (TotalPages,
        /// HasNext, the row numbers) are computed from the four values that do
        /// come over the wire, so they need no wire representation and none is
        /// sent — the JSON carries Items, Page, PageSize and TotalCount.
        /// </para>
        /// </summary>
        public Task<PagedResult<Bill>> GetBillsAsync(
            BillQuery query,
            CancellationToken ct = default) =>
            GetBillsAsync(query, spaceId: null, ct);

        private async Task<PagedResult<Bill>> GetBillsAsync(
            BillQuery query,
            long? spaceId,
            CancellationToken ct)
        {
            await AuthorizeAsync();

            using var request = CreateRequest(HttpMethod.Get, $"{Route}?{query.ToQueryString()}", spaceId);
            using var response = await _http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            return await response.Content.ReadFromJsonAsync<PagedResult<Bill>>(ct)
                   ?? PagedResult<Bill>.Empty(query.Page, query.PageSize);
        }

        /// <summary>
        /// How many bills match a status, without fetching any of them.
        /// <para>
        /// Asks for the smallest page the API will serve and reads TotalCount
        /// off it. That is one row over the wire to answer a question the page
        /// asks on every load — the overdue badge counts the whole table, not
        /// the page you are looking at, so it cannot be derived from the rows.
        /// </para>
        /// </summary>
        public async Task<int> CountAsync(BillStatus status, CancellationToken ct = default)
        {
            var probe = new BillQuery(
                Page: 1,
                PageSize: 1,
                Search: null,
                Status: status,
                Sort: BillSort.Id,
                Descending: false,
                From: null,
                To: null);

            var page = await GetBillsAsync(probe, ct);
            return page.TotalCount;
        }

        /// <summary>
        /// The report aggregates for a due-date window, computed in Postgres.
        /// </summary>
        public async Task<BillSummary> GetSummaryAsync(
            DateTime? from,
            DateTime? to,
            CancellationToken ct = default)
        {
            await AuthorizeAsync();

            var url = $"{Route}/summary{SummaryQuery(from, to)}";
            using var request = CreateRequest(HttpMethod.Get, url);
            using var response = await _http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            return await response.Content.ReadFromJsonAsync<BillSummary>(ct)
                   ?? new BillSummary();
        }

        /// <summary>
        /// Every bill in a due-date window, oldest due first, walked a page at a
        /// time.
        /// <para>
        /// Only the CSV export needs this: a download is meant to be the whole
        /// range, and paging it would produce a file that quietly stopped after
        /// ten rows. It still goes through the paged endpoint rather than around
        /// it, so the export sees exactly what the list would — and the page size
        /// is the API's own maximum, which is the largest the server will agree
        /// to serve.
        /// </para>
        /// </summary>
        public Task<List<Bill>> GetAllInRangeAsync(
            DateTime? from,
            DateTime? to,
            CancellationToken ct = default) =>
            GetAllInRangeAsync(from, to, spaceId: null, ct);

        /// <summary>
        /// Overload for out-of-circuit callers (the <c>/reports/bills.csv</c>
        /// proxy endpoint) that receive an explicit <paramref name="spaceId"/>
        /// query parameter instead of reading a Blazor circuit's
        /// <see cref="SpaceState"/>.
        /// </summary>
        public async Task<List<Bill>> GetAllInRangeAsync(
            DateTime? from,
            DateTime? to,
            long? spaceId,
            CancellationToken ct = default)
        {
            var all = new List<Bill>();
            var page = 1;

            while (true)
            {
                var query = new BillQuery(
                    Page: page,
                    PageSize: BillQuery.MaxPageSize,
                    Search: null,
                    Status: BillStatus.All,
                    Sort: BillSort.DueDate,
                    Descending: false,
                    From: from,
                    To: to);

                var result = await GetBillsAsync(query, spaceId, ct);
                all.AddRange(result.Items);

                if (!result.HasNext)
                {
                    return all;
                }

                page = result.Page + 1;
            }
        }

        /// <summary>
        /// Every bill in a due-date window from the Pro-only <c>/export</c>
        /// endpoint, distinguishing <c>402 Payment Required</c> from success
        /// and connectivity or authorization failures.
        /// </summary>
        public async Task<BillExportResult> GetExportInRangeAsync(
            DateTime? from,
            DateTime? to,
            long? spaceId = null,
            CancellationToken ct = default)
        {
            await AuthorizeAsync();

            try
            {
                var url = $"{Route}/export{SummaryQuery(from, to)}";
                using var request = CreateRequest(HttpMethod.Get, url, spaceId);
                using var response = await _http.SendAsync(request, ct);

                if (response.StatusCode == HttpStatusCode.PaymentRequired)
                {
                    var quota = await QuotaError.TryReadAsync(response, ct);
                    return new BillExportResult(false, null, response.StatusCode, quota, quota?.Message);
                }

                if (!response.IsSuccessStatusCode)
                {
                    var message = await ReadMessageAsync(response, ct);
                    return new BillExportResult(false, null, response.StatusCode, null, message);
                }

                try
                {
                    var rows = await response.Content.ReadFromJsonAsync<List<Bill>>(ct) ?? new List<Bill>();
                    return new BillExportResult(true, rows, response.StatusCode);
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException)
                {
                    return new BillExportResult(false, null, response.StatusCode, null, "Could not read export response.");
                }
            }
            catch (HttpRequestException ex)
            {
                return new BillExportResult(false, null, ex.StatusCode);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new BillExportResult(false, null, null);
            }
        }

        /// <summary>
        /// Walks the paged endpoint until the query is exhausted or
        /// <paramref name="cap"/> rows are in hand.
        /// <para>
        /// The Bills page groups by due window, and a due window spans the whole
        /// book — so it can no longer ask for one page at a time. This is the
        /// same walk <see cref="GetAllInRangeAsync"/> does for CSV export, with
        /// two differences: it carries the page's own filter, search and sort
        /// rather than fetching everything, and it stops.
        /// </para>
        /// <para>
        /// The cap is a real bound, not a formality. Without it a 20,000-row
        /// account would render 20,000 rows into a Blazor Server circuit and send
        /// the whole diff over the wire.
        /// </para>
        /// </summary>
        /// <param name="seed">
        /// The query to repeat. Its <c>Page</c> and <c>PageSize</c> are ignored —
        /// the walk sets them.
        /// </param>
        public async Task<BillBook> GetBookAsync(
            BillQuery seed,
            int cap,
            CancellationToken ct = default)
        {
            var all = new List<Bill>();
            var page = 1;
            var total = 0;

            while (true)
            {
                var result = await GetBillsAsync(
                    seed with { Page = page, PageSize = BillQuery.MaxPageSize },
                    ct);

                // Every page carries it, and it is the same number each time; the
                // last one read is as good as the first.
                total = result.TotalCount;
                all.AddRange(result.Items);

                if (all.Count >= cap || !result.HasNext)
                {
                    break;
                }

                page = result.Page + 1;
            }

            // A page is 100 rows, so a cap of 500 lands exactly — but the cap is a
            // constant someone may change, and 501 rows under a cap of 450 would
            // otherwise be handed to the page as if it had asked for them.
            if (all.Count > cap)
            {
                all.RemoveRange(cap, all.Count - cap);
            }

            return new BillBook(all, total);
        }

        private static string SummaryQuery(DateTime? from, DateTime? to)
        {
            var parts = new List<string>(2);

            if (from is { } start)
            {
                parts.Add($"from={start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
            }

            if (to is { } end)
            {
                parts.Add($"to={end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
            }

            return parts.Count == 0 ? string.Empty : $"?{string.Join("&", parts)}";
        }

        public Task<BillWriteResult> CreateBillAsync(Bill bill, CancellationToken ct = default)
            => SendAsync(() => SendJsonAsync(HttpMethod.Post, Route, ToDto(bill), ct), ct);

        public Task<BillWriteResult> UpdateBillAsync(Bill bill, CancellationToken ct = default)
            => SendAsync(() => SendJsonAsync(HttpMethod.Put, $"{Route}/{bill.Id}", ToDto(bill), ct), ct);

        public Task<BillWriteResult> DeleteBillAsync(long id, CancellationToken ct = default)
            => SendAsync(() => SendWithoutBodyAsync(HttpMethod.Delete, $"{Route}/{id}", ct), ct);

        /// <summary>Makes a bill repeat, or changes how its series repeats.</summary>
        public Task<BillWriteResult> SetRepeatAsync(long id, RepeatRequest request, CancellationToken ct = default)
        {
            var payload = new RepeatRequest
            {
                Unit = request.Unit,
                Every = request.Every,
                PaysItself = request.PaysItself,
                PaidByUserId = !_spaces.IsPersonal && request.PaysItself ? request.PaidByUserId : null,
                Version = request.Version,
            };

            return SendAsync(() => SendJsonAsync(HttpMethod.Put, $"{Route}/{id}/repeat", payload, ct), ct);
        }

        /// <summary>Stops a bill's series; its unpaid bills due after today go
        /// with it.</summary>
        public Task<BillWriteResult> StopRepeatAsync(long id, CancellationToken ct = default)
            => SendAsync(() => SendWithoutBodyAsync(HttpMethod.Delete, $"{Route}/{id}/repeat", ct), ct);

        private Bill ToDto(Bill bill)
        {
            var isMoving = bill.TargetSpaceId is { } targetId && targetId != _spaces.ActiveSpaceId;
            var includeSharedFields = !_spaces.IsPersonal && !isMoving;

            BillRepeat? repeat = bill.Repeat is { } r
                ? new BillRepeat
                {
                    Unit = r.Unit,
                    Every = r.Every,
                    PaysItself = r.PaysItself,
                    PaidByUserId = !_spaces.IsPersonal && r.PaysItself ? r.PaidByUserId : null,
                    NextDueDate = r.NextDueDate,
                    Version = r.Version,
                }
                : null;

            return new Bill
            {
                Id = bill.Id,
                PayeeName = bill.PayeeName,
                DueDate = bill.DueDate,
                PaymentDue = bill.PaymentDue,
                Paid = bill.Paid,
                Category = bill.Category,
                IsCardPayment = bill.IsCardPayment,
                ChargedToCard = bill.ChargedToCard,
                Repeat = repeat,
                PaidByUserId = includeSharedFields && bill.Paid ? bill.PaidByUserId : null,
                SplitUserIds = includeSharedFields ? bill.SplitUserIds?.ToList() : null,
                TargetSpaceId = bill.TargetSpaceId,
                Version = bill.Version,
            };
        }

        /// <summary>
        /// Marks one bill paid given only its id.
        /// <para>
        /// Two round trips, and deliberately so. The Overview's late list is built
        /// from <see cref="SummaryBill"/>, which carries no concurrency token —
        /// that omission is the point of the type, since a report should not be
        /// able to write. Fetching the real bill is how this gets a token, and it
        /// means a bill someone else changed in the meantime comes back as a 409
        /// rather than being silently overwritten.
        /// </para>
        /// <para>
        /// The Bills page does not use this. It already holds every row with its
        /// token, so it writes them directly.
        /// </para>
        /// </summary>
        public async Task<BillWriteResult> MarkPaidAsync(long id, CancellationToken ct = default)
        {
            await AuthorizeAsync();

            Bill? bill;

            try
            {
                using var request = CreateRequest(HttpMethod.Get, $"{Route}/{id}");
                using var response = await _http.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();
                bill = await response.Content.ReadFromJsonAsync<Bill>(ct);
            }
            catch (HttpRequestException ex)
            {
                // Same reason SendAsync catches it: an unhandled exception here
                // tears down the Blazor circuit and the page goes blank.
                return new BillWriteResult(false, ex.StatusCode);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The timeout on the read half of the two round trips. See
                // SendAsync, which covers the write half the same way — this
                // method is only safe to call from an event handler if both are
                // caught, and a hung API times out here first.
                return new BillWriteResult(false, null);
            }

            if (bill is null)
            {
                return new BillWriteResult(false, HttpStatusCode.NotFound);
            }

            bill.Paid = true;

            return await UpdateBillAsync(bill, ct);
        }

        /// <summary>
        /// Marks each of <paramref name="bills"/> paid, and reports how many
        /// landed.
        /// <para>
        /// One request per bill, because the API has no batch endpoint and adding
        /// one would mean inventing a partial-failure semantics on the server
        /// too — a 207 nobody else consumes. The concurrency token on each row
        /// still does its job this way: a bill someone else changed comes back
        /// 409 and is counted as a failure rather than being silently overwritten.
        /// </para>
        /// <para>
        /// Sequential rather than concurrent, deliberately. The API rate-limits
        /// per client, so firing fifty writes at once is the one thing guaranteed
        /// to turn a working batch into a wall of 429s — and a queue of one makes
        /// the failure counts mean what they say.
        /// </para>
        /// <para>
        /// Note that a batch is not a transaction. Writes that succeed before a
        /// failure stay written, which is exactly why the result carries counts
        /// instead of a bool.
        /// </para>
        /// </summary>
        /// <param name="bills">
        /// Bills to mark paid. Already-paid bills should be filtered out by the
        /// caller — sending them would spend a request to write what is already
        /// there.
        /// </param>
        public async Task<BulkPaidResult> MarkManyPaidAsync(
            IReadOnlyList<Bill> bills,
            CancellationToken ct = default)
        {
            var succeeded = 0;
            var failed = 0;
            HttpStatusCode? firstFailure = null;

            foreach (var bill in bills)
            {
                // A copy, not the caller's instance. The page still has these
                // rendered; flipping Paid here would move rows between groups
                // one at a time as the batch ran, and leave them moved if the
                // write was refused.
                var payload = new Bill
                {
                    Id = bill.Id,
                    PayeeName = bill.PayeeName,
                    DueDate = bill.DueDate,
                    PaymentDue = bill.PaymentDue,
                    Paid = true,
                    Version = bill.Version,

                    // Every field the PUT writes has to be here. Leaving these
                    // three out would reset each bill to Other, "not a card
                    // payment" and "not charged to a card" as a side effect of
                    // marking it paid.
                    Category = bill.Category,
                    IsCardPayment = bill.IsCardPayment,
                    ChargedToCard = bill.ChargedToCard,
                };

                var result = await UpdateBillAsync(payload, ct);

                if (result.Success)
                {
                    succeeded++;
                    continue;
                }

                failed++;

                // First, not last: the first refusal is the one that explains the
                // batch — later ones are often knock-on effects of the same
                // expired session or the same stale list.
                firstFailure ??= result.Status;
            }

            return new BulkPaidResult(new BulkPaidOutcome(succeeded, failed), firstFailure);
        }

        /// <summary>
        /// Deletes each of <paramref name="ids"/>, and reports how many went.
        /// <para>
        /// Ids rather than bills, which is the whole difference from
        /// <see cref="MarkManyPaidAsync"/>: a delete sends no body and carries
        /// no concurrency token, so the row being deleted is not something this
        /// method needs to have seen. Sequential for the same reason that one is
        /// — the API rate-limits per client, and fifty writes at once is how a
        /// working batch becomes a wall of 429s.
        /// </para>
        /// <para>
        /// Not a transaction, and less forgiving about it than the paid batch:
        /// rows deleted before a failure stay deleted, and there is no undo.
        /// That is why the result carries counts rather than a bool, and why
        /// the caller confirms before getting here.
        /// </para>
        /// </summary>
        public async Task<BulkDeleteResult> DeleteManyAsync(
            IReadOnlyList<long> ids,
            CancellationToken ct = default)
        {
            var succeeded = 0;
            var failed = 0;
            HttpStatusCode? firstFailure = null;

            foreach (var id in ids)
            {
                var result = await DeleteBillAsync(id, ct);

                if (result.Success)
                {
                    succeeded++;
                    continue;
                }

                failed++;

                // First, not last, for the same reason the paid batch keeps the
                // first: one expired session explains every refusal after it.
                firstFailure ??= result.Status;
            }

            return new BulkDeleteResult(new BulkDeleteOutcome(succeeded, failed), firstFailure);
        }

        /// <summary>
        /// The server's reading of a line like "Verizon 89.20 fri". Nothing is
        /// created — the caller shows the reading for confirmation and then posts
        /// a real bill through <see cref="CreateBillAsync"/>.
        /// </summary>
        /// <returns>
        /// Null when there is no reading to show: the server was unreachable, it
        /// refused, or a newer keystroke cancelled this call. All three mean the
        /// preview stays as it was.
        /// </returns>
        public async Task<ParsedBill?> ParseBillAsync(string text, CancellationToken ct = default)
        {
            await AuthorizeAsync();

            try
            {
                using var request = CreateRequest(HttpMethod.Post, $"{Route}/parse");
                request.Content = JsonContent.Create(new ParseBillRequest { Text = text });
                using var response = await _http.SendAsync(request, ct);

                return response.IsSuccessStatusCode
                    ? await response.Content.ReadFromJsonAsync<ParsedBill>(ct)
                    : null;
            }
            catch (OperationCanceledException)
            {
                // The caller debounces typing, so a cancelled read is the normal
                // case, not a fault. Rethrowing would surface every superseded
                // keystroke as an unhandled exception and tear down the circuit.
                return null;
            }
            catch (HttpRequestException)
            {
                return null;
            }
        }

        private async Task<BillWriteResult> SendAsync(
            Func<Task<HttpResponseMessage>> send,
            CancellationToken ct)
        {
            await AuthorizeAsync();

            try
            {
                using var response = await send();

                // A refusal carries its sentence as a JSON string; read it so the
                // toast can say what to change.
                var message = response.IsSuccessStatusCode ? null : await ReadMessageAsync(response, ct);

                return new BillWriteResult(response.IsSuccessStatusCode, response.StatusCode, message);
            }
            catch (HttpRequestException)
            {
                // The API is unreachable. Surfaced as a failed result rather than
                // rethrown: in Blazor Server an unhandled exception tears down
                // the circuit and replaces the page with the yellow error bar.
                return new BillWriteResult(false, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The HttpClient timeout, which does not raise
                // HttpRequestException — it raises TaskCanceledException, and
                // without this the catch above misses the case it exists for.
                // An API that hangs rather than refusing is the likelier fault
                // of the two, and it took the whole page down with it.
                //
                // Filtered on the token so this only ever swallows the timeout.
                // A caller that cancels its own write is not reporting a failed
                // one, and gets its OperationCanceledException back.
                return new BillWriteResult(false, null);
            }
        }

        /// <summary>
        /// The sentence in a refusal whose body is a JSON string (what
        /// <c>Results.BadRequest("…")</c> sends) or a <c>ProblemDetails</c>
        /// object with a <c>detail</c> field (what <c>Results.Problem(…, 403)</c>
        /// sends). A validation problem or an empty body has no sentence to show,
        /// and gives null. Internal so ExpenseService and ImportService read
        /// refusals the same way.
        /// </summary>
        internal static async Task<string?> ReadMessageAsync(HttpResponseMessage response, CancellationToken ct)
        {
            var body = (await response.Content.ReadAsStringAsync(ct)).Trim();

            if (body.Length == 0)
            {
                return null;
            }

            if (body.StartsWith('"'))
            {
                try
                {
                    return JsonSerializer.Deserialize<string>(body);
                }
                catch (JsonException)
                {
                    return null;
                }
            }

            if (body.StartsWith('{'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);

                    if (doc.RootElement.TryGetProperty("detail", out var detail)
                        && detail.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(detail.GetString()))
                    {
                        return detail.GetString();
                    }

                    if (doc.RootElement.TryGetProperty("message", out var message)
                        && message.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(message.GetString()))
                    {
                        return message.GetString();
                    }
                }
                catch (JsonException)
                {
                    return null;
                }
            }

            return null;
        }
    }
}
