namespace BillsMinimalApi.Contracts;

/// <param name="SharePercent">This category's part of the month, 0–100.</param>
public sealed record CategoryShare(
    SpendingCategory Category,
    decimal Total,
    int Count,
    double SharePercent)
{
    public string Name => Category.DisplayName();
}

/// <summary>
/// Per-category totals → a ranking, most expensive first. Here rather than in
/// the component because empty months, ties and zero totals are worth testing
/// without a renderer in the way.
/// </summary>
public static class CategoryRanking
{
    public static List<CategoryShare> Build(IEnumerable<CategoryTotal>? totals)
    {
        var spent = (totals ?? Enumerable.Empty<CategoryTotal>())
            .Where(t => t.Total > 0m)
            .ToList();

        // The denominator is the rows themselves, so the shares sum to 100
        // whatever rounding the server's own total went through.
        var sum = spent.Sum(t => t.Total);

        if (sum <= 0m)
        {
            return new List<CategoryShare>();
        }

        return spent
            .OrderByDescending(t => t.Total)
            .ThenBy(t => PickerOrder(t.Category))
            .Select(t => new CategoryShare(
                t.Category,
                t.Total,
                t.Count,
                (double)(t.Total / sum) * 100d))
            .ToList();
    }

    private static int PickerOrder(SpendingCategory category)
    {
        for (var i = 0; i < SpendingCategories.All.Count; i++)
        {
            if (SpendingCategories.All[i] == category)
            {
                return i;
            }
        }

        return int.MaxValue;
    }
}
