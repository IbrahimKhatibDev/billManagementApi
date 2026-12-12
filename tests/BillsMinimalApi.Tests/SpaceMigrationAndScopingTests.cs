using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BillsMinimalApi.Auth;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Personal-as-a-space data model, display names, <c>X-Space-Id</c> middleware
/// resolution, demo seeding, and the <c>AddSpaces</c> migration SQL backfill.
/// </summary>
public sealed class SpaceMigrationAndScopingTests : ApiTestBase
{
    public SpaceMigrationAndScopingTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private async Task<(HttpClient Client, MeDto Me)> RegisterFreshAsync(
        string email,
        string? displayName = null)
    {
        var response = await Fixture.AnonymousClient.PostAsJsonAsync("/auth/register", new RegisterRequest
        {
            Email = email,
            Password = PostgresApiFixture.Password,
            DisplayName = displayName,
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;

        var client = Fixture.CreateClientWithToken(auth.Token);
        var me = await client.GetFromJsonAsync<MeDto>("/auth/me");
        Assert.NotNull(me);

        return (client, me!);
    }

    [Fact]
    public async Task Register_creates_Personal_space_and_defaults_DisplayName_from_email()
    {
        var email = $"alice-{Guid.NewGuid():N}@tests.local";
        var (_, me) = await RegisterFreshAsync(email);

        var expectedName = DisplayNames.FromEmail(email);
        Assert.Equal(email, me.Email);
        Assert.Equal(expectedName, me.DisplayName);

        var (space, isMember) = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var personal = await db.Spaces
                .AsNoTracking()
                .SingleOrDefaultAsync(s => s.PersonalOwnerId == me.Id);

            var member = personal is not null
                && await db.SpaceMembers
                    .AsNoTracking()
                    .AnyAsync(m => m.SpaceId == personal.Id && m.UserId == me.Id);

            return (personal, member);
        });

        Assert.NotNull(space);
        Assert.True(space!.IsPersonal);
        Assert.Equal("Personal", space.Name);
        Assert.Equal(me.Id, space.PersonalOwnerId);
        Assert.Equal(1, space.Version);
        Assert.True(isMember);
    }

    [Fact]
    public async Task Register_with_DisplayName_stores_trimmed_name_and_PutMe_updates_it()
    {
        var tooLong = new string('a', SpaceLimits.MaxDisplayNameLength + 1);
        var tooLongRegister = await Fixture.AnonymousClient.PostAsJsonAsync("/auth/register", new RegisterRequest
        {
            Email = $"toolong-{Guid.NewGuid():N}@tests.local",
            Password = PostgresApiFixture.Password,
            DisplayName = tooLong,
        });
        Assert.Equal(HttpStatusCode.BadRequest, tooLongRegister.StatusCode);
        Assert.Contains(SpaceMessages.BadDisplayName, await tooLongRegister.Content.ReadAsStringAsync());

        var email = $"bob-{Guid.NewGuid():N}@tests.local";
        var (client, me) = await RegisterFreshAsync(email, displayName: "  Bob  ");

        Assert.Equal("Bob", me.DisplayName);

        var updatedResponse = await client.PutAsJsonAsync("/auth/me", new UpdateMeRequest("  Bobby  "));
        Assert.Equal(HttpStatusCode.OK, updatedResponse.StatusCode);
        var updated = (await updatedResponse.Content.ReadFromJsonAsync<MeDto>())!;
        Assert.Equal("Bobby", updated.DisplayName);

        var fetched = (await client.GetFromJsonAsync<MeDto>("/auth/me"))!;
        Assert.Equal("Bobby", fetched.DisplayName);

        var blankResponse = await client.PutAsJsonAsync("/auth/me", new UpdateMeRequest("   "));
        Assert.Equal(HttpStatusCode.BadRequest, blankResponse.StatusCode);
        Assert.Contains(SpaceMessages.BadDisplayName, await blankResponse.Content.ReadAsStringAsync());

        var longResponse = await client.PutAsJsonAsync("/auth/me", new UpdateMeRequest(tooLong));
        Assert.Equal(HttpStatusCode.BadRequest, longResponse.StatusCode);
        Assert.Contains(SpaceMessages.BadDisplayName, await longResponse.Content.ReadAsStringAsync());

        // Anonymous caller cannot call PUT /auth/me.
        var anon = await Fixture.AnonymousClient.PutAsJsonAsync("/auth/me", new UpdateMeRequest("Anon"));
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
    }

    [Fact]
    public async Task Anonymous_PutMe_with_malformed_or_empty_body_returns_401_not_400()
    {
        using var malformedBody = new StringContent("{not-json", System.Text.Encoding.UTF8, "application/json");
        var malformedResponse = await Fixture.AnonymousClient.PutAsync("/auth/me", malformedBody);
        Assert.Equal(HttpStatusCode.Unauthorized, malformedResponse.StatusCode);

        using var emptyBody = new StringContent(string.Empty, System.Text.Encoding.UTF8, "application/json");
        var emptyResponse = await Fixture.AnonymousClient.PutAsync("/auth/me", emptyBody);
        Assert.Equal(HttpStatusCode.Unauthorized, emptyResponse.StatusCode);
    }

