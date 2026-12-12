using BillsMinimalApi.Auth;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using BillsMinimalApi.RateLimiting;
using BillsMinimalApi.Spaces;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Endpoints;

public static class InviteEndpoints
{
    public const string Route = "/restapi/invites";

    public static void MapInviteEndpoints(this IEndpointRouteBuilder app)
    {
        var spaceInvites = app.MapGroup($"{SpaceEndpoints.Route}/{{id:long}}/invites")
            .WithTags("Invites");

        // CREATE SINGLE-USE 7-DAY INVITE
        spaceInvites.MapPost("/", async (
            long id,
            AppDbContext db,
            ICurrentUser currentUser,
            TimeProvider time,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var now = time.GetUtcNow().UtcDateTime;
            var expiresAt = now.AddDays(SpaceLimits.InviteLifetimeDays);
            var (rawToken, tokenHash) = InviteTokens.Generate();
            var strategy = db.Database.CreateExecutionStrategy();
            var lockKey = FormattableString.Invariant($"space:{id}");

            var outcome = await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                // Serialise per-space invite creation so concurrent requests cannot
                // slip past the 20-active-invites cap.
                await db.Database.ExecuteSqlAsync(
                    $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
                    ct);

                var space = await LoadMemberSpaceAsync(db, id, userId, ct);
                if (space is null)
                    return (Result: Results.NotFound(), CreatedId: (long?)null);

                if (space.IsPersonal)
                    return (Result: Results.BadRequest(SpaceMessages.PersonalReadOnly), CreatedId: (long?)null);

                var activeCount = await db.SpaceInvites.CountAsync(
                    i => i.SpaceId == id
                         && i.UsedAt == null
                         && i.CancelledAt == null
                         && i.ExpiresAt > now,
                    ct);

                if (activeCount >= SpaceLimits.MaxActiveInvites)
                    return (Result: Results.BadRequest(SpaceMessages.TooManyInvites), CreatedId: (long?)null);

                var createdByName = await db.Users
                    .AsNoTracking()
                    .Where(u => u.Id == userId)
                    .Select(u => u.DisplayName)
                    .SingleAsync(ct);

                var invite = new SpaceInvite
                {
                    SpaceId = id,
                    TokenHash = tokenHash,
                    CreatedByUserId = userId,
                    CreateTime = now,
                    ExpiresAt = expiresAt,
                };

                db.SpaceInvites.Add(invite);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                return (
                    Result: Results.Created(
                        $"{SpaceEndpoints.Route}/{id}/invites/{invite.Id}",
                        new CreatedInviteDto(invite.Id, rawToken, createdByName, invite.ExpiresAt)),
                    CreatedId: (long?)invite.Id);
            }, cancellationToken);

            if (outcome.CreatedId is { } inviteId)
            {
                loggers.CreateLogger(SpaceEndpoints.LogCategory).LogInformation(
                    "Invite created {SpaceId} {InviteId}",
                    id,
                    inviteId);
            }

            return outcome.Result;
        });

        // LIST ACTIVE INVITES (NEVER RAW TOKENS)
        spaceInvites.MapGet("/", async (
            long id,
            AppDbContext db,
            ICurrentUser currentUser,
            TimeProvider time,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var space = await LoadMemberSpaceAsync(db, id, userId, cancellationToken);
            if (space is null)
                return Results.NotFound();

            if (space.IsPersonal)
                return Results.BadRequest(SpaceMessages.PersonalReadOnly);

            var now = time.GetUtcNow().UtcDateTime;

            var invites = await (
                from i in db.SpaceInvites.AsNoTracking()
                join u in db.Users.AsNoTracking() on i.CreatedByUserId equals u.Id
                where i.SpaceId == id
                      && i.UsedAt == null
                      && i.CancelledAt == null
                      && i.ExpiresAt > now
                orderby i.CreateTime descending, i.Id descending
                select new SpaceInviteDto(i.Id, u.DisplayName, i.CreateTime, i.ExpiresAt)
            ).ToListAsync(cancellationToken);

            return Results.Ok(invites);
        });

        // CANCEL INVITE (IDEMPOTENT)
        spaceInvites.MapDelete("/{inviteId:long}", async (
            long id,
            long inviteId,
            AppDbContext db,
            ICurrentUser currentUser,
            TimeProvider time,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var space = await LoadMemberSpaceAsync(db, id, userId, cancellationToken);
            if (space is null)
                return Results.NotFound();

            if (space.IsPersonal)
                return Results.BadRequest(SpaceMessages.PersonalReadOnly);

            var invite = await db.SpaceInvites
                .SingleOrDefaultAsync(i => i.Id == inviteId && i.SpaceId == id, cancellationToken);

            if (invite is null)
                return Results.NotFound();

            if (invite.CancelledAt is null && invite.UsedAt is null)
            {
                invite.CancelledAt = time.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(cancellationToken);

                loggers.CreateLogger(SpaceEndpoints.LogCategory).LogInformation(
                    "Invite cancelled {SpaceId} {InviteId}",
                    id,
                    invite.Id);
            }

            return Results.NoContent();
        });

        var tokenGroup = app.MapGroup(Route).WithTags("Invites");

        // PREVIEW INVITE
        tokenGroup.MapGet("/{token}", async (
            string token,
            AppDbContext db,
            ICurrentUser currentUser,
            TimeProvider time,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            if (string.IsNullOrWhiteSpace(token))
                return InvalidInvite();

            var tokenHash = InviteTokens.Hash(token);
            var now = time.GetUtcNow().UtcDateTime;

            var invite = await (
                from i in db.SpaceInvites.AsNoTracking()
                join s in db.Spaces.AsNoTracking() on i.SpaceId equals s.Id
                where i.TokenHash == tokenHash
                select new
                {
                    i.SpaceId,
                    SpaceName = s.Name,
                    i.ExpiresAt,
                    i.UsedAt,
                    i.CancelledAt,
                }
            ).SingleOrDefaultAsync(cancellationToken);

            if (invite is null
                || invite.UsedAt is not null
                || invite.CancelledAt is not null
                || invite.ExpiresAt <= now)
            {
                return InvalidInvite();
            }

            var memberCount = await db.SpaceMembers
                .AsNoTracking()
                .CountAsync(m => m.SpaceId == invite.SpaceId, cancellationToken);

            var alreadyMember = await db.SpaceMembers
                .AsNoTracking()
                .AnyAsync(m => m.SpaceId == invite.SpaceId && m.UserId == userId, cancellationToken);

            return Results.Ok(new InvitePreviewDto(invite.SpaceId, invite.SpaceName, memberCount, alreadyMember));
        })
        .RequireRateLimiting(RateLimitSetup.AuthPolicy);

        // ACCEPT INVITE & JOIN SPACE
        tokenGroup.MapPost("/{token}/join", async (
            string token,
            AppDbContext db,
            ICurrentUser currentUser,
            TimeProvider time,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            if (string.IsNullOrWhiteSpace(token))
                return InvalidInvite();

            var tokenHash = InviteTokens.Hash(token);
            var now = time.GetUtcNow().UtcDateTime;
            var strategy = db.Database.CreateExecutionStrategy();

            var outcome = await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var initialSpaceId = await db.SpaceInvites
                    .AsNoTracking()
                    .Where(i => i.TokenHash == tokenHash)
                    .Select(i => (long?)i.SpaceId)
                    .SingleOrDefaultAsync(ct);

                if (initialSpaceId is null)
                    return (Result: InvalidInvite(), JoinedSpaceId: (long?)null, InviteId: (long?)null);

                // Serialise with last-member leave and concurrent joins on the same space.
                var lockKey = FormattableString.Invariant($"space:{initialSpaceId.Value}");
                await db.Database.ExecuteSqlAsync(
                    $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
                    ct);

                var invite = await (
                    from i in db.SpaceInvites.AsNoTracking()
                    join s in db.Spaces.AsNoTracking() on i.SpaceId equals s.Id
                    where i.TokenHash == tokenHash
                    select new
                    {
                        i.Id,
                        i.SpaceId,
                        SpaceName = s.Name,
                        i.ExpiresAt,
                        i.UsedAt,
                        i.CancelledAt,
                    }
                ).SingleOrDefaultAsync(ct);

                if (invite is null
                    || invite.UsedAt is not null
                    || invite.CancelledAt is not null
                    || invite.ExpiresAt <= now)
                {
                    return (Result: InvalidInvite(), JoinedSpaceId: (long?)null, InviteId: (long?)null);
                }

                var alreadyMember = await db.SpaceMembers
                    .AsNoTracking()
                    .AnyAsync(m => m.SpaceId == invite.SpaceId && m.UserId == userId, ct);

                if (alreadyMember)
                {
                    await transaction.CommitAsync(ct);
                    return (
                        Result: Results.Ok(new JoinSpaceResult(invite.SpaceId, invite.SpaceName, AlreadyMember: true)),
                        JoinedSpaceId: (long?)null,
                        InviteId: (long?)null);
                }

                // Atomic conditional update ensures single-use even without the advisory lock.
                var updated = await db.SpaceInvites
                    .Where(i => i.Id == invite.Id
                                && i.UsedAt == null
                                && i.CancelledAt == null
                                && i.ExpiresAt > now)
                    .ExecuteUpdateAsync(
                        s => s.SetProperty(i => i.UsedAt, now)
                              .SetProperty(i => i.UsedByUserId, userId),
                        ct);

                if (updated == 0)
                {
                    await transaction.RollbackAsync(ct);
                    return (Result: InvalidInvite(), JoinedSpaceId: (long?)null, InviteId: (long?)null);
                }

                db.SpaceMembers.Add(new SpaceMember
                {
                    SpaceId = invite.SpaceId,
                    UserId = userId,
                    JoinedAt = now,
                });

                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                return (
                    Result: Results.Ok(new JoinSpaceResult(invite.SpaceId, invite.SpaceName, AlreadyMember: false)),
                    JoinedSpaceId: (long?)invite.SpaceId,
                    InviteId: (long?)invite.Id);
            }, cancellationToken);

            if (outcome.JoinedSpaceId is { } joinedSpaceId && outcome.InviteId is { } joinedInviteId)
            {
                loggers.CreateLogger(SpaceEndpoints.LogCategory).LogInformation(
                    "Invite accepted {SpaceId} {InviteId}",
                    joinedSpaceId,
                    joinedInviteId);
            }

            return outcome.Result;
        })
        .RequireRateLimiting(RateLimitSetup.AuthPolicy);
    }

    private sealed record MemberSpaceInfo(long Id, bool IsPersonal);

    private static Task<MemberSpaceInfo?> LoadMemberSpaceAsync(
        AppDbContext db,
        long spaceId,
        string userId,
        CancellationToken cancellationToken) =>
        (from m in db.SpaceMembers.AsNoTracking()
         join s in db.Spaces.AsNoTracking() on m.SpaceId equals s.Id
         where m.SpaceId == spaceId && m.UserId == userId
         select new MemberSpaceInfo(s.Id, s.IsPersonal))
        .SingleOrDefaultAsync(cancellationToken);

    private static IResult InvalidInvite() =>
        Results.Problem(
            SpaceMessages.InvalidInvite,
            statusCode: StatusCodes.Status404NotFound);
}
