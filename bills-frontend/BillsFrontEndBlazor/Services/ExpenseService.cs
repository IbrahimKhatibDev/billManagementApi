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

        /// <summary>The one write an expense a bill recorded allows: its date.
        /// Only the date and the version travel — the rest follows the
        /// bill.</summary>
        public Task<ExpenseWriteResult> ChangeDateAsync(Expense expense, CancellationToken ct = default)
            => SendAsync(() => _http.PutAsJsonAsync(
                $"{Route}/{expense.Id}/date", new { date = expense.Date, version = expense.Version }, ct), ct);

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
