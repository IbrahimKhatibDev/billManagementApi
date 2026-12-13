namespace BillsMinimalApi.Billing;

/// <summary>
/// Builds consistent HTTP 402 Payment Required <see cref="Microsoft.AspNetCore.Mvc.ProblemDetails"/>
/// responses carrying machine-readable quota metadata for the UI.
/// </summary>
public static class QuotaResults
{
    public static IResult Exceeded(
        string code,
        string detail,
        bool upgradeAvailable,
        long? limit = null,
        long? used = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);

        var extensions = new Dictionary<string, object?>
        {
            ["code"] = code,
            ["upgradeAvailable"] = upgradeAvailable,
        };

        if (limit.HasValue)
        {
            extensions["limit"] = limit.Value;
        }

        if (used.HasValue)
        {
            extensions["used"] = used.Value;
        }

        return Results.Problem(
            title: "Plan limit reached",
            detail: detail,
            statusCode: StatusCodes.Status402PaymentRequired,
            extensions: extensions);
    }
}
