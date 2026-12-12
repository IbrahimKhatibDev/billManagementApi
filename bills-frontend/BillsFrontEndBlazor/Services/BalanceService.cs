using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Services
{
    /// <summary>Outcome of one balances or settlement API call.</summary>
    public sealed record BalanceResult<T>(bool Success, T? Value, HttpStatusCode? Status, string? Message)
    {
        public bool IsConflict => Status == HttpStatusCode.Conflict;

        public bool IsNotFound => Status == HttpStatusCode.NotFound;

        public string ToMessage(string fallback) => Message ?? Status switch
        {
            HttpStatusCode.Unauthorized => "Your session has expired. Reload the page to sign in again.",
            HttpStatusCode.Conflict => SpaceMessages.LockedByFormerMember,
            HttpStatusCode.NotFound => "That space or settlement could not be found.",
            HttpStatusCode.BadRequest => fallback,
            _ => fallback,
        };
    }

    /// <summary>
    /// Calls the API's <c>/restapi/balances</c> and <c>/restapi/settlements</c>
    /// endpoints for the active shared space. Attaches both
    /// <c>Authorization</c> and <c>X-Space-Id</c> per
    /// <see cref="HttpRequestMessage"/> (never mutating shared
    /// <see cref="HttpClient.DefaultRequestHeaders"/>), and returns structured
    /// results instead of throwing out of Blazor event handlers.
    /// </summary>
    public class BalanceService
    {
        private const string BalancesRoute = "restapi/balances";
        private const string SettlementsRoute = "restapi/settlements";

        private readonly HttpClient _http;
        private readonly ApiTokenAccessor _tokens;
        private readonly SpaceState _spaces;

        public BalanceService(HttpClient http, ApiTokenAccessor tokens, SpaceState spaces)
        {
            _http = http;
            _tokens = tokens;
            _spaces = spaces;
        }

        public Task<BalanceResult<BalancesResponse>> GetBalancesAsync(CancellationToken ct = default) =>
            SendAsync<BalancesResponse>(HttpMethod.Get, BalancesRoute, content: null, ct);

        public Task<BalanceResult<SettlementDto>> CreateSettlementAsync(
            CreateSettlementRequest request,
            CancellationToken ct = default) =>
            SendAsync<SettlementDto>(
                HttpMethod.Post,
                SettlementsRoute,
                JsonContent.Create(request),
                ct);

        public Task<BalanceResult<bool>> DeleteSettlementAsync(long id, CancellationToken ct = default) =>
            SendAsync<bool>(HttpMethod.Delete, $"{SettlementsRoute}/{id}", content: null, ct);

        private async Task<HttpRequestMessage> CreateRequestAsync(
            HttpMethod method,
            string url,
            long? spaceId,
            HttpContent? content = null)
        {
            var request = new HttpRequestMessage(method, url) { Content = content };

            if (await _tokens.GetTokenAsync() is { Length: > 0 } token)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            if (spaceId is { } id)
            {
                request.Headers.Add(SpaceHeaders.HeaderName, id.ToString(CultureInfo.InvariantCulture));
            }

            return request;
        }

        private async Task<BalanceResult<T>> SendAsync<T>(
            HttpMethod method,
            string url,
            HttpContent? content,
            CancellationToken ct)
        {
            // Snapshot the active space before awaiting token lookup so a space
            // switch mid-call cannot redirect an in-flight write to another space.
            var spaceId = _spaces.ActiveSpaceId;

            try
            {
                using var request = await CreateRequestAsync(method, url, spaceId, content);
                using var response = await _http.SendAsync(request, ct);

                if (!response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsStringAsync(ct);
                    return new BalanceResult<T>(false, default, response.StatusCode, ExtractErrorMessage(body));
                }

                if (response.StatusCode == HttpStatusCode.NoContent)
                {
                    var value = typeof(T) == typeof(bool) ? (T)(object)true : default;
                    return new BalanceResult<T>(true, value, response.StatusCode, null);
                }

                try
                {
                    var value = await response.Content.ReadFromJsonAsync<T>(ct);
                    return new BalanceResult<T>(value is not null, value, response.StatusCode, null);
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException)
                {
                    return new BalanceResult<T>(false, default, response.StatusCode, null);
                }
            }
            catch (HttpRequestException)
            {
                return new BalanceResult<T>(false, default, null, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new BalanceResult<T>(false, default, null, null);
            }
        }

        private static string? ExtractErrorMessage(string body)
        {
            var trimmed = body.Trim();
            if (trimmed.Length == 0)
            {
                return null;
            }

            if (trimmed.StartsWith('"'))
            {
                try
                {
                    var parsed = JsonSerializer.Deserialize<string>(trimmed);
                    return string.IsNullOrWhiteSpace(parsed) ? null : parsed;
                }
                catch (JsonException)
                {
                    return null;
                }
            }

            if (trimmed.StartsWith('{'))
            {
                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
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

                return null;
            }

            if (!trimmed.StartsWith('<') && trimmed.Length <= 300)
            {
                return trimmed;
            }

            return null;
        }
    }
}
