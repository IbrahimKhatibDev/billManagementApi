using System.Globalization;

namespace BillsMinimalApi.Contracts;

/// <summary>
/// What the form says when a receipt's items do not add up to its total.
/// </summary>
public static class ItemsHint
{
    /// <returns>Null when there are no items or they add up exactly.</returns>
    public static string? Describe(decimal total, IEnumerable<decimal>? itemAmounts)
    {
        var amounts = itemAmounts?.ToList() ?? new List<decimal>();

        if (amounts.Count == 0)
        {
            return null;
        }

        var sum = amounts.Sum();
        var gap = total - sum;

        if (gap == 0m)
        {
            return null;
        }

        // Invariant with a literal "$": this project has no culture of its own,
        // and "¤" is what the invariant culture's currency format would print.
        return string.Format(
            CultureInfo.InvariantCulture,
            "Items add up to ${0:N2} — ${1:N2} {2} the total",
            sum,
            Math.Abs(gap),
            gap > 0m ? "short of" : "over");
    }
}
