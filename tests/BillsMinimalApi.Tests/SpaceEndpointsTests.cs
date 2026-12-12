using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BillsMinimalApi.Tests;

public sealed class SpaceEndpointsTests : ApiTestBase
{
    private const string SpacesRoute = "/restapi/spaces";

    public SpaceEndpointsTests(PostgresApiFixture fixture) : base(fixture)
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

    private async Task<SpaceDto> CreateSpaceAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync(SpacesRoute, new CreateSpaceRequest(name));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SpaceDto>())!;
    }

    private async Task AddMemberAsync(long spaceId, string userId, DateTime? joinedAt = null)
    {
        await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.SpaceMembers.Add(new SpaceMember
            {
                SpaceId = spaceId,
                UserId = userId,
                JoinedAt = joinedAt ?? new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc),
            });
            await db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task GetSpaces_returns_Personal_first_then_shared_alphabetically_with_members()
    {
        var anonResponse = await Fixture.AnonymousClient.GetAsync(SpacesRoute);
        Assert.Equal(HttpStatusCode.Unauthorized, anonResponse.StatusCode);

        var (bobClient, bob) = await RegisterFreshAsync($"bob-{Guid.NewGuid():N}@tests.local", "Bob");
        var (_, alice) = await RegisterFreshAsync($"alice-{Guid.NewGuid():N}@tests.local", "alice");
        var (_, secondAlice) = await RegisterFreshAsync($"alice2-{Guid.NewGuid():N}@tests.local", "Alice");

        var zeta = await CreateSpaceAsync(Client, "zeta");
        var upperAlpha = await CreateSpaceAsync(Client, "Alpha");
        var beta = await CreateSpaceAsync(Client, "beta");
        var lowerAlpha = await CreateSpaceAsync(Client, "alpha");

        // Unrelated space owned by Bob must not appear in Client's list.
        await CreateSpaceAsync(bobClient, "Bob Only");

        // Add multiple members to Beta to check member ordering by DisplayName, then UserId.
        await AddMemberAsync(beta.Id, bob.Id);
        await AddMemberAsync(beta.Id, alice.Id);
        await AddMemberAsync(beta.Id, secondAlice.Id);

        var spaces = await Client.GetFromJsonAsync<List<SpaceDto>>(SpacesRoute);
        Assert.NotNull(spaces);
        Assert.Equal(5, spaces!.Count);

        Assert.True(spaces[0].IsPersonal);
        Assert.Equal(Fixture.PersonalSpaceId, spaces[0].Id);
        Assert.Equal("Personal", spaces[0].Name);
        var personalMember = Assert.Single(spaces[0].Members);
        Assert.Equal(Fixture.OwnerId, personalMember.UserId);
        Assert.Equal(PostgresApiFixture.UserEmail, personalMember.Email);

        // Shared spaces sorted by Name OrdinalIgnoreCase, then Id.
        Assert.Equal(new[] { upperAlpha.Id, lowerAlpha.Id, beta.Id, zeta.Id }, spaces.Skip(1).Select(s => s.Id).ToArray());

        var betaFetched = spaces.Single(s => s.Id == beta.Id);
        var expectedMembers = new[]
        {
            (Id: Fixture.OwnerId, DisplayName: DisplayNames.FromEmail(PostgresApiFixture.UserEmail)),
            (Id: bob.Id, DisplayName: bob.DisplayName),
            (Id: alice.Id, DisplayName: alice.DisplayName),
            (Id: secondAlice.Id, DisplayName: secondAlice.DisplayName),
        }
        .OrderBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
        .ThenBy(m => m.Id, StringComparer.Ordinal)
        .Select(m => m.Id)
        .ToArray();

        Assert.Equal(expectedMembers, betaFetched.Members.Select(m => m.UserId).ToArray());
        Assert.All(betaFetched.Members, m =>
        {
            Assert.False(string.IsNullOrWhiteSpace(m.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(m.Email));
            Assert.Equal(DateTimeKind.Utc, m.JoinedAt.Kind);
        });
    }

    [Fact]
    public async Task CreateSpace_trims_name_adds_creator_as_member_and_rejects_bad_names()
    {
        var day = new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
        Fixture.Clock.Set(day);

        var createResponse = await Client.PostAsJsonAsync(SpacesRoute, new CreateSpaceRequest("  Banff Trip  "));
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Assert.NotNull(createResponse.Headers.Location);
        var created = (await createResponse.Content.ReadFromJsonAsync<SpaceDto>())!;
        Assert.EndsWith($"{SpacesRoute}/{created.Id}", createResponse.Headers.Location!.ToString());

        Assert.True(created.Id > 0);
        Assert.Equal("Banff Trip", created.Name);
        Assert.False(created.IsPersonal);
        Assert.Equal(1, created.Version);

        var member = Assert.Single(created.Members);
        Assert.Equal(Fixture.OwnerId, member.UserId);
        Assert.Equal(PostgresApiFixture.UserEmail, member.Email);
        Assert.Equal(day, member.JoinedAt);

        // Exact max length succeeds.
        var maxLenName = new string('x', SpaceLimits.MaxNameLength);
        var maxResponse = await Client.PostAsJsonAsync(SpacesRoute, new CreateSpaceRequest($" {maxLenName} "));
        Assert.Equal(HttpStatusCode.Created, maxResponse.StatusCode);

        // Empty, whitespace, and >60 chars fail with 400 BadName.
        foreach (var bad in new[] { "", "   ", new string('a', SpaceLimits.MaxNameLength + 1) })
        {
            var badResponse = await Client.PostAsJsonAsync(SpacesRoute, new CreateSpaceRequest(bad));
            Assert.Equal(HttpStatusCode.BadRequest, badResponse.StatusCode);
            Assert.Contains(SpaceMessages.BadName, await badResponse.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task RenameSpace_updates_name_enforces_version_409_and_refuses_Personal_or_non_member()
    {
        var created = await CreateSpaceAsync(Client, "Cottage");

        var renameResponse = await Client.PutAsJsonAsync(
            $"{SpacesRoute}/{created.Id}",
            new RenameSpaceRequest("  Lake House  ", created.Version));

        Assert.Equal(HttpStatusCode.OK, renameResponse.StatusCode);
        var renamed = (await renameResponse.Content.ReadFromJsonAsync<SpaceDto>())!;
        Assert.Equal("Lake House", renamed.Name);
        Assert.Equal(created.Version + 1, renamed.Version);
        Assert.Single(renamed.Members);

        // Stale Version -> 409 Conflict.
        var staleResponse = await Client.PutAsJsonAsync(
            $"{SpacesRoute}/{created.Id}",
            new RenameSpaceRequest("Stale Name", created.Version));
        Assert.Equal(HttpStatusCode.Conflict, staleResponse.StatusCode);
        Assert.Contains(SpaceMessages.Changed, await staleResponse.Content.ReadAsStringAsync());

        // Bad name -> 400 BadName.
        foreach (var bad in new[] { "", "   ", new string('b', SpaceLimits.MaxNameLength + 1) })
        {
            var badResponse = await Client.PutAsJsonAsync(
                $"{SpacesRoute}/{created.Id}",
                new RenameSpaceRequest(bad, renamed.Version));
            Assert.Equal(HttpStatusCode.BadRequest, badResponse.StatusCode);
            Assert.Contains(SpaceMessages.BadName, await badResponse.Content.ReadAsStringAsync());
        }

        // Personal space -> 400 PersonalReadOnly.
        var personalResponse = await Client.PutAsJsonAsync(
            $"{SpacesRoute}/{Fixture.PersonalSpaceId}",
            new RenameSpaceRequest("My Personal", 1));
        Assert.Equal(HttpStatusCode.BadRequest, personalResponse.StatusCode);
        Assert.Contains(SpaceMessages.PersonalReadOnly, await personalResponse.Content.ReadAsStringAsync());

        // Non-member -> 404 NotFound.
        var foreignResponse = await Fixture.OtherClient.PutAsJsonAsync(
            $"{SpacesRoute}/{created.Id}",
            new RenameSpaceRequest("Hijacked", renamed.Version));
        Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);

        // Nonexistent -> 404 NotFound.
        var missingResponse = await Client.PutAsJsonAsync(
            $"{SpacesRoute}/999999999",
            new RenameSpaceRequest("Missing", 1));
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
    }

    [Fact]
    public async Task LeaveSpace_when_not_last_member_removes_only_caller_and_preserves_space_data()
    {
        var space = await CreateSpaceAsync(Client, "House");
        await AddMemberAsync(space.Id, Fixture.OtherOwnerId);

        using var ownerSpaceClient = Fixture.WithSpace(Client, space.Id);
        var bill = await Fixture.CreateBillAsync("Hydro", 120m, paid: false, client: ownerSpaceClient);
        var expense = await Fixture.CreateExpenseAsync("Groceries", 55m, client: ownerSpaceClient);

        // Settle the shared expense share ($27.50) so the caller is at $0.00 before leaving.
        var settleResponse = await ownerSpaceClient.PostAsJsonAsync(
            "/restapi/settlements",
            new CreateSettlementRequest(Fixture.OtherOwnerId, Fixture.OwnerId, 27.50m, null, null));
        Assert.Equal(HttpStatusCode.Created, settleResponse.StatusCode);

        // Leaving with empty body succeeds when other members remain and balance is $0.
        var leaveResponse = await Client.PostAsync($"{SpacesRoute}/{space.Id}/leave", content: null);
        Assert.Equal(HttpStatusCode.NoContent, leaveResponse.StatusCode);

        // Caller no longer sees the space or can access it via X-Space-Id.
        var mySpaces = (await Client.GetFromJsonAsync<List<SpaceDto>>(SpacesRoute))!;
        Assert.DoesNotContain(mySpaces, s => s.Id == space.Id);

        var scopedGet = await ownerSpaceClient.GetAsync(Routes.Bills);
        Assert.Equal(HttpStatusCode.NotFound, scopedGet.StatusCode);

        // Remaining member still sees the space, its bill, and its expense.
        var otherSpaces = (await Fixture.OtherClient.GetFromJsonAsync<List<SpaceDto>>(SpacesRoute))!;
        var remaining = Assert.Single(otherSpaces, s => s.Id == space.Id);
        var soleMember = Assert.Single(remaining.Members);
        Assert.Equal(Fixture.OtherOwnerId, soleMember.UserId);

        using var otherSpaceClient = Fixture.WithSpace(Fixture.OtherClient, space.Id);
        var billsPage = await Fixture.GetPageAsync(client: otherSpaceClient);
        Assert.Equal(bill.Id, Assert.Single(billsPage.Items).Id);

        var expenses = await Fixture.GetExpensesAsync(query: "month=2026-11", client: otherSpaceClient);
        Assert.Equal(expense.Id, Assert.Single(expenses.Items).Id);
    }

    [Fact]
    public async Task LeaveSpace_when_last_member_returns_409_counts_until_confirmed_then_deletes_space_and_preserves_bank_rows()
    {
        var space = await CreateSpaceAsync(Client, "Solo Trip");

        using var spaceClient = Fixture.WithSpace(Client, space.Id);
        var unpaidBill = await Fixture.CreateBillAsync("Hotel", 200m, paid: false, client: spaceClient);
        var paidBill = await Fixture.CreateBillAsync("Flight", 450m, paid: true, client: spaceClient);
        var linkedExpense = await Fixture.ReadExpenseForBillAsync(paidBill.Id);
        Assert.NotNull(linkedExpense);

        var bankAccount = await Fixture.CreateAccountAsync("TD Chequing", AccountKind.Chequing);
        await Fixture.SaveBankRowsAsync(new BankRow
        {
            OwnerId = Fixture.OwnerId,
            AccountId = bankAccount.Id,
            Date = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc),
            Amount = 450m,
            Description = "AIRLINE",
            Key = "airline",
            Fingerprint = new string('a', 64),
            Outcome = BankRowOutcome.PaidBill,
            BillId = paidBill.Id,
            ExpenseId = linkedExpense!.Id,
        });

        // Empty body -> 409 Conflict with counts and warning message.
        var emptyLeave = await Client.PostAsync($"{SpacesRoute}/{space.Id}/leave", content: null);
        Assert.Equal(HttpStatusCode.Conflict, emptyLeave.StatusCode);
        var conflict = (await emptyLeave.Content.ReadFromJsonAsync<LeaveSpaceConflict>())!;
        Assert.Equal(2, conflict.BillCount);
        Assert.Equal(1, conflict.ExpenseCount);
        Assert.Equal(
            "You're the last member. Leaving will permanently delete Solo Trip, including 2 bills and 1 expense.",
            conflict.Message);

        // Explicit confirmDelete: false -> 409 Conflict too.
        var unconfirmedLeave = await Client.PostAsJsonAsync(
            $"{SpacesRoute}/{space.Id}/leave",
            new LeaveSpaceRequest(false));
        Assert.Equal(HttpStatusCode.Conflict, unconfirmedLeave.StatusCode);

        // Nothing deleted yet.
        Assert.NotNull(await Fixture.ReadEntityAsync(unpaidBill.Id));
        Assert.NotNull(await Fixture.ReadEntityAsync(paidBill.Id));

        // Confirmed -> 204 No Content and cascades space data while preserving BankRow.
        var confirmedLeave = await Client.PostAsJsonAsync(
            $"{SpacesRoute}/{space.Id}/leave",
            new LeaveSpaceRequest(true));
        Assert.Equal(HttpStatusCode.NoContent, confirmedLeave.StatusCode);

        var spaceExists = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.Spaces.AnyAsync(s => s.Id == space.Id);
        });
        Assert.False(spaceExists);
        Assert.Null(await Fixture.ReadEntityAsync(unpaidBill.Id));
        Assert.Null(await Fixture.ReadEntityAsync(paidBill.Id));
        Assert.Empty(await Fixture.ReadExpensesAsync());

        var savedBankRow = Assert.Single(await Fixture.ReadBankRowsAsync());
        Assert.Null(savedBankRow.BillId);
        Assert.Null(savedBankRow.ExpenseId);
    }

    [Fact]
    public async Task LeaveSpace_refuses_Personal_with_400_and_non_member_with_404()
    {
        var personalUnconfirmed = await Client.PostAsJsonAsync(
            $"{SpacesRoute}/{Fixture.PersonalSpaceId}/leave",
            new LeaveSpaceRequest(false));
        Assert.Equal(HttpStatusCode.BadRequest, personalUnconfirmed.StatusCode);
        Assert.Contains(SpaceMessages.PersonalReadOnly, await personalUnconfirmed.Content.ReadAsStringAsync());

        var personalConfirmed = await Client.PostAsJsonAsync(
            $"{SpacesRoute}/{Fixture.PersonalSpaceId}/leave",
            new LeaveSpaceRequest(true));
        Assert.Equal(HttpStatusCode.BadRequest, personalConfirmed.StatusCode);
        Assert.Contains(SpaceMessages.PersonalReadOnly, await personalConfirmed.Content.ReadAsStringAsync());

        var space = await CreateSpaceAsync(Client, "Private Group");
        var nonMember = await Fixture.OtherClient.PostAsJsonAsync(
            $"{SpacesRoute}/{space.Id}/leave",
            new LeaveSpaceRequest(true));
        Assert.Equal(HttpStatusCode.NotFound, nonMember.StatusCode);

        var missing = await Client.PostAsJsonAsync(
            $"{SpacesRoute}/999999999/leave",
            new LeaveSpaceRequest(true));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Space_logs_contain_no_space_name_or_user_email()
    {
        var space = await CreateSpaceAsync(Client, "Confidential Vacation");

        var renameResponse = await Client.PutAsJsonAsync(
            $"{SpacesRoute}/{space.Id}",
            new RenameSpaceRequest("Top Secret Budget", space.Version));
        renameResponse.EnsureSuccessStatusCode();

        using var spaceClient = Fixture.WithSpace(Client, space.Id);
        await Fixture.CreateBillAsync("Secret Payee", 50m, paid: true, client: spaceClient);

        var leaveResponse = await Client.PostAsJsonAsync(
            $"{SpacesRoute}/{space.Id}/leave",
            new LeaveSpaceRequest(true));
        Assert.Equal(HttpStatusCode.NoContent, leaveResponse.StatusCode);

        var spaceLogs = Fixture.Logs.Entries("BillsMinimalApi.Spaces");
        Assert.Contains(spaceLogs, e => e.Message.Contains(space.Id.ToString(), StringComparison.Ordinal));
        Assert.Contains(spaceLogs, e => e.Message.Contains("(1 bills, 1 expenses)", StringComparison.Ordinal));

        foreach (var secret in new[]
                 {
                     "Confidential Vacation",
                     "Top Secret Budget",
                     "Secret Payee",
                     PostgresApiFixture.UserEmail,
                     PostgresApiFixture.OtherUserEmail,
                     "user-a",
                     "user-b",
                 })
        {
            Assert.DoesNotContain(
                Fixture.Logs.All(),
                e => e.Message.Contains(secret, StringComparison.OrdinalIgnoreCase));
        }
    }
}
