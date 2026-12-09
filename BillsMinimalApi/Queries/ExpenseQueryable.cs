using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Queries;

/// <summary>
/// The filtering behind <c>GET /restapi/expenses</c>, as composable
/// <see cref="IQueryable{T}"/> steps that EF turns into one statement.
/// </summary>
public static class ExpenseQueryable
{
    public static IQueryable<Expense> ApplyFilters(this IQueryable<Expense> expenses, ExpenseQuery query)
    {
        // Search spans every month; otherwise the month is the window.
        expenses = query.IsSearch
            ? expenses.ApplySearch(query.Search!)
            : expenses.InMonth(query.Month);

        if (query.Category is { } category)
        {
            expenses = expenses.Where(e => e.Category == category);
        }

        if (query.PendingOnly)
        {
            expenses = expenses.Where(e => !e.Paid);
        }

        return expenses;
    }

    /// <summary>
    /// The calendar month containing <paramref name="month"/>, as a half-open
    /// range on the bare column so the (OwnerId, Date) index serves it.
    /// </summary>
    public static IQueryable<Expense> InMonth(this IQueryable<Expense> expenses, DateTime month)
    {
        var start = ExpenseQuery.MonthOf(month);
        var end = start.AddMonths(1);

        return expenses.Where(e => e.Date >= start && e.Date < end);
    }

    /// <summary>
    /// The store or any item, case-insensitively — so "printer ink" finds the
    /// receipt it was on even when the store was a supermarket.
    /// </summary>
    public static IQueryable<Expense> ApplySearch(this IQueryable<Expense> expenses, string search)
    {
        var pattern = LikePattern.Contains(search);

        return expenses.Where(e =>
            EF.Functions.ILike(e.Merchant, pattern, LikePattern.EscapeCharacter)
            || e.Items.Any(i => EF.Functions.ILike(i.Name, pattern, LikePattern.EscapeCharacter)));
    }

    /// <summary>Newest first, with the id as a tiebreak so two purchases on one
    /// day always come back in the same order.</summary>
    public static IOrderedQueryable<Expense> Newest(this IQueryable<Expense> expenses) =>
        expenses.OrderByDescending(e => e.Date).ThenByDescending(e => e.Id);
}
