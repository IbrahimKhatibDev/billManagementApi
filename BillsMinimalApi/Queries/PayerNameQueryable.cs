using BillsMinimalApi.Data;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Queries;

/// <summary>
/// Batched lookup of <c>AppUser.DisplayName</c> by user id so listing bills or
/// expenses fills <c>PaidByName</c> in at most one small query rather than one
/// per row.
/// </summary>
public static class PayerNameQueryable
{
    public static async Task<Dictionary<string, string>> DisplayNamesByIdAsync(
        this AppDbContext db,
        IEnumerable<string?> userIds,
        CancellationToken cancellationToken = default)
    {
        var ids = userIds
            .Where(id => !string.IsNullOrEmpty(id))
            .Select(id => id!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (ids.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        return await db.Users
            .AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, StringComparer.Ordinal, cancellationToken);
    }

    public static async Task<string?> DisplayNameOfAsync(
        this AppDbContext db,
        string? userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
        {
            return null;
        }

        return await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.DisplayName)
            .SingleOrDefaultAsync(cancellationToken);
    }
}
