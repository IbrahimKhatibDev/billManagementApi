using System.Net;
using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Services;

/// <summary>
/// Structured representation of an HTTP 402 Payment Required quota refusal
/// returned by the API's <c>QuotaResults.Exceeded</c>.
/// </summary>
public sealed record QuotaError(
    string Code,
    string Message,
    bool UpgradeAvailable,
    long? Limit,
    long? Used)
{
    public string BillingHref => UpgradeSlug switch
    {
        { Length: > 0 } slug => $"billing?upgrade={Uri.EscapeDataString(slug)}",
        _ => "billing",
    };

    private string? UpgradeSlug => Code switch
    {
        QuotaErrorCodes.CsvExportProOnly => "csv_export",
        QuotaErrorCodes.ReceiptScanLimit => "receipt_scans",
        QuotaErrorCodes.PhotoStorageLimit => "photo_storage",
        QuotaErrorCodes.SharedSpaceLimit => "shared_spaces",
        QuotaErrorCodes.SpaceMemberLimit => "space_members",
        QuotaErrorCodes.BankAccountLimit => "bank_accounts",
        _ when !string.IsNullOrWhiteSpace(Code) => Code,
        _ => null,
    };

    public static async Task<QuotaError?> TryReadAsync(
        HttpResponseMessage response,
        CancellationToken ct = default)
    {
        if (response.StatusCode != HttpStatusCode.PaymentRequired)
        {
            return null;
        }

        string body;
        try
        {
            body = (await response.Content.ReadAsStringAsync(ct)).Trim();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or ObjectDisposedException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }

        return TryParse(body);
    }

    internal static QuotaError? TryParse(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        var trimmed = body.Trim();
        if (!trimmed.StartsWith('{'))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var code = TryGetString(root, "code", "Code");
            var message = TryGetString(root, "detail", "Detail")
                ?? TryGetString(root, "message", "Message")
                ?? TryGetString(root, "title", "Title");

            if (string.IsNullOrWhiteSpace(code) && string.IsNullOrWhiteSpace(message))
            {
                return null;
            }

            var upgradeAvailable = TryGetBool(root, "upgradeAvailable", "UpgradeAvailable") ?? false;
            var limit = TryGetInt64(root, "limit", "Limit");
            var used = TryGetInt64(root, "used", "Used");

            return new QuotaError(
                code ?? string.Empty,
                message ?? "You've reached a plan limit.",
                upgradeAvailable,
                limit,
                used);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TryGetString(JsonElement root, string camelName, string pascalName)
    {
        if ((root.TryGetProperty(camelName, out var prop) || root.TryGetProperty(pascalName, out prop))
            && prop.ValueKind == JsonValueKind.String)
        {
            var value = prop.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        return null;
    }

    private static bool? TryGetBool(JsonElement root, string camelName, string pascalName)
    {
        if (root.TryGetProperty(camelName, out var prop) || root.TryGetProperty(pascalName, out prop))
        {
            if (prop.ValueKind == JsonValueKind.True)
            {
                return true;
            }

            if (prop.ValueKind == JsonValueKind.False)
            {
                return false;
            }
        }

        return null;
    }

    private static long? TryGetInt64(JsonElement root, string camelName, string pascalName)
    {
        if ((root.TryGetProperty(camelName, out var prop) || root.TryGetProperty(pascalName, out prop))
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetInt64(out var value))
        {
            return value;
        }

        return null;
    }
}
