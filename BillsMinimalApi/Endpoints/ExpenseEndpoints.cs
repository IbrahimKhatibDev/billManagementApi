using BillsMinimalApi.Auth;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Mappers;
using BillsMinimalApi.Models;
using BillsMinimalApi.Queries;
using BillsMinimalApi.Repeating;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Endpoints;

public static class ExpenseEndpoints
{
    public const string Route = "/restapi/expenses";

    /// <summary>The 409 for a direct write to an expense a bill recorded. The
    /// Spending page never offers one; this is the safety net.</summary>
    public const string FromBillMessage =
        "This was recorded by paying a bill — change the bill instead.";

    public static void MapExpenseEndpoints(this IEndpointRouteBuilder app)
    {
        // Every GET here first brings the user's repeating bills up to date, so
        // the spending they record is there before it is listed or summed.
        var group = app.MapGroup(Route)
                       .WithTags("Expenses")
                       .AddEndpointFilter<CatchUpFilter>();

        // GET A MONTH, OR SEARCH EVERY MONTH
        //
        // Query values arrive as strings and are parsed by ExpenseQuery, which
        // falls back rather than refusing — the same contract the bill list keeps.
        group.MapGet("/", async (
            AppDbContext db,
            CancellationToken cancellationToken,
            string? month = null,
            string? search = null,
            string? category = null,
            string? pending = null) =>
        {
            var query = ExpenseQuery.Parse(month, search, category, pending, UtcDateTime.Today);

            var filtered = db.Expenses
                .AsNoTracking()
                .ApplyFilters(query);

            var totalCount = await filtered.CountAsync(cancellationToken);

            var ordered = filtered.Newest();

            var rows = query.IsSearch
                ? await ordered.Take(ExpenseQuery.SearchCap).ToListAsync(cancellationToken)
                : await ordered.ToListAsync(cancellationToken);

            // One more query for the whole page of rows, ids only.
            var photoIds = await db.PhotoIdsByExpenseAsync(
                rows.Select(e => e.Id).ToList(), cancellationToken);
            var payerNames = await db.DisplayNamesByIdAsync(
                rows.Select(e => e.PaidByUserId), cancellationToken);

            return Results.Ok(new CappedList<ExpenseDto>
            {
                Items = rows.Select(e => ExpenseMapper.ToDto(
                    e,
                    photoIds[e.Id],
                    payerNames.TryGetValue(e.PaidByUserId, out var name) ? name : null)).ToList(),
                TotalCount = totalCount,
            });
        });

        // GET THE MONTH'S FIGURES
        group.MapGet("/summary", async (
            AppDbContext db,
            CancellationToken cancellationToken,
            string? month = null) =>
        {
            var start = ExpenseQuery.ParseMonth(month, UtcDateTime.Today);
            return Results.Ok(await ExpenseSummaryBuilder.BuildAsync(db, start, cancellationToken));
        });

        // GET BY ID
        group.MapGet("/{id:long}", async (long id, AppDbContext db, CancellationToken cancellationToken) =>
        {
            var expense = await db.Expenses
                .AsNoTracking()
                .SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

            return expense is null
                ? Results.NotFound()
                : Results.Ok(ExpenseMapper.ToDto(
                    expense,
                    await db.PhotoIdsOfAsync(id, cancellationToken),
                    await db.DisplayNameOfAsync(expense.PaidByUserId, cancellationToken)));
        });

        // POST
        group.MapPost("/", async (ExpenseDto dto, AppDbContext db, ICurrentUser currentUser, CancellationToken cancellationToken) =>
        {
            var entity = ExpenseMapper.ToNewEntity(dto);
            entity.PaidByUserId = currentUser.Id ?? throw new InvalidOperationException(
                "Cannot insert an Expense with no authenticated user.");
            db.Expenses.Add(entity);
            await db.SaveChangesAsync(cancellationToken);

            var paidByName = await db.DisplayNameOfAsync(entity.PaidByUserId, cancellationToken);
            return Results.Created($"{Route}/{entity.Id}", ExpenseMapper.ToDto(entity, paidByName: paidByName));
        });

        // MARK PAID
        //
        // One call for a set, not a PUT per row: a PUT has to carry every item,
        // and "mark the whole import paid" can be hundreds of rows. Only rows
        // that are still pending are touched, and each gets its version bumped
        // so a form left open on one 409s instead of writing the old status back.
        group.MapPost("/paid", async (MarkPaidRequest request, AppDbContext db, CancellationToken cancellationToken) =>
        {
            var ids = (request.Ids ?? new List<long>()).Distinct().ToList();

            if (ids.Count > MarkPaidRequest.MaxIds)
                return Results.BadRequest($"At most {MarkPaidRequest.MaxIds} expenses at a time.");

            // The ownership filter applies here as everywhere: someone else's id
            // simply is not found, and lands in Skipped.
            var pending = await db.Expenses
                .Where(e => ids.Contains(e.Id) && !e.Paid)
                .ToListAsync(cancellationToken);

            foreach (var expense in pending)
            {
                expense.Paid = true;
                expense.Version++;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict("The data has changed since your last read.");
            }

            return Results.Ok(new ExpensePaidOutcome(pending.Count, ids.Count - pending.Count));
        });

        // PUT
        group.MapPut("/{id:long}", async (
            long id,
            ExpenseDto dto,
            AppDbContext db,
            ICurrentUser currentUser,
            ICurrentSpace currentSpace,
            CancellationToken cancellationToken) =>
        {
            if (id != dto.Id)
                return Results.BadRequest("ID mismatch");

            var isMoving = dto.TargetSpaceId is { } targetSpaceId && targetSpaceId != currentSpace.Id;

            if (!isMoving)
            {
                var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
                if (existing is null)
                    return Results.NotFound();

                if (existing.BillId is not null)
                    return Results.Conflict(FromBillMessage);

                ExpenseMapper.ApplyEditableFields(dto, existing);

                // Optimistic concurrency, exactly as the bill PUT does it: the
                // UPDATE's WHERE clause is built from the original value, so it has
                // to be the version the client read, not the one just loaded.
                db.Entry(existing).Property(e => e.Version).OriginalValue = dto.Version;
                existing.Version = dto.Version + 1;

                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    return Results.Conflict("The data has changed since your last read.");
                }

                return Results.Ok(ExpenseMapper.ToDto(
                    existing,
                    await db.PhotoIdsOfAsync(id, cancellationToken),
                    await db.DisplayNameOfAsync(existing.PaidByUserId, cancellationToken)));
            }

            // Moving an expense updates both Expenses and ReceiptPhotos atomically
            // in one transaction under the retrying execution strategy.
            var destinationId = dto.TargetSpaceId!.Value;
            var strategy = db.Database.CreateExecutionStrategy();

            var outcome = await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id, ct);
                if (existing is null)
                    return (Error: (IResult?)Results.NotFound(), Moved: (Expense?)null);

                if (existing.BillId is not null)
                    return (Error: (IResult?)Results.Conflict(FromBillMessage), Moved: (Expense?)null);

                if (currentUser.Id is not { } userId)
                    return (Error: (IResult?)Results.Unauthorized(), Moved: (Expense?)null);

                var targetSpace = await (
                    from m in db.SpaceMembers.AsNoTracking()
                    join s in db.Spaces.AsNoTracking() on m.SpaceId equals s.Id
                    where m.SpaceId == destinationId && m.UserId == userId
                    select new { s.Id, s.IsPersonal }
                ).SingleOrDefaultAsync(ct);

                if (targetSpace is null)
                    return (Error: (IResult?)Results.NotFound(), Moved: (Expense?)null);

                if (!currentSpace.IsPersonal && existing.PaidByUserId != userId)
                    return (
                        Error: (IResult?)Results.Problem(
                            SpaceMessages.OnlyPayerCanMoveOut,
                            statusCode: StatusCodes.Status403Forbidden),
                        Moved: (Expense?)null);

                ExpenseMapper.ApplyEditableFields(dto, existing);
                existing.SpaceId = targetSpace.Id;
                if (!targetSpace.IsPersonal)
                {
                    existing.PaidByUserId = userId;
                }

                db.Entry(existing).Property(e => e.Version).OriginalValue = dto.Version;
                existing.Version = dto.Version + 1;

                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException)
                {
                    await transaction.RollbackAsync(ct);
                    return (
                        Error: (IResult?)Results.Conflict("The data has changed since your last read."),
                        Moved: (Expense?)null);
                }

