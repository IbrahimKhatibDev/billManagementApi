using BillsMinimalApi.Data;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Queries;

/// <summary>
/// Which photos each expense has, as ids only. A projection on purpose: the
/// image bytes stay in the database, so filling <c>photoIds</c> on a month of
/// expenses costs one small query and not a megabyte per receipt.
/// </summary>
public static class ReceiptPhotoQueryable
{
    /// <summary>Photo ids keyed by expense id, each expense's in receipt
    /// order. An expense with no photos is simply not a key — and indexing an
    /// <see cref="ILookup{TKey,TElement}"/> by a missing key gives an empty
    /// sequence, not an exception.</summary>
    public static async Task<ILookup<long, long>> PhotoIdsByExpenseAsync(
        this AppDbContext db,
        IReadOnlyCollection<long> expenseIds,
        CancellationToken cancellationToken = default)
    {
        if (expenseIds.Count == 0)
        {
            return Enumerable.Empty<long>().ToLookup(id => id);
        }

        var rows = await db.ReceiptPhotos
            .AsNoTracking()
            .Where(p => expenseIds.Contains(p.ExpenseId))
            .OrderBy(p => p.Position)
            .Select(p => new { p.ExpenseId, p.Id })
            .ToListAsync(cancellationToken);

        return rows.ToLookup(row => row.ExpenseId, row => row.Id);
    }

    /// <summary>One expense's photo ids, in receipt order.</summary>
    public static async Task<long[]> PhotoIdsOfAsync(
        this AppDbContext db,
        long expenseId,
        CancellationToken cancellationToken = default) =>
        await db.ReceiptPhotos
            .AsNoTracking()
            .Where(p => p.ExpenseId == expenseId)
            .OrderBy(p => p.Position)
            .Select(p => p.Id)
            .ToArrayAsync(cancellationToken);
}
