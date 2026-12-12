using BillsMinimalApi.Auth;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Mappers;
using BillsMinimalApi.Models;
using BillsMinimalApi.Parsing;
using BillsMinimalApi.Queries;
using BillsMinimalApi.Repeating;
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

                var payerNames = await db.DisplayNamesByIdAsync(
                    rows.Select(b => b.PaidByUserId), cancellationToken);

                return Results.Ok(new PagedResult<BillDto>
                {
                    Items = rows.Select(b => BillMapper.ToDto(
                        b,
                        b.PaidByUserId is { } uid && payerNames.TryGetValue(uid, out var name) ? name : null)).ToList(),
                    Page = currentPage,
                    PageSize = query.PageSize,
                    TotalCount = totalCount,
                });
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
            group.MapGet("/{id:long}", async (long id, AppDbContext db, CancellationToken cancellationToken) =>
            {
                var bill = await db.Bills
                    .Include(b => b.Series)
                    .SingleOrDefaultAsync(b => b.Id == id, cancellationToken);

                return bill is null
                    ? Results.NotFound()
                    : Results.Ok(BillMapper.ToDto(bill, await db.DisplayNameOfAsync(bill.PaidByUserId, cancellationToken)));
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

                // ToNewEntity, not ToEntity: a client-supplied Id must never
                // reach the identity column. See BillMapper for why.
                var entity = BillMapper.ToNewEntity(dto);
                if (entity.Paid)
                {
                    entity.PaidByUserId = currentUser.Id;
                }

                // A schedule starts a series with the bill, in the same write.
                if (dto.Repeat is { } repeat)
                {
                    var schedule = repeat.Schedule();
                    if (!schedule.IsValid())
                        return Results.BadRequest(BillMessages.InvalidSchedule);

                    var today = UtcDateTime.TodayFrom(time);
                    if (RepeatSchedule.IsTooOld(entity.DueDate, today))
                        return Results.BadRequest(BillMessages.TooOld);

                    if (!schedule.CanFollow(entity.DueDate))
                        return Results.BadRequest(BillMessages.TooFarAhead);

                    // The navigation, not SeriesId: neither row has an id yet,
                    // and EF fills the key in when both are saved.
                    entity.Series = RepeatingBills.Start(entity, schedule, repeat.PaysItself, today, currentUser.Id);
                }

                db.Bills.Add(entity);

                // A bill can be created already paid, and then it is spending
                // from the start. Same SaveChanges, so both rows or neither.
                await BillSpending.ReconcileAsync(db, entity, UtcDateTime.Today, cancellationToken);

                await db.SaveChangesAsync(cancellationToken);

                var paidByName = await db.DisplayNameOfAsync(entity.PaidByUserId, cancellationToken);
                return Results.Created($"/restapi/BillDtos/{entity.Id}", BillMapper.ToDto(entity, paidByName));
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

                var existing = await db.Bills
                    .Include(b => b.Series)
                    .SingleOrDefaultAsync(b => b.Id == id, cancellationToken);

                if (existing is null)
                    return Results.NotFound();

                var dueBefore = existing.DueDate;
                var paidBefore = existing.Paid;
                var paidByBefore = existing.PaidByUserId;
                bool targetIsPersonal = currentSpace.IsPersonal;

                if (isMoving)
                {
                    if (existing.SeriesId is not null)
                        return Results.BadRequest(SpaceMessages.CannotMoveRepeating);

                    if (currentUser.Id is not { } userId)
                        return Results.Unauthorized();

                    var targetSpace = await (
                        from m in db.SpaceMembers.AsNoTracking()
                        join s in db.Spaces.AsNoTracking() on m.SpaceId equals s.Id
                        where m.SpaceId == dto.TargetSpaceId!.Value && m.UserId == userId
                        select new { s.Id, s.IsPersonal }
                    ).SingleOrDefaultAsync(cancellationToken);

                    if (targetSpace is null)
                        return Results.NotFound();

                    if (!targetSpace.IsPersonal && (existing.IsCardPayment || dto.IsCardPayment))
                        return Results.BadRequest(SpaceMessages.NoCardPaymentInShared);

                    // Check original paid state & payer BEFORE applying dto.Paid so a
                    // non-payer cannot unpay-and-move someone else's paid bill in one PUT.
                    if (!currentSpace.IsPersonal && paidBefore && paidByBefore != userId)
                        return Results.Problem(
                            SpaceMessages.OnlyPayerCanMoveOut,
                            statusCode: StatusCodes.Status403Forbidden);

                    targetIsPersonal = targetSpace.IsPersonal;
                }

                BillMapper.ApplyEditableFields(dto, existing);

                if (!paidBefore && existing.Paid)
                {
                    existing.PaidByUserId = currentUser.Id;
                }
                else if (paidBefore && !existing.Paid)
                {
                    existing.PaidByUserId = null;
                }

                if (isMoving)
                {
                    existing.SpaceId = dto.TargetSpaceId!.Value;
                    if (!targetIsPersonal && existing.Paid)
                    {
                        existing.PaidByUserId = currentUser.Id;
                    }
                }

                // Moving the series' latest bill moves the series: the next bill
                // is made one step after wherever this one now is, on its day.
                // Moving any other bill moves only that bill.
                if (existing.Series is { Stopped: false } series
                    && dueBefore == series.LastDueDate
                    && existing.DueDate != dueBefore)
                {
                    if (RepeatSchedule.IsTooOld(existing.DueDate, UtcDateTime.TodayFrom(time)))
                        return Results.BadRequest(BillMessages.TooOld);

                    if (!series.Schedule().CanFollow(existing.DueDate))
                        return Results.BadRequest(BillMessages.TooFarAhead);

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

                // Every paid-status change reaches the server through this route
                // or POST — the Bills page's bulk "mark paid" is a series of
                // these — so this is the one place spending is kept in step.
                await BillSpending.ReconcileAsync(db, existing, UtcDateTime.Today, cancellationToken);

                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    return Results.Conflict(BillMessages.Changed);
                }
                catch (DbUpdateException ex) when (IsSeriesDateTaken(ex))
                {
                    return Results.Conflict(BillMessages.DateTaken);
                }

                var paidByName = await db.DisplayNameOfAsync(existing.PaidByUserId, cancellationToken);
                return Results.Ok(BillMapper.ToDto(existing, paidByName));
            });

            // DELETE
            group.MapDelete("/{id:long}", async (long id, AppDbContext db) =>
            {
                var existing = await db.Bills.FindAsync(id);
                if (existing is null) return Results.NotFound();

                db.Bills.Remove(existing);

                // A series with no bill left has nothing to copy the next one
                // from, so it has ended.
                if (existing.SeriesId is { } seriesId
                    && !await db.Bills.AnyAsync(b => b.SeriesId == seriesId && b.Id != id))
                {
                    var series = await db.BillSeries.FindAsync(seriesId);
                    if (series is not null)
                        series.Stopped = true;
                }

                await db.SaveChangesAsync();

                return Results.NoContent();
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
                var bill = await db.Bills
                    .Include(b => b.Series)
                    .SingleOrDefaultAsync(b => b.Id == id, cancellationToken);

                if (bill is null)
                    return Results.NotFound();

                if (!currentSpace.IsPersonal && bill.IsCardPayment)
                    return Results.BadRequest(SpaceMessages.NoCardPaymentInShared);

                var schedule = new RepeatSchedule(request.Unit, request.Every);
                if (!schedule.IsValid())
                    return Results.BadRequest(BillMessages.InvalidSchedule);

                var today = UtcDateTime.TodayFrom(time);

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
                    RepeatingBills.Change(series, schedule, request.PaysItself, today, currentUser.Id);
                }
                else
                {
                    if (RepeatSchedule.IsTooOld(bill.DueDate, today))
                        return Results.BadRequest(BillMessages.TooOld);

                    if (!schedule.CanFollow(bill.DueDate))
                        return Results.BadRequest(BillMessages.TooFarAhead);

                    bill.Series = RepeatingBills.Start(bill, schedule, request.PaysItself, today, currentUser.Id);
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

                var paidByName = await db.DisplayNameOfAsync(bill.PaidByUserId, cancellationToken);
                return Results.Ok(BillMapper.ToDto(bill, paidByName));
            });

            // STOP REPEATING
            //
            // The series is cancelled, so the bills it made ahead of time go too.
            // Paid and late ones are history and stay. An unpaid bill has no
            // expense, so nothing of the ledger changes. Stopping a bill that
            // doesn't repeat is not an error: there is simply nothing to stop.
            group.MapDelete("/{id:long}/repeat", async (long id, AppDbContext db, TimeProvider time) =>
            {
                var bill = await db.Bills
                    .Include(b => b.Series)
                    .SingleOrDefaultAsync(b => b.Id == id);

                if (bill is null)
                    return Results.NotFound();

                if (bill.Series is { Stopped: false } series)
                {
                    var today = UtcDateTime.TodayFrom(time);

                    series.Stopped = true;
                    series.Version++;

                    var ahead = await db.Bills
                        .Where(b => b.SeriesId == series.Id && !b.Paid && b.DueDate > today)
                        .ToListAsync();

                    db.Bills.RemoveRange(ahead);

                    try
                    {
                        await db.SaveChangesAsync();
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        return Results.Conflict(BillMessages.Changed);
                    }
                }

                return Results.NoContent();
            });
        }
    }
}
