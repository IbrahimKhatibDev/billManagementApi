using BillsMinimalApi.Auth;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using BillsMinimalApi.Queries;
using BillsMinimalApi.Repeating;
using BillsMinimalApi.Spaces;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Endpoints;

public static class BalanceEndpoints
{
    public const string BalancesRoute = "/restapi/balances";
    public const string SettlementsRoute = "/restapi/settlements";

    /// <summary>Where settlement lifecycle events log. IDs only: never member
    /// names, emails, notes, or amounts.</summary>
    public const string LogCategory = "BillsMinimalApi.Balances";

    private const decimal MaxSettlementAmount = 10_000_000_000m;

    public static void MapBalanceEndpoints(this IEndpointRouteBuilder app)
    {
        // GET NET BALANCES, SUGGESTED SETTLE-UPS, AND SETTLEMENT HISTORY
        //
        // CatchUpFilter runs first so repeating autopay bills due today are
        // reflected immediately in balances even if the user landed straight here.
        app.MapGet(BalancesRoute, async (
            AppDbContext db,
            ICurrentSpace currentSpace,
            CancellationToken cancellationToken) =>
        {
            if (currentSpace.IsPersonal)
                return Results.BadRequest(SpaceMessages.PersonalReadOnly);

            var response = await SpaceBalances.BuildResponseAsync(db, currentSpace.Id, cancellationToken);
            return Results.Ok(response);
        })
        .WithTags("Balances")
        .AddEndpointFilter<CatchUpFilter>();

        var settlements = app.MapGroup(SettlementsRoute).WithTags("Balances");

        // RECORD A SETTLE-UP
        settlements.MapPost("/", async (
            CreateSettlementRequest request,
            AppDbContext db,
            ICurrentUser currentUser,
            ICurrentSpace currentSpace,
            TimeProvider time,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } callerId)
                return Results.Unauthorized();

            if (currentSpace.IsPersonal)
                return Results.BadRequest(SpaceMessages.PersonalReadOnly);

            if (!ValidateSettlementInput(request, out var fromUserId, out var toUserId, out var amount, out var note))
                return Results.BadRequest(SpaceMessages.BadSettlement);

            var date = request.Date.HasValue
                ? UtcDateTime.Normalize(request.Date.Value).Date
                : UtcDateTime.TodayFrom(time);

            var spaceId = currentSpace.Id;
            var lockKey = FormattableString.Invariant($"space:{spaceId}");
            var strategy = db.Database.CreateExecutionStrategy();

            var outcome = await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                // Share the per-space advisory lock with DELETE settlement and
                // POST /leave so a member cannot leave concurrently with a
                // settlement that changes their balance.
                await db.Database.ExecuteSqlAsync(
                    $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
                    ct);

                var currentMembers = await SplitRules.LoadMemberIdsAsync(db, spaceId, ct);

                if (!currentMembers.Contains(callerId))
                    return (Error: (IResult?)Results.NotFound(), Created: (Settlement?)null);

                if (!currentMembers.Contains(fromUserId) || !currentMembers.Contains(toUserId))
                    return (Error: (IResult?)Results.BadRequest(SpaceMessages.BadSettlement), Created: (Settlement?)null);

                var entity = new Settlement
                {
                    SpaceId = spaceId,
                    FromUserId = fromUserId,
                    ToUserId = toUserId,
                    Amount = amount,
                    Date = date,
                    Note = note,
                };

                db.Settlements.Add(entity);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                return (Error: (IResult?)null, Created: (Settlement?)entity);
            }, cancellationToken);

            if (outcome.Error is not null)
                return outcome.Error;

            var created = outcome.Created!;

            loggers.CreateLogger(LogCategory).LogInformation(
                "Settlement created {SpaceId} {SettlementId}",
                spaceId,
                created.Id);

            // Post-commit read stays outside strategy.ExecuteAsync so a retry
            // cannot re-run or duplicate the committed insert.
            var names = await db.DisplayNamesByIdAsync(
                new[] { created.FromUserId, created.ToUserId },
                cancellationToken);

            var dto = new SettlementDto(
                created.Id,
                created.FromUserId,
                names.TryGetValue(created.FromUserId, out var fromName) ? fromName : string.Empty,
                created.ToUserId,
                names.TryGetValue(created.ToUserId, out var toName) ? toName : string.Empty,
                created.Amount,
                created.Date,
                created.Note,
                IsLocked: false);

            return Results.Created($"{SettlementsRoute}/{created.Id}", dto);
        });

        // DELETE A SETTLE-UP
        settlements.MapDelete("/{id:long}", async (
            long id,
            AppDbContext db,
            ICurrentUser currentUser,
            ICurrentSpace currentSpace,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } callerId)
                return Results.Unauthorized();

            if (currentSpace.IsPersonal)
                return Results.BadRequest(SpaceMessages.PersonalReadOnly);

            var spaceId = currentSpace.Id;
            var lockKey = FormattableString.Invariant($"space:{spaceId}");
            var strategy = db.Database.CreateExecutionStrategy();

            var outcome = await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                await db.Database.ExecuteSqlAsync(
                    $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
                    ct);

                var currentMembers = await SplitRules.LoadMemberIdsAsync(db, spaceId, ct);

                if (!currentMembers.Contains(callerId))
                    return (Error: (IResult?)Results.NotFound(), Deleted: false);

                var settlement = await db.Settlements
                    .SingleOrDefaultAsync(s => s.Id == id, ct);

                if (settlement is null)
                    return (Error: (IResult?)Results.NotFound(), Deleted: false);

                if (!currentMembers.Contains(settlement.FromUserId) || !currentMembers.Contains(settlement.ToUserId))
                    return (Error: (IResult?)Results.Conflict(SpaceMessages.LockedByFormerMember), Deleted: false);

                db.Settlements.Remove(settlement);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                return (Error: (IResult?)null, Deleted: true);
            }, cancellationToken);

            if (outcome.Error is not null)
                return outcome.Error;

            if (outcome.Deleted)
            {
                loggers.CreateLogger(LogCategory).LogInformation(
                    "Settlement deleted {SpaceId} {SettlementId}",
                    spaceId,
                    id);
            }

            return Results.NoContent();
        });
    }

    private static bool ValidateSettlementInput(
        CreateSettlementRequest request,
        out string fromUserId,
        out string toUserId,
        out decimal amount,
        out string? note)
    {
        fromUserId = request.FromUserId?.Trim() ?? string.Empty;
        toUserId = request.ToUserId?.Trim() ?? string.Empty;
        amount = request.Amount;
        note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();

        if (string.IsNullOrEmpty(fromUserId)
            || string.IsNullOrEmpty(toUserId)
            || string.Equals(fromUserId, toUserId, StringComparison.Ordinal))
        {
            return false;
        }

        if (amount <= 0m
            || amount >= MaxSettlementAmount
            || decimal.Round(amount, 2) != amount)
        {
            return false;
        }

        if (note is not null && note.Length > SpaceLimits.MaxSettlementNoteLength)
        {
            return false;
        }

        amount = decimal.Round(amount, 2);
        return true;
    }
}
