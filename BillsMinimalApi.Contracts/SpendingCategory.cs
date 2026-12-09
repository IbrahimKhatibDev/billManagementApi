namespace BillsMinimalApi.Contracts;

/// <summary>
/// What a purchase or a bill was for. A fixed list on purpose: there is no
/// settings screen, and the receipt reader that comes later needs a known set to
/// choose from.
/// <para>
/// Stored in Postgres as the member <em>name</em>, so the numbers below can be
/// reordered or added to without re-filing a single row. They do cross the wire
/// as numbers, like every other enum in this API.
/// </para>
/// </summary>
public enum SpendingCategory
{
    // Zero, so anything that leaves the category out — an old client, a bill
    // posted without one, a default(Expense) — lands in Other rather than being
    // silently filed as the first real category.
    Other = 0,
    Groceries,
    Dining,
    GasTransport,
    Shopping,
    Household,
    Health,
    Entertainment,
    Travel,
    Housing,
    Utilities,
    Subscriptions,
    Insurance,
}

public static class SpendingCategories
{
    /// <summary>Picker order: the everyday categories first, the ones bills
    /// mostly land in after them, and Other last.</summary>
    public static IReadOnlyList<SpendingCategory> All { get; } = new[]
    {
        SpendingCategory.Groceries,
        SpendingCategory.Dining,
        SpendingCategory.GasTransport,
        SpendingCategory.Shopping,
        SpendingCategory.Household,
        SpendingCategory.Health,
        SpendingCategory.Entertainment,
        SpendingCategory.Travel,
        SpendingCategory.Housing,
        SpendingCategory.Utilities,
        SpendingCategory.Subscriptions,
        SpendingCategory.Insurance,
        SpendingCategory.Other,
    };

    public static string DisplayName(this SpendingCategory category) => category switch
    {
        SpendingCategory.Groceries => "Groceries",
        SpendingCategory.Dining => "Dining",
        SpendingCategory.GasTransport => "Gas & Transport",
        SpendingCategory.Shopping => "Shopping",
        SpendingCategory.Household => "Household",
        SpendingCategory.Health => "Health",
        SpendingCategory.Entertainment => "Entertainment",
        SpendingCategory.Travel => "Travel",
        SpendingCategory.Housing => "Housing",
        SpendingCategory.Utilities => "Utilities",
        SpendingCategory.Subscriptions => "Subscriptions",
        SpendingCategory.Insurance => "Insurance",
        SpendingCategory.Other => "Other",
        _ => category.ToString(),
    };

    /// <summary>
    /// Reads a member name from a query string or a form. Letters only, so "3"
    /// is refused rather than read as whichever member happens to be number 3 —
    /// <see cref="Enum.TryParse{TEnum}(string?, bool, out TEnum)"/> would accept it.
    /// </summary>
    public static bool TryParse(string? value, out SpendingCategory category)
    {
        category = SpendingCategory.Other;

        var trimmed = value?.Trim();

        if (string.IsNullOrEmpty(trimmed) || !trimmed.All(char.IsLetter))
        {
            return false;
        }

        if (Enum.TryParse(trimmed, ignoreCase: true, out SpendingCategory parsed)
            && Enum.IsDefined(parsed))
        {
            category = parsed;
            return true;
        }

        return false;
    }
}