    [Fact]
    public async Task X_Space_Id_omitted_defaults_to_Personal_and_invalid_or_foreign_header_is_rejected()
    {
        var mine = await Fixture.CreateBillAsync(payeeName: "My Hydro");
        await Fixture.CreateBillAsync(payeeName: "Their Hydro", client: Fixture.OtherClient);

        // Omitted header resolves to caller's Personal space.
        var omitted = await Fixture.GetPageAsync();
        Assert.Equal(mine.Id, Assert.Single(omitted.Items).Id);

        // Explicit PersonalSpaceId header works identically.
        using var explicitPersonal = Fixture.CreateSpaceClient(Client, Fixture.PersonalSpaceId);
        var explicitPage = await Fixture.GetPageAsync(client: explicitPersonal);
        Assert.Equal(mine.Id, Assert.Single(explicitPage.Items).Id);

        // Invalid non-long header -> 400 Bad Request.
        using var invalidRequest = new HttpRequestMessage(HttpMethod.Get, Routes.Bills);
        invalidRequest.Headers.Add(SpaceHeaders.HeaderName, "abc");
        var invalidResponse = await Client.SendAsync(invalidRequest);
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);

        // Foreign Personal space -> 404 Not Found.
        using var foreignClient = Fixture.CreateSpaceClient(Client, Fixture.OtherPersonalSpaceId);
        var foreignResponse = await foreignClient.GetAsync(Routes.Bills);
        Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);

        // Nonexistent space ID -> 404 Not Found.
        using var missingClient = Fixture.CreateSpaceClient(Client, 999_999_999L);
        var missingResponse = await missingClient.GetAsync(Routes.Bills);
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);

        // Expenses and receipt-photos also reject foreign space with 404.
        Assert.Equal(HttpStatusCode.NotFound, (await foreignClient.GetAsync(Routes.Expenses)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreignClient.GetAsync($"{Routes.ReceiptPhotos}/1")).StatusCode);
    }

    [Fact]
    public async Task Seeded_demo_user_has_Personal_space_and_bills_in_it()
    {
        await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var users = sp.GetRequiredService<UserManager<AppUser>>();

            // ResetAsync cleared Bills and Expenses before this test, while
            // leaving demo@billsapp.dev and its Personal space intact. Re-run
            // DbSeeder to verify seeded bills & purchases land in that space.
            await DbSeeder.SeedAsync(db, users);

            var demo = await users.FindByEmailAsync(DbSeeder.DemoEmail);
            Assert.NotNull(demo);
            Assert.Equal("Demo", demo!.DisplayName);

            var space = await db.Spaces
                .AsNoTracking()
                .SingleOrDefaultAsync(s => s.PersonalOwnerId == demo.Id);
            Assert.NotNull(space);
            Assert.True(space!.IsPersonal);
            Assert.Equal("Personal", space.Name);

            var isMember = await db.SpaceMembers
                .AsNoTracking()
                .AnyAsync(m => m.SpaceId == space.Id && m.UserId == demo.Id);
            Assert.True(isMember);

            var bills = await db.Bills
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(b => b.SpaceId == space.Id)
                .ToListAsync();
            Assert.Equal(25, bills.Count);
            Assert.All(bills, b =>
            {
                Assert.Equal(space.Id, b.SpaceId);
                Assert.Equal(b.Paid ? demo.Id : null, b.PaidByUserId);
            });

            var expenses = await db.Expenses
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(e => e.SpaceId == space.Id)
                .ToListAsync();
            Assert.True(expenses.Count >= DemoPurchases.Count);
            Assert.All(expenses, e =>
            {
                Assert.Equal(space.Id, e.SpaceId);
                Assert.Equal(demo.Id, e.PaidByUserId);
            });
        });
    }

    [Fact]
    public async Task AddSpaces_migration_backfills_existing_users_bills_series_expenses_and_photos()
    {
        var baseCsb = new NpgsqlConnectionStringBuilder(Fixture.ConnectionString);
        var tempDbName = $"spaces_mig_{Guid.NewGuid():N}";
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

            // Migrate up to the pre-spaces schema.
            await migrator.MigrateAsync("20261210195719_AddBankImport");

            // Seed pre-spaces data directly in SQL.
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "AspNetUsers"
                    ("Id", "UserName", "NormalizedUserName", "Email", "NormalizedEmail", "EmailConfirmed",
                     "SecurityStamp", "ConcurrencyStamp", "PhoneNumberConfirmed", "TwoFactorEnabled",
                     "LockoutEnabled", "AccessFailedCount")
                VALUES
                    ('legacy-u1', 'jordan@example.ca', 'JORDAN@EXAMPLE.CA', 'jordan@example.ca', 'JORDAN@EXAMPLE.CA',
                     TRUE, 's1', 'c1', FALSE, FALSE, TRUE, 0);

                INSERT INTO "BillSeries"
                    ("OwnerId", "Unit", "Every", "AnchorDay", "LastDueDate", "PaysItself", "AutoPaidThrough",
                     "Stopped", "Version", "CreateTime")
                VALUES
                    ('legacy-u1', 'Month', 1, 1, '2026-12-01T00:00:00Z', TRUE, '2026-12-01T00:00:00Z', FALSE, 1, now()),
                    ('legacy-u1', 'Month', 1, 15, '2026-12-15T00:00:00Z', FALSE, '2026-12-01T00:00:00Z', FALSE, 1, now());

                INSERT INTO "Bills"
                    ("OwnerId", "PayeeName", "DueDate", "PaymentDue", "Paid", "Category", "IsCardPayment",
                     "ChargedToCard", "Version", "CreateTime")
                VALUES
                    ('legacy-u1', 'Hydro Paid', '2026-12-01T00:00:00Z', 95.00, TRUE, 'Utilities', FALSE, FALSE, 1, now()),
                    ('legacy-u1', 'Rent Unpaid', '2026-12-15T00:00:00Z', 1800.00, FALSE, 'Housing', FALSE, FALSE, 1, now());

                INSERT INTO "Expenses"
                    ("OwnerId", "Merchant", "Date", "Total", "Category", "Paid", "Version", "CreateTime")
                VALUES
                    ('legacy-u1', 'Corner Grocery', '2026-12-02T00:00:00Z', 42.50, 'Groceries', TRUE, 1, now());

                INSERT INTO "ReceiptPhotos"
                    ("ExpenseId", "OwnerId", "Position", "ContentType", "Bytes", "CreateTime")
                SELECT e."Id", 'legacy-u1', 1, 'image/jpeg', E'\\x010203', now()
                FROM "Expenses" AS e
                WHERE e."Merchant" = 'Corner Grocery';
                """);

            // First apply AddSpaces and verify it backfilled ReceiptPhotos.SpaceId
            // before MoveReceiptPhotosToObjectStorage clears pre-launch photo rows.
            await migrator.MigrateAsync("20261211184225_AddSpaces");

            var spaceIdAtAddSpaces = await db.Database
                .SqlQueryRaw<long>("SELECT \"Id\" AS \"Value\" FROM \"Spaces\" WHERE \"PersonalOwnerId\" = 'legacy-u1'")
                .SingleAsync();
            var expenseIdAtAddSpaces = await db.Database
                .SqlQueryRaw<long>("SELECT \"Id\" AS \"Value\" FROM \"Expenses\" WHERE \"Merchant\" = 'Corner Grocery'")
                .SingleAsync();
            var photoSpaceId = await db.Database
                .SqlQuery<long>($"SELECT \"SpaceId\" AS \"Value\" FROM \"ReceiptPhotos\" WHERE \"ExpenseId\" = {expenseIdAtAddSpaces}")
                .SingleAsync();
            Assert.Equal(spaceIdAtAddSpaces, photoSpaceId);

            // Now apply all subsequent migrations (AddSplitsAndSettlements, MoveReceiptPhotosToObjectStorage).
            await migrator.MigrateAsync();

            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == "legacy-u1");
            Assert.Equal("jordan", user.DisplayName);

            var space = await db.Spaces.AsNoTracking().SingleAsync(s => s.PersonalOwnerId == "legacy-u1");
            Assert.True(space.IsPersonal);
            Assert.Equal("Personal", space.Name);
            Assert.True(await db.SpaceMembers.AsNoTracking().AnyAsync(m => m.SpaceId == space.Id && m.UserId == "legacy-u1"));

            var paidBill = await db.Bills.IgnoreQueryFilters().AsNoTracking().SingleAsync(b => b.PayeeName == "Hydro Paid");
            Assert.Equal(space.Id, paidBill.SpaceId);
            Assert.Equal("legacy-u1", paidBill.PaidByUserId);

            var unpaidBill = await db.Bills.IgnoreQueryFilters().AsNoTracking().SingleAsync(b => b.PayeeName == "Rent Unpaid");
            Assert.Equal(space.Id, unpaidBill.SpaceId);
            Assert.Null(unpaidBill.PaidByUserId);

            var autopaySeries = await db.BillSeries.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.PaysItself);
            Assert.Equal(space.Id, autopaySeries.SpaceId);
            Assert.Equal("legacy-u1", autopaySeries.PaidByUserId);

            var manualSeries = await db.BillSeries.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => !s.PaysItself);
            Assert.Equal(space.Id, manualSeries.SpaceId);
            Assert.Null(manualSeries.PaidByUserId);

            var expense = await db.Expenses.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.Merchant == "Corner Grocery");
            Assert.Equal(space.Id, expense.SpaceId);
            Assert.Equal("legacy-u1", expense.PaidByUserId);

            Assert.Empty(await db.ReceiptPhotos.IgnoreQueryFilters().AsNoTracking().ToListAsync());

            var migratedColumns = await db.Database
                .SqlQueryRaw<int>("""
                    SELECT COUNT(*)::int AS "Value"
                    FROM information_schema.columns
                    WHERE table_name = 'ReceiptPhotos'
                      AND column_name IN ('StorageKey', 'SizeBytes')
                    """)
                .SingleAsync();
            Assert.Equal(2, migratedColumns);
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
