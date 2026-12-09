using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Queries;

/// <summary>
/// The Spending page's figures, computed in Postgres: one GROUP BY for the
/// month's categories, from which the month's total and count are summed, and
/// one pass over everything still pending.
/// </summary>
public static class ExpenseSummaryBuilder
{
    public static async Task<ExpenseSummary> BuildAsync(
        AppDbContext db,
        DateTime month,
        CancellationToken cancellationToken)
    {
        var categories = await db.Expenses
            .AsNoTracking()
            .InMonth(month)
            .GroupBy(e => e.Category)
            .Select(g => new CategoryTotal
            {
                Category = g.Key,
                Total = g.Sum(e => e.Total),
                Count = g.Count(),
            })
            .ToListAsync(cancellationToken);

        var pending = db.Expenses.AsNoTracking().Where(e => !e.Paid);

        return new ExpenseSummary
        {
            Month = ExpenseQuery.MonthOf(month),

            // Derived from the category rows rather than queried again, so the
            // headline can never disagree with the breakdown beneath it.
            Spent = categories.Sum(c => c.Total),
            Count = categories.Sum(c => c.Count),

            PendingTotal = await pending.SumAsync(e => e.Total, cancellationToken),
            PendingCount = await pending.CountAsync(cancellationToken),
            Categories = categories,
        };
    }
}
