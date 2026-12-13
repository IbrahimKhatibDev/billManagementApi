using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Balances, settlement CRUD, validation, catch-up integration, leave-at-zero
/// guard, unpaid bill &amp; autopay departure cleanup, departed-member settlement
/// locking, last-member deletion cascade, and log privacy.
/// </summary>
public sealed class BalanceAndSettlementTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private const string SpacesRoute = "/restapi/spaces";
    private const string InvitesRoute = "/restapi/invites";
    private const string BalancesRoute = "/restapi/balances";
    private const string SettlementsRoute = "/restapi/settlements";

    private static DateTime D(int year, int month, int day) =>
        new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static string[] Sorted(params string[] userIds) =>
        userIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();

    private async Task<(HttpClient Client, MeDto Me)> RegisterFreshAsync(string displayName)
    {
        var email = $"user-{Guid.NewGuid():N}@tests.local";
        var response = await Fixture.AnonymousClient.PostAsJsonAsync("/auth/register", new RegisterRequest
        {
            Email = email,
            Password = PostgresApiFixture.Password,
            DisplayName = displayName,
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
        var client = Fixture.CreateClientWithToken(auth.Token);
        var me = (await client.GetFromJsonAsync<MeDto>("/auth/me"))!;
        return (client, me);
    }

    private async Task<SpaceDto> CreateSharedSpaceAsync(
        string name = "Home",
        HttpClient? owner = null,
        params HttpClient[] joiners)
    {
        var creator = owner ?? Client;
        var createResponse = await creator.PostAsJsonAsync(SpacesRoute, new CreateSpaceRequest(name));
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        var space = (await createResponse.Content.ReadFromJsonAsync<SpaceDto>())!;

        foreach (var joiner in joiners)
        {
            var inviteResponse = await creator.PostAsync($"{SpacesRoute}/{space.Id}/invites", content: null);
            Assert.Equal(HttpStatusCode.Created, inviteResponse.StatusCode);
            var invite = (await inviteResponse.Content.ReadFromJsonAsync<CreatedInviteDto>())!;

            var joinResponse = await joiner.PostAsync($"{InvitesRoute}/{invite.Token}/join", content: null);
            Assert.Equal(HttpStatusCode.OK, joinResponse.StatusCode);
        }

        return space;
    }

    private Task<List<string>> ReadBillSplitsAsync(long billId) =>
        Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var ids = await db.BillSplits
                .AsNoTracking()
                .Where(s => s.BillId == billId)
                .Select(s => s.UserId)
                .ToListAsync();
            return ids.OrderBy(id => id, StringComparer.Ordinal).ToList();
        });

    [Fact]
    public async Task Balances_and_settlements_refuse_Personal_space_with_400_PersonalReadOnly()
    {
        // Unauthenticated requests are rejected with 401.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Fixture.AnonymousClient.GetAsync(BalancesRoute)).StatusCode);

        // Implicit Personal (no X-Space-Id header).
        var getDefault = await Client.GetAsync(BalancesRoute);
        Assert.Equal(HttpStatusCode.BadRequest, getDefault.StatusCode);
        Assert.Contains(SpaceMessages.PersonalReadOnly, await getDefault.Content.ReadAsStringAsync());

        // Explicit Personal space header.
        using var personalClient = Fixture.WithSpace(Client, Fixture.PersonalSpaceId);
        var getExplicit = await personalClient.GetAsync(BalancesRoute);
        Assert.Equal(HttpStatusCode.BadRequest, getExplicit.StatusCode);
        Assert.Contains(SpaceMessages.PersonalReadOnly, await getExplicit.Content.ReadAsStringAsync());

        var postPersonal = await personalClient.PostAsJsonAsync(
            SettlementsRoute,
            new CreateSettlementRequest(Fixture.OwnerId, Fixture.OtherOwnerId, 25m, null, null));
        Assert.Equal(HttpStatusCode.BadRequest, postPersonal.StatusCode);
        Assert.Contains(SpaceMessages.PersonalReadOnly, await postPersonal.Content.ReadAsStringAsync());

        var deletePersonal = await personalClient.DeleteAsync($"{SettlementsRoute}/1");
        Assert.Equal(HttpStatusCode.BadRequest, deletePersonal.StatusCode);
        Assert.Contains(SpaceMessages.PersonalReadOnly, await deletePersonal.Content.ReadAsStringAsync());

        // Non-member shared space returns 404 from SpaceResolutionMiddleware.
        var space = await CreateSharedSpaceAsync("Private");
        using var outsider = Fixture.WithSpace(Fixture.OtherClient, space.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(BalancesRoute)).StatusCode);
    }

    [Fact]
    public async Task Balances_count_expenses_paid_bills_pending_card_expenses_and_refunds_and_ignore_unpaid_bills()
    {
        var (aliceClient, alice) = await RegisterFreshAsync("alice");
        var (bobClient, bob) = await RegisterFreshAsync("Bob");
        var (carolClient, carol) = await RegisterFreshAsync("Carol");
        await Fixture.SetUserSubscriptionAsync(alice.Id, SubscriptionStatus.Active);

        var space = await CreateSharedSpaceAsync("Household", aliceClient, bobClient, carolClient);
        using var spaceAlice = Fixture.WithSpace(aliceClient, space.Id);

        // 1. Paid expense: Alice pays $90 split [Alice, Bob, Carol] -> A +60, B -30, C -30.
        var expResp = await spaceAlice.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Groceries",
            Date = D(2026, 12, 1),
            Total = 90.00m,
            Category = SpendingCategory.Groceries,
            Paid = true,
            PaidByUserId = alice.Id,
            SplitUserIds = [alice.Id, bob.Id, carol.Id],
        });
        Assert.Equal(HttpStatusCode.Created, expResp.StatusCode);

        // 2. Paid bill: Bob pays $60 split [Alice, Bob] -> A -30, B +30.
        var paidBillResp = await spaceAlice.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Internet",
            DueDate = D(2026, 12, 2),
            PaymentDue = 60.00m,
            Paid = true,
            Category = SpendingCategory.Utilities,
            PaidByUserId = bob.Id,
            SplitUserIds = [alice.Id, bob.Id],
        });
        Assert.Equal(HttpStatusCode.Created, paidBillResp.StatusCode);

        // 3. Pending card expense (Paid = false): Carol pays $40 split [Alice, Carol] -> A -20, C +20.
        var pendingResp = await spaceAlice.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Hardware Store",
            Date = D(2026, 12, 3),
            Total = 40.00m,
            Category = SpendingCategory.Housing,
            Paid = false,
            PaidByUserId = carol.Id,
            SplitUserIds = [alice.Id, carol.Id],
        });
        Assert.Equal(HttpStatusCode.Created, pendingResp.StatusCode);

        // 4. Negative refund: Alice receives -$30 refund split [Alice, Bob, Carol] -> A -20, B +10, C +10.
        var refundResp = await spaceAlice.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Groceries Return",
            Date = D(2026, 12, 4),
            Total = -30.00m,
            Category = SpendingCategory.Groceries,
            Paid = true,
            PaidByUserId = alice.Id,
            SplitUserIds = [alice.Id, bob.Id, carol.Id],
        });
        Assert.Equal(HttpStatusCode.Created, refundResp.StatusCode);

        // 5. Unpaid bill: $500 split [Alice, Bob, Carol] -> MUST be ignored in balances.
        var unpaidBillResp = await spaceAlice.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Property Tax",
            DueDate = D(2026, 12, 20),
            PaymentDue = 500.00m,
            Paid = false,
            Category = SpendingCategory.Housing,
            SplitUserIds = [alice.Id, bob.Id, carol.Id],
        });
        Assert.Equal(HttpStatusCode.Created, unpaidBillResp.StatusCode);

        // Net totals:
        // Alice: +60 - 30 - 20 - 20 = -10.00
        // Bob:   -30 + 30 + 0  + 10 = +10.00
        // Carol: -30 + 0  + 20 + 10 =   0.00
        var balances = await spaceAlice.GetFromJsonAsync<BalancesResponse>(BalancesRoute);
        Assert.NotNull(balances);

        Assert.Equal(
            new[] { alice.Id, bob.Id, carol.Id },
            balances!.Members.Select(m => m.UserId).ToArray());

        Assert.Equal(-10.00m, balances.Members.Single(m => m.UserId == alice.Id).NetAmount);
        Assert.Equal(10.00m, balances.Members.Single(m => m.UserId == bob.Id).NetAmount);
        Assert.Equal(0.00m, balances.Members.Single(m => m.UserId == carol.Id).NetAmount);
        Assert.Equal(0.00m, balances.Members.Sum(m => m.NetAmount));

        var suggestion = Assert.Single(balances.Suggestions);
        Assert.Equal(alice.Id, suggestion.FromUserId);
        Assert.Equal("alice", suggestion.FromName);
        Assert.Equal(bob.Id, suggestion.ToUserId);
        Assert.Equal("Bob", suggestion.ToName);
        Assert.Equal(10.00m, suggestion.Amount);
        Assert.Empty(balances.Settlements);
    }

    [Fact]
    public async Task Balances_include_repeating_autopay_bills_due_today_via_catch_up()
    {
        Fixture.Clock.Set(D(2026, 12, 1));

        var space = await CreateSharedSpaceAsync("Apt", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, space.Id);

        // Create an unpaid bill due Dec 10 split evenly between A and B.
        var billResp = await spaceA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Rent",
            DueDate = D(2026, 12, 10),
            PaymentDue = 100.00m,
            Paid = false,
            Category = SpendingCategory.Housing,
            SplitUserIds = [Fixture.OwnerId, Fixture.OtherOwnerId],
        });
        Assert.Equal(HttpStatusCode.Created, billResp.StatusCode);
        var bill = (await billResp.Content.ReadFromJsonAsync<BillDto>())!;

        // Enable monthly autopay paid by User B.
        var repeatResp = await spaceA.PutAsJsonAsync(
            Routes.Repeat(bill.Id),
            new RepeatRequest
            {
                Unit = RepeatUnit.Month,
                Every = 1,
                PaysItself = true,
                PaidByUserId = Fixture.OtherOwnerId,
                Version = 0,
            });
        Assert.Equal(HttpStatusCode.OK, repeatResp.StatusCode);

        // Before due date (Dec 1): balances are $0.
        var before = (await spaceA.GetFromJsonAsync<BalancesResponse>(BalancesRoute))!;
        Assert.All(before.Members, m => Assert.Equal(0.00m, m.NetAmount));
        Assert.Empty(before.Suggestions);

        // Advance clock to due date (Dec 10) and call GET /restapi/balances directly.
        Fixture.Clock.Set(D(2026, 12, 10));

        var after = (await spaceA.GetFromJsonAsync<BalancesResponse>(BalancesRoute))!;
        Assert.Equal(-50.00m, after.Members.Single(m => m.UserId == Fixture.OwnerId).NetAmount);
        Assert.Equal(50.00m, after.Members.Single(m => m.UserId == Fixture.OtherOwnerId).NetAmount);

        var suggestion = Assert.Single(after.Suggestions);
        Assert.Equal(Fixture.OwnerId, suggestion.FromUserId);
        Assert.Equal(Fixture.OtherOwnerId, suggestion.ToUserId);
        Assert.Equal(50.00m, suggestion.Amount);
    }

    [Fact]
    public async Task Settlement_create_updates_balances_and_suggestions_and_delete_reverses_it()
    {
        Fixture.Clock.Set(D(2026, 12, 12));

        var space = await CreateSharedSpaceAsync("Trip", Client, Fixture.OtherClient);
        var otherSpace = await CreateSharedSpaceAsync("Other", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, space.Id);
        using var otherSpaceA = Fixture.WithSpace(Client, otherSpace.Id);

        // User A pays $100 split [A, B] -> A +$50, B -$50.
        var expResp = await spaceA.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Hotel",
            Date = D(2026, 12, 10),
            Total = 100.00m,
            Category = SpendingCategory.Other,
            Paid = true,
            PaidByUserId = Fixture.OwnerId,
            SplitUserIds = [Fixture.OwnerId, Fixture.OtherOwnerId],
        });
        Assert.Equal(HttpStatusCode.Created, expResp.StatusCode);

        // Partial settlement with default date (today) and trimmed note.
        var s1Resp = await spaceA.PostAsJsonAsync(
            SettlementsRoute,
            new CreateSettlementRequest(Fixture.OtherOwnerId, Fixture.OwnerId, 30.00m, null, "  e-Transfer  "));
        Assert.Equal(HttpStatusCode.Created, s1Resp.StatusCode);
        Assert.NotNull(s1Resp.Headers.Location);
        var s1 = (await s1Resp.Content.ReadFromJsonAsync<SettlementDto>())!;
        Assert.EndsWith($"{SettlementsRoute}/{s1.Id}", s1Resp.Headers.Location!.ToString());
        Assert.Equal(Fixture.OtherOwnerId, s1.FromUserId);
        Assert.Equal(Fixture.OwnerId, s1.ToUserId);
        Assert.Equal(30.00m, s1.Amount);
        Assert.Equal(D(2026, 12, 12), s1.Date);
        Assert.Equal(DateTimeKind.Utc, s1.Date.Kind);
        Assert.Equal("e-Transfer", s1.Note);
        Assert.False(s1.IsLocked);

        var afterFirst = (await spaceA.GetFromJsonAsync<BalancesResponse>(BalancesRoute))!;
        Assert.Equal(20.00m, afterFirst.Members.Single(m => m.UserId == Fixture.OwnerId).NetAmount);
        Assert.Equal(-20.00m, afterFirst.Members.Single(m => m.UserId == Fixture.OtherOwnerId).NetAmount);
        Assert.Equal(20.00m, Assert.Single(afterFirst.Suggestions).Amount);

        // Second settlement with newer explicit date settles to $0.
        var s2Resp = await spaceA.PostAsJsonAsync(
            SettlementsRoute,
            new CreateSettlementRequest(Fixture.OtherOwnerId, Fixture.OwnerId, 20.00m, D(2026, 12, 15), "   "));
        Assert.Equal(HttpStatusCode.Created, s2Resp.StatusCode);
        var s2 = (await s2Resp.Content.ReadFromJsonAsync<SettlementDto>())!;
        Assert.Equal(D(2026, 12, 15), s2.Date);
        Assert.Null(s2.Note);

        var settled = (await spaceA.GetFromJsonAsync<BalancesResponse>(BalancesRoute))!;
        Assert.All(settled.Members, m => Assert.Equal(0.00m, m.NetAmount));
        Assert.Empty(settled.Suggestions);
        // Ordered newest Date desc, then Id desc.
        Assert.Equal(new[] { s2.Id, s1.Id }, settled.Settlements.Select(s => s.Id).ToArray());

        // Deleting from another space returns 404.
        Assert.Equal(HttpStatusCode.NotFound, (await otherSpaceA.DeleteAsync($"{SettlementsRoute}/{s2.Id}")).StatusCode);

        // Delete second settlement reverses it.
        Assert.Equal(HttpStatusCode.NoContent, (await spaceA.DeleteAsync($"{SettlementsRoute}/{s2.Id}")).StatusCode);

        var afterDelete = (await spaceA.GetFromJsonAsync<BalancesResponse>(BalancesRoute))!;
        Assert.Equal(20.00m, afterDelete.Members.Single(m => m.UserId == Fixture.OwnerId).NetAmount);
        Assert.Equal(-20.00m, afterDelete.Members.Single(m => m.UserId == Fixture.OtherOwnerId).NetAmount);
        Assert.Equal(20.00m, Assert.Single(afterDelete.Suggestions).Amount);
        Assert.Equal(s1.Id, Assert.Single(afterDelete.Settlements).Id);

        // Deleting an already-deleted settlement returns 404.
        Assert.Equal(HttpStatusCode.NotFound, (await spaceA.DeleteAsync($"{SettlementsRoute}/{s2.Id}")).StatusCode);
    }

    [Fact]
    public async Task Settlement_validation_rejects_same_user_non_member_zero_negative_overlong_note_and_3_decimals()
    {
        var (_, outsider) = await RegisterFreshAsync("Outsider");
        var space = await CreateSharedSpaceAsync("Shared", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, space.Id);

        var badRequests = new[]
        {
            // Same user
            new CreateSettlementRequest(Fixture.OwnerId, Fixture.OwnerId, 10m, null, null),
            // Non-member From
            new CreateSettlementRequest(outsider.Id, Fixture.OwnerId, 10m, null, null),
            // Non-member To
            new CreateSettlementRequest(Fixture.OwnerId, outsider.Id, 10m, null, null),
            // Zero amount
            new CreateSettlementRequest(Fixture.OwnerId, Fixture.OtherOwnerId, 0m, null, null),
            // Negative amount
            new CreateSettlementRequest(Fixture.OwnerId, Fixture.OtherOwnerId, -5m, null, null),
            // Too large amount (>= 10_000_000_000m)
            new CreateSettlementRequest(Fixture.OwnerId, Fixture.OtherOwnerId, 10_000_000_000m, null, null),
            // 3 decimal places
            new CreateSettlementRequest(Fixture.OwnerId, Fixture.OtherOwnerId, 10.123m, null, null),
            // Overlong note (> 140 chars after trim)
            new CreateSettlementRequest(
                Fixture.OwnerId,
                Fixture.OtherOwnerId,
                10m,
                null,
                new string('n', SpaceLimits.MaxSettlementNoteLength + 1)),
        };

        foreach (var bad in badRequests)
        {
            var resp = await spaceA.PostAsJsonAsync(SettlementsRoute, bad);
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            Assert.Contains(SpaceMessages.BadSettlement, await resp.Content.ReadAsStringAsync());
        }

        // Exact max note length (with surrounding whitespace trimmed to 140) succeeds.
        var maxNote = new string('x', SpaceLimits.MaxSettlementNoteLength);
        var okResp = await spaceA.PostAsJsonAsync(
            SettlementsRoute,
            new CreateSettlementRequest(Fixture.OwnerId, Fixture.OtherOwnerId, 12.34m, D(2026, 12, 5), $"  {maxNote}  "));
        Assert.Equal(HttpStatusCode.Created, okResp.StatusCode);
        var created = (await okResp.Content.ReadFromJsonAsync<SettlementDto>())!;
        Assert.Equal(maxNote, created.Note);
    }

    [Fact]
    public async Task Leave_refuses_non_zero_balance_and_succeeds_after_settling_to_zero()
    {
        var space = await CreateSharedSpaceAsync("Flat", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, space.Id);

        // User A pays $80 split [A, B] -> A +$40, B -$40.
        var expResp = await spaceA.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Utilities",
            Date = D(2026, 12, 3),
            Total = 80.00m,
            Category = SpendingCategory.Utilities,
            Paid = true,
            PaidByUserId = Fixture.OwnerId,
            SplitUserIds = [Fixture.OwnerId, Fixture.OtherOwnerId],
        });
        Assert.Equal(HttpStatusCode.Created, expResp.StatusCode);

        // Debtor (B) cannot leave -> 409 ProblemDetails with SettleBeforeLeaving.
        var debtorLeave = await Fixture.OtherClient.PostAsync($"{SpacesRoute}/{space.Id}/leave", content: null);
        Assert.Equal(HttpStatusCode.Conflict, debtorLeave.StatusCode);
        var debtorBody = await debtorLeave.Content.ReadAsStringAsync();
        Assert.Contains(SpaceMessages.SettleBeforeLeaving, debtorBody);
        using (var doc = JsonDocument.Parse(debtorBody))
        {
            Assert.Equal(SpaceMessages.SettleBeforeLeaving, doc.RootElement.GetProperty("detail").GetString());
            Assert.False(doc.RootElement.TryGetProperty("message", out _));
        }

        // Creditor (A) cannot leave either -> 409 SettleBeforeLeaving.
        var creditorLeave = await Client.PostAsync($"{SpacesRoute}/{space.Id}/leave", content: null);
        Assert.Equal(HttpStatusCode.Conflict, creditorLeave.StatusCode);
        Assert.Contains(SpaceMessages.SettleBeforeLeaving, await creditorLeave.Content.ReadAsStringAsync());

        // Settle B -> A $40.
        var settleResp = await spaceA.PostAsJsonAsync(
            SettlementsRoute,
            new CreateSettlementRequest(Fixture.OtherOwnerId, Fixture.OwnerId, 40.00m, D(2026, 12, 4), "Settled up"));
        Assert.Equal(HttpStatusCode.Created, settleResp.StatusCode);

        // Now B can leave!
        var leaveOk = await Fixture.OtherClient.PostAsync($"{SpacesRoute}/{space.Id}/leave", content: null);
        Assert.Equal(HttpStatusCode.NoContent, leaveOk.StatusCode);

        // Only A remains in balances; settlement shows B's name and IsLocked = true.
        var balances = (await spaceA.GetFromJsonAsync<BalancesResponse>(BalancesRoute))!;
        var soleMember = Assert.Single(balances.Members);
        Assert.Equal(Fixture.OwnerId, soleMember.UserId);
        Assert.Equal(0.00m, soleMember.NetAmount);
        Assert.Empty(balances.Suggestions);

        var historical = Assert.Single(balances.Settlements);
        Assert.Equal(DisplayNames.FromEmail(PostgresApiFixture.OtherUserEmail), historical.FromName);
        Assert.True(historical.IsLocked);
    }

    [Fact]
    public async Task Leave_strips_leaver_from_unpaid_bills_reassigns_empty_splits_and_disables_their_autopay()
    {
        Fixture.Clock.Set(D(2026, 12, 1));

        var (aliceClient, alice) = await RegisterFreshAsync("Alice");
        var (bobClient, bob) = await RegisterFreshAsync("Bob");
        var (carolClient, carol) = await RegisterFreshAsync("Carol");
        await Fixture.SetUserSubscriptionAsync(alice.Id, SubscriptionStatus.Active);

        var space = await CreateSharedSpaceAsync("Co-op", aliceClient, bobClient, carolClient);
        using var spaceA = Fixture.WithSpace(aliceClient, space.Id);

        // Unpaid bill 1: split [Alice, Bob] -> after Bob leaves, must become [Alice] (not Carol).
        var sharedUnpaid = (await (await spaceA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Water",
            DueDate = D(2026, 12, 15),
            PaymentDue = 60m,
            Paid = false,
            SplitUserIds = [alice.Id, bob.Id],
        })).Content.ReadFromJsonAsync<BillDto>())!;

        // Unpaid bill 2: split [Bob] ONLY -> after Bob leaves, must be reassigned to [Alice, Carol].
        var bobOnlyUnpaid = (await (await spaceA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Parking",
            DueDate = D(2026, 12, 18),
            PaymentDue = 80m,
            Paid = false,
            SplitUserIds = [bob.Id],
        })).Content.ReadFromJsonAsync<BillDto>())!;

        // Paid bill 3: paid by Bob ($90), split [Alice, Bob, Carol] -> historical, stays intact!
        var paidBill = (await (await spaceA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Electric",
            DueDate = D(2026, 12, 1),
            PaymentDue = 90m,
            Paid = true,
            PaidByUserId = bob.Id,
            SplitUserIds = [alice.Id, bob.Id, carol.Id],
        })).Content.ReadFromJsonAsync<BillDto>())!;

        // Active repeating series 1: autopay by Bob on an unpaid bill due Dec 10.
        var bobSeriesBill = (await (await spaceA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Fiber",
            DueDate = D(2026, 12, 10),
            PaymentDue = 75m,
            Paid = false,
            SplitUserIds = [alice.Id, bob.Id, carol.Id],
        })).Content.ReadFromJsonAsync<BillDto>())!;

        var bobRepeatResp = await spaceA.PutAsJsonAsync(
            Routes.Repeat(bobSeriesBill.Id),
            new RepeatRequest
            {
                Unit = RepeatUnit.Month,
                Every = 1,
                PaysItself = true,
                PaidByUserId = bob.Id,
                Version = 0,
            });
        Assert.Equal(HttpStatusCode.OK, bobRepeatResp.StatusCode);

        // Active repeating series 2: autopay by Alice -> must NOT be disabled when Bob leaves.
        var aliceSeriesBill = (await (await spaceA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Gas",
            DueDate = D(2026, 12, 12),
            PaymentDue = 50m,
            Paid = false,
            SplitUserIds = [alice.Id, carol.Id],
        })).Content.ReadFromJsonAsync<BillDto>())!;

        var aliceRepeatResp = await spaceA.PutAsJsonAsync(
            Routes.Repeat(aliceSeriesBill.Id),
            new RepeatRequest
            {
                Unit = RepeatUnit.Month,
                Every = 1,
                PaysItself = true,
                PaidByUserId = alice.Id,
                Version = 0,
            });
        Assert.Equal(HttpStatusCode.OK, aliceRepeatResp.StatusCode);

        // Settle Alice -> Bob $30 and Carol -> Bob $30 so Bob's balance is $0.
        Assert.Equal(
            HttpStatusCode.Created,
            (await spaceA.PostAsJsonAsync(
                SettlementsRoute,
                new CreateSettlementRequest(alice.Id, bob.Id, 30m, D(2026, 12, 2), null))).StatusCode);
        Assert.Equal(
            HttpStatusCode.Created,
            (await spaceA.PostAsJsonAsync(
                SettlementsRoute,
                new CreateSettlementRequest(carol.Id, bob.Id, 30m, D(2026, 12, 2), null))).StatusCode);

        // Bob leaves!
        var leaveResp = await bobClient.PostAsync($"{SpacesRoute}/{space.Id}/leave", content: null);
        Assert.Equal(HttpStatusCode.NoContent, leaveResp.StatusCode);

        // 1. Unpaid bill 1 stripped Bob -> [Alice].
        Assert.Equal(new[] { alice.Id }, await ReadBillSplitsAsync(sharedUnpaid.Id));

        // 2. Unpaid bill 2 became empty -> reassigned to all remaining members [Alice, Carol].
        Assert.Equal(Sorted(alice.Id, carol.Id), await ReadBillSplitsAsync(bobOnlyUnpaid.Id));

        // 3. Unpaid bobSeriesBill stripped Bob -> [Alice, Carol].
        Assert.Equal(Sorted(alice.Id, carol.Id), await ReadBillSplitsAsync(bobSeriesBill.Id));

        // 4. Paid historical bill keeps Bob in splits and PaidByUserId intact.
        Assert.Equal(Sorted(alice.Id, bob.Id, carol.Id), await ReadBillSplitsAsync(paidBill.Id));
        var paidBillDto = (await spaceA.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{paidBill.Id}"))!;
        Assert.Equal(bob.Id, paidBillDto.PaidByUserId);
        Assert.True(paidBillDto.IsLockedByFormerMember);

        // 5. Bob's repeating series has PaysItself = false and PaidByUserId = null; Alice's stays autopay.
        var (bobSeries, aliceSeries) = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var bobBillRow = await db.Bills.IgnoreQueryFilters().AsNoTracking().SingleAsync(b => b.Id == bobSeriesBill.Id);
            var aliceBillRow = await db.Bills.IgnoreQueryFilters().AsNoTracking().SingleAsync(b => b.Id == aliceSeriesBill.Id);
            var bs = await db.BillSeries.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == bobBillRow.SeriesId);
            var asRow = await db.BillSeries.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == aliceBillRow.SeriesId);
            return (bs, asRow);
        });

        Assert.False(bobSeries.PaysItself);
        Assert.Null(bobSeries.PaidByUserId);
        Assert.Equal(2, bobSeries.Version);
        Assert.True(aliceSeries.PaysItself);
        Assert.Equal(alice.Id, aliceSeries.PaidByUserId);
        Assert.Equal(1, aliceSeries.Version);

        // 6. Advance clock past Dec 10: Fiber (Bob's former autopay) is NOT auto-paid, and its generated Jan bill splits [Alice, Carol].
        Fixture.Clock.Set(D(2026, 12, 11));
        var page = await Fixture.GetPageAsync(client: spaceA);
        var decFiber = Assert.Single(page.Items, b => b.Id == bobSeriesBill.Id);
        Assert.False(decFiber.Paid);
        Assert.Null(decFiber.PaidByUserId);

        var janFiber = Assert.Single(page.Items, b => b.PayeeName == "Fiber" && b.DueDate == D(2027, 1, 10));
        Assert.False(janFiber.Paid);
        Assert.Equal(Sorted(alice.Id, carol.Id), janFiber.SplitUserIds);
    }

    [Fact]
    public async Task Settlement_involving_departed_member_cannot_be_deleted_409_and_reports_IsLocked_true()
    {
        var (aliceClient, alice) = await RegisterFreshAsync("Alice");
        var (bobClient, bob) = await RegisterFreshAsync("Bob");
        var (carolClient, carol) = await RegisterFreshAsync("Carol");
        await Fixture.SetUserSubscriptionAsync(alice.Id, SubscriptionStatus.Active);

        var space = await CreateSharedSpaceAsync("Cottage", aliceClient, bobClient, carolClient);
        using var spaceA = Fixture.WithSpace(aliceClient, space.Id);

        // Alice pays $90 split [Alice, Bob, Carol] -> A +$60, B -$30, C -$30.
        Assert.Equal(
            HttpStatusCode.Created,
            (await spaceA.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
            {
                Merchant = "Firewood",
                Date = D(2026, 12, 5),
                Total = 90m,
                Category = SpendingCategory.Housing,
                Paid = true,
                PaidByUserId = alice.Id,
                SplitUserIds = [alice.Id, bob.Id, carol.Id],
            })).StatusCode);

        // Bob settles $30 -> Alice (so Bob reaches $0).
        var bobSettlement = (await (await spaceA.PostAsJsonAsync(
            SettlementsRoute,
            new CreateSettlementRequest(bob.Id, alice.Id, 30m, D(2026, 12, 6), "Bob paid"))).Content
            .ReadFromJsonAsync<SettlementDto>())!;

        // Carol partially settles $10 -> Alice (both remain current members).
        var carolSettlement = (await (await spaceA.PostAsJsonAsync(
            SettlementsRoute,
            new CreateSettlementRequest(carol.Id, alice.Id, 10m, D(2026, 12, 7), "Carol partial"))).Content
            .ReadFromJsonAsync<SettlementDto>())!;

        // Bob leaves.
        Assert.Equal(HttpStatusCode.NoContent, (await bobClient.PostAsync($"{SpacesRoute}/{space.Id}/leave", null)).StatusCode);

        // GET /restapi/balances: only current members (Alice, Carol) in Members; Bob's settlement is locked with his display name; Carol's is unlocked.
        var balances = (await spaceA.GetFromJsonAsync<BalancesResponse>(BalancesRoute))!;
        Assert.Equal(new[] { alice.Id, carol.Id }, balances.Members.Select(m => m.UserId).ToArray());

        var bobRow = Assert.Single(balances.Settlements, s => s.Id == bobSettlement.Id);
        Assert.True(bobRow.IsLocked);
        Assert.Equal("Bob", bobRow.FromName);
        Assert.Equal("Alice", bobRow.ToName);

        var carolRow = Assert.Single(balances.Settlements, s => s.Id == carolSettlement.Id);
        Assert.False(carolRow.IsLocked);

        // Deleting Bob's settlement returns 409 LockedByFormerMember.
        var lockedDelete = await spaceA.DeleteAsync($"{SettlementsRoute}/{bobSettlement.Id}");
        Assert.Equal(HttpStatusCode.Conflict, lockedDelete.StatusCode);
        Assert.Contains(SpaceMessages.LockedByFormerMember, await lockedDelete.Content.ReadAsStringAsync());

        // Deleting Carol's settlement succeeds with 204.
        var unlockedDelete = await spaceA.DeleteAsync($"{SettlementsRoute}/{carolSettlement.Id}");
        Assert.Equal(HttpStatusCode.NoContent, unlockedDelete.StatusCode);
    }

    [Fact]
    public async Task Last_member_leaving_bypasses_balance_check_and_deletes_space_including_settlements()
    {
        var space = await CreateSharedSpaceAsync("Weekend", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, space.Id);

        // Create an expense and a settlement, then let B leave so A becomes the last member.
        Assert.Equal(
            HttpStatusCode.Created,
            (await spaceA.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
            {
                Merchant = "Dinner",
                Date = D(2026, 12, 1),
                Total = 80m,
                Category = SpendingCategory.Dining,
                Paid = true,
                PaidByUserId = Fixture.OwnerId,
                SplitUserIds = [Fixture.OwnerId, Fixture.OtherOwnerId],
            })).StatusCode);

        var settlement = (await (await spaceA.PostAsJsonAsync(
            SettlementsRoute,
            new CreateSettlementRequest(Fixture.OtherOwnerId, Fixture.OwnerId, 40m, D(2026, 12, 2), "Dinner share")))
            .Content.ReadFromJsonAsync<SettlementDto>())!;

        Assert.Equal(
            HttpStatusCode.NoContent,
            (await Fixture.OtherClient.PostAsync($"{SpacesRoute}/{space.Id}/leave", null)).StatusCode);

        // Even if the last member somehow had a non-zero net balance (insert an extra settlement directly),
        // last-member leave must bypass the $0 balance check and go straight to LeaveSpaceConflict / delete.
        await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            db.Settlements.Add(new Settlement
            {
                SpaceId = space.Id,
                FromUserId = Fixture.OwnerId,
                ToUserId = Fixture.OtherOwnerId,
                Amount = 15m,
                Date = D(2026, 12, 3),
                Note = "Unbalanced",
            });
            await db.SaveChangesAsync();
        });

        // Without confirmDelete -> 409 LeaveSpaceConflict (NOT SettleBeforeLeaving).
        var unconfirmed = await Client.PostAsJsonAsync(
            $"{SpacesRoute}/{space.Id}/leave",
            new LeaveSpaceRequest(false));
        Assert.Equal(HttpStatusCode.Conflict, unconfirmed.StatusCode);
        var conflict = (await unconfirmed.Content.ReadFromJsonAsync<LeaveSpaceConflict>())!;
        Assert.Equal(0, conflict.BillCount);
        Assert.Equal(1, conflict.ExpenseCount);
        Assert.Contains("You're the last member", conflict.Message);

        // With confirmDelete: true -> 204 No Content and space + all settlements cascade deleted.
        var confirmed = await Client.PostAsJsonAsync(
            $"{SpacesRoute}/{space.Id}/leave",
            new LeaveSpaceRequest(true));
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);

        var remainingSettlements = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.Settlements
                .IgnoreQueryFilters()
                .CountAsync(s => s.SpaceId == space.Id || s.Id == settlement.Id);
        });
        Assert.Equal(0, remainingSettlements);
    }

    [Fact]
    public async Task Balance_and_settlement_logs_never_contain_names_notes_or_amounts()
    {
        var (aliceClient, alice) = await RegisterFreshAsync("SecretAliceDisplay");
        var (bobClient, bob) = await RegisterFreshAsync("SecretBobDisplay");

        var space = await CreateSharedSpaceAsync("SecretSpaceTitle", aliceClient, bobClient);
        using var spaceA = Fixture.WithSpace(aliceClient, space.Id);

        Assert.Equal(
            HttpStatusCode.Created,
            (await spaceA.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
            {
                Merchant = "SecretCoffeeShop",
                Date = D(2026, 12, 8),
                Total = 42.18m,
                Category = SpendingCategory.Dining,
                Paid = true,
                PaidByUserId = alice.Id,
                SplitUserIds = [alice.Id, bob.Id],
            })).StatusCode);

        Fixture.Logs.Clear();

        var settlement = (await (await spaceA.PostAsJsonAsync(
            SettlementsRoute,
            new CreateSettlementRequest(bob.Id, alice.Id, 21.09m, D(2026, 12, 9), "SecretMemoPhrase")))
            .Content.ReadFromJsonAsync<SettlementDto>())!;

        var balancesResp = await spaceA.GetAsync(BalancesRoute);
        Assert.Equal(HttpStatusCode.OK, balancesResp.StatusCode);

        var deleteResp = await spaceA.DeleteAsync($"{SettlementsRoute}/{settlement.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);

        var allLogs = Fixture.Logs.All();
        Assert.Contains(allLogs, e =>
            e.Message.Contains(space.Id.ToString(), StringComparison.Ordinal)
            && e.Message.Contains(settlement.Id.ToString(), StringComparison.Ordinal));

        foreach (var secret in new[]
                 {
                     "SecretAliceDisplay",
                     "SecretBobDisplay",
                     "SecretSpaceTitle",
                     "SecretCoffeeShop",
                     "SecretMemoPhrase",
                     "42.18",
                     "21.09",
                     alice.Email,
                     bob.Email,
                 })
        {
            Assert.DoesNotContain(
                allLogs,
                e => e.Message.Contains(secret, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task Concurrent_shared_write_and_leave_serialize_and_opposite_shared_moves_do_not_deadlock()
    {
        // 1. Concurrent expense create (splitting with Bob) + Bob leaving must serialize:
        //    never both 201 and 204 (which would leave Bob departed with a non-zero balance).
        for (var i = 0; i < 4; i++)
        {
            var (aliceClient, alice) = await RegisterFreshAsync($"Alice{i}");
            var (bobClient, bob) = await RegisterFreshAsync($"Bob{i}");
            var space = await CreateSharedSpaceAsync($"Home{i}", aliceClient, bobClient);
            using var spaceA = Fixture.WithSpace(aliceClient, space.Id);

            var createTask = spaceA.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
            {
                Merchant = "Shared Dinner",
                Date = D(2026, 12, 10),
                Total = 60.00m,
                Category = SpendingCategory.Dining,
                Paid = true,
                PaidByUserId = alice.Id,
                SplitUserIds = [alice.Id, bob.Id],
            });
            var leaveTask = bobClient.PostAsync($"{SpacesRoute}/{space.Id}/leave", content: null);

            await Task.WhenAll(createTask, leaveTask);
            var createResp = await createTask;
            var leaveResp = await leaveTask;

            Assert.False(
                createResp.StatusCode == HttpStatusCode.Created && leaveResp.StatusCode == HttpStatusCode.NoContent,
                "Both shared expense creation and member leave succeeded concurrently.");

            if (createResp.StatusCode == HttpStatusCode.Created)
            {
                Assert.Equal(HttpStatusCode.Conflict, leaveResp.StatusCode);
            }
            else
            {
                Assert.Equal(HttpStatusCode.BadRequest, createResp.StatusCode);
                Assert.Equal(HttpStatusCode.NoContent, leaveResp.StatusCode);
            }
        }

        // 2. Concurrent opposite-direction Shared <-> Shared moves acquire locks in ascending
        //    spaceId order and complete cleanly without deadlocking.
        var (ownerClient, owner) = await RegisterFreshAsync("Mover");
        var (partnerClient, partner) = await RegisterFreshAsync("Partner");
        await Fixture.SetUserSubscriptionAsync(owner.Id, SubscriptionStatus.Active);
        await Fixture.SetUserSubscriptionAsync(partner.Id, SubscriptionStatus.Active);
        var spaceOne = await CreateSharedSpaceAsync("Alpha", ownerClient, partnerClient);
        var spaceTwo = await CreateSharedSpaceAsync("Beta", ownerClient, partnerClient);
        using var oneClient = Fixture.WithSpace(ownerClient, spaceOne.Id);
        using var twoClient = Fixture.WithSpace(ownerClient, spaceTwo.Id);

        var expInOne = await Fixture.CreateExpenseAsync("FromAlpha", 40.00m, D(2026, 12, 11), client: oneClient);
        var expInTwo = await Fixture.CreateExpenseAsync("FromBeta", 50.00m, D(2026, 12, 11), client: twoClient);
        var billInOne = await Fixture.CreateBillAsync("BillAlpha", 80.00m, paid: true, dueDate: D(2026, 12, 12), client: oneClient);
        var billInTwo = await Fixture.CreateBillAsync("BillBeta", 90.00m, paid: true, dueDate: D(2026, 12, 12), client: twoClient);

        expInOne.TargetSpaceId = spaceTwo.Id;
        expInTwo.TargetSpaceId = spaceOne.Id;
        billInOne.TargetSpaceId = spaceTwo.Id;
        billInTwo.TargetSpaceId = spaceOne.Id;

        var moveResults = await Task.WhenAll(
            oneClient.PutAsJsonAsync($"{Routes.Expenses}/{expInOne.Id}", expInOne),
            twoClient.PutAsJsonAsync($"{Routes.Expenses}/{expInTwo.Id}", expInTwo),
            oneClient.PutAsJsonAsync($"{Routes.Bills}/{billInOne.Id}", billInOne),
            twoClient.PutAsJsonAsync($"{Routes.Bills}/{billInTwo.Id}", billInTwo));

        Assert.All(moveResults, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
    }
}
