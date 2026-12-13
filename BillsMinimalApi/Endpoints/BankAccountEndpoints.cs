using BillsMinimalApi.Auth;
using BillsMinimalApi.Billing;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BillsMinimalApi.Endpoints;

public static class BankAccountEndpoints
{
    public const string Route = "/restapi/bank-accounts";

    /// <summary>The unique index on ("OwnerId", lower("Name")), made in the
    /// AddBankImport migration.</summary>
    public const string NameIndex = "IX_BankAccounts_OwnerId_LowerName";

    public static BankAccountDto ToDto(BankAccount account) => new()
    {
        Id = account.Id,
        Name = account.Name,
        Kind = account.Kind,
        HasLayout = account.Layout is not null,
        Version = account.Version,
    };

    public static void MapBankAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Route).WithTags("Bank accounts");

        // LIST, BY NAME
        group.MapGet("/", async (AppDbContext db, CancellationToken cancellationToken) =>
        {
            var accounts = await db.BankAccounts
                .AsNoTracking()
                .OrderBy(a => a.Name.ToLower())
                .ThenBy(a => a.Id)
                .ToListAsync(cancellationToken);

            return Results.Ok(accounts.Select(ToDto).ToList());
        });

        // CREATE
        group.MapPost("/", async (
            BankAccountDto dto,
            AppDbContext db,
            ICurrentUser currentUser,
            EntitlementService entitlements,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            if (Problem(dto, out var name) is { } problem)
                return Results.BadRequest(problem);

            var strategy = db.Database.CreateExecutionStrategy();
            var outcome = await strategy.ExecuteAsync(async ct =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                await entitlements.LockUserQuotaAsync(userId, ct);

                var plan = await entitlements.GetEffectivePlanAsync(userId, ct);
                var limits = PlanLimits.For(plan);
                if (limits.MaxBankAccounts is { } cap)
                {
                    var count = await db.BankAccounts
                        .IgnoreQueryFilters()
                        .CountAsync(a => a.OwnerId == userId, ct);

                    if (count >= cap)
                    {
                        await transaction.RollbackAsync(ct);
                        return (
                            Error: (IResult?)QuotaResults.Exceeded(
                                QuotaErrorCodes.BankAccountLimit,
                                $"Free accounts can connect {cap} bank account. Upgrade to Pro for unlimited bank accounts.",
                                upgradeAvailable: plan == PlanTier.Free,
                                limit: cap,
                                used: count),
                            Account: (BankAccount?)null);
                    }
                }

                if (await NameTakenAsync(db, name, exceptId: 0, ct))
                {
                    await transaction.RollbackAsync(ct);
                    return (Error: (IResult?)Results.Conflict(ImportMessages.NameTaken), Account: (BankAccount?)null);
                }

                var created = new BankAccount { Name = name, Kind = dto.Kind };
                db.BankAccounts.Add(created);

                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException ex) when (IsNameTaken(ex))
                {
                    // Two creates at once: the index decides.
                    await transaction.RollbackAsync(ct);
                    return (Error: (IResult?)Results.Conflict(ImportMessages.NameTaken), Account: (BankAccount?)null);
                }

                await transaction.CommitAsync(ct);
                return (Error: (IResult?)null, Account: (BankAccount?)created);
            }, cancellationToken);

            if (outcome.Error is { } error)
                return error;

            var account = outcome.Account!;
            return Results.Created($"{Route}/{account.Id}", ToDto(account));
        });

        // RENAME, OR CHANGE THE KIND
        group.MapPut("/{id:long}", async (long id, BankAccountDto dto, AppDbContext db, CancellationToken cancellationToken) =>
        {
            if (Problem(dto, out var name) is { } problem)
                return Results.BadRequest(problem);

            var account = await db.BankAccounts.SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
            if (account is null)
                return Results.NotFound();

            if (await NameTakenAsync(db, name, exceptId: id, cancellationToken))
                return Results.Conflict(ImportMessages.NameTaken);

            account.Name = name;
            account.Kind = dto.Kind;

            // Optimistic concurrency, exactly as the bill PUT does it.
            db.Entry(account).Property(a => a.Version).OriginalValue = dto.Version;
            account.Version = dto.Version + 1;

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(BillMessages.Changed);
            }
            catch (DbUpdateException ex) when (IsNameTaken(ex))
            {
                return Results.Conflict(ImportMessages.NameTaken);
            }

            return Results.Ok(ToDto(account));
        });

        // DELETE
        //
        // Its bank rows go with it, at the database. The expenses they added or
        // joined, and the bills they paid, stay.
        group.MapDelete("/{id:long}", async (long id, AppDbContext db, CancellationToken cancellationToken) =>
        {
            var account = await db.BankAccounts.SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
            if (account is null)
                return Results.NotFound();

            db.BankAccounts.Remove(account);
            await db.SaveChangesAsync(cancellationToken);

            return Results.NoContent();
        });
    }

    /// <summary>The refusal for a bad name or kind, or null; <paramref name="name"/>
    /// is the name trimmed.</summary>
    private static string? Problem(BankAccountDto dto, out string name)
    {
        name = (dto.Name ?? string.Empty).Trim();

        if (name.Length is < 1 or > ImportLimits.MaxNameLength)
            return ImportMessages.BadName;

        return Enum.IsDefined(dto.Kind) ? null : ImportMessages.BadKind;
    }

    /// <summary>Compared lower-cased, as the unique index compares them. The
    /// index stays the backstop for two writes at once.</summary>
    private static Task<bool> NameTakenAsync(AppDbContext db, string name, long exceptId, CancellationToken cancellationToken) =>
        db.BankAccounts.AnyAsync(a => a.Id != exceptId && a.Name.ToLower() == name.ToLower(), cancellationToken);

    private static bool IsNameTaken(DbUpdateException ex) =>
        ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: NameIndex,
        };
}
