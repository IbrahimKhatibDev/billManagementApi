using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Services;

/// <summary>Outcome of one billing or Stripe session API call.</summary>
public sealed record BillingResult<T>(
    bool Success,
    T? Value,
    HttpStatusCode? Status,
    string? Message)
{
    public bool IsUnauthorized => Status == HttpStatusCode.Unauthorized;

    public bool IsNotFound => Status == HttpStatusCode.NotFound;

    public bool IsConflict => Status == HttpStatusCode.Conflict;

    public bool IsServiceUnavailable => Status == HttpStatusCode.ServiceUnavailable;

    public string ToMessage(string fallback) => Message ?? Status switch
    {
        HttpStatusCode.Unauthorized => "Your session has expired. Reload the page to sign in again.",
        HttpStatusCode.Forbidden => "This account cannot manage billing.",
        HttpStatusCode.Conflict => "You already have an active Pro subscription.",
        HttpStatusCode.ServiceUnavailable => "Billing isn't set up on this server yet.",
        HttpStatusCode.TooManyRequests => "Too many requests right now — wait a moment and try again.",
        HttpStatusCode.NotFound => "That checkout session could not be found.",
        HttpStatusCode.BadRequest => fallback,
        _ => fallback,
    };
}

/// <summary>
/// Calls the API's <c>/restapi/billing</c> endpoints. Attaches the bearer token
/// per <see cref="HttpRequestMessage"/> (never mutating shared
/// <see cref="HttpClient.DefaultRequestHeaders"/>), and returns structured
/// results instead of throwing out of Blazor event handlers.
/// </summary>
public class BillingService
{
    private const string BillingRoute = "restapi/billing";
    private const string CheckoutRoute = BillingRoute + "/checkout";
    private const string PortalRoute = BillingRoute + "/portal";
    private const string SyncRoute = CheckoutRoute + "/sync";

    private readonly HttpClient _http;
    private readonly ApiTokenAccessor _tokens;

    public BillingService(HttpClient http, ApiTokenAccessor tokens)
    {
        _http = http;
        _tokens = tokens;
    }

    public Task<BillingResult<BillingOverviewDto>> GetOverviewAsync(CancellationToken ct = default) =>
        SendAsync<BillingOverviewDto>(HttpMethod.Get, BillingRoute, content: null, ct);

    public async Task<BillingResult<BillingRedirectDto>> StartCheckoutAsync(CancellationToken ct = default)
    {
        var result = await SendAsync<BillingRedirectDto>(HttpMethod.Post, CheckoutRoute, content: null, ct);
        return ValidateRedirect(result);
    }

    public async Task<BillingResult<BillingRedirectDto>> OpenPortalAsync(CancellationToken ct = default)
    {
        var result = await SendAsync<BillingRedirectDto>(HttpMethod.Post, PortalRoute, content: null, ct);
        return ValidateRedirect(result);
    }

    public Task<BillingResult<BillingOverviewDto>> SyncCheckoutAsync(
        string sessionId,
        CancellationToken ct = default) =>
        SendAsync<BillingOverviewDto>(
            HttpMethod.Post,
            SyncRoute,
            JsonContent.Create(new SyncCheckoutRequest(sessionId)),
            ct);

    private static BillingResult<BillingRedirectDto> ValidateRedirect(BillingResult<BillingRedirectDto> result)
    {
        if (!result.Success)
        {
            return result;
        }

        var url = result.Value?.Url;
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return new BillingResult<BillingRedirectDto>(
                false,
                null,
                result.Status,
                "The server did not return a valid billing redirect link.");
        }

        return result;
    }

    private async Task<HttpRequestMessage> CreateRequestAsync(
        HttpMethod method,
        string url,
        HttpContent? content)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };

        if (await _tokens.GetTokenAsync() is { Length: > 0 } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    private async Task<BillingResult<T>> SendAsync<T>(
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
                var message = await BillService.ReadMessageAsync(response, ct);
                return new BillingResult<T>(false, default, response.StatusCode, message);
            }

            try
            {
                var value = await response.Content.ReadFromJsonAsync<T>(ct);
                return new BillingResult<T>(value is not null, value, response.StatusCode, null);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                return new BillingResult<T>(false, default, response.StatusCode, null);
            }
        }
        catch (HttpRequestException ex)
        {
            return new BillingResult<T>(false, default, ex.StatusCode, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new BillingResult<T>(false, default, null, null);
        }
    }
}
