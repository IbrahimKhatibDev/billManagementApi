using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BillsFrontEndBlazor.Models;
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Services
{
    /// <summary>Outcome of one expense write — see <see cref="BillWriteResult"/>
    /// for why a bool is not enough.</summary>
    /// <param name="CreatedId">The new expense's id, after a successful
    /// <see cref="ExpenseService.CreateAsync"/> only — what its photos are then
    /// stored against.</param>
    public sealed record ExpenseWriteResult(
        bool Success,
        HttpStatusCode? Status,
        long? CreatedId = null,
        string? Message = null,
        QuotaError? Quota = null)
    {
        public bool IsConflict => Status == HttpStatusCode.Conflict;

        public bool IsNotFound => Status == HttpStatusCode.NotFound;

        public bool IsPaymentRequired => Status == HttpStatusCode.PaymentRequired;

        public string ToMessage(string action) => this switch
        {
            { Quota: { Message: { Length: > 0 } quotaMessage } } => quotaMessage,
            { Status: HttpStatusCode.PaymentRequired, Message: { Length: > 0 } message } => message,
            { Status: HttpStatusCode.PaymentRequired } => "You've reached a plan limit.",
            { Status: HttpStatusCode.BadRequest or HttpStatusCode.Forbidden, Message: { } message } => message,
            { Status: HttpStatusCode.Conflict, Message: SpaceMessages.LockedByFormerMember } =>
                SpaceMessages.LockedByFormerMember,
            { Status: HttpStatusCode.Conflict } =>
                "This expense changed since you opened it — it has been reloaded.",
            { Status: HttpStatusCode.NotFound } =>
                "That expense no longer exists. Reload to see the current list.",
            { Status: HttpStatusCode.BadRequest } =>
                $"Could not {action} the expense: the server rejected the details.",
            { Status: HttpStatusCode.Forbidden } =>
                "You don't have permission to make that change.",
            { Status: HttpStatusCode.Unauthorized } =>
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

    /// <summary>Outcome of <c>POST /restapi/receipts/read</c>: the reading, or
    /// the status it failed with. A receipt the model could not read is still
    /// a success here — the reading says so itself.</summary>
    public sealed record ReceiptReadResult(
        ReceiptReading? Reading,
        HttpStatusCode? Status,
        QuotaError? Quota = null)
    {
        public bool Success => Reading is not null;

        public bool IsPaymentRequired => Status == HttpStatusCode.PaymentRequired;

        public string ToMessage() => this switch
        {
            { Quota: { Message: { Length: > 0 } quotaMessage } } => quotaMessage,
            { Status: HttpStatusCode.PaymentRequired } =>
                "You've reached your monthly receipt scan limit.",
            { Status: HttpStatusCode.TooManyRequests } =>
                "Too many receipts read in the last hour — try again later.",
            { Status: HttpStatusCode.BadRequest } =>
                "Those photos were not accepted. Use up to 4 JPEG, PNG or WebP images.",
            { Status: HttpStatusCode.RequestEntityTooLarge } =>
                "Those photos are too large to send.",
            { Status: HttpStatusCode.Unauthorized } =>
                "Your session has expired. Reload the page to sign in again.",
            { Reading: null, Status: >= HttpStatusCode.OK and < HttpStatusCode.MultipleChoices } =>
                "The server's answer couldn't be read — try again.",
            _ => "Could not read the receipt. Is the API running?",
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
                HttpStatusCode.Conflict => "Some couldn't be deleted because they belong to bills or involve a former member.",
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

        private const string ReceiptReadRoute = "restapi/receipts/read";

        private const string PhotoRoute = "restapi/receipt-photos";

        private readonly HttpClient _http;
        private readonly ApiTokenAccessor _tokens;
        private readonly SpaceState _spaces;
        private bool _tokenAttached;

        public ExpenseService(HttpClient http, ApiTokenAccessor tokens, SpaceState spaces)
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

            using var request = CreateRequest(HttpMethod.Get, $"{Route}?{query.ToQueryString()}");
            using var response = await _http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            return await response.Content.ReadFromJsonAsync<CappedList<Expense>>(ct)
                   ?? new CappedList<Expense>();
        }

        public async Task<ExpenseSummary> GetSummaryAsync(DateTime month, CancellationToken ct = default)
        {
            await AuthorizeAsync();

            var key = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            using var request = CreateRequest(HttpMethod.Get, $"{Route}/summary?month={key}");
            using var response = await _http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            return await response.Content.ReadFromJsonAsync<ExpenseSummary>(ct)
                   ?? new ExpenseSummary();
        }

        /// <summary>One expense, or null if it is gone or the API is
        /// unreachable — used to refill a form after a 409.</summary>
        public async Task<Expense?> GetExpenseAsync(long id, CancellationToken ct = default)
        {
            await AuthorizeAsync();

            try
            {
                using var request = CreateRequest(HttpMethod.Get, $"{Route}/{id}");
                using var response = await _http.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<Expense>(ct);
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

        /// <summary>Creates the expense and, unlike the other writes, reads the
        /// answer: the new id is what a scanned receipt's photos are stored
        /// against.</summary>
        public async Task<ExpenseWriteResult> CreateAsync(Expense expense, CancellationToken ct = default)
        {
            await AuthorizeAsync();

            try
            {
                using var response = await SendJsonAsync(HttpMethod.Post, Route, ToDto(expense), ct);

                if (!response.IsSuccessStatusCode)
                {
                    return await ReadFailureAsync(response, ct);
                }

                Expense? created;

                try
                {
                    created = await response.Content.ReadFromJsonAsync<Expense>(ct);
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException)
                {
                    // The save went through, so the answer is only a bonus: a body
                    // that will not parse must not read as a failed save, or the
                    // user would save the expense again. The id is simply unknown.
                    return new ExpenseWriteResult(true, response.StatusCode, null);
                }

                return new ExpenseWriteResult(true, response.StatusCode,
                    created is { Id: > 0 } ? created.Id : null);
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

        public Task<ExpenseWriteResult> UpdateAsync(Expense expense, CancellationToken ct = default)
            => SendAsync(() => SendJsonAsync(HttpMethod.Put, $"{Route}/{expense.Id}", ToDto(expense), ct), ct);

        private Expense ToDto(Expense expense)
        {
            var isMoving = expense.TargetSpaceId is { } targetId && targetId != _spaces.ActiveSpaceId;
            var includeSharedFields = !_spaces.IsPersonal && !isMoving;

            return new Expense
            {
                Id = expense.Id,
                Merchant = expense.Merchant,
                Date = expense.Date,
                Total = expense.Total,
                Category = expense.Category,
                Paid = expense.Paid,
                BillId = expense.BillId,
                Items = expense.Items.Select(i => new ExpenseItem { Name = i.Name, Amount = i.Amount }).ToList(),
                PaidByUserId = includeSharedFields ? expense.PaidByUserId : null,
                SplitUserIds = includeSharedFields ? expense.SplitUserIds?.ToList() : null,
                TargetSpaceId = expense.TargetSpaceId,
                Version = expense.Version,
            };
        }

        /// <summary>The one write an expense a bill recorded allows: its date.
        /// Only the date and the version travel — the rest follows the
        /// bill.</summary>
        public Task<ExpenseWriteResult> ChangeDateAsync(Expense expense, CancellationToken ct = default)
            => SendAsync(() => SendJsonAsync(
                HttpMethod.Put,
                $"{Route}/{expense.Id}/date",
                new { date = expense.Date, version = expense.Version },
                ct), ct);

        public Task<ExpenseWriteResult> DeleteAsync(long id, CancellationToken ct = default)
            => SendAsync(() => SendWithoutBodyAsync(HttpMethod.Delete, $"{Route}/{id}", ct), ct);

        /// <summary>
        /// Has the API read a receipt. Nothing is stored by this: the reading
        /// fills the form, and only saving the form creates anything. Takes as
        /// long as the model does — typically 5 to 15 seconds, at most a minute.
        /// </summary>
        public async Task<ReceiptReadResult> ReadReceiptAsync(
            IReadOnlyList<ScannedPhoto> photos, CancellationToken ct = default)
        {
            await AuthorizeAsync();

            try
            {
                using var request = CreateRequest(HttpMethod.Post, ReceiptReadRoute);
                request.Content = PhotoForm(photos);
                using var response = await _http.SendAsync(request, ct);

                if (response.StatusCode == HttpStatusCode.PaymentRequired)
                {
                    var quota = await QuotaError.TryReadAsync(response, ct);
                    return new ReceiptReadResult(null, response.StatusCode, quota);
                }

                if (!response.IsSuccessStatusCode)
                {
                    return new ReceiptReadResult(null, response.StatusCode);
                }

                ReceiptReading? reading;

                try
                {
                    reading = await response.Content.ReadFromJsonAsync<ReceiptReading>(ct);
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException)
                {
                    // A success whose body will not parse (an HTML page from a proxy,
                    // say). Returned as an unreadable answer, not thrown, so the
                    // circuit survives and the page can say so.
                    return new ReceiptReadResult(null, response.StatusCode);
                }

                return new ReceiptReadResult(reading, response.StatusCode);
            }
            catch (HttpRequestException)
            {
                return new ReceiptReadResult(null, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new ReceiptReadResult(null, null);
            }
        }

        /// <summary>Stores a scanned receipt's photos on the expense just
        /// created from it. All of them or none: the API saves them together.</summary>
        public Task<ExpenseWriteResult> UploadPhotosAsync(
            long expenseId, IReadOnlyList<ScannedPhoto> photos, CancellationToken ct = default) =>
            UploadPhotosAsync(expenseId, photos, spaceId: null, ct);

        /// <summary>Overload targeting an explicit space (for example when an
        /// expense with pending photos is moved between spaces on retry).</summary>
        public Task<ExpenseWriteResult> UploadPhotosAsync(
            long expenseId, IReadOnlyList<ScannedPhoto> photos, long? spaceId, CancellationToken ct = default)
            => SendAsync(
                async () =>
                {
                    using var request = CreateRequest(HttpMethod.Post, $"{Route}/{expenseId}/photos", spaceId);
                    request.Content = PhotoForm(photos);
                    return await _http.SendAsync(request, ct);
                },
                ct);

        public Task<ExpenseWriteResult> DeletePhotoAsync(long photoId, CancellationToken ct = default)
            => SendAsync(() => SendWithoutBodyAsync(HttpMethod.Delete, $"{PhotoRoute}/{photoId}", ct), ct);

        /// <summary>
        /// One stored photo, for this app's own <c>/receipt-photo/{id}</c> to
        /// pass on to the browser — which never holds the API token, so cannot
        /// ask the API itself. Headers only: the caller streams the body and
        /// disposes the response. Null when the API cannot be reached.
        /// </summary>
        public Task<HttpResponseMessage?> OpenPhotoAsync(long photoId, CancellationToken ct = default) =>
            OpenPhotoAsync(photoId, spaceId: null, ct);

        /// <summary>Overload for <c>/receipt-photo/{id}?spaceId=...</c> passing
        /// an explicit space ID from the proxy endpoint's query string.</summary>
        public async Task<HttpResponseMessage?> OpenPhotoAsync(
            long photoId,
            long? spaceId,
            CancellationToken ct = default)
        {
            await AuthorizeAsync();

            try
            {
                using var request = CreateRequest(HttpMethod.Get, $"{PhotoRoute}/{photoId}", spaceId);
                return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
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

        /// <summary>The multipart body both photo routes take: every photo
        /// under the one field name, in order.</summary>
        private static MultipartFormDataContent PhotoForm(IReadOnlyList<ScannedPhoto> photos)
        {
            var form = new MultipartFormDataContent();

            for (var i = 0; i < photos.Count; i++)
            {
                var part = new ByteArrayContent(photos[i].Bytes);
                part.Headers.ContentType = new MediaTypeHeaderValue(photos[i].ContentType);
                form.Add(part, "photos", $"receipt-{i + 1}.jpg");
            }

            return form;
        }

        public async Task<ExpensePaidResult> MarkPaidAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        {
            await AuthorizeAsync();

            try
            {
                using var response = await SendJsonAsync(
                    HttpMethod.Post,
                    $"{Route}/paid",
                    new MarkPaidRequest { Ids = ids.ToList() },
                    ct);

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
                return response.IsSuccessStatusCode
                    ? new ExpenseWriteResult(true, response.StatusCode)
                    : await ReadFailureAsync(response, ct);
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

        private static async Task<ExpenseWriteResult> ReadFailureAsync(
            HttpResponseMessage response,
            CancellationToken ct)
        {
            if (response.StatusCode == HttpStatusCode.PaymentRequired)
            {
                var quota = await QuotaError.TryReadAsync(response, ct);
                return new ExpenseWriteResult(false, response.StatusCode, null, quota?.Message, quota);
            }

            var message = await BillService.ReadMessageAsync(response, ct);
            return new ExpenseWriteResult(false, response.StatusCode, null, message);
        }
    }
}
