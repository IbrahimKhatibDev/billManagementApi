using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Services
{
    /// <summary>Outcome of one spaces, profile, or invite call.</summary>
    public sealed record SpaceResult<T>(
        bool Success,
        T? Value,
        HttpStatusCode? Status,
        string? Message,
        QuotaError? Quota = null)
    {
        public bool IsNotFound => Status == HttpStatusCode.NotFound;

        public bool IsConflict => Status == HttpStatusCode.Conflict;

        public bool IsPaymentRequired => Status == HttpStatusCode.PaymentRequired;

        public string ToMessage(string fallback) => Quota?.Message ?? Message ?? Status switch
        {
            HttpStatusCode.Unauthorized => "Your session has expired. Reload the page to sign in again.",
            HttpStatusCode.Conflict => SpaceMessages.Changed,
            HttpStatusCode.PaymentRequired => "You've reached a plan limit.",
            HttpStatusCode.TooManyRequests => "Too many requests right now — wait a moment and try again.",
            HttpStatusCode.NotFound => "That space or link could not be found.",
            HttpStatusCode.BadRequest => fallback,
            _ => fallback,
        };
    }

    /// <summary>Outcome of <c>POST /restapi/spaces/{id}/leave</c>, carrying the
    /// last-member counts when the server asks for delete confirmation.</summary>
    public sealed record LeaveSpaceResult(
        bool Success,
        HttpStatusCode? Status,
        LeaveSpaceConflict? Conflict,
        string? Message)
    {
        public bool RequiresDeleteConfirmation => Status == HttpStatusCode.Conflict && Conflict is not null;

        public bool IsNotFound => Status == HttpStatusCode.NotFound;

        public string ToMessage() => Message ?? Status switch
        {
            HttpStatusCode.Unauthorized => "Your session has expired. Reload the page to sign in again.",
            HttpStatusCode.Conflict => SpaceMessages.SettleBeforeLeaving,
            HttpStatusCode.NotFound => "That space no longer exists.",
            _ => "Could not leave the space. Is the API running?",
        };
    }

    /// <summary>
    /// Calls the API's <c>/auth/me</c>, <c>/restapi/spaces</c>, and
    /// <c>/restapi/invites</c> endpoints. Attaches the bearer token per request
    /// (never mutating shared <see cref="HttpClient.DefaultRequestHeaders"/> so
    /// concurrent calls like <c>Task.WhenAll(GetMeAsync(), GetSpacesAsync())</c>
    /// stay race-free), and every failure returns a structured result instead
    /// of throwing out of a Blazor event handler.
    /// </summary>
    public class SpaceService
    {
        private const string MeRoute = "auth/me";
        private const string SpacesRoute = "restapi/spaces";
        private const string InvitesRoute = "restapi/invites";

        private readonly HttpClient _http;
        private readonly ApiTokenAccessor _tokens;

        public SpaceService(HttpClient http, ApiTokenAccessor tokens)
        {
            _http = http;
            _tokens = tokens;
        }

        private async Task<HttpRequestMessage> CreateRequestAsync(
            HttpMethod method,
            string url,
            HttpContent? content = null)
        {
            var request = new HttpRequestMessage(method, url) { Content = content };

            if (await _tokens.GetTokenAsync() is { Length: > 0 } token)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            return request;
        }

        public Task<SpaceResult<MeDto>> GetMeAsync(CancellationToken ct = default) =>
            SendAsync<MeDto>(HttpMethod.Get, MeRoute, content: null, ct);

        public Task<SpaceResult<MeDto>> UpdateDisplayNameAsync(string displayName, CancellationToken ct = default) =>
            SendAsync<MeDto>(HttpMethod.Put, MeRoute, JsonContent.Create(new UpdateMeRequest(displayName)), ct);

        public Task<SpaceResult<List<SpaceDto>>> GetSpacesAsync(CancellationToken ct = default) =>
            SendAsync<List<SpaceDto>>(HttpMethod.Get, SpacesRoute, content: null, ct);

        public Task<SpaceResult<SpaceDto>> CreateSpaceAsync(string name, CancellationToken ct = default) =>
            SendAsync<SpaceDto>(HttpMethod.Post, SpacesRoute, JsonContent.Create(new CreateSpaceRequest(name)), ct);

        public Task<SpaceResult<SpaceDto>> RenameSpaceAsync(
            long spaceId,
            string name,
            int version,
            CancellationToken ct = default) =>
            SendAsync<SpaceDto>(
                HttpMethod.Put,
                $"{SpacesRoute}/{spaceId}",
                JsonContent.Create(new RenameSpaceRequest(name, version)),
                ct);

        public async Task<LeaveSpaceResult> LeaveSpaceAsync(
            long spaceId,
            bool confirmDelete = false,
            CancellationToken ct = default)
        {
            try
            {
                using var request = await CreateRequestAsync(
                    HttpMethod.Post,
                    $"{SpacesRoute}/{spaceId}/leave",
                    JsonContent.Create(new LeaveSpaceRequest(confirmDelete)));
                using var response = await _http.SendAsync(request, ct);

                if (response.IsSuccessStatusCode)
                {
                    return new LeaveSpaceResult(true, response.StatusCode, null, null);
                }

                var body = await response.Content.ReadAsStringAsync(ct);

                if (response.StatusCode == HttpStatusCode.Conflict
                    && TryParseLeaveSpaceConflict(body, out var conflict))
                {
                    return new LeaveSpaceResult(false, response.StatusCode, conflict, conflict!.Message);
                }

                return new LeaveSpaceResult(false, response.StatusCode, null, ExtractErrorMessage(body));
            }
            catch (HttpRequestException)
            {
                return new LeaveSpaceResult(false, null, null, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new LeaveSpaceResult(false, null, null, null);
            }
        }

        public Task<SpaceResult<List<SpaceInviteDto>>> GetInvitesAsync(long spaceId, CancellationToken ct = default) =>
            SendAsync<List<SpaceInviteDto>>(HttpMethod.Get, $"{SpacesRoute}/{spaceId}/invites", content: null, ct);

        public Task<SpaceResult<CreatedInviteDto>> CreateInviteAsync(long spaceId, CancellationToken ct = default) =>
            SendAsync<CreatedInviteDto>(HttpMethod.Post, $"{SpacesRoute}/{spaceId}/invites", content: null, ct);

        public Task<SpaceResult<bool>> CancelInviteAsync(
            long spaceId,
            long inviteId,
            CancellationToken ct = default) =>
            SendAsync<bool>(HttpMethod.Delete, $"{SpacesRoute}/{spaceId}/invites/{inviteId}", content: null, ct);

        public Task<SpaceResult<InvitePreviewDto>> PreviewInviteAsync(string token, CancellationToken ct = default) =>
            SendAsync<InvitePreviewDto>(
                HttpMethod.Get,
                $"{InvitesRoute}/{Uri.EscapeDataString(token)}",
                content: null,
                ct);

        public Task<SpaceResult<JoinSpaceResult>> JoinInviteAsync(string token, CancellationToken ct = default) =>
            SendAsync<JoinSpaceResult>(
                HttpMethod.Post,
                $"{InvitesRoute}/{Uri.EscapeDataString(token)}/join",
                content: null,
                ct);

        private async Task<SpaceResult<T>> SendAsync<T>(
            HttpMethod method,
            string url,
            HttpContent? content,
            CancellationToken ct)
        {
            try
            {
                using var request = await CreateRequestAsync(method, url, content);
                using var response = await _http.SendAsync(request, ct);

                if (!response.IsSuccessStatusCode)
                {
                    if (response.StatusCode == HttpStatusCode.PaymentRequired)
                    {
                        var quota = await QuotaError.TryReadAsync(response, ct);
                        return new SpaceResult<T>(false, default, response.StatusCode, quota?.Message, quota);
                    }

                    var body = await response.Content.ReadAsStringAsync(ct);
                    return new SpaceResult<T>(false, default, response.StatusCode, ExtractErrorMessage(body));
                }

                if (response.StatusCode == HttpStatusCode.NoContent)
                {
                    return new SpaceResult<T>(true, default, response.StatusCode, null);
                }

                try
                {
                    var value = await response.Content.ReadFromJsonAsync<T>(ct);
                    return new SpaceResult<T>(value is not null, value, response.StatusCode, null);
                }
                catch (Exception ex) when (ex is JsonException or NotSupportedException)
                {
                    return new SpaceResult<T>(false, default, response.StatusCode, null);
                }
            }
            catch (HttpRequestException)
            {
                return new SpaceResult<T>(false, default, null, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new SpaceResult<T>(false, default, null, null);
            }
        }

        private static bool TryParseLeaveSpaceConflict(string body, out LeaveSpaceConflict? conflict)
        {
            conflict = null;
            var trimmed = body.Trim();
            if (!trimmed.StartsWith('{'))
            {
                return false;
            }

            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }

                // Only treat a 409 as a last-member delete confirmation when
                // the payload explicitly carries billCount and expenseCount;
                // ProblemDetails conflicts (e.g. SettleBeforeLeaving) must fall
                // through to ExtractErrorMessage instead.
                if (!TryGetInt32(root, "billCount", "BillCount", out var billCount)
                    || !TryGetInt32(root, "expenseCount", "ExpenseCount", out var expenseCount))
                {
                    return false;
                }

                var message = TryGetString(root, "message", "Message");
                if (string.IsNullOrWhiteSpace(message))
                {
                    return false;
                }

                conflict = new LeaveSpaceConflict(billCount, expenseCount, message);
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryGetInt32(JsonElement root, string camelName, string pascalName, out int value)
        {
            if ((root.TryGetProperty(camelName, out var prop) || root.TryGetProperty(pascalName, out prop))
                && prop.ValueKind == JsonValueKind.Number
                && prop.TryGetInt32(out value))
            {
                return true;
            }

            value = 0;
            return false;
        }

        private static string? TryGetString(JsonElement root, string camelName, string pascalName)
        {
            if ((root.TryGetProperty(camelName, out var prop) || root.TryGetProperty(pascalName, out prop))
                && prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }

            return null;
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
                    return JsonSerializer.Deserialize<string>(trimmed);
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
            }

            return null;
        }
    }
}
