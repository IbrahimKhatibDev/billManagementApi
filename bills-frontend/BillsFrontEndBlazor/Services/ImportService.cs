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
    public sealed record ImportResult<T>(
        bool Success,
        T? Value,
        HttpStatusCode? Status,
        string? Message,
        QuotaError? Quota = null)
    {
        public bool IsPaymentRequired => Status == HttpStatusCode.PaymentRequired;

        public string ToMessage() => Quota?.Message ?? Message ?? Status switch
        {
            HttpStatusCode.Unauthorized => "Your session has expired. Reload the page to sign in again.",
            HttpStatusCode.NotFound => "That account no longer exists. Close this and open Import again.",
            HttpStatusCode.Conflict => ImportMessages.Changed,
            HttpStatusCode.PaymentRequired => "You've reached a plan limit.",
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
                    if (response.StatusCode == HttpStatusCode.PaymentRequired)
                    {
                        var quota = await QuotaError.TryReadAsync(response, ct);
                        return new ImportResult<T>(false, default, response.StatusCode, quota?.Message, quota);
                    }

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
