using BillsMinimalApi.Auth;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Mappers;
using BillsMinimalApi.Models;
using BillsMinimalApi.Photos;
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

            Expense entity;
            List<string> targetSplits;

            if (currentSpace.IsPersonal)
            {
                var emptyMembers = new HashSet<string>(StringComparer.Ordinal);
                var splitRes = SplitRules.ResolveCreateSplits(
                    emptyMembers, isPersonal: true, dto.SplitUserIds);
                if (splitRes.Error is not null)
                    return Results.BadRequest(splitRes.Error);

                var payerRes = SplitRules.ResolvePayer(
                    emptyMembers, isPersonal: true, dto.PaidByUserId, userId);
                if (payerRes.Error is not null)
                    return Results.BadRequest(payerRes.Error);

                targetSplits = splitRes.UserIds!;
                entity = ExpenseMapper.ToNewEntity(dto);
                entity.PaidByUserId = payerRes.UserId!;
                db.Expenses.Add(entity);
                await db.SaveChangesAsync(cancellationToken);
            }
            else
            {
                var strategy = db.Database.CreateExecutionStrategy();
                var createOutcome = await strategy.ExecuteAsync(async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);

                    await SplitRules.AcquireSpaceLockAsync(db, currentSpace.Id, ct);

                    var memberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, ct);
                    if (!memberIds.Contains(userId))
                        return (Error: (IResult?)Results.NotFound(), Created: (Expense?)null, Splits: (List<string>?)null);

                    var splitRes = SplitRules.ResolveCreateSplits(
                        memberIds, isPersonal: false, dto.SplitUserIds);
                    if (splitRes.Error is not null)
                        return (Error: (IResult?)Results.BadRequest(splitRes.Error), Created: (Expense?)null, Splits: (List<string>?)null);

                    var payerRes = SplitRules.ResolvePayer(
                        memberIds, isPersonal: false, dto.PaidByUserId, userId);
                    if (payerRes.Error is not null)
                        return (Error: (IResult?)Results.BadRequest(payerRes.Error), Created: (Expense?)null, Splits: (List<string>?)null);

                    var resolvedSplits = splitRes.UserIds!;
                    var created = ExpenseMapper.ToNewEntity(dto);
                    created.PaidByUserId = payerRes.UserId!;
                    db.Expenses.Add(created);
                    await db.SaveChangesAsync(ct);

                    SplitRules.AddExpenseSplits(db, created.Id, resolvedSplits);
                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    return (Error: (IResult?)null, Created: (Expense?)created, Splits: (List<string>?)resolvedSplits);
                }, cancellationToken);

                if (createOutcome.Error is not null)
                    return createOutcome.Error;

                entity = createOutcome.Created!;
                targetSplits = createOutcome.Splits!;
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
        group.MapPost("/paid", async (
            MarkPaidRequest request,
            AppDbContext db,
            ICurrentUser currentUser,
            ICurrentSpace currentSpace,
            CancellationToken cancellationToken) =>
        {
            var ids = (request.Ids ?? new List<long>()).Distinct().ToList();

            if (ids.Count > MarkPaidRequest.MaxIds)
                return Results.BadRequest($"At most {MarkPaidRequest.MaxIds} expenses at a time.");

            if (currentSpace.IsPersonal)
            {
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
            }

            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync<IResult>(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                await SplitRules.AcquireSpaceLockAsync(db, currentSpace.Id, ct);

                var memberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, ct);
                if (!memberIds.Contains(userId))
                    return Results.NotFound();

                var pending = await db.Expenses
                    .Where(e => ids.Contains(e.Id) && !e.Paid)
                    .ToListAsync(ct);

                foreach (var expense in pending)
                {
                    expense.Paid = true;
                    expense.Version++;
                }

                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException)
                {
                    await transaction.RollbackAsync(ct);
                    return Results.Conflict("The data has changed since your last read.");
                }

                await transaction.CommitAsync(ct);
                return Results.Ok(new ExpensePaidOutcome(pending.Count, ids.Count - pending.Count));
            }, cancellationToken);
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

            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var isMoving = dto.TargetSpaceId is { } targetSpaceId && targetSpaceId != currentSpace.Id;

            if (!isMoving && currentSpace.IsPersonal)
            {
                var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
                if (existing is null)
                    return Results.NotFound();

                if (existing.BillId is not null)
                    return Results.Conflict(FromBillMessage);

                if (dto.SplitUserIds is { Count: > 0 })
                    return Results.BadRequest(SplitRules.PersonalSplitsNotAllowed);

                var payerRes = SplitRules.ResolvePayer(
                    new HashSet<string>(StringComparer.Ordinal), isPersonal: true, dto.PaidByUserId, existing.PaidByUserId);
                if (payerRes.Error is not null)
                    return Results.BadRequest(payerRes.Error);

                var targetSplits = new List<string>();
                ExpenseMapper.ApplyEditableFields(dto, existing);
                existing.PaidByUserId = payerRes.UserId!;

                // Optimistic concurrency, exactly as the bill PUT does it: the
                // UPDATE's WHERE clause is built from the original value, so it has
                // to be the version the client read, not the one just loaded.
                db.Entry(existing).Property(e => e.Version).OriginalValue = dto.Version;
                existing.Version = dto.Version + 1;

                await SplitRules.SyncExpenseSplitsAsync(db, existing.Id, targetSplits, cancellationToken);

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
                    isLockedByFormerMember: false));
            }

            if (!isMoving)
            {
                var putStrategy = db.Database.CreateExecutionStrategy();
                var putOutcome = await putStrategy.ExecuteAsync(async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);

                    await SplitRules.AcquireSpaceLockAsync(db, currentSpace.Id, ct);

                    var currentMemberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, ct);
                    if (!currentMemberIds.Contains(userId))
                        return (Error: (IResult?)Results.NotFound(), Saved: (Expense?)null, Splits: (List<string>?)null, Locked: false);

                    var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id, ct);
                    if (existing is null)
                        return (Error: (IResult?)Results.NotFound(), Saved: (Expense?)null, Splits: (List<string>?)null, Locked: false);

                    if (existing.BillId is not null)
                        return (Error: (IResult?)Results.Conflict(FromBillMessage), Saved: (Expense?)null, Splits: (List<string>?)null, Locked: false);

                    var existingSplits = await SplitRules.LoadExpenseSplitsAsync(db, existing.Id, ct);
                    var isLocked = SplitRules.IsLockedByFormerMember(currentMemberIds, existing.PaidByUserId, existingSplits);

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
                            return (Error: (IResult?)Results.Conflict(SpaceMessages.LockedByFormerMember), Saved: (Expense?)null, Splits: (List<string>?)null, Locked: false);

                        targetSplits = existingSplits;
                        resolvedPayerId = existing.PaidByUserId;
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
                                return (Error: (IResult?)Results.BadRequest(splitRes.Error), Saved: (Expense?)null, Splits: (List<string>?)null, Locked: false);
                            targetSplits = splitRes.UserIds!;
                        }

                        var payerRes = SplitRules.ResolvePayer(
                            currentMemberIds, isPersonal: false, dto.PaidByUserId, existing.PaidByUserId);
                        if (payerRes.Error is not null)
                            return (Error: (IResult?)Results.BadRequest(payerRes.Error), Saved: (Expense?)null, Splits: (List<string>?)null, Locked: false);
                        resolvedPayerId = payerRes.UserId!;
                    }

                    ExpenseMapper.ApplyEditableFields(dto, existing);
                    existing.PaidByUserId = resolvedPayerId;

                    db.Entry(existing).Property(e => e.Version).OriginalValue = dto.Version;
                    existing.Version = dto.Version + 1;

                    if (!isLocked)
                    {
                        await SplitRules.SyncExpenseSplitsAsync(db, existing.Id, targetSplits, ct);
                    }

                    try
                    {
                        await db.SaveChangesAsync(ct);
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        await transaction.RollbackAsync(ct);
                        return (Error: (IResult?)Results.Conflict("The data has changed since your last read."), Saved: (Expense?)null, Splits: (List<string>?)null, Locked: false);
                    }

                    await transaction.CommitAsync(ct);
                    return (Error: (IResult?)null, Saved: (Expense?)existing, Splits: (List<string>?)targetSplits, Locked: isLocked);
                }, cancellationToken);

                if (putOutcome.Error is not null)
                    return putOutcome.Error;

                var saved = putOutcome.Saved!;
                return Results.Ok(ExpenseMapper.ToDto(
                    saved,
                    await db.PhotoIdsOfAsync(id, cancellationToken),
                    await db.DisplayNameOfAsync(saved.PaidByUserId, cancellationToken),
                    putOutcome.Splits,
                    putOutcome.Locked));
            }

            // Moving an expense updates Expenses, ExpenseSplits, and ReceiptPhotos
            // atomically in one transaction under the retrying execution strategy.
            var destinationId = dto.TargetSpaceId!.Value;
            var strategy = db.Database.CreateExecutionStrategy();

            var outcome = await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                var destIsPersonal = await db.Spaces
                    .AsNoTracking()
                    .Where(s => s.Id == destinationId)
                    .Select(s => (bool?)s.IsPersonal)
                    .SingleOrDefaultAsync(ct);

                if (destIsPersonal is null)
                    return (Error: (IResult?)Results.NotFound(), Moved: (Expense?)null, Splits: (List<string>?)null);

                // Acquire shared-space advisory lock(s) in ascending spaceId order
                // so Shared -> Shared moves never deadlock and always serialize with /leave.
                var lockIds = new List<long>(2);
                if (!currentSpace.IsPersonal)
                    lockIds.Add(currentSpace.Id);
                if (!destIsPersonal.Value)
                    lockIds.Add(destinationId);
                if (lockIds.Count > 0)
                    await SplitRules.AcquireSpaceLocksAsync(db, lockIds, ct);

                HashSet<string>? currentMemberIds = null;
                if (!currentSpace.IsPersonal)
                {
                    currentMemberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, ct);
                    if (!currentMemberIds.Contains(userId))
                        return (Error: (IResult?)Results.NotFound(), Moved: (Expense?)null, Splits: (List<string>?)null);
                }

                var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id, ct);
                if (existing is null)
                    return (Error: (IResult?)Results.NotFound(), Moved: (Expense?)null, Splits: (List<string>?)null);

                if (existing.BillId is not null)
                    return (Error: (IResult?)Results.Conflict(FromBillMessage), Moved: (Expense?)null, Splits: (List<string>?)null);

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
                    if (SplitRules.IsLockedByFormerMember(currentMemberIds!, existing.PaidByUserId, existingSplits))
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
            ICurrentUser currentUser,
            ICurrentSpace currentSpace,
            CancellationToken cancellationToken) =>
        {
            if (currentSpace.IsPersonal)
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
                    await db.DisplayNameOfAsync(existing.PaidByUserId, cancellationToken),
                    splitUserIds: null,
                    isLockedByFormerMember: false));
            }

            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var dateStrategy = db.Database.CreateExecutionStrategy();
            var dateOutcome = await dateStrategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                await SplitRules.AcquireSpaceLockAsync(db, currentSpace.Id, ct);

                var memberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, ct);
                if (!memberIds.Contains(userId))
                    return (Error: (IResult?)Results.NotFound(), Saved: (Expense?)null, Splits: (List<string>?)null, Locked: false);

                var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id, ct);
                if (existing is null)
                    return (Error: (IResult?)Results.NotFound(), Saved: (Expense?)null, Splits: (List<string>?)null, Locked: false);

                existing.Date = UtcDateTime.Normalize(dto.Date!.Value).Date;
                db.Entry(existing).Property(e => e.Version).OriginalValue = dto.Version;
                existing.Version = dto.Version + 1;

                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateConcurrencyException)
                {
                    await transaction.RollbackAsync(ct);
                    return (Error: (IResult?)Results.Conflict("The data has changed since your last read."), Saved: (Expense?)null, Splits: (List<string>?)null, Locked: false);
                }

                var splits = await SplitRules.LoadExpenseSplitsAsync(db, id, ct);
                var isLocked = SplitRules.IsLockedByFormerMember(memberIds, existing.PaidByUserId, splits);

                await transaction.CommitAsync(ct);
                return (Error: (IResult?)null, Saved: (Expense?)existing, Splits: (List<string>?)splits, Locked: isLocked);
            }, cancellationToken);

            if (dateOutcome.Error is not null)
                return dateOutcome.Error;

            var savedDate = dateOutcome.Saved!;
            return Results.Ok(ExpenseMapper.ToDto(
                savedDate,
                await db.PhotoIdsOfAsync(id, cancellationToken),
                await db.DisplayNameOfAsync(savedDate.PaidByUserId, cancellationToken),
                dateOutcome.Splits,
                dateOutcome.Locked));
        });

        // DELETE
        group.MapDelete("/{id:long}", async (
            long id,
            AppDbContext db,
            ICurrentUser currentUser,
            ICurrentSpace currentSpace,
            PhotoDeletionSignal deletionSignal,
            CancellationToken cancellationToken) =>
        {
            if (currentSpace.IsPersonal)
            {
                var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
                if (existing is null)
                    return Results.NotFound();

                if (existing.BillId is not null)
                    return Results.Conflict(FromBillMessage);

                db.Expenses.Remove(existing);
                await db.SaveChangesAsync(cancellationToken);
                deletionSignal.Notify();

                return Results.NoContent();
            }

            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var strategy = db.Database.CreateExecutionStrategy();
            var outcome = await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                await SplitRules.AcquireSpaceLockAsync(db, currentSpace.Id, ct);

                var memberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, ct);
                if (!memberIds.Contains(userId))
                    return (Result: Results.NotFound(), Deleted: false);

                var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id, ct);
                if (existing is null)
                    return (Result: Results.NotFound(), Deleted: false);

                if (existing.BillId is not null)
                    return (Result: Results.Conflict(FromBillMessage), Deleted: false);

                var splits = await SplitRules.LoadExpenseSplitsAsync(db, existing.Id, ct);
                if (SplitRules.IsLockedByFormerMember(memberIds, existing.PaidByUserId, splits))
                    return (Result: Results.Conflict(SpaceMessages.LockedByFormerMember), Deleted: false);

                db.Expenses.Remove(existing);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                return (Result: Results.NoContent(), Deleted: true);
            }, cancellationToken);

            if (outcome.Deleted)
            {
                deletionSignal.Notify();
            }

            return outcome.Result;
        });
    }
}
