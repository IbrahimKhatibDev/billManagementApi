using System.Globalization;

namespace BillsMinimalApi.Contracts;

/// <summary>
/// Everything <c>GET /restapi/expenses</c> accepts. Two modes: a month, or —
/// when <see cref="Search"/> has text — every month, newest first, capped at
/// <see cref="SearchCap"/>. Category and pending filter in both.
/// <para>
/// Every parser falls back instead of throwing, as <see cref="BillQuery"/>'s do:
/// these values come straight off a URL.
/// </para>
/// </summary>
public sealed record ExpenseQuery(
    DateTime Month,
    string? Search,
    SpendingCategory? Category,
    bool PendingOnly)
{
    /// <summary>The most rows a search returns. A month is not capped — it is
    /// bounded by being a month.</summary>
    public const int SearchCap = 200;

    public bool IsSearch => !string.IsNullOrWhiteSpace(Search);

    /// <summary>The first of <paramref name="date"/>'s month, midnight UTC.</summary>
    public static DateTime MonthOf(DateTime date) =>
        new(date.Year, date.Month, 1, 0, 0, 0, DateTimeKind.Utc);

    public static ExpenseQuery Parse(
        string? month,
        string? search,
        string? category,
        string? pending,
        DateTime today) =>
        new(
            Month: ParseMonth(month, today),
            Search: string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            Category: SpendingCategories.TryParse(category, out var parsed) ? parsed : null,
            PendingOnly: string.Equals(pending, "true", StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads <c>yyyy-MM</c>; anything else is the current month.</summary>
    public static DateTime ParseMonth(string? value, DateTime today) =>
        DateTime.TryParseExact(
            value,
            "yyyy-MM",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var parsed)
            ? MonthOf(parsed)
            : MonthOf(today);

    /// <summary>Written next to the parser so the two cannot drift.</summary>
    public string ToQueryString()
    {
        var parts = new List<string>
        {
            $"month={Month.ToString("yyyy-MM", CultureInfo.InvariantCulture)}",
        };

        if (!string.IsNullOrWhiteSpace(Search))
        {
            parts.Add($"search={Uri.EscapeDataString(Search)}");
        }

        if (Category is { } category)
        {
            parts.Add($"category={category}");
        }

        if (PendingOnly)
        {
            parts.Add("pending=true");
        }

        return string.Join("&", parts);
    }
}
