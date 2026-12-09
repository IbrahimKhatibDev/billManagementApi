using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Mappers;
using BillsMinimalApi.Queries;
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
        var group = app.MapGroup(Route)
                       .WithTags("Expenses");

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

            return Results.Ok(new CappedList<ExpenseDto>
            {
                Items = rows.Select(ExpenseMapper.ToDto).ToList(),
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

            return expense is null ? Results.NotFound() : Results.Ok(ExpenseMapper.ToDto(expense));
        });

        // POST
        group.MapPost("/", async (ExpenseDto dto, AppDbContext db) =>
        {
            var entity = ExpenseMapper.ToNewEntity(dto);
            db.Expenses.Add(entity);
            await db.SaveChangesAsync();

            return Results.Created($"{Route}/{entity.Id}", ExpenseMapper.ToDto(entity));
        });

        // PUT
        group.MapPut("/{id:long}", async (long id, ExpenseDto dto, AppDbContext db) =>
        {
            if (id != dto.Id)
                return Results.BadRequest("ID mismatch");

            var existing = await db.Expenses.SingleOrDefaultAsync(e => e.Id == id);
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
                await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict("The data has changed since your last read.");
            }

            return Results.Ok(ExpenseMapper.ToDto(existing));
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
