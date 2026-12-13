using BillsMinimalApi.Auth;
using BillsMinimalApi.Billing;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Mappers;
using BillsMinimalApi.Models;
using BillsMinimalApi.Parsing;
using BillsMinimalApi.Queries;
using BillsMinimalApi.Repeating;
using BillsMinimalApi.Spaces;
using BillsMinimalApi.Spending;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BillsMinimalApi.Endpoints
{
    public static class BillEndPoints
    {
        /// <summary>The unique index on (SeriesId, DueDate) — see AppDbContext.</summary>
        private const string SeriesDateIndex = "IX_Bills_SeriesId_DueDate";

        private static bool IsSeriesDateTaken(DbUpdateException ex) =>
            ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: SeriesDateIndex,
            };

        private static string? LookupName(Dictionary<string, string> names, string? userId) =>
            userId is { } uid && names.TryGetValue(uid, out var name) ? name : null;

        private static async Task<List<BillDto>> MapBillDtosAsync(
            AppDbContext db,
            ICurrentSpace currentSpace,
            List<Bill> rows,
            CancellationToken cancellationToken)
        {
            if (rows.Count == 0)
            {
                return new List<BillDto>();
            }

            var payerNames = await db.DisplayNamesByIdAsync(
                rows.Select(b => b.PaidByUserId).Concat(rows.Select(b => b.Series?.PaidByUserId)),
                cancellationToken);

            Dictionary<long, List<string>>? splitsByBill = null;
            HashSet<string>? currentMemberIds = null;
            if (!currentSpace.IsPersonal)
            {
                splitsByBill = await SplitRules.LoadBillSplitsAsync(
                    db, rows.Select(b => b.Id).ToList(), cancellationToken);
                currentMemberIds = await SplitRules.LoadMemberIdsAsync(
                    db, currentSpace.Id, cancellationToken);
            }

            return rows.Select(b =>
            {
                var splits = splitsByBill is not null && splitsByBill.TryGetValue(b.Id, out var s)
                    ? s
                    : null;
                var isLocked = !currentSpace.IsPersonal
                    && b.Paid
                    && currentMemberIds is not null
                    && SplitRules.IsLockedByFormerMember(currentMemberIds, b.PaidByUserId, splits);

                return BillMapper.ToDto(
                    b,
                    LookupName(payerNames, b.PaidByUserId),
                    LookupName(payerNames, b.Series?.PaidByUserId),
                    splits,
                    isLocked);
            }).ToList();
        }

        public static void MapBillEndpoints(this IEndpointRouteBuilder app)
        {
            // Every GET here first brings the user's repeating bills up to date.
            var group = app.MapGroup("/restapi/BillDtos")
                       .WithTags("Bills")
                       .AddEndpointFilter<CatchUpFilter>();

            // GET A PAGE
            //
            // This used to be `db.Bills.ToListAsync()` — every row, every time,
            // with the client left to filter, sort and paginate it. The work now
            // happens in Postgres: the filters below compose into a single
            // statement whose LIMIT is what bounds the response, and pageSize is
            // clamped in BillQuery.Parse so that asking for the whole table is
            // not an option a client has.
            group.MapGet("/", async (
                AppDbContext db,
                ICurrentSpace currentSpace,
                CancellationToken cancellationToken,
                int? page = null,
                int? pageSize = null,
                string? search = null,
                string? status = null,
                string? sort = null,
                string? dir = null,
                DateTime? from = null,
                DateTime? to = null) =>
            {
                var query = BillQuery.Parse(page, pageSize, search, status, sort, dir, from, to);

                // Read once and pass it down: "overdue" is a comparison against
                // today, and a request that straddled midnight would otherwise
                // count with one date and page with another.
                var today = UtcDateTime.Today;

                var filtered = db.Bills
                    .AsNoTracking()
                    .Include(b => b.Series)
                    .ApplyFilters(query, today);

                var totalCount = await filtered.CountAsync(cancellationToken);

                // Clamp to the last page rather than serving an empty one. The
                // set can shrink under a client that is standing on page 5 —
                // a delete, or another user's write — and an empty table with
                // "showing 0 of 40" reads as a bug.
                var totalPages = Math.Max(1, (int)Math.Ceiling(totalCount / (double)query.PageSize));
                var currentPage = Math.Clamp(query.Page, 1, totalPages);

                // Materialise the page first, then map. BillMapper.ToDto is a
                // method call EF cannot translate, and inlining the projection
                // here instead would leave two definitions of what a BillDto is.
                var rows = await filtered
                    .ApplySort(query)
                    .Skip((currentPage - 1) * query.PageSize)
                    .Take(query.PageSize)
                    .ToListAsync(cancellationToken);

                var items = await MapBillDtosAsync(db, currentSpace, rows, cancellationToken);

                return Results.Ok(new PagedResult<BillDto>
                {
                    Items = items,
                    Page = currentPage,
                    PageSize = query.PageSize,
                    TotalCount = totalCount,
                });
            });

            // EXPORT BILLS FOR REPORTS CSV (PRO-ONLY)
            //
            // Registered before /{id:long} for the same reason as /summary.
            group.MapGet("/export", async (
                AppDbContext db,
                ICurrentUser currentUser,
                ICurrentSpace currentSpace,
                EntitlementService entitlements,
                CancellationToken cancellationToken,
                DateTime? from = null,
                DateTime? to = null) =>
            {
                if (currentUser.Id is not { } userId)
                    return Results.Unauthorized();

                var plan = await entitlements.GetEffectivePlanAsync(userId, cancellationToken);
                var limits = PlanLimits.For(plan);
                if (!limits.CanExportCsv)
                {
                    return QuotaResults.Exceeded(
                        QuotaErrorCodes.CsvExportProOnly,
                        "Reports CSV export is included in Pro. Upgrade to Pro to export bills to CSV.",
                        upgradeAvailable: plan == PlanTier.Free);
                }

                var rows = await db.Bills
                    .AsNoTracking()
                    .Include(b => b.Series)
                    .ApplyWindow(from, to)
                    .OrderBy(b => b.DueDate)
                    .ThenBy(b => b.Id)
                    .ToListAsync(cancellationToken);

                return Results.Ok(await MapBillDtosAsync(db, currentSpace, rows, cancellationToken));
            });

            // GET THE REPORT
            //
            // Before the id route, or "/summary" would be tried against
            // "/{id:long}" first. It does not match — the constraint sees to
            // that — but relying on a route constraint to disambiguate two
            // endpoints is a fragile thing to leave lying around.
            group.MapGet("/summary", async (
                AppDbContext db,
                CancellationToken cancellationToken,
                DateTime? from = null,
                DateTime? to = null) =>
            {
                var summary = await BillSummaryBuilder.BuildAsync(
                    db, from, to, UtcDateTime.Today, cancellationToken);

                return Results.Ok(summary);
            });

            // PARSE A LINE OF TEXT
            //
            // Reads and returns; it never touches the DbContext. The client
            // renders the reading, the user corrects it, and the bill is created
            // through POST "/" like any other — so a misread costs a keystroke
            // rather than a row that has to be found and fixed.
            //
            // Today is read here rather than in the parser so that "fri" is
            // resolved against the server's clock, which is the same clock every
            // other date comparison in this API uses.
            group.MapPost("/parse", (ParseBillRequest request) =>
                Results.Ok(BillTextParser.Parse(request.Text, UtcDateTime.Today)));

            // GET BY ID
            group.MapGet("/{id:long}", async (
                long id,
                AppDbContext db,
                ICurrentSpace currentSpace,
                CancellationToken cancellationToken) =>
            {
                var bill = await db.Bills
                    .AsNoTracking()
                    .Include(b => b.Series)
                    .SingleOrDefaultAsync(b => b.Id == id, cancellationToken);

                if (bill is null)
                    return Results.NotFound();

                var payerNames = await db.DisplayNamesByIdAsync(
                    [bill.PaidByUserId, bill.Series?.PaidByUserId], cancellationToken);

                List<string>? splits = null;
                var isLocked = false;
                if (!currentSpace.IsPersonal)
                {
                    splits = await SplitRules.LoadBillSplitsAsync(db, bill.Id, cancellationToken);
                    if (bill.Paid)
                    {
                        var memberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, cancellationToken);
                        isLocked = SplitRules.IsLockedByFormerMember(memberIds, bill.PaidByUserId, splits);
                    }
                }

                return Results.Ok(BillMapper.ToDto(
                    bill,
                    LookupName(payerNames, bill.PaidByUserId),
                    LookupName(payerNames, bill.Series?.PaidByUserId),
                    splits,
                    isLocked));
            });

            // POST
            group.MapPost("/", async (
                BillDto dto,
                AppDbContext db,
                ICurrentUser currentUser,
                ICurrentSpace currentSpace,
                TimeProvider time,
                CancellationToken cancellationToken) =>
            {
                if (dto.IsCardPayment && dto.ChargedToCard)
                    return Results.BadRequest(BillMessages.BothCardFlags);

                if (!currentSpace.IsPersonal && dto.IsCardPayment)
                    return Results.BadRequest(SpaceMessages.NoCardPaymentInShared);

                if (currentUser.Id is not { } userId)
                    return Results.Unauthorized();

                var todayForSeries = dto.Repeat is not null ? UtcDateTime.TodayFrom(time) : default;
                RepeatSchedule? repeatSchedule = null;
                bool repeatPaysItself = false;

                // Validate repeating schedule shape/dates before starting a transaction.
                if (dto.Repeat is { } repeat)
                {
                    repeatSchedule = repeat.Schedule();
                    if (!repeatSchedule.IsValid())
                        return Results.BadRequest(BillMessages.InvalidSchedule);

                    var normalizedDue = UtcDateTime.Normalize(dto.DueDate);
                    if (RepeatSchedule.IsTooOld(normalizedDue, todayForSeries))
                        return Results.BadRequest(BillMessages.TooOld);

                    if (!repeatSchedule.CanFollow(normalizedDue))
                        return Results.BadRequest(BillMessages.TooFarAhead);

                    repeatPaysItself = repeat.PaysItself;
                }

                Bill BuildEntity(string? resolvedPayerId, string? repeatPayerId)
                {
                    // ToNewEntity, not ToEntity: a client-supplied Id must never
                    // reach the identity column. See BillMapper for why.
                    var created = BillMapper.ToNewEntity(dto);
                    created.PaidByUserId = resolvedPayerId;

                    // A schedule starts a series with the bill, in the same write.
                    if (repeatSchedule is not null)
                    {
                        created.Series = RepeatingBills.Start(
                            created, repeatSchedule, repeatPaysItself, todayForSeries, repeatPayerId);
                    }

                    return created;
                }

                var paidOn = UtcDateTime.Today;
                Bill entity;
                List<string> targetSplits;

                if (currentSpace.IsPersonal)
                {
                    var emptyMembers = new HashSet<string>(StringComparer.Ordinal);
                    var splitResolution = SplitRules.ResolveCreateSplits(
                        emptyMembers, isPersonal: true, dto.SplitUserIds);
                    if (splitResolution.Error is not null)
                        return Results.BadRequest(splitResolution.Error);

                    string? resolvedPayerId = null;
                    if (dto.Paid)
                    {
                        var payerResolution = SplitRules.ResolvePayer(
                            emptyMembers, isPersonal: true, dto.PaidByUserId, userId);
                        if (payerResolution.Error is not null)
                            return Results.BadRequest(payerResolution.Error);
                        resolvedPayerId = payerResolution.UserId;
                    }

                    string? repeatPayerId = null;
                    if (repeatSchedule is not null && repeatPaysItself)
                    {
                        var repeatPayerResolution = SplitRules.ResolvePayer(
                            emptyMembers, isPersonal: true, dto.Repeat!.PaidByUserId, userId);
                        if (repeatPayerResolution.Error is not null)
                            return Results.BadRequest(repeatPayerResolution.Error);
                        repeatPayerId = repeatPayerResolution.UserId;
                    }

                    targetSplits = splitResolution.UserIds!;
                    entity = BuildEntity(resolvedPayerId, repeatPayerId);
                    db.Bills.Add(entity);
                    await BillSpending.ReconcileAsync(db, entity, paidOn, targetSplits, cancellationToken);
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
                            return (Error: (IResult?)Results.NotFound(), Created: (Bill?)null, Splits: (List<string>?)null);

                        var splitResolution = SplitRules.ResolveCreateSplits(
                            memberIds, isPersonal: false, dto.SplitUserIds);
                        if (splitResolution.Error is not null)
                            return (Error: (IResult?)Results.BadRequest(splitResolution.Error), Created: (Bill?)null, Splits: (List<string>?)null);

                        string? resolvedPayerId = null;
                        if (dto.Paid)
                        {
                            var payerResolution = SplitRules.ResolvePayer(
                                memberIds, isPersonal: false, dto.PaidByUserId, userId);
                            if (payerResolution.Error is not null)
                                return (Error: (IResult?)Results.BadRequest(payerResolution.Error), Created: (Bill?)null, Splits: (List<string>?)null);
                            resolvedPayerId = payerResolution.UserId;
                        }

                        string? repeatPayerId = null;
                        if (repeatSchedule is not null && repeatPaysItself)
                        {
                            var repeatPayerResolution = SplitRules.ResolvePayer(
                                memberIds, isPersonal: false, dto.Repeat!.PaidByUserId, userId);
                            if (repeatPayerResolution.Error is not null)
                                return (Error: (IResult?)Results.BadRequest(repeatPayerResolution.Error), Created: (Bill?)null, Splits: (List<string>?)null);
                            repeatPayerId = repeatPayerResolution.UserId;
                        }

                        var resolvedSplits = splitResolution.UserIds!;
                        var created = BuildEntity(resolvedPayerId, repeatPayerId);
                        db.Bills.Add(created);

                        // A bill can be created already paid, and then it is spending
                        // from the start. Same transaction, so all rows or none.
                        var pendingExpSplits = await BillSpending.ReconcileAsync(
                            db, created, paidOn, resolvedSplits, ct);

                        await db.SaveChangesAsync(ct);

                        SplitRules.AddBillSplits(db, created.Id, resolvedSplits);
                        if (pendingExpSplits is { } pending)
                        {
                            SplitRules.AddExpenseSplits(db, pending.Expense.Id, pending.UserIds);
                        }

                        await db.SaveChangesAsync(ct);
                        await transaction.CommitAsync(ct);
                        return (Error: (IResult?)null, Created: (Bill?)created, Splits: (List<string>?)resolvedSplits);
                    }, cancellationToken);

                    if (createOutcome.Error is not null)
                        return createOutcome.Error;

                    entity = createOutcome.Created!;
                    targetSplits = createOutcome.Splits!;
                }

                var payerNames = await db.DisplayNamesByIdAsync(
                    [entity.PaidByUserId, entity.Series?.PaidByUserId], cancellationToken);

                return Results.Created(
                    $"/restapi/BillDtos/{entity.Id}",
                    BillMapper.ToDto(
                        entity,
                        LookupName(payerNames, entity.PaidByUserId),
                        LookupName(payerNames, entity.Series?.PaidByUserId),
                        targetSplits,
                        isLockedByFormerMember: false));
            });

            // PUT
            group.MapPut("/{id:long}", async (
                long id,
                BillDto dto,
                AppDbContext db,
                ICurrentUser currentUser,
                ICurrentSpace currentSpace,
                TimeProvider time,
                CancellationToken cancellationToken) =>
            {
                if (id != dto.Id)
                    return Results.BadRequest("ID mismatch");

                if (dto.IsCardPayment && dto.ChargedToCard)
                    return Results.BadRequest(BillMessages.BothCardFlags);

                var isMoving = dto.TargetSpaceId is { } targetSpaceId && targetSpaceId != currentSpace.Id;

                if (!isMoving && !currentSpace.IsPersonal && dto.IsCardPayment)
                    return Results.BadRequest(SpaceMessages.NoCardPaymentInShared);

                if (currentUser.Id is not { } userId)
                    return Results.Unauthorized();

                var strategy = db.Database.CreateExecutionStrategy();
                var todayForSeries = UtcDateTime.TodayFrom(time);
                var paidOn = UtcDateTime.Today;

                var putOutcome = await strategy.ExecuteAsync(async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);

                    if (isMoving)
                    {
                        var destinationId = dto.TargetSpaceId!.Value;
                        var destIsPersonal = await db.Spaces
                            .AsNoTracking()
                            .Where(s => s.Id == destinationId)
                            .Select(s => (bool?)s.IsPersonal)
                            .SingleOrDefaultAsync(ct);

                        if (destIsPersonal is null)
                            return (Error: (IResult?)Results.NotFound(), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        // Acquire shared-space advisory lock(s) in ascending spaceId
                        // order so Shared -> Shared moves never deadlock and serialize
                        // with POST /restapi/spaces/{id}/leave.
                        var lockIds = new List<long>(2);
                        if (!currentSpace.IsPersonal)
                            lockIds.Add(currentSpace.Id);
                        if (!destIsPersonal.Value)
                            lockIds.Add(destinationId);
                        if (lockIds.Count > 0)
                            await SplitRules.AcquireSpaceLocksAsync(db, lockIds, ct);
                    }
                    else if (!currentSpace.IsPersonal)
                    {
                        await SplitRules.AcquireSpaceLockAsync(db, currentSpace.Id, ct);
                    }

                    HashSet<string> currentMemberIds;
                    if (currentSpace.IsPersonal)
                    {
                        currentMemberIds = new HashSet<string>(StringComparer.Ordinal);
                    }
                    else
                    {
                        currentMemberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, ct);
                        if (!currentMemberIds.Contains(userId))
                            return (Error: (IResult?)Results.NotFound(), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);
                    }

                    var existing = await db.Bills
                        .Include(b => b.Series)
                        .SingleOrDefaultAsync(b => b.Id == id, ct);

                    if (existing is null)
                        return (Error: (IResult?)Results.NotFound(), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                    var dueBefore = existing.DueDate;
                    var paidBefore = existing.Paid;
                    var paidByBefore = existing.PaidByUserId;

                    var existingSplits = currentSpace.IsPersonal
                        ? new List<string>()
                        : await SplitRules.LoadBillSplitsAsync(db, existing.Id, ct);

                    var isLocked = !currentSpace.IsPersonal
                        && paidBefore
                        && SplitRules.IsLockedByFormerMember(currentMemberIds, paidByBefore, existingSplits);

                    List<string> targetSplits;
                    string? resolvedPayerId;

                    if (isMoving)
                    {
                        if (existing.SeriesId is not null)
                            return (Error: (IResult?)Results.BadRequest(SpaceMessages.CannotMoveRepeating), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        var targetSpace = await (
                            from m in db.SpaceMembers.AsNoTracking()
                            join s in db.Spaces.AsNoTracking() on m.SpaceId equals s.Id
                            where m.SpaceId == dto.TargetSpaceId!.Value && m.UserId == userId
                            select new { s.Id, s.IsPersonal }
                        ).SingleOrDefaultAsync(ct);

                        if (targetSpace is null)
                            return (Error: (IResult?)Results.NotFound(), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        if (isLocked)
                            return (Error: (IResult?)Results.Conflict(SpaceMessages.LockedByFormerMember), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        if (!targetSpace.IsPersonal && (existing.IsCardPayment || dto.IsCardPayment))
                            return (Error: (IResult?)Results.BadRequest(SpaceMessages.NoCardPaymentInShared), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        // Check original paid state & payer BEFORE applying dto.Paid so a
                        // non-payer cannot unpay-and-move someone else's paid bill in one PUT.
                        if (!currentSpace.IsPersonal && paidBefore && paidByBefore != userId)
                            return (
                                Error: (IResult?)Results.Problem(
                                    SpaceMessages.OnlyPayerCanMoveOut,
                                    statusCode: StatusCodes.Status403Forbidden),
                                Saved: (Bill?)null,
                                Splits: (List<string>?)null,
                                Locked: false);

                        if (targetSpace.IsPersonal)
                        {
                            if (dto.SplitUserIds is { Count: > 0 }
                                && (currentSpace.IsPersonal || !SplitRules.SameUserSet(dto.SplitUserIds, existingSplits)))
                            {
                                return (Error: (IResult?)Results.BadRequest(SplitRules.PersonalSplitsNotAllowed), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);
                            }

                            targetSplits = new List<string>();
                            if (dto.Paid)
                            {
                                var payerRes = SplitRules.ResolvePayer(
                                    currentMemberIds, isPersonal: true, dto.PaidByUserId, userId);
                                if (payerRes.Error is not null)
                                    return (Error: (IResult?)Results.BadRequest(payerRes.Error), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);
                                resolvedPayerId = payerRes.UserId;
                            }
                            else
                            {
                                resolvedPayerId = null;
                            }
                        }
                        else
                        {
                            var targetMemberIds = await SplitRules.LoadMemberIdsAsync(
                                db, targetSpace.Id, ct);

                            var requestedForTarget = dto.SplitUserIds is { Count: > 0 }
                                && !currentSpace.IsPersonal
                                && SplitRules.SameUserSet(dto.SplitUserIds, existingSplits)
                                ? null
                                : dto.SplitUserIds;

                            var splitRes = SplitRules.ResolveCreateSplits(
                                targetMemberIds, isPersonal: false, requestedForTarget);
                            if (splitRes.Error is not null)
                                return (Error: (IResult?)Results.BadRequest(splitRes.Error), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                            targetSplits = splitRes.UserIds!;
                            if (dto.Paid)
                            {
                                var payerRes = SplitRules.ResolvePayer(
                                    targetMemberIds, isPersonal: false, dto.PaidByUserId, userId);
                                if (payerRes.Error is not null)
                                    return (Error: (IResult?)Results.BadRequest(payerRes.Error), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);
                                resolvedPayerId = payerRes.UserId;
                            }
                            else
                            {
                                resolvedPayerId = null;
                            }
                        }
                    }
                    else if (isLocked)
                    {
                        var amountChanged = dto.PaymentDue != existing.PaymentDue;
                        var unpaidRequested = !dto.Paid;
                        var payerChanged = !string.IsNullOrEmpty(dto.PaidByUserId)
                            && !string.Equals(dto.PaidByUserId, paidByBefore, StringComparison.Ordinal);
                        var splitsChanged = dto.SplitUserIds is not null
                            && !SplitRules.SameUserSet(dto.SplitUserIds, existingSplits);

                        if (amountChanged || unpaidRequested || payerChanged || splitsChanged)
                            return (Error: (IResult?)Results.Conflict(SpaceMessages.LockedByFormerMember), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        targetSplits = existingSplits;
                        resolvedPayerId = paidByBefore;
                    }
                    else if (currentSpace.IsPersonal)
                    {
                        if (dto.SplitUserIds is { Count: > 0 })
                            return (Error: (IResult?)Results.BadRequest(SplitRules.PersonalSplitsNotAllowed), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        targetSplits = new List<string>();
                        if (dto.Paid)
                        {
                            var payerRes = SplitRules.ResolvePayer(
                                currentMemberIds, isPersonal: true, dto.PaidByUserId, userId);
                            if (payerRes.Error is not null)
                                return (Error: (IResult?)Results.BadRequest(payerRes.Error), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);
                            resolvedPayerId = payerRes.UserId;
                        }
                        else
                        {
                            resolvedPayerId = null;
                        }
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
                                return (Error: (IResult?)Results.BadRequest(splitRes.Error), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);
                            targetSplits = splitRes.UserIds!;
                        }

                        if (dto.Paid)
                        {
                            var fallbackPayer = paidBefore && !string.IsNullOrEmpty(paidByBefore)
                                ? paidByBefore
                                : userId;
                            var payerRes = SplitRules.ResolvePayer(
                                currentMemberIds, isPersonal: false, dto.PaidByUserId, fallbackPayer);
                            if (payerRes.Error is not null)
                                return (Error: (IResult?)Results.BadRequest(payerRes.Error), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);
                            resolvedPayerId = payerRes.UserId;
                        }
                        else
                        {
                            resolvedPayerId = null;
                        }
                    }

                    BillMapper.ApplyEditableFields(dto, existing);
                    existing.PaidByUserId = resolvedPayerId;

                    if (isMoving)
                    {
                        existing.SpaceId = dto.TargetSpaceId!.Value;
                    }

                    // Moving the series' latest bill moves the series: the next bill
                    // is made one step after wherever this one now is, on its day.
                    // Moving any other bill moves only that bill.
                    if (existing.Series is { Stopped: false } series
                        && dueBefore == series.LastDueDate
                        && existing.DueDate != dueBefore)
                    {
                        if (RepeatSchedule.IsTooOld(existing.DueDate, todayForSeries))
                            return (Error: (IResult?)Results.BadRequest(BillMessages.TooOld), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        if (!series.Schedule().CanFollow(existing.DueDate))
                            return (Error: (IResult?)Results.BadRequest(BillMessages.TooFarAhead), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        series.LastDueDate = existing.DueDate;
                        series.AnchorDay = existing.DueDate.Day;
                    }

                    // Optimistic concurrency. EF builds the UPDATE's WHERE clause
                    // from the *original* value of the concurrency token, and the
                    // load above read it microseconds ago — so assigning
                    // existing.Version alone can never conflict. Overwriting
                    // OriginalValue with what the client believed the version to be
                    // is what makes the check real.
                    db.Entry(existing).Property(b => b.Version).OriginalValue = dto.Version;
                    existing.Version = dto.Version + 1;

                    if (!isLocked)
                    {
                        await SplitRules.SyncBillSplitsAsync(db, existing.Id, targetSplits, ct);
                    }

                    // Every paid-status change reaches the server through this route
                    // or POST — the Bills page's bulk "mark paid" is a series of
                    // these — so this is the one place spending is kept in step.
                    var pendingExpSplits = await BillSpending.ReconcileAsync(
                        db, existing, paidOn, targetSplits, ct);

                    try
                    {
                        await db.SaveChangesAsync(ct);

                        if (pendingExpSplits is { } pending)
                        {
                            SplitRules.AddExpenseSplits(db, pending.Expense.Id, pending.UserIds);
                            await db.SaveChangesAsync(ct);
                        }
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        await transaction.RollbackAsync(ct);
                        return (Error: (IResult?)Results.Conflict(BillMessages.Changed), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);
                    }
                    catch (DbUpdateException ex) when (IsSeriesDateTaken(ex))
                    {
                        await transaction.RollbackAsync(ct);
                        return (Error: (IResult?)Results.Conflict(BillMessages.DateTaken), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);
                    }

                    await transaction.CommitAsync(ct);

                    var resultIsLocked = !isMoving
                        && !currentSpace.IsPersonal
                        && existing.Paid
                        && SplitRules.IsLockedByFormerMember(currentMemberIds, existing.PaidByUserId, targetSplits);

                    return (Error: (IResult?)null, Saved: (Bill?)existing, Splits: (List<string>?)targetSplits, Locked: resultIsLocked);
                }, cancellationToken);

                if (putOutcome.Error is not null)
                    return putOutcome.Error;

                var saved = putOutcome.Saved!;
                var payerNames = await db.DisplayNamesByIdAsync(
                    [saved.PaidByUserId, saved.Series?.PaidByUserId], cancellationToken);

                return Results.Ok(BillMapper.ToDto(
                    saved,
                    LookupName(payerNames, saved.PaidByUserId),
                    LookupName(payerNames, saved.Series?.PaidByUserId),
                    putOutcome.Splits,
                    putOutcome.Locked));
            });

            // DELETE
            group.MapDelete("/{id:long}", async (
                long id,
                AppDbContext db,
                ICurrentUser currentUser,
                ICurrentSpace currentSpace,
                CancellationToken cancellationToken) =>
            {
                if (currentSpace.IsPersonal)
                {
                    var existing = await db.Bills.SingleOrDefaultAsync(b => b.Id == id, cancellationToken);
                    if (existing is null) return Results.NotFound();

                    db.Bills.Remove(existing);

                    // A series with no bill left has nothing to copy the next one
                    // from, so it has ended.
                    if (existing.SeriesId is { } seriesId
                        && !await db.Bills.AnyAsync(b => b.SeriesId == seriesId && b.Id != id, cancellationToken))
                    {
                        var series = await db.BillSeries.FindAsync([seriesId], cancellationToken);
                        if (series is not null)
                            series.Stopped = true;
                    }

                    await db.SaveChangesAsync(cancellationToken);

                    return Results.NoContent();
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

                    var existing = await db.Bills.SingleOrDefaultAsync(b => b.Id == id, ct);
                    if (existing is null)
                        return Results.NotFound();

                    if (existing.Paid)
                    {
                        var splits = await SplitRules.LoadBillSplitsAsync(db, existing.Id, ct);
                        if (SplitRules.IsLockedByFormerMember(memberIds, existing.PaidByUserId, splits))
                            return Results.Conflict(SpaceMessages.LockedByFormerMember);
                    }

                    db.Bills.Remove(existing);

                    if (existing.SeriesId is { } seriesId
                        && !await db.Bills.AnyAsync(b => b.SeriesId == seriesId && b.Id != id, ct))
                    {
                        var series = await db.BillSeries.FindAsync([seriesId], ct);
                        if (series is not null)
                            series.Stopped = true;
                    }

                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);

                    return Results.NoContent();
                }, cancellationToken);
            });

            // MAKE A BILL REPEAT, OR CHANGE HOW ITS SERIES REPEATS
            //
            // A bill in no series — or in one that has stopped — starts a new
            // series from itself. A bill in a running series changes that
            // series, checked against the version the sheet was opened with.
            group.MapPut("/{id:long}/repeat", async (
                long id,
                RepeatRequest request,
                AppDbContext db,
                ICurrentUser currentUser,
                ICurrentSpace currentSpace,
                TimeProvider time,
                CancellationToken cancellationToken) =>
            {
                if (currentUser.Id is not { } userId)
                    return Results.Unauthorized();

                var schedule = new RepeatSchedule(request.Unit, request.Every);
                if (!schedule.IsValid())
                    return Results.BadRequest(BillMessages.InvalidSchedule);

                var today = UtcDateTime.TodayFrom(time);

                if (currentSpace.IsPersonal)
                {
                    var bill = await db.Bills
                        .Include(b => b.Series)
                        .SingleOrDefaultAsync(b => b.Id == id, cancellationToken);

                    if (bill is null)
                        return Results.NotFound();

                    string? repeatPayerId = null;
                    if (request.PaysItself)
                    {
                        var fallbackPayer = bill.Series is { Stopped: false, PaysItself: true } activeSeries
                            && !string.IsNullOrEmpty(activeSeries.PaidByUserId)
                            ? activeSeries.PaidByUserId
                            : userId;

                        var payerRes = SplitRules.ResolvePayer(
                            new HashSet<string>(StringComparer.Ordinal), isPersonal: true, request.PaidByUserId, fallbackPayer);
                        if (payerRes.Error is not null)
                            return Results.BadRequest(payerRes.Error);
                        repeatPayerId = payerRes.UserId;
                    }

                    if (bill.Series is { Stopped: false } series)
                    {
                        if (request.Version != series.Version)
                            return Results.Conflict(BillMessages.Changed);

                        // The new schedule has to have a date after where the series
                        // has reached.
                        if (!schedule.CanFollow(series.LastDueDate))
                            return Results.BadRequest(BillMessages.TooFarAhead);

                        // EF checks the loaded version in the UPDATE's WHERE, which
                        // catches a change that lands between this read and the save.
                        series.Version++;
                        RepeatingBills.Change(series, schedule, request.PaysItself, today, repeatPayerId);
                    }
                    else
                    {
                        if (RepeatSchedule.IsTooOld(bill.DueDate, today))
                            return Results.BadRequest(BillMessages.TooOld);

                        if (!schedule.CanFollow(bill.DueDate))
                            return Results.BadRequest(BillMessages.TooFarAhead);

                        bill.Series = RepeatingBills.Start(bill, schedule, request.PaysItself, today, repeatPayerId);
                        bill.Version++;
                    }

                    try
                    {
                        await db.SaveChangesAsync(cancellationToken);
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        return Results.Conflict(BillMessages.Changed);
                    }

                    var personalPayerNames = await db.DisplayNamesByIdAsync(
                        [bill.PaidByUserId, bill.Series?.PaidByUserId], cancellationToken);

                    return Results.Ok(BillMapper.ToDto(
                        bill,
                        LookupName(personalPayerNames, bill.PaidByUserId),
                        LookupName(personalPayerNames, bill.Series?.PaidByUserId),
                        splitUserIds: null,
                        isLockedByFormerMember: false));
                }

                var strategy = db.Database.CreateExecutionStrategy();
                var repeatOutcome = await strategy.ExecuteAsync(async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);

                    await SplitRules.AcquireSpaceLockAsync(db, currentSpace.Id, ct);

                    var memberIds = await SplitRules.LoadMemberIdsAsync(db, currentSpace.Id, ct);
                    if (!memberIds.Contains(userId))
                        return (Error: (IResult?)Results.NotFound(), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                    var bill = await db.Bills
                        .Include(b => b.Series)
                        .SingleOrDefaultAsync(b => b.Id == id, ct);

                    if (bill is null)
                        return (Error: (IResult?)Results.NotFound(), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                    if (bill.IsCardPayment)
                        return (Error: (IResult?)Results.BadRequest(SpaceMessages.NoCardPaymentInShared), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                    string? repeatPayerId = null;
                    if (request.PaysItself)
                    {
                        var fallbackPayer = bill.Series is { Stopped: false, PaysItself: true } activeSeries
                            && !string.IsNullOrEmpty(activeSeries.PaidByUserId)
                            && memberIds.Contains(activeSeries.PaidByUserId)
                            ? activeSeries.PaidByUserId
                            : userId;

                        var payerRes = SplitRules.ResolvePayer(
                            memberIds, isPersonal: false, request.PaidByUserId, fallbackPayer);
                        if (payerRes.Error is not null)
                            return (Error: (IResult?)Results.BadRequest(payerRes.Error), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);
                        repeatPayerId = payerRes.UserId;
                    }

                    if (bill.Series is { Stopped: false } series)
                    {
                        if (request.Version != series.Version)
                            return (Error: (IResult?)Results.Conflict(BillMessages.Changed), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        if (!schedule.CanFollow(series.LastDueDate))
                            return (Error: (IResult?)Results.BadRequest(BillMessages.TooFarAhead), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        series.Version++;
                        RepeatingBills.Change(series, schedule, request.PaysItself, today, repeatPayerId);
                    }
                    else
                    {
                        if (RepeatSchedule.IsTooOld(bill.DueDate, today))
                            return (Error: (IResult?)Results.BadRequest(BillMessages.TooOld), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        if (!schedule.CanFollow(bill.DueDate))
                            return (Error: (IResult?)Results.BadRequest(BillMessages.TooFarAhead), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);

                        bill.Series = RepeatingBills.Start(bill, schedule, request.PaysItself, today, repeatPayerId);
                        bill.Version++;
                    }

                    try
                    {
                        await db.SaveChangesAsync(ct);
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        await transaction.RollbackAsync(ct);
                        return (Error: (IResult?)Results.Conflict(BillMessages.Changed), Saved: (Bill?)null, Splits: (List<string>?)null, Locked: false);
                    }

                    var splits = await SplitRules.LoadBillSplitsAsync(db, bill.Id, ct);
                    var isLocked = bill.Paid
                        && SplitRules.IsLockedByFormerMember(memberIds, bill.PaidByUserId, splits);

                    await transaction.CommitAsync(ct);
                    return (Error: (IResult?)null, Saved: (Bill?)bill, Splits: (List<string>?)splits, Locked: isLocked);
                }, cancellationToken);

                if (repeatOutcome.Error is not null)
                    return repeatOutcome.Error;

                var savedBill = repeatOutcome.Saved!;
                var payerNames = await db.DisplayNamesByIdAsync(
                    [savedBill.PaidByUserId, savedBill.Series?.PaidByUserId], cancellationToken);

                return Results.Ok(BillMapper.ToDto(
                    savedBill,
                    LookupName(payerNames, savedBill.PaidByUserId),
                    LookupName(payerNames, savedBill.Series?.PaidByUserId),
                    repeatOutcome.Splits,
                    repeatOutcome.Locked));
            });

            // STOP REPEATING
            //
            // The series is cancelled, so the bills it made ahead of time go too.
            // Paid and late ones are history and stay. An unpaid bill has no
            // expense, so nothing of the ledger changes. Stopping a bill that
            // doesn't repeat is not an error: there is simply nothing to stop.
            group.MapDelete("/{id:long}/repeat", async (
                long id,
                AppDbContext db,
                ICurrentUser currentUser,
                ICurrentSpace currentSpace,
                TimeProvider time,
                CancellationToken cancellationToken) =>
            {
                if (currentSpace.IsPersonal)
                {
                    var bill = await db.Bills
                        .Include(b => b.Series)
                        .SingleOrDefaultAsync(b => b.Id == id, cancellationToken);

                    if (bill is null)
                        return Results.NotFound();

                    if (bill.Series is { Stopped: false } series)
                    {
                        var today = UtcDateTime.TodayFrom(time);

                        series.Stopped = true;
                        series.Version++;

                        var ahead = await db.Bills
                            .Where(b => b.SeriesId == series.Id && !b.Paid && b.DueDate > today)
                            .ToListAsync(cancellationToken);

                        db.Bills.RemoveRange(ahead);

                        try
                        {
                            await db.SaveChangesAsync(cancellationToken);
                        }
                        catch (DbUpdateConcurrencyException)
                        {
                            return Results.Conflict(BillMessages.Changed);
                        }
                    }

                    return Results.NoContent();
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

                    var bill = await db.Bills
                        .Include(b => b.Series)
                        .SingleOrDefaultAsync(b => b.Id == id, ct);

                    if (bill is null)
                        return Results.NotFound();

                    if (bill.Series is { Stopped: false } series)
                    {
                        var today = UtcDateTime.TodayFrom(time);

                        series.Stopped = true;
                        series.Version++;

                        var ahead = await db.Bills
                            .Where(b => b.SeriesId == series.Id && !b.Paid && b.DueDate > today)
                            .ToListAsync(ct);

                        db.Bills.RemoveRange(ahead);

                        try
                        {
                            await db.SaveChangesAsync(ct);
                        }
                        catch (DbUpdateConcurrencyException)
                        {
                            await transaction.RollbackAsync(ct);
                            return Results.Conflict(BillMessages.Changed);
                        }
                    }

                    await transaction.CommitAsync(ct);
                    return Results.NoContent();
                }, cancellationToken);
            });
        }
    }
}
