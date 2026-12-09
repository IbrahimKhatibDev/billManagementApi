namespace BillsMinimalApi.Contracts;

public sealed class MarkPaidRequest
{
    /// <summary>A bound on one request's work. A whole bank import is a few
    /// hundred rows; a thousand is room to spare, not an invitation.</summary>
    public const int MaxIds = 1000;

    public List<long> Ids { get; set; } = new();
}
