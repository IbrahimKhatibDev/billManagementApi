using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using BillsMinimalApi.Queries;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Spaces;

/// <summary>
/// Loads shared-space expenses, splits, and settlements to compute net member
/// balances, suggested settle-ups, and settlement history.
/// <para>
/// Every query bypasses the EF global space filter with
/// <c>IgnoreQueryFilters()</c> and scopes explicitly to <c>spaceId</c>, so the
/// same helpers work both inside space-scoped routes (<c>/restapi/balances</c>)
/// and inside space-management routes (<c>POST /restapi/spaces/{id}/leave</c>,
/// where <c>ICurrentSpace.Id</c> is <c>0</c>).
/// </para>
/// </summary>
public static class SpaceBalances
{
    public static async Task<Dictionary<string, decimal>> ComputeNetAsync(
        AppDbContext db,
        long spaceId,
        CancellationToken cancellationToken = default)
    {
        var memberIds = await db.SpaceMembers
            .AsNoTracking()
            .Where(m => m.SpaceId == spaceId)
            .Select(m => m.UserId)
            .ToListAsync(cancellationToken);

        var (splitExpenses, settlements) = await LoadInputsAsync(db, spaceId, cancellationToken);

        var computed = BalanceCalculator.Compute(
            memberIds,
            splitExpenses,
            settlements.Select(s => new SettlementEntry(s.FromUserId, s.ToUserId, s.Amount)));

        return new Dictionary<string, decimal>(computed, StringComparer.Ordinal);
    }

    public static async Task<BalancesResponse> BuildResponseAsync(
        AppDbContext db,
        long spaceId,
        CancellationToken cancellationToken = default)
    {
        var memberRows = await (
            from m in db.SpaceMembers.AsNoTracking()
            join u in db.Users.AsNoTracking() on m.UserId equals u.Id
            where m.SpaceId == spaceId
            select new
            {
                m.UserId,
                u.DisplayName,
                Email = u.Email ?? string.Empty,
            }
        ).ToListAsync(cancellationToken);

        var sortedMembers = memberRows
            .OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.UserId, StringComparer.Ordinal)
            .ToList();

        var currentMemberIds = sortedMembers
            .Select(m => m.UserId)
            .ToHashSet(StringComparer.Ordinal);

        var (splitExpenses, settlements) = await LoadInputsAsync(db, spaceId, cancellationToken);

        var net = BalanceCalculator.Compute(
            sortedMembers.Select(m => m.UserId),
            splitExpenses,
            settlements.Select(s => new SettlementEntry(s.FromUserId, s.ToUserId, s.Amount)));

        var transfers = SettlementPlanner.Suggest(net);

        var displayNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var member in sortedMembers)
        {
            displayNames[member.UserId] = member.DisplayName;
        }

        // Historical settlements can reference departed members; load their
        // display names so the settlement log still identifies them.
        var missingUserIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in settlements)
        {
            if (!displayNames.ContainsKey(s.FromUserId))
            {
                missingUserIds.Add(s.FromUserId);
            }

            if (!displayNames.ContainsKey(s.ToUserId))
            {
                missingUserIds.Add(s.ToUserId);
            }
        }

        foreach (var t in transfers)
        {
            if (!displayNames.ContainsKey(t.FromUserId))
            {
                missingUserIds.Add(t.FromUserId);
            }

            if (!displayNames.ContainsKey(t.ToUserId))
            {
                missingUserIds.Add(t.ToUserId);
            }
        }

        if (missingUserIds.Count > 0)
        {
            var extraNames = await db.DisplayNamesByIdAsync(missingUserIds, cancellationToken);
            foreach (var (uid, name) in extraNames)
            {
                displayNames[uid] = name;
            }
        }

        string NameOf(string userId) =>
            displayNames.TryGetValue(userId, out var name) ? name : string.Empty;

        var memberDtos = sortedMembers
            .Select(m => new MemberBalanceDto(
                m.UserId,
                m.DisplayName,
                m.Email,
                net.GetValueOrDefault(m.UserId, 0.00m)))
            .ToList();

        var suggestionDtos = transfers
            .Select(t => new SuggestedSettlementDto(
                t.FromUserId,
                NameOf(t.FromUserId),
                t.ToUserId,
                NameOf(t.ToUserId),
                t.Amount))
            .ToList();

        var settlementDtos = settlements
            .Select(s => new SettlementDto(
                s.Id,
                s.FromUserId,
                NameOf(s.FromUserId),
                s.ToUserId,
                NameOf(s.ToUserId),
                s.Amount,
                s.Date,
                s.Note,
                IsLocked: !currentMemberIds.Contains(s.FromUserId) || !currentMemberIds.Contains(s.ToUserId)))
            .ToList();

        return new BalancesResponse(memberDtos, suggestionDtos, settlementDtos);
    }

    private static async Task<(List<SplitExpenseEntry> Expenses, List<Settlement> Settlements)> LoadInputsAsync(
        AppDbContext db,
        long spaceId,
        CancellationToken cancellationToken)
    {
        var expenses = await db.Expenses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(e => e.SpaceId == spaceId)
            .Select(e => new { e.Id, e.PaidByUserId, e.Total })
            .ToListAsync(cancellationToken);

        var splitsByExpense = expenses.Count > 0
            ? await SplitRules.LoadExpenseSplitsAsync(
                db,
                expenses.Select(e => e.Id).ToList(),
                cancellationToken)
            : new Dictionary<long, List<string>>();

        var splitExpenses = new List<SplitExpenseEntry>(expenses.Count);
        foreach (var e in expenses)
        {
            var splits = splitsByExpense.TryGetValue(e.Id, out var found) && found.Count > 0
                ? found
                : new List<string> { e.PaidByUserId };

            splitExpenses.Add(new SplitExpenseEntry(e.PaidByUserId, e.Total, splits));
        }

        var settlements = await db.Settlements
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.SpaceId == spaceId)
            .OrderByDescending(s => s.Date)
            .ThenByDescending(s => s.Id)
            .ToListAsync(cancellationToken);

        return (splitExpenses, settlements);
    }
}
