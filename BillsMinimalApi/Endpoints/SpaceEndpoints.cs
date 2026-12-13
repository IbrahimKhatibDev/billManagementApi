using BillsMinimalApi.Auth;
using BillsMinimalApi.Billing;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using BillsMinimalApi.Photos;
using BillsMinimalApi.Spaces;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Endpoints;

public static class SpaceEndpoints
{
    public const string Route = "/restapi/spaces";

    /// <summary>Where space lifecycle events log. IDs and counts only: never a
    /// space name, display name, or email.</summary>
    public const string LogCategory = "BillsMinimalApi.Spaces";

    public static void MapSpaceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Route).WithTags("Spaces");

        // LIST CALLER'S SPACES
        group.MapGet("/", async (
            AppDbContext db,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var spaces = await (
                from m in db.SpaceMembers.AsNoTracking()
                join s in db.Spaces.AsNoTracking() on m.SpaceId equals s.Id
                where m.UserId == userId
                select s
            ).ToListAsync(cancellationToken);

            if (spaces.Count == 0)
                return Results.Ok(new List<SpaceDto>());

            var spaceIds = spaces.Select(s => s.Id).ToList();

            var memberRows = await (
                from m in db.SpaceMembers.AsNoTracking()
                join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                where spaceIds.Contains(m.SpaceId)
                select new
                {
                    m.SpaceId,
                    Member = new SpaceMemberDto(m.UserId, u.DisplayName, u.Email ?? string.Empty, m.JoinedAt),
                }
            ).ToListAsync(cancellationToken);

            var membersBySpace = memberRows
                .GroupBy(x => x.SpaceId)
                .ToDictionary(
                    g => g.Key,
                    g => SortMembers(g.Select(x => x.Member)));

            var ordered = spaces
                .OrderByDescending(s => s.IsPersonal)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Id)
                .Select(s => ToDto(s, membersBySpace.GetValueOrDefault(s.Id) ?? new List<SpaceMemberDto>()))
                .ToList();

            return Results.Ok(ordered);
        });

        // CREATE SHARED SPACE
        group.MapPost("/", async (
            CreateSpaceRequest request,
            AppDbContext db,
            ICurrentUser currentUser,
            EntitlementService entitlements,
            TimeProvider time,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            if (ValidateName(request.Name, out var name) is { } problem)
                return Results.BadRequest(problem);

            var now = time.GetUtcNow().UtcDateTime;
            var strategy = db.Database.CreateExecutionStrategy();

            var outcome = await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                await entitlements.LockUserQuotaAsync(userId, ct);

                var plan = await entitlements.GetEffectivePlanAsync(userId, ct);
                var limits = PlanLimits.For(plan);
                var sharedSpacesCount = await entitlements.GetSharedSpacesCountAsync(userId, ct);

                if (sharedSpacesCount >= limits.MaxSharedSpaces)
                {
                    await transaction.RollbackAsync(ct);
                    return (
                        Error: (IResult?)QuotaResults.Exceeded(
                            QuotaErrorCodes.SharedSpaceLimit,
                            plan == PlanTier.Free
                                ? $"Free accounts can belong to {limits.MaxSharedSpaces} shared space. Upgrade to Pro for up to {PlanLimits.ProMaxSharedSpaces} shared spaces."
                                : $"You've reached the limit of {limits.MaxSharedSpaces} shared spaces.",
                            upgradeAvailable: plan == PlanTier.Free,
                            limit: limits.MaxSharedSpaces,
                            used: sharedSpacesCount),
                        Space: (Space?)null);
                }

                var created = new Space
                {
                    Name = name,
                    IsPersonal = false,
                    PersonalOwnerId = null,
                    Version = 1,
                    CreateTime = now,
                };

                db.Spaces.Add(created);
                await db.SaveChangesAsync(ct);

                db.SpaceMembers.Add(new SpaceMember
                {
                    SpaceId = created.Id,
                    UserId = userId,
                    JoinedAt = now,
                });
                await db.SaveChangesAsync(ct);

                await transaction.CommitAsync(ct);
                return (Error: (IResult?)null, Space: (Space?)created);
            }, cancellationToken);

            if (outcome.Error is { } error)
                return error;

            var space = outcome.Space!;
            loggers.CreateLogger(LogCategory).LogInformation("Space created {SpaceId}", space.Id);

            var members = await LoadMembersAsync(db, space.Id, cancellationToken);
            return Results.Created($"{Route}/{space.Id}", ToDto(space, members));
        });

        // RENAME SHARED SPACE
        group.MapPut("/{id:long}", async (
            long id,
            RenameSpaceRequest request,
            AppDbContext db,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var space = await (
                from m in db.SpaceMembers
                join s in db.Spaces on m.SpaceId equals s.Id
                where m.SpaceId == id && m.UserId == userId
                select s
            ).SingleOrDefaultAsync(cancellationToken);

            if (space is null)
                return Results.NotFound();

            if (space.IsPersonal)
                return Results.BadRequest(SpaceMessages.PersonalReadOnly);

            if (ValidateName(request.Name, out var name) is { } problem)
                return Results.BadRequest(problem);

            space.Name = name;

            db.Entry(space).Property(s => s.Version).OriginalValue = request.Version;
            space.Version = request.Version + 1;

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(SpaceMessages.Changed);
            }

            var members = await LoadMembersAsync(db, space.Id, cancellationToken);
            return Results.Ok(ToDto(space, members));
        });

        // LEAVE SHARED SPACE
        group.MapPost("/{id:long}/leave", async (
            long id,
            AppDbContext db,
            ICurrentUser currentUser,
            TimeProvider time,
            PhotoDeletionSignal deletionSignal,
            ILoggerFactory loggers,
            CancellationToken cancellationToken,
            LeaveSpaceRequest? request = null) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var confirmDelete = request?.ConfirmDelete ?? false;
            var now = time.GetUtcNow().UtcDateTime;
            var strategy = db.Database.CreateExecutionStrategy();
            var lockKey = FormattableString.Invariant($"space:{id}");

            var outcome = await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                // Serialise concurrent leave and settlement requests for the same
                // space so two members leaving at once cannot miss the last-member
                // guard or race with a settlement changing their balance.
                await db.Database.ExecuteSqlAsync(
                    $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
                    ct);

                var space = await (
                    from m in db.SpaceMembers.AsNoTracking()
                    join s in db.Spaces.AsNoTracking() on m.SpaceId equals s.Id
                    where m.SpaceId == id && m.UserId == userId
                    select new { s.Id, s.Name, s.IsPersonal }
                ).SingleOrDefaultAsync(ct);

                if (space is null)
                    return (Result: Results.NotFound(), DeletedSpace: false, LeftSpace: false, BillCount: 0, ExpenseCount: 0);

                if (space.IsPersonal)
                    return (Result: Results.BadRequest(SpaceMessages.PersonalReadOnly), DeletedSpace: false, LeftSpace: false, BillCount: 0, ExpenseCount: 0);

                var memberIds = await SplitRules.LoadMemberIdsAsync(db, id, ct);

                if (memberIds.Count <= 1)
                {
                    // /restapi/spaces is not scoped by X-Space-Id, so _currentSpace.Id
                    // is 0; bypass the global filter and scope explicitly by SpaceId.
                    var billCount = await db.Bills
                        .IgnoreQueryFilters()
                        .CountAsync(b => b.SpaceId == id, ct);

                    var expenseCount = await db.Expenses
                        .IgnoreQueryFilters()
                        .CountAsync(e => e.SpaceId == id, ct);

                    if (!confirmDelete)
                    {
                        var billWord = billCount == 1 ? "bill" : "bills";
                        var expenseWord = expenseCount == 1 ? "expense" : "expenses";
                        return (
                            Result: Results.Conflict(new LeaveSpaceConflict(
                                billCount,
                                expenseCount,
                                $"You're the last member. Leaving will permanently delete {space.Name}, including {billCount} {billWord} and {expenseCount} {expenseWord}.")),
                            DeletedSpace: false,
                            LeftSpace: false,
                            BillCount: billCount,
                            ExpenseCount: expenseCount);
                    }

                    await db.Spaces
                        .Where(s => s.Id == id)
                        .ExecuteDeleteAsync(ct);

                    await transaction.CommitAsync(ct);

                    return (Result: Results.NoContent(), DeletedSpace: true, LeftSpace: false, BillCount: billCount, ExpenseCount: expenseCount);
                }

                // Non-last member must be at $0.00 before leaving so historical
                // balances stay closed and remaining members are never deadlocked.
                var netBalances = await SpaceBalances.ComputeNetAsync(db, id, ct);
                if (netBalances.GetValueOrDefault(userId, 0.00m) != 0.00m)
                {
                    return (
                        Result: Results.Problem(SpaceMessages.SettleBeforeLeaving, statusCode: 409),
                        DeletedSpace: false,
                        LeftSpace: false,
                        BillCount: 0,
                        ExpenseCount: 0);
                }

                var remainingMemberIds = memberIds
                    .Where(m => !string.Equals(m, userId, StringComparison.Ordinal))
                    .OrderBy(m => m, StringComparer.Ordinal)
                    .ToList();

                // 1. Strip the leaver from every unpaid bill split; any unpaid bill
                // left with 0 split participants is reassigned to all remaining members.
                var unpaidBillIdsWithLeaver = await (
                    from b in db.Bills.IgnoreQueryFilters().AsNoTracking()
                    join s in db.BillSplits.AsNoTracking() on b.Id equals s.BillId
                    where b.SpaceId == id && !b.Paid && s.UserId == userId
                    select b.Id
                ).ToListAsync(ct);

                if (unpaidBillIdsWithLeaver.Count > 0)
                {
                    await db.BillSplits
                        .Where(s => unpaidBillIdsWithLeaver.Contains(s.BillId) && s.UserId == userId)
                        .ExecuteDeleteAsync(ct);

                    var stillHasSplits = (await db.BillSplits
                        .AsNoTracking()
                        .Where(s => unpaidBillIdsWithLeaver.Contains(s.BillId))
                        .Select(s => s.BillId)
                        .Distinct()
                        .ToListAsync(ct))
                        .ToHashSet();

                    foreach (var billId in unpaidBillIdsWithLeaver)
                    {
                        if (!stillHasSplits.Contains(billId))
                        {
                            SplitRules.AddBillSplits(db, billId, remainingMemberIds);
                        }
                    }

                    if (db.ChangeTracker.HasChanges())
                    {
                        await db.SaveChangesAsync(ct);
                    }
                }

                // 2. Disable autopay on any active repeating series paid by the leaver.
                await db.BillSeries
                    .IgnoreQueryFilters()
                    .Where(s => s.SpaceId == id && !s.Stopped && s.PaidByUserId == userId)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(s => s.PaysItself, false)
                        .SetProperty(s => s.PaidByUserId, (string?)null)
                        .SetProperty(s => s.Version, s => s.Version + 1)
                        .SetProperty(s => s.UpdateTime, now),
                        ct);

                // 3. Remove the caller's membership.
                await db.SpaceMembers
                    .Where(m => m.SpaceId == id && m.UserId == userId)
                    .ExecuteDeleteAsync(ct);

                await transaction.CommitAsync(ct);

                return (Result: Results.NoContent(), DeletedSpace: false, LeftSpace: true, BillCount: 0, ExpenseCount: 0);
            }, cancellationToken);

            if (outcome.DeletedSpace)
            {
                deletionSignal.Notify();
                loggers.CreateLogger(LogCategory).LogInformation(
                    "Space deleted {SpaceId} ({BillCount} bills, {ExpenseCount} expenses)",
                    id,
                    outcome.BillCount,
                    outcome.ExpenseCount);
            }
            else if (outcome.LeftSpace)
            {
                loggers.CreateLogger(LogCategory).LogInformation("Space left {SpaceId}", id);
            }

            return outcome.Result;
        });
    }

    private static string? ValidateName(string? rawName, out string name)
    {
        name = (rawName ?? string.Empty).Trim();
        return name.Length is >= 1 and <= SpaceLimits.MaxNameLength ? null : SpaceMessages.BadName;
    }

    private static async Task<List<SpaceMemberDto>> LoadMembersAsync(
        AppDbContext db,
        long spaceId,
        CancellationToken cancellationToken)
    {
        var members = await (
            from m in db.SpaceMembers.AsNoTracking()
            join u in db.Users.AsNoTracking() on m.UserId equals u.Id
            where m.SpaceId == spaceId
            select new SpaceMemberDto(m.UserId, u.DisplayName, u.Email ?? string.Empty, m.JoinedAt)
        ).ToListAsync(cancellationToken);

        return SortMembers(members);
    }

    private static List<SpaceMemberDto> SortMembers(IEnumerable<SpaceMemberDto> members) =>
        members
            .OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.UserId, StringComparer.Ordinal)
            .ToList();

    private static SpaceDto ToDto(Space space, List<SpaceMemberDto> members) =>
        new(space.Id, space.Name, space.IsPersonal, space.Version, members);
}
