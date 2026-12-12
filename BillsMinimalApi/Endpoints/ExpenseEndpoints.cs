using BillsMinimalApi.Auth;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Mappers;
using BillsMinimalApi.Models;
using BillsMinimalApi.Queries;
using BillsMinimalApi.Repeating;
using BillsMinimalApi.Spaces;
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
            ICurrentSpace currentSpace,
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

            Dictionary<long, List<string>>? splitsByExpense = null;
            HashSet<string>? currentMemberIds = null;
            if (!currentSpace.IsPersonal && rows.Count > 0)
            {
                splitsByExpense = await SplitRules.LoadExpenseSplitsAsync(
                    db, rows.Select(e => e.Id).ToList(), cancellationToken);
                currentMemberIds = await SplitRules.LoadMemberIdsAsync(
                    db, currentSpace.Id, cancellationToken);
            }

            return Results.Ok(new CappedList<ExpenseDto>
            {
                Items = rows.Select(e =>
                {
                    var splits = splitsByExpense is not null && splitsByExpense.TryGetValue(e.Id, out var s)
                        ? s
                        : null;
                    var isLocked = !currentSpace.IsPersonal
                        && currentMemberIds is not null
                        && SplitRules.IsLockedByFormerMember(currentMemberIds, e.PaidByUserId, splits);

                    return ExpenseMapper.ToDto(
                        e,
                        photoIds[e.Id],
                        payerNames.TryGetValue(e.PaidByUserId, out var name) ? name : null,
                        splits,
                        isLocked);
                }).ToList(),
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
        group.MapGet("/{id:long}", async (
            long id,
            AppDbContext db,
            ICurrentSpace currentSpace,
            CancellationToken cancellationToken) =>
        {
            var expense = await db.Expenses
                .AsNoTracking()
                .SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

            if (expense is null)
                return Results.NotFound();

            List<string>? splits = null;
            var isLocked = false;
            if (!currentSpace.IsPersonal)
            {
                splits = await SplitRules.LoadExpenseSplitsAsync(db, id, cancellationToken);
                var memberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, cancellationToken);
                isLocked = SplitRules.IsLockedByFormerMember(memberIds, expense.PaidByUserId, splits);
            }

            return Results.Ok(ExpenseMapper.ToDto(
                expense,
                await db.PhotoIdsOfAsync(id, cancellationToken),
                await db.DisplayNameOfAsync(expense.PaidByUserId, cancellationToken),
                splits,
                isLocked));
        });

        // POST
        group.MapPost("/", async (
            ExpenseDto dto,
            AppDbContext db,
            ICurrentUser currentUser,
            ICurrentSpace currentSpace,
            CancellationToken cancellationToken) =>
        {
            var userId = currentUser.Id ?? throw new InvalidOperationException(
                "Cannot insert an Expense with no authenticated user.");

            var memberIds = currentSpace.IsPersonal
                ? new HashSet<string>(StringComparer.Ordinal)
                : await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, cancellationToken);

            var splitRes = SplitRules.ResolveCreateSplits(
                memberIds, currentSpace.IsPersonal, dto.SplitUserIds);
            if (splitRes.Error is not null)
                return Results.BadRequest(splitRes.Error);

            var payerRes = SplitRules.ResolvePayer(
                memberIds, currentSpace.IsPersonal, dto.PaidByUserId, userId);
            if (payerRes.Error is not null)
                return Results.BadRequest(payerRes.Error);

            var targetSplits = splitRes.UserIds!;
            Expense entity;

            if (targetSplits.Count == 0)
            {
                entity = ExpenseMapper.ToNewEntity(dto);
                entity.PaidByUserId = payerRes.UserId!;
                db.Expenses.Add(entity);
                await db.SaveChangesAsync(cancellationToken);
            }
            else
            {
                var strategy = db.Database.CreateExecutionStrategy();
                entity = await strategy.ExecuteAsync(async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);

                    var created = ExpenseMapper.ToNewEntity(dto);
                    created.PaidByUserId = payerRes.UserId!;
                    db.Expenses.Add(created);
                    await db.SaveChangesAsync(ct);

                    SplitRules.AddExpenseSplits(db, created.Id, targetSplits);
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    return created;
                }, cancellationToken);
            }

            var paidByName = await db.DisplayNameOfAsync(entity.PaidByUserId, cancellationToken);
            return Results.Created(
                $"{Route}/{entity.Id}",
                ExpenseMapper.ToDto(
                    entity,
                    paidByName: paidByName,
                    splitUserIds: targetSplits,
                    isLockedByFormerMember: false));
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

                var currentMemberIds = currentSpace.IsPersonal
                    ? new HashSet<string>(StringComparer.Ordinal)
                    : await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, cancellationToken);
                var existingSplits = currentSpace.IsPersonal
                    ? new List<string>()
                    : await SplitRules.LoadExpenseSplitsAsync(db, existing.Id, cancellationToken);

                var isLocked = !currentSpace.IsPersonal
                    && SplitRules.IsLockedByFormerMember(currentMemberIds, existing.PaidByUserId, existingSplits);

                List<string> targetSplits;
                string resolvedPayerId;

                if (isLocked)
                {
                    var amountChanged = dto.Total != existing.Total;
                    var payerChanged = !string.IsNullOrEmpty(dto.PaidByUserId)
                        && !string.Equals(dto.PaidByUserId, existing.PaidByUserId, StringComparison.Ordinal);
                    var splitsChanged = dto.SplitUserIds is not null
                        && !SplitRules.SameUserSet(dto.SplitUserIds, existingSplits);

                    if (amountChanged || payerChanged || splitsChanged)
                        return Results.Conflict(SpaceMessages.LockedByFormerMember);

                    targetSplits = existingSplits;
                    resolvedPayerId = existing.PaidByUserId;
                }
                else if (currentSpace.IsPersonal)
                {
                    if (dto.SplitUserIds is { Count: > 0 })
                        return Results.BadRequest(SplitRules.PersonalSplitsNotAllowed);

                    var payerRes = SplitRules.ResolvePayer(
                        currentMemberIds, isPersonal: true, dto.PaidByUserId, existing.PaidByUserId);
                    if (payerRes.Error is not null)
                        return Results.BadRequest(payerRes.Error);

                    targetSplits = new List<string>();
                    resolvedPayerId = payerRes.UserId!;
                }
                else
                {
                    if (dto.SplitUserIds is null)
                    {
                        targetSplits = existingSplits;
                    }
                    else
                    {
                        var splitRes = SplitRules.ResolveCreateSplits(
                            currentMemberIds, isPersonal: false, dto.SplitUserIds);
                        if (splitRes.Error is not null)
                            return Results.BadRequest(splitRes.Error);
                        targetSplits = splitRes.UserIds!;
                    }

                    var payerRes = SplitRules.ResolvePayer(
                        currentMemberIds, isPersonal: false, dto.PaidByUserId, existing.PaidByUserId);
                    if (payerRes.Error is not null)
                        return Results.BadRequest(payerRes.Error);
                    resolvedPayerId = payerRes.UserId!;
                }

                ExpenseMapper.ApplyEditableFields(dto, existing);
                existing.PaidByUserId = resolvedPayerId;

                // Optimistic concurrency, exactly as the bill PUT does it: the
                // UPDATE's WHERE clause is built from the original value, so it has
                // to be the version the client read, not the one just loaded.
                db.Entry(existing).Property(e => e.Version).OriginalValue = dto.Version;
                existing.Version = dto.Version + 1;

                if (!isLocked)
                {
                    await SplitRules.SyncExpenseSplitsAsync(db, existing.Id, targetSplits, cancellationToken);
                }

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
                    await db.DisplayNameOfAsync(existing.PaidByUserId, cancellationToken),
                    targetSplits,
                    isLocked));
            }

            // Moving an expense updates Expenses, ExpenseSplits, and ReceiptPhotos
            // atomically in one transaction under the retrying execution strategy.
            var destinationId = dto.TargetSpaceId!.Value;
            var strategy = db.Database.CreateExecutionStrategy();

            var outcome = await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id, ct);
                if (existing is null)
                    return (Error: (IResult?)Results.NotFound(), Moved: (Expense?)null, Splits: (List<string>?)null);

                if (existing.BillId is not null)
                    return (Error: (IResult?)Results.Conflict(FromBillMessage), Moved: (Expense?)null, Splits: (List<string>?)null);

                if (currentUser.Id is not { } userId)
                    return (Error: (IResult?)Results.Unauthorized(), Moved: (Expense?)null, Splits: (List<string>?)null);

                var targetSpace = await (
                    from m in db.SpaceMembers.AsNoTracking()
                    join s in db.Spaces.AsNoTracking() on m.SpaceId equals s.Id
                    where m.SpaceId == destinationId && m.UserId == userId
                    select new { s.Id, s.IsPersonal }
                ).SingleOrDefaultAsync(ct);

                if (targetSpace is null)
                    return (Error: (IResult?)Results.NotFound(), Moved: (Expense?)null, Splits: (List<string>?)null);

                var existingSplits = currentSpace.IsPersonal
                    ? new List<string>()
                    : await SplitRules.LoadExpenseSplitsAsync(db, existing.Id, ct);

                if (!currentSpace.IsPersonal)
                {
                    var currentMemberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, ct);
                    if (SplitRules.IsLockedByFormerMember(currentMemberIds, existing.PaidByUserId, existingSplits))
                        return (
                            Error: (IResult?)Results.Conflict(SpaceMessages.LockedByFormerMember),
                            Moved: (Expense?)null,
                            Splits: (List<string>?)null);

                    if (existing.PaidByUserId != userId)
                        return (
                            Error: (IResult?)Results.Problem(
                                SpaceMessages.OnlyPayerCanMoveOut,
                                statusCode: StatusCodes.Status403Forbidden),
                            Moved: (Expense?)null,
                            Splits: (List<string>?)null);
                }

                List<string> targetSplits;
                string resolvedPayerId;

                if (targetSpace.IsPersonal)
                {
                    if (dto.SplitUserIds is { Count: > 0 }
                        && (currentSpace.IsPersonal || !SplitRules.SameUserSet(dto.SplitUserIds, existingSplits)))
                    {
                        return (
                            Error: (IResult?)Results.BadRequest(SplitRules.PersonalSplitsNotAllowed),
                            Moved: (Expense?)null,
                            Splits: (List<string>?)null);
                    }

                    var payerRes = SplitRules.ResolvePayer(
                        new HashSet<string>(StringComparer.Ordinal), isPersonal: true, dto.PaidByUserId, userId);
                    if (payerRes.Error is not null)
                        return (
                            Error: (IResult?)Results.BadRequest(payerRes.Error),
                            Moved: (Expense?)null,
                            Splits: (List<string>?)null);

                    targetSplits = new List<string>();
                    resolvedPayerId = payerRes.UserId!;
                }
                else
                {
                    var targetMemberIds = await SplitRules.LoadMemberIdsAsync(db, targetSpace.Id, ct);

                    var requestedForTarget = dto.SplitUserIds is { Count: > 0 }
                        && !currentSpace.IsPersonal
                        && SplitRules.SameUserSet(dto.SplitUserIds, existingSplits)
                        ? null
                        : dto.SplitUserIds;

                    var splitRes = SplitRules.ResolveCreateSplits(
                        targetMemberIds, isPersonal: false, requestedForTarget);
                    if (splitRes.Error is not null)
                        return (
                            Error: (IResult?)Results.BadRequest(splitRes.Error),
                            Moved: (Expense?)null,
                            Splits: (List<string>?)null);

                    var payerRes = SplitRules.ResolvePayer(
                        targetMemberIds, isPersonal: false, dto.PaidByUserId, userId);
                    if (payerRes.Error is not null)
                        return (
                            Error: (IResult?)Results.BadRequest(payerRes.Error),
                            Moved: (Expense?)null,
                            Splits: (List<string>?)null);

                    targetSplits = splitRes.UserIds!;
                    resolvedPayerId = payerRes.UserId!;
                }

                ExpenseMapper.ApplyEditableFields(dto, existing);
                existing.SpaceId = targetSpace.Id;
                existing.PaidByUserId = resolvedPayerId;

                db.Entry(existing).Property(e => e.Version).OriginalValue = dto.Version;
                existing.Version = dto.Version + 1;

                await SplitRules.SyncExpenseSplitsAsync(db, existing.Id, targetSplits, ct);

                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException)
                {
                    await transaction.RollbackAsync(ct);
                    return (
                        Error: (IResult?)Results.Conflict("The data has changed since your last read."),
                        Moved: (Expense?)null,
                        Splits: (List<string>?)null);
                }

                // Move all receipt photos without loading image bytes. The global
                // query filter still scopes to the source space for this request.
                await db.ReceiptPhotos
                    .Where(p => p.ExpenseId == id)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.SpaceId, targetSpace.Id), ct);

                await transaction.CommitAsync(ct);
                return (Error: (IResult?)null, Moved: (Expense?)existing, Splits: (List<string>?)targetSplits);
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
            return Results.Ok(ExpenseMapper.ToDto(
                moved,
                photoIds,
                paidByName,
                outcome.Splits,
                isLockedByFormerMember: false));
        });

        // PUT THE DATE
        //
        // The one write allowed on an expense a bill recorded: paying a bill late
        // can put it in the wrong month. Everything else about it follows the
        // bill, and BillSpending.Mirror leaves the date alone, so an edit made
        // here survives later edits to the bill. Works on a purchase too.
        group.MapPut("/{id:long}/date", async (
            long id,
            ExpenseDateDto dto,
            AppDbContext db,
            ICurrentSpace currentSpace,
            CancellationToken cancellationToken) =>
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

            List<string>? splits = null;
            var isLocked = false;
            if (!currentSpace.IsPersonal)
            {
                splits = await SplitRules.LoadExpenseSplitsAsync(db, id, cancellationToken);
                var memberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, cancellationToken);
                isLocked = SplitRules.IsLockedByFormerMember(memberIds, existing.PaidByUserId, splits);
            }

            return Results.Ok(ExpenseMapper.ToDto(
                existing,
                await db.PhotoIdsOfAsync(id, cancellationToken),
                await db.DisplayNameOfAsync(existing.PaidByUserId, cancellationToken),
                splits,
                isLocked));
        });

        // DELETE
        group.MapDelete("/{id:long}", async (
            long id,
            AppDbContext db,
            ICurrentSpace currentSpace,
            CancellationToken cancellationToken) =>
        {
            var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
            if (existing is null)
                return Results.NotFound();

            if (existing.BillId is not null)
                return Results.Conflict(FromBillMessage);

            if (!currentSpace.IsPersonal)
            {
                var memberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, cancellationToken);
                var splits = await SplitRules.LoadExpenseSplitsAsync(db, existing.Id, cancellationToken);
                if (SplitRules.IsLockedByFormerMember(memberIds, existing.PaidByUserId, splits))
                    return Results.Conflict(SpaceMessages.LockedByFormerMember);
            }

            db.Expenses.Remove(existing);
            await db.SaveChangesAsync(cancellationToken);

            return Results.NoContent();
        });
    }
}
