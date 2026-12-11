using BillsMinimalApi.Auth;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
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

            var space = await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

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
                return created;
            }, cancellationToken);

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
            TimeProvider time,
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
            space.UpdateTime = time.GetUtcNow().UtcDateTime;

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
            ILoggerFactory loggers,
            CancellationToken cancellationToken,
            LeaveSpaceRequest? request = null) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var confirmDelete = request?.ConfirmDelete ?? false;
            var strategy = db.Database.CreateExecutionStrategy();
            var lockKey = $"space:{id}";

            return await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                // Serialise concurrent leave requests for the same space so two
                // members leaving at once cannot both miss the last-member guard.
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
                    return Results.NotFound();

                if (space.IsPersonal)
                    return Results.BadRequest(SpaceMessages.PersonalReadOnly);

                var memberCount = await db.SpaceMembers.CountAsync(m => m.SpaceId == id, ct);

                if (memberCount <= 1)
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
                        return Results.Conflict(new LeaveSpaceConflict(
                            billCount,
                            expenseCount,
                            $"You're the last member. Leaving will permanently delete {space.Name}, including {billCount} {billWord} and {expenseCount} {expenseWord}."));
                    }

                    await db.Spaces
                        .Where(s => s.Id == id)
                        .ExecuteDeleteAsync(ct);

                    await transaction.CommitAsync(ct);

                    loggers.CreateLogger(LogCategory).LogInformation(
                        "Space deleted {SpaceId} ({BillCount} bills, {ExpenseCount} expenses)",
                        id,
                        billCount,
                        expenseCount);

                    return Results.NoContent();
                }

                await db.SpaceMembers
                    .Where(m => m.SpaceId == id && m.UserId == userId)
                    .ExecuteDeleteAsync(ct);

                await transaction.CommitAsync(ct);

                loggers.CreateLogger(LogCategory).LogInformation("Space left {SpaceId}", id);

                return Results.NoContent();
            }, cancellationToken);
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
