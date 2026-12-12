using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Spaces;

/// <summary>
/// Result of validating and normalizing a split participant list.
/// </summary>
public readonly record struct SplitResolution(List<string>? UserIds, string? Error);

/// <summary>
/// Result of validating and resolving a payer user ID.
/// </summary>
public readonly record struct PayerResolution(string? UserId, string? Error);

/// <summary>
/// Shared-space split validation, payer resolution, departed-member financial
/// lock checks, and batched split-row queries and sync helpers.
/// </summary>
public static class SplitRules
{
    public const string PersonalSplitsNotAllowed = "Splits are only supported in shared spaces.";
    public const string NonMemberSplit = "Every person in the split must be a member of this space.";
    public const string NonMemberPayer = "The payer must be a member of this space.";
    public const string PersonalForeignPayer = "Cannot assign another user as payer in Personal space.";

    /// <summary>
    /// Acquires the transaction-scoped PostgreSQL advisory lock
    /// (<c>space:{spaceId}</c>) shared across leave, join, settlement,
    /// catch-up, and shared-space bill/expense writes.
    /// </summary>
    public static Task AcquireSpaceLockAsync(
        AppDbContext db,
        long spaceId,
        CancellationToken cancellationToken = default)
    {
        var lockKey = FormattableString.Invariant($"space:{spaceId}");
        return db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
            cancellationToken);
    }

    /// <summary>
    /// Acquires transaction-scoped PostgreSQL advisory locks for all distinct
    /// <paramref name="spaceIds"/> in ascending ID order to prevent deadlocks
    /// on multi-space operations (such as shared-to-shared moves or bank imports).
    /// </summary>
    public static async Task AcquireSpaceLocksAsync(
        AppDbContext db,
        IEnumerable<long> spaceIds,
        CancellationToken cancellationToken = default)
    {
        foreach (var spaceId in spaceIds.Distinct().OrderBy(id => id))
        {
            await AcquireSpaceLockAsync(db, spaceId, cancellationToken);
        }
    }

    public static async Task<HashSet<string>> LoadMemberIdsAsync(
        AppDbContext db,
        long spaceId,
        CancellationToken cancellationToken = default)
    {
        var ids = await db.SpaceMembers
            .AsNoTracking()
            .Where(m => m.SpaceId == spaceId)
            .Select(m => m.UserId)
            .ToListAsync(cancellationToken);

        return ids.ToHashSet(StringComparer.Ordinal);
    }

    public static async Task<Dictionary<long, List<string>>> LoadBillSplitsAsync(
        AppDbContext db,
        IReadOnlyCollection<long> billIds,
        CancellationToken cancellationToken = default)
    {
        if (billIds.Count == 0)
        {
            return new Dictionary<long, List<string>>();
        }

        var rows = await db.BillSplits
            .AsNoTracking()
            .Where(s => billIds.Contains(s.BillId))
            .Select(s => new { s.BillId, s.UserId })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(r => r.BillId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(r => r.UserId).OrderBy(id => id, StringComparer.Ordinal).ToList());
    }

    public static async Task<List<string>> LoadBillSplitsAsync(
        AppDbContext db,
        long billId,
        CancellationToken cancellationToken = default)
    {
        var ids = await db.BillSplits
            .AsNoTracking()
            .Where(s => s.BillId == billId)
            .Select(s => s.UserId)
            .ToListAsync(cancellationToken);

        ids.Sort(StringComparer.Ordinal);
        return ids;
    }

    public static async Task<Dictionary<long, List<string>>> LoadExpenseSplitsAsync(
        AppDbContext db,
        IReadOnlyCollection<long> expenseIds,
        CancellationToken cancellationToken = default)
    {
        if (expenseIds.Count == 0)
        {
            return new Dictionary<long, List<string>>();
        }

        var rows = await db.ExpenseSplits
            .AsNoTracking()
            .Where(s => expenseIds.Contains(s.ExpenseId))
            .Select(s => new { s.ExpenseId, s.UserId })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(r => r.ExpenseId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(r => r.UserId).OrderBy(id => id, StringComparer.Ordinal).ToList());
    }

    public static async Task<List<string>> LoadExpenseSplitsAsync(
        AppDbContext db,
        long expenseId,
        CancellationToken cancellationToken = default)
    {
        var ids = await db.ExpenseSplits
            .AsNoTracking()
            .Where(s => s.ExpenseId == expenseId)
            .Select(s => s.UserId)
            .ToListAsync(cancellationToken);

        ids.Sort(StringComparer.Ordinal);
        return ids;
    }

    public static async Task<SplitResolution> ResolveCreateSplitsAsync(
        AppDbContext db,
        long spaceId,
        bool isPersonal,
        List<string>? requestedSplitIds,
        CancellationToken cancellationToken = default)
    {
        if (isPersonal)
        {
            return ResolveCreateSplits(new HashSet<string>(StringComparer.Ordinal), isPersonal: true, requestedSplitIds);
        }

        var memberIds = await LoadMemberIdsAsync(db, spaceId, cancellationToken);
        return ResolveCreateSplits(memberIds, isPersonal: false, requestedSplitIds);
    }

    public static SplitResolution ResolveCreateSplits(
        IReadOnlySet<string> currentMemberIds,
        bool isPersonal,
        List<string>? requestedSplitIds)
    {
        if (isPersonal)
        {
            if (requestedSplitIds is { Count: > 0 })
            {
                return new SplitResolution(null, PersonalSplitsNotAllowed);
            }

            return new SplitResolution(new List<string>(), null);
        }

        if (requestedSplitIds is null)
        {
            var all = currentMemberIds.OrderBy(id => id, StringComparer.Ordinal).ToList();
            if (all.Count == 0)
            {
                return new SplitResolution(null, SpaceMessages.EmptySplit);
            }

            return new SplitResolution(all, null);
        }

        if (requestedSplitIds.Count == 0)
        {
            return new SplitResolution(null, SpaceMessages.EmptySplit);
        }

        var normalized = new List<string>(requestedSplitIds.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawId in requestedSplitIds)
        {
            if (string.IsNullOrWhiteSpace(rawId) || !currentMemberIds.Contains(rawId))
            {
                return new SplitResolution(null, NonMemberSplit);
            }

            if (seen.Add(rawId))
            {
                normalized.Add(rawId);
            }
        }

        normalized.Sort(StringComparer.Ordinal);
        return new SplitResolution(normalized, null);
    }

    public static async Task<PayerResolution> ResolvePayerAsync(
        AppDbContext db,
        long spaceId,
        bool isPersonal,
        string? requestedPayerId,
        string fallbackUserId,
        CancellationToken cancellationToken = default)
    {
        if (isPersonal)
        {
            return ResolvePayer(new HashSet<string>(StringComparer.Ordinal), isPersonal: true, requestedPayerId, fallbackUserId);
        }

        var memberIds = await LoadMemberIdsAsync(db, spaceId, cancellationToken);
        return ResolvePayer(memberIds, isPersonal: false, requestedPayerId, fallbackUserId);
    }

    public static PayerResolution ResolvePayer(
        IReadOnlySet<string> currentMemberIds,
        bool isPersonal,
        string? requestedPayerId,
        string fallbackUserId)
    {
        if (isPersonal)
        {
            if (!string.IsNullOrEmpty(requestedPayerId)
                && !string.Equals(requestedPayerId, fallbackUserId, StringComparison.Ordinal))
            {
                return new PayerResolution(null, PersonalForeignPayer);
            }

            return new PayerResolution(fallbackUserId, null);
        }

        if (string.IsNullOrEmpty(requestedPayerId))
        {
            if (!currentMemberIds.Contains(fallbackUserId))
            {
                return new PayerResolution(null, NonMemberPayer);
            }

            return new PayerResolution(fallbackUserId, null);
        }

        if (!currentMemberIds.Contains(requestedPayerId))
        {
            return new PayerResolution(null, NonMemberPayer);
        }

        return new PayerResolution(requestedPayerId, null);
    }

    /// <summary>
    /// True when the item's payer or any split participant is no longer in
    /// <paramref name="currentMemberIds"/>. Callers apply this to shared-space
    /// expenses and paid bills only.
    /// </summary>
    public static bool IsLockedByFormerMember(
        IReadOnlySet<string> currentMemberIds,
        string? paidByUserId,
        IReadOnlyCollection<string>? splitUserIds)
    {
        if (!string.IsNullOrEmpty(paidByUserId) && !currentMemberIds.Contains(paidByUserId))
        {
            return true;
        }

        if (splitUserIds is not null)
        {
            foreach (var uid in splitUserIds)
            {
                if (!currentMemberIds.Contains(uid))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static bool SameUserSet(IEnumerable<string> first, IEnumerable<string> second)
    {
        var left = first.ToHashSet(StringComparer.Ordinal);
        var right = second.ToHashSet(StringComparer.Ordinal);
        return left.SetEquals(right);
    }

    public static void AddBillSplits(AppDbContext db, long billId, IReadOnlyCollection<string> userIds)
    {
        foreach (var uid in userIds)
        {
            db.BillSplits.Add(new BillSplit { BillId = billId, UserId = uid });
        }
    }

    public static void AddExpenseSplits(AppDbContext db, long expenseId, IReadOnlyCollection<string> userIds)
    {
        foreach (var uid in userIds)
        {
            db.ExpenseSplits.Add(new ExpenseSplit { ExpenseId = expenseId, UserId = uid });
        }
    }

    public static async Task SyncBillSplitsAsync(
        AppDbContext db,
        long billId,
        IReadOnlyCollection<string> targetUserIds,
        CancellationToken cancellationToken = default)
    {
        var existing = await db.BillSplits
            .Where(s => s.BillId == billId)
            .ToListAsync(cancellationToken);

        var targetSet = targetUserIds.ToHashSet(StringComparer.Ordinal);
        var existingSet = new HashSet<string>(StringComparer.Ordinal);

        foreach (var row in existing)
        {
            existingSet.Add(row.UserId);
            if (!targetSet.Contains(row.UserId))
            {
                db.BillSplits.Remove(row);
            }
        }

        foreach (var userId in targetSet)
        {
            if (!existingSet.Contains(userId))
            {
                db.BillSplits.Add(new BillSplit
                {
                    BillId = billId,
                    UserId = userId,
                });
            }
        }
    }

    public static async Task SyncExpenseSplitsAsync(
        AppDbContext db,
        long expenseId,
        IReadOnlyCollection<string> targetUserIds,
        CancellationToken cancellationToken = default)
    {
        var existing = await db.ExpenseSplits
            .Where(s => s.ExpenseId == expenseId)
            .ToListAsync(cancellationToken);

        var targetSet = targetUserIds.ToHashSet(StringComparer.Ordinal);
        var existingSet = new HashSet<string>(StringComparer.Ordinal);

        foreach (var row in existing)
        {
            existingSet.Add(row.UserId);
            if (!targetSet.Contains(row.UserId))
            {
                db.ExpenseSplits.Remove(row);
            }
        }

        foreach (var userId in targetSet)
        {
            if (!existingSet.Contains(userId))
            {
                db.ExpenseSplits.Add(new ExpenseSplit
                {
                    ExpenseId = expenseId,
                    UserId = userId,
                });
            }
        }
    }
}