                // Move all receipt photos without loading image bytes. The global
                // query filter still scopes to the source space for this request.
                await db.ReceiptPhotos
                    .Where(p => p.ExpenseId == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.SpaceId, targetSpace.Id), ct);

                await transaction.CommitAsync(ct);
                return (Error: (IResult?)null, Moved: (Expense?)existing);
            }, cancellationToken);

            if (outcome.Error is not null)
                return outcome.Error;

            var moved = outcome.Moved!;

            // Read photo ids and payer display name outside the execution strategy
            // so a transient post-commit read fault cannot replay the move transaction.
            var photoIds = await db.ReceiptPhotos
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(p => p.ExpenseId == id && p.SpaceId == moved.SpaceId)
                .OrderBy(p => p.Position)
                .Select(p => p.Id)
                .ToArrayAsync(cancellationToken);

            var paidByName = await db.DisplayNameOfAsync(moved.PaidByUserId, cancellationToken);
            return Results.Ok(ExpenseMapper.ToDto(moved, photoIds, paidByName));
        });

        // PUT THE DATE
        //
        // The one write allowed on an expense a bill recorded: paying a bill late
        // can put it in the wrong month. Everything else about it follows the
        // bill, and BillSpending.Mirror leaves the date alone, so an edit made
        // here survives later edits to the bill. Works on a purchase too.
        group.MapPut("/{id:long}/date", async (long id, ExpenseDateDto dto, AppDbContext db, CancellationToken cancellationToken) =>
        {
            var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
            if (existing is null)
                return Results.NotFound();

            // Validation guarantees a value. Cut to the day, as ApplyEditableFields does.
            existing.Date = UtcDateTime.Normalize(dto.Date!.Value).Date;

            // Optimistic concurrency, exactly as the PUT above.
            db.Entry(existing).Property(e => e.Version).OriginalValue = dto.Version;
            existing.Version = dto.Version + 1;

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict("The data has changed since your last read.");
            }

            return Results.Ok(ExpenseMapper.ToDto(
                existing,
                await db.PhotoIdsOfAsync(id, cancellationToken),
                await db.DisplayNameOfAsync(existing.PaidByUserId, cancellationToken)));
        });

        // DELETE
        group.MapDelete("/{id:long}", async (long id, AppDbContext db) =>
        {
            var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id);
            if (existing is null)
                return Results.NotFound();

            if (existing.BillId is not null)
                return Results.Conflict(FromBillMessage);

            db.Expenses.Remove(existing);
            await db.SaveChangesAsync();

            return Results.NoContent();
        });
    }
}
