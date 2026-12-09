namespace BillsMinimalApi.Contracts;

/// <summary>
/// The Spending page's figures for one month, plus what is still pending on
/// credit across every month.
/// <para>
/// Pending ignores the month on purpose: "how much is pending" is read as "what
/// do I still owe on my cards", and that does not reset on the first.
/// </para>
/// </summary>
public sealed class ExpenseSummary
{
    /// <summary>The first of the month these figures cover, midnight UTC.</summary>
    public DateTime Month { get; set; }

    public decimal Spent { get; set; }

    /// <summary>Purchases in the month, bill payments included.</summary>
    public int Count { get; set; }

    public decimal PendingTotal { get; set; }

    public int PendingCount { get; set; }

    /// <summary>One row per category the month touched. Unordered — rank with
    /// <see cref="CategoryRanking.Build"/>.</summary>
    public List<CategoryTotal> Categories { get; set; } = new();
}

public sealed class CategoryTotal
{
    public SpendingCategory Category { get; set; }

    public decimal Total { get; set; }

    public int Count { get; set; }
}
