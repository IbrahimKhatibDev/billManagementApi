using BillsMinimalApi.Auth;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Verifies the <c>AddSplitsAndSettlements</c> migration backfill for shared
/// vs. Personal spaces, and the <c>Settlements</c> check constraints and space
/// scoping.
/// </summary>
public sealed class SplitsMigrationTests : ApiTestBase
{
    public SplitsMigrationTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task AddSplitsAndSettlements_migration_backfills_shared_space_bills_and_expenses_and_leaves_Personal_empty()
    {
        var baseCsb = new NpgsqlConnectionStringBuilder(Fixture.ConnectionString);
        var tempDbName = $"splits_mig_{Guid.NewGuid():N}";
        var tempCsb = new NpgsqlConnectionStringBuilder(Fixture.ConnectionString)
        {
            Database = tempDbName,
        };

        await using (var adminConn = new NpgsqlConnection(baseCsb.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var createCmd = new NpgsqlCommand($"CREATE DATABASE \"{tempDbName}\"", adminConn);
            await createCmd.ExecuteNonQueryAsync();
        }

        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(tempCsb.ConnectionString)
                .Options;

            await using var db = new AppDbContext(options, new NoCurrentUser(), new NoCurrentSpace());
            var migrator = db.GetService<IMigrator>();

            // Migrate up to the pre-splits schema (Stage 5a).
            await migrator.MigrateAsync("20261211184225_AddSpaces");

            // Seed two users, a Personal space for user-1 (1 bill + 1 expense),
            // and a 2-member shared space (1 bill + 1 expense).
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "AspNetUsers"
                    ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed",
                     "SecurityStamp", "ConcurrencyStamp", "PhoneNumberConfirmed", "TwoFactorEnabled",
                     "LockoutEnabled", "AccessFailedCount", "DisplayName")
                VALUES
                    ('mig-u1', 'alice@example.ca', 'ALICE@EXAMPLE.CA', 'alice@example.ca', 'ALICE@EXAMPLE.CA',
                     TRUE, 's1', 'c1', FALSE, FALSE, TRUE, 0, 'Alice'),
                    ('mig-u2', 'bob@example.ca', 'BOB@EXAMPLE.CA', 'bob@example.ca', 'BOB@EXAMPLE.CA',
                     TRUE, 's2', 'c2', FALSE, FALSE, TRUE, 0, 'Bob');

                INSERT INTO "Spaces" ("Id", "Name", "IsPersonal", "PersonalOwnerId", "Version", "CreateTime")
                OVERRIDING SYSTEM VALUE
                VALUES
                    (100, 'Personal', TRUE, 'mig-u1', 1, now()),
                    (200, 'Home', FALSE, NULL, 1, now());

                INSERT INTO "SpaceMembers" ("SpaceId", "UserId", "JoinedAt")
                VALUES
                    (100, 'mig-u1', now()),
                    (200, 'mig-u1', now()),
                    (200, 'mig-u2', now());

                INSERT INTO "Bills"
                    ("SpaceId", "PaidByUserId", "PayeeName", "DueDate", "PaymentDue", "Paid", "Category",
                     "IsCardPayment", "ChargedToCard", "Version", "CreateTime")
                VALUES
                    (100, NULL, 'Personal Hydro', '2026-12-15T00:00:00Z', 80.00, FALSE, 'Utilities', FALSE, FALSE, 1, now()),
                    (200, 'mig-u1', 'Shared Rent', '2026-12-01T00:00:00Z', 2000.00, TRUE, 'Housing', FALSE, FALSE, 1, now());

                INSERT INTO "Expenses"
                    ("SpaceId", "PaidByUserId", "Merchant", "Date", "Total", "Category", "Paid", "Version", "CreateTime")
                VALUES
                    (100, 'mig-u1', 'Personal Coffee', '2026-12-02T00:00:00Z', 6.50, 'Dining', TRUE, 1, now()),
                    (200, 'mig-u1', 'Shared Groceries', '2026-12-03T00:00:00Z', 120.00, 'Groceries', TRUE, 1, now());
                """);

            var targetMigration = db.Database
                .GetMigrations()
                .Single(m => m.EndsWith("_AddSplitsAndSettlements", StringComparison.Ordinal));

            await migrator.MigrateAsync(targetMigration);

            var personalBill = await db.Bills.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(b => b.PayeeName == "Personal Hydro");
            var sharedBill = await db.Bills.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(b => b.PayeeName == "Shared Rent");

            var personalExpense = await db.Expenses.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(e => e.Merchant == "Personal Coffee");
            var sharedExpense = await db.Expenses.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(e => e.Merchant == "Shared Groceries");

            var sharedBillSplits = await db.BillSplits.AsNoTracking()
                .Where(s => s.BillId == sharedBill.Id)
                .OrderBy(s => s.UserId)
                .Select(s => s.UserId)
                .ToListAsync();
            Assert.Equal(new[] { "mig-u1", "mig-u2" }, sharedBillSplits);

            var personalBillSplits = await db.BillSplits.AsNoTracking()
                .Where(s => s.BillId == personalBill.Id)
                .ToListAsync();
            Assert.Empty(personalBillSplits);

            var sharedExpenseSplits = await db.ExpenseSplits.AsNoTracking()
                .Where(s => s.ExpenseId == sharedExpense.Id)
                .OrderBy(s => s.UserId)
                .Select(s => s.UserId)
                .ToListAsync();
            Assert.Equal(new[] { "mig-u1", "mig-u2" }, sharedExpenseSplits);

            var personalExpenseSplits = await db.ExpenseSplits.AsNoTracking()
                .Where(s => s.ExpenseId == personalExpense.Id)
                .ToListAsync();
            Assert.Empty(personalExpenseSplits);

            // Settlements table exists and enforces Amount > 0 and FromUserId <> ToUserId.
            var zeroAmountEx = await Assert.ThrowsAsync<PostgresException>(() =>
                db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "Settlements" ("SpaceId", "FromUserId", "ToUserId", "Amount", "Date", "Note", "CreateTime")
                    VALUES (200, 'mig-u2', 'mig-u1', 0.00, '2026-12-05T00:00:00Z', NULL, now());
                    """));
            Assert.Equal(PostgresErrorCodes.CheckViolation, zeroAmountEx.SqlState);

            var negativeAmountEx = await Assert.ThrowsAsync<PostgresException>(() =>
                db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "Settlements" ("SpaceId", "FromUserId", "ToUserId", "Amount", "Date", "Note", "CreateTime")
                    VALUES (200, 'mig-u2', 'mig-u1', -15.00, '2026-12-05T00:00:00Z', NULL, now());
                    """));
            Assert.Equal(PostgresErrorCodes.CheckViolation, negativeAmountEx.SqlState);

            var sameUserEx = await Assert.ThrowsAsync<PostgresException>(() =>
                db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "Settlements" ("SpaceId", "FromUserId", "ToUserId", "Amount", "Date", "Note", "CreateTime")
                    VALUES (200, 'mig-u1', 'mig-u1', 50.00, '2026-12-05T00:00:00Z', NULL, now());
                    """));
            Assert.Equal(PostgresErrorCodes.CheckViolation, sameUserEx.SqlState);

            // Valid settlement inserts cleanly and respects the global space query filter.
            db.Settlements.Add(new Settlement
            {
                SpaceId = 200,
                FromUserId = "mig-u2",
                ToUserId = "mig-u1",
                Amount = 60.00m,
                Date = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc),
                Note = "Groceries share",
            });
            await db.SaveChangesAsync();

            // NoCurrentSpace fails closed on Settlements.
            Assert.Equal(0, await db.Settlements.AsNoTracking().CountAsync());

            var saved = await db.Settlements.IgnoreQueryFilters().AsNoTracking().SingleAsync();
            Assert.Equal(200, saved.SpaceId);
            Assert.Equal("mig-u2", saved.FromUserId);
            Assert.Equal("mig-u1", saved.ToUserId);
            Assert.Equal(60.00m, saved.Amount);
            Assert.Equal(DateTimeKind.Utc, saved.Date.Kind);
            Assert.Equal("Groceries share", saved.Note);
            Assert.NotEqual(default, saved.CreateTime);
            Assert.Equal(DateTimeKind.Utc, saved.CreateTime.Kind);
        }
        finally
        {
            await using var adminConn = new NpgsqlConnection(baseCsb.ConnectionString);
            await adminConn.OpenAsync();
            await using var dropCmd = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{tempDbName}\" WITH (FORCE)", adminConn);
            await dropCmd.ExecuteNonQueryAsync();
        }
    }
}
