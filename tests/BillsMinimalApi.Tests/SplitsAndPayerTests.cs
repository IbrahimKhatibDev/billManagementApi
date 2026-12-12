using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Shared-space splits, editable payers, synced bill-expense splits, repeating
/// bill split inheritance, space moves, bank import splits, and departed-member
/// historical financial locks.
/// </summary>
public sealed class SplitsAndPayerTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private const string SpacesRoute = "/restapi/spaces";
    private const string InvitesRoute = "/restapi/invites";

    private static DateTime D(int year, int month, int day) =>
        new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static string UserADisplayName => DisplayNames.FromEmail(PostgresApiFixture.UserEmail);

    private static string UserBDisplayName => DisplayNames.FromEmail(PostgresApiFixture.OtherUserEmail);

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
            await InviteAndJoinAsync(creator, space.Id, joiner);
        }

        return space;
    }

    private async Task InviteAndJoinAsync(HttpClient inviter, long spaceId, HttpClient joiner)
    {
        var inviteResponse = await inviter.PostAsync($"{SpacesRoute}/{spaceId}/invites", content: null);
        Assert.Equal(HttpStatusCode.Created, inviteResponse.StatusCode);
        var invite = (await inviteResponse.Content.ReadFromJsonAsync<CreatedInviteDto>())!;

        var joinResponse = await joiner.PostAsync($"{InvitesRoute}/{invite.Token}/join", content: null);
        Assert.Equal(HttpStatusCode.OK, joinResponse.StatusCode);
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

    private Task<List<string>> ReadExpenseSplitsAsync(long expenseId) =>
        Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var ids = await db.ExpenseSplits
                .AsNoTracking()
                .Where(s => s.ExpenseId == expenseId)
                .Select(s => s.UserId)
                .ToListAsync();
            return ids.OrderBy(id => id, StringComparer.Ordinal).ToList();
        });

    [Fact]
    public async Task Personal_space_rejects_non_empty_SplitUserIds_and_stores_zero_split_rows()
    {
        // Reject non-empty SplitUserIds on Personal POST.
        var badExpPost = await Client.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Cafe",
            Date = D(2026, 12, 1),
            Total = 12m,
            Category = SpendingCategory.Dining,
            Paid = true,
            SplitUserIds = [Fixture.OwnerId],
        });
        Assert.Equal(HttpStatusCode.BadRequest, badExpPost.StatusCode);

        var badBillPost = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Hydro",
            DueDate = D(2026, 12, 10),
            PaymentDue = 80m,
            Paid = false,
            SplitUserIds = [Fixture.OwnerId],
        });
        Assert.Equal(HttpStatusCode.BadRequest, badBillPost.StatusCode);

        // Reject foreign PaidByUserId in Personal space on expense, paid bill, and autopay repeat.
        var foreignExpPayer = await Client.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Cafe",
            Date = D(2026, 12, 1),
            Total = 12m,
            Category = SpendingCategory.Dining,
            Paid = true,
            PaidByUserId = Fixture.OtherOwnerId,
        });
        Assert.Equal(HttpStatusCode.BadRequest, foreignExpPayer.StatusCode);

        var foreignBillPayer = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Hydro",
            DueDate = D(2026, 12, 10),
            PaymentDue = 80m,
            Paid = true,
            PaidByUserId = Fixture.OtherOwnerId,
        });
        Assert.Equal(HttpStatusCode.BadRequest, foreignBillPayer.StatusCode);

        var foreignRepeatPayer = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Hydro",
            DueDate = D(2026, 12, 10),
            PaymentDue = 80m,
            Paid = false,
            Repeat = new BillRepeat
            {
                Unit = RepeatUnit.Month,
                Every = 1,
                PaysItself = true,
                PaidByUserId = Fixture.OtherOwnerId,
            },
        });
        Assert.Equal(HttpStatusCode.BadRequest, foreignRepeatPayer.StatusCode);

        // Valid Personal expense & paid bill store zero split rows and return null SplitUserIds.
        var expense = await Fixture.CreateExpenseAsync("Personal Grocery", 45m, D(2026, 12, 2), client: Client);
        Assert.Null(expense.SplitUserIds);
        Assert.False(expense.IsLockedByFormerMember);
        Assert.Empty(await ReadExpenseSplitsAsync(expense.Id));

        var bill = await Fixture.CreateBillAsync("Personal Internet", 75m, paid: true, dueDate: D(2026, 12, 5), client: Client);
        Assert.Null(bill.SplitUserIds);
        Assert.False(bill.IsLockedByFormerMember);
        Assert.Empty(await ReadBillSplitsAsync(bill.Id));
        var syncedExp = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.Empty(await ReadExpenseSplitsAsync(syncedExp.Id));

        // Reject non-empty SplitUserIds and foreign PaidByUserId on Personal PUT.
        expense.SplitUserIds = [Fixture.OwnerId];
        Assert.Equal(HttpStatusCode.BadRequest, (await Client.PutAsJsonAsync($"{Routes.Expenses}/{expense.Id}", expense)).StatusCode);

        expense.SplitUserIds = null;
        expense.PaidByUserId = Fixture.OtherOwnerId;
        Assert.Equal(HttpStatusCode.BadRequest, (await Client.PutAsJsonAsync($"{Routes.Expenses}/{expense.Id}", expense)).StatusCode);

        bill.SplitUserIds = [Fixture.OwnerId];
        Assert.Equal(HttpStatusCode.BadRequest, (await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill)).StatusCode);

        bill.SplitUserIds = null;
        bill.PaidByUserId = Fixture.OtherOwnerId;
        Assert.Equal(HttpStatusCode.BadRequest, (await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill)).StatusCode);
    }

    [Fact]
    public async Task Shared_expense_defaults_to_all_members_and_caller_payer_and_allows_custom_subset_and_payer()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, shared.Id);
        using var spaceB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        // Omitted SplitUserIds & PaidByUserId -> defaults to all current members and caller as payer.
        var defaultExp = await Fixture.CreateExpenseAsync("Metro", 80m, D(2026, 12, 3), client: spaceA);
        Assert.Equal(Fixture.OwnerId, defaultExp.PaidByUserId);
        Assert.Equal(UserADisplayName, defaultExp.PaidByName);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), defaultExp.SplitUserIds);
        Assert.False(defaultExp.IsLockedByFormerMember);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), await ReadExpenseSplitsAsync(defaultExp.Id));

        // Custom subset (with duplicate entry deduplicated) and custom payer (User B) on POST by User A.
        var customResp = await spaceA.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Pharmacy",
            Date = D(2026, 12, 4),
            Total = 30m,
            Category = SpendingCategory.Health,
            Paid = true,
            PaidByUserId = Fixture.OtherOwnerId,
            SplitUserIds = [Fixture.OtherOwnerId, Fixture.OtherOwnerId],
        });
        Assert.Equal(HttpStatusCode.Created, customResp.StatusCode);
        var customExp = (await customResp.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(Fixture.OtherOwnerId, customExp.PaidByUserId);
        Assert.Equal(UserBDisplayName, customExp.PaidByName);
        Assert.Equal(new[] { Fixture.OtherOwnerId }, customExp.SplitUserIds);
        Assert.Equal(new[] { Fixture.OtherOwnerId }, await ReadExpenseSplitsAsync(customExp.Id));

        // List & single GET both populate splits and payer.
        var list = await Fixture.GetExpensesAsync("month=2026-12", client: spaceB);
        Assert.Equal(2, list.TotalCount);
        var listCustom = Assert.Single(list.Items, e => e.Id == customExp.Id);
        Assert.Equal(new[] { Fixture.OtherOwnerId }, listCustom.SplitUserIds);
        Assert.Equal(Fixture.OtherOwnerId, listCustom.PaidByUserId);
        Assert.Equal(UserBDisplayName, listCustom.PaidByName);

        var fetchedCustom = (await spaceB.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{customExp.Id}"))!;
        Assert.Equal(new[] { Fixture.OtherOwnerId }, fetchedCustom.SplitUserIds);

        // PUT updates payer and split subset.
        customExp.PaidByUserId = Fixture.OwnerId;
        customExp.SplitUserIds = [Fixture.OwnerId, Fixture.OtherOwnerId];
        var editResp = await spaceB.PutAsJsonAsync($"{Routes.Expenses}/{customExp.Id}", customExp);
        Assert.Equal(HttpStatusCode.OK, editResp.StatusCode);
        var edited = (await editResp.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(Fixture.OwnerId, edited.PaidByUserId);
        Assert.Equal(UserADisplayName, edited.PaidByName);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), edited.SplitUserIds);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), await ReadExpenseSplitsAsync(customExp.Id));

        // PUT omitting SplitUserIds & PaidByUserId (null) preserves existing splits and payer.
        edited.Merchant = "Shoppers Drug Mart";
        edited.SplitUserIds = null;
        edited.PaidByUserId = null;
        var preserveResp = await spaceB.PutAsJsonAsync($"{Routes.Expenses}/{edited.Id}", edited);
        Assert.Equal(HttpStatusCode.OK, preserveResp.StatusCode);
        var preserved = (await preserveResp.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal("Shoppers Drug Mart", preserved.Merchant);
        Assert.Equal(Fixture.OwnerId, preserved.PaidByUserId);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), preserved.SplitUserIds);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), await ReadExpenseSplitsAsync(customExp.Id));
    }

    [Fact]
    public async Task Shared_expense_and_bill_reject_empty_split_with_EmptySplit_and_non_member_split_or_payer_with_400()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        var (_, outsider) = await RegisterFreshAsync("Outsider");
        using var spaceA = Fixture.WithSpace(Client, shared.Id);

        // Empty split on expense POST -> 400 EmptySplit.
        var emptyExpPost = await spaceA.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Cafe",
            Date = D(2026, 12, 3),
            Total = 15m,
            Paid = true,
            SplitUserIds = [],
        });
        Assert.Equal(HttpStatusCode.BadRequest, emptyExpPost.StatusCode);
        Assert.Contains(SpaceMessages.EmptySplit, await emptyExpPost.Content.ReadAsStringAsync());

        // Empty split on bill POST -> 400 EmptySplit.
        var emptyBillPost = await spaceA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Hydro",
            DueDate = D(2026, 12, 10),
            PaymentDue = 90m,
            SplitUserIds = [],
        });
        Assert.Equal(HttpStatusCode.BadRequest, emptyBillPost.StatusCode);
        Assert.Contains(SpaceMessages.EmptySplit, await emptyBillPost.Content.ReadAsStringAsync());

        // Non-member in SplitUserIds or PaidByUserId on POST -> 400.
        var badExpSplitPost = await spaceA.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Cafe",
            Date = D(2026, 12, 3),
            Total = 15m,
            Paid = true,
            SplitUserIds = [Fixture.OwnerId, outsider.Id],
        });
        Assert.Equal(HttpStatusCode.BadRequest, badExpSplitPost.StatusCode);

        var badExpPayerPost = await spaceA.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Cafe",
            Date = D(2026, 12, 3),
            Total = 15m,
            Paid = true,
            PaidByUserId = outsider.Id,
        });
        Assert.Equal(HttpStatusCode.BadRequest, badExpPayerPost.StatusCode);

        var badBillSplitPost = await spaceA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Hydro",
            DueDate = D(2026, 12, 10),
            PaymentDue = 90m,
            SplitUserIds = [outsider.Id],
        });
        Assert.Equal(HttpStatusCode.BadRequest, badBillSplitPost.StatusCode);

        var badBillPayerPost = await spaceA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Hydro",
            DueDate = D(2026, 12, 10),
            PaymentDue = 90m,
            Paid = true,
            PaidByUserId = outsider.Id,
        });
        Assert.Equal(HttpStatusCode.BadRequest, badBillPayerPost.StatusCode);

        // Create valid shared expense and bill, then verify PUT rejections.
        var exp = await Fixture.CreateExpenseAsync("Metro", 50m, D(2026, 12, 3), client: spaceA);
        var bill = await Fixture.CreateBillAsync("Gas", 70m, paid: true, dueDate: D(2026, 12, 12), client: spaceA);

        exp.SplitUserIds = [];
        var emptyExpPut = await spaceA.PutAsJsonAsync($"{Routes.Expenses}/{exp.Id}", exp);
        Assert.Equal(HttpStatusCode.BadRequest, emptyExpPut.StatusCode);
        Assert.Contains(SpaceMessages.EmptySplit, await emptyExpPut.Content.ReadAsStringAsync());

        exp.SplitUserIds = [outsider.Id];
        Assert.Equal(HttpStatusCode.BadRequest, (await spaceA.PutAsJsonAsync($"{Routes.Expenses}/{exp.Id}", exp)).StatusCode);

        exp.SplitUserIds = null;
        exp.PaidByUserId = outsider.Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await spaceA.PutAsJsonAsync($"{Routes.Expenses}/{exp.Id}", exp)).StatusCode);

        bill.SplitUserIds = [];
        var emptyBillPut = await spaceA.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);
        Assert.Equal(HttpStatusCode.BadRequest, emptyBillPut.StatusCode);
        Assert.Contains(SpaceMessages.EmptySplit, await emptyBillPut.Content.ReadAsStringAsync());

        bill.SplitUserIds = [Fixture.OwnerId, outsider.Id];
        Assert.Equal(HttpStatusCode.BadRequest, (await spaceA.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill)).StatusCode);

        bill.SplitUserIds = null;
        bill.PaidByUserId = outsider.Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await spaceA.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill)).StatusCode);

        // Non-member autopay payer on PUT /{id}/repeat -> 400.
        var badRepeatResp = await spaceA.PutAsJsonAsync(Routes.Repeat(bill.Id), new RepeatRequest
        {
            Unit = RepeatUnit.Month,
            Every = 1,
            PaysItself = true,
            PaidByUserId = outsider.Id,
        });
        Assert.Equal(HttpStatusCode.BadRequest, badRepeatResp.StatusCode);
    }

    [Fact]
    public async Task Shared_bill_mirrors_its_splits_and_payer_into_synced_expense_on_pay_edit_and_unpay()
    {
        var (clientC, userC) = await RegisterFreshAsync("Charlie");
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient, clientC);
        using var spaceA = Fixture.WithSpace(Client, shared.Id);

        // Create unpaid bill with custom subset [A, B].
        var createResp = await spaceA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Hydro",
            DueDate = D(2026, 12, 15),
            PaymentDue = 120m,
            Paid = false,
            SplitUserIds = [Fixture.OwnerId, Fixture.OtherOwnerId],
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var bill = (await createResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Null(bill.PaidByUserId);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), bill.SplitUserIds);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), await ReadBillSplitsAsync(bill.Id));
        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));

        // Mark paid by User B -> synced expense mirrors payer=B and splits=[A, B].
        bill.Paid = true;
        bill.PaidByUserId = Fixture.OtherOwnerId;
        var payResp = await spaceA.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);
        Assert.Equal(HttpStatusCode.OK, payResp.StatusCode);
        var paidBill = (await payResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(Fixture.OtherOwnerId, paidBill.PaidByUserId);
        Assert.Equal(UserBDisplayName, paidBill.PaidByName);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), paidBill.SplitUserIds);

        var syncedAfterPay = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.Equal(Fixture.OtherOwnerId, syncedAfterPay.PaidByUserId);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), await ReadExpenseSplitsAsync(syncedAfterPay.Id));

        var syncedDto = (await spaceA.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{syncedAfterPay.Id}"))!;
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), syncedDto.SplitUserIds);

        // Edit paid bill's splits -> [B, C] and payer -> C; synced expense mirrors both.
        paidBill.PaidByUserId = userC.Id;
        paidBill.SplitUserIds = [Fixture.OtherOwnerId, userC.Id];
        var editResp = await spaceA.PutAsJsonAsync($"{Routes.Bills}/{paidBill.Id}", paidBill);
        Assert.Equal(HttpStatusCode.OK, editResp.StatusCode);
        var editedBill = (await editResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(userC.Id, editedBill.PaidByUserId);
        Assert.Equal("Charlie", editedBill.PaidByName);
        Assert.Equal(Sorted(Fixture.OtherOwnerId, userC.Id), editedBill.SplitUserIds);
        Assert.Equal(Sorted(Fixture.OtherOwnerId, userC.Id), await ReadBillSplitsAsync(bill.Id));

        var syncedAfterEdit = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.Equal(userC.Id, syncedAfterEdit.PaidByUserId);
        Assert.Equal(Sorted(Fixture.OtherOwnerId, userC.Id), await ReadExpenseSplitsAsync(syncedAfterEdit.Id));

        // Edit paid bill with null SplitUserIds & null PaidByUserId preserves both.
        editedBill.PayeeName = "Toronto Hydro";
        editedBill.SplitUserIds = null;
        editedBill.PaidByUserId = null;
        var preserveResp = await spaceA.PutAsJsonAsync($"{Routes.Bills}/{editedBill.Id}", editedBill);
        Assert.Equal(HttpStatusCode.OK, preserveResp.StatusCode);
        var preservedBill = (await preserveResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(userC.Id, preservedBill.PaidByUserId);
        Assert.Equal(Sorted(Fixture.OtherOwnerId, userC.Id), preservedBill.SplitUserIds);
        Assert.Equal(Sorted(Fixture.OtherOwnerId, userC.Id), await ReadExpenseSplitsAsync(syncedAfterEdit.Id));

        // Unpay -> clears payer, removes synced expense & its splits, keeps bill splits.
        preservedBill.Paid = false;
        var unpayResp = await spaceA.PutAsJsonAsync($"{Routes.Bills}/{preservedBill.Id}", preservedBill);
        Assert.Equal(HttpStatusCode.OK, unpayResp.StatusCode);
        var unpaidBill = (await unpayResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Null(unpaidBill.PaidByUserId);
        Assert.Equal(Sorted(Fixture.OtherOwnerId, userC.Id), unpaidBill.SplitUserIds);
        Assert.Equal(Sorted(Fixture.OtherOwnerId, userC.Id), await ReadBillSplitsAsync(bill.Id));
        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));
        Assert.Empty(await ReadExpenseSplitsAsync(syncedAfterEdit.Id));

        // Creating a bill already paid with custom splits & payer mirrors immediately.
        var createdPaidResp = await spaceA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Internet",
            DueDate = D(2026, 12, 18),
            PaymentDue = 90m,
            Paid = true,
            PaidByUserId = Fixture.OtherOwnerId,
            SplitUserIds = [Fixture.OwnerId, userC.Id],
        });
        Assert.Equal(HttpStatusCode.Created, createdPaidResp.StatusCode);
        var createdPaid = (await createdPaidResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(Fixture.OtherOwnerId, createdPaid.PaidByUserId);
        Assert.Equal(Sorted(Fixture.OwnerId, userC.Id), createdPaid.SplitUserIds);
        var createdPaidExp = (await Fixture.ReadExpenseForBillAsync(createdPaid.Id))!;
        Assert.Equal(Fixture.OtherOwnerId, createdPaidExp.PaidByUserId);
        Assert.Equal(Sorted(Fixture.OwnerId, userC.Id), await ReadExpenseSplitsAsync(createdPaidExp.Id));
    }

    [Fact]
    public async Task Repeating_bill_catch_up_copies_latest_bills_splits_and_series_autopay_payer_and_ignores_later_joiners()
    {
        Fixture.Clock.Set(D(2026, 11, 10));
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, shared.Id);

        // Start a monthly autopay repeating bill paid by User B, split between A and B.
        var createResp = await spaceA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Internet",
            DueDate = D(2026, 11, 15),
            PaymentDue = 80m,
            Paid = false,
            SplitUserIds = [Fixture.OwnerId, Fixture.OtherOwnerId],
            Repeat = new BillRepeat
            {
                Unit = RepeatUnit.Month,
                Every = 1,
                PaysItself = true,
                PaidByUserId = Fixture.OtherOwnerId,
            },
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var first = (await createResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.NotNull(first.Repeat);
        Assert.Equal(Fixture.OtherOwnerId, first.Repeat!.PaidByUserId);
        Assert.Equal(UserBDisplayName, first.Repeat.PaidByName);

        // Changing autopay payer via PUT /{id}/repeat updates BillSeries.PaidByUserId and BillRepeat DTO.
        var switchToAResp = await spaceA.PutAsJsonAsync(Routes.Repeat(first.Id), new RepeatRequest
        {
            Unit = RepeatUnit.Month,
            Every = 1,
            PaysItself = true,
            PaidByUserId = Fixture.OwnerId,
            Version = first.Repeat.Version,
        });
        Assert.Equal(HttpStatusCode.OK, switchToAResp.StatusCode);
        var switchedToA = (await switchToAResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(Fixture.OwnerId, switchedToA.Repeat!.PaidByUserId);
        Assert.Equal(UserADisplayName, switchedToA.Repeat.PaidByName);

        var switchBackToBResp = await spaceA.PutAsJsonAsync(Routes.Repeat(first.Id), new RepeatRequest
        {
            Unit = RepeatUnit.Month,
            Every = 1,
            PaysItself = true,
            PaidByUserId = Fixture.OtherOwnerId,
            Version = switchedToA.Repeat.Version,
        });
        Assert.Equal(HttpStatusCode.OK, switchBackToBResp.StatusCode);
        var switchedBackToB = (await switchBackToBResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(Fixture.OtherOwnerId, switchedBackToB.Repeat!.PaidByUserId);
        Assert.Equal(UserBDisplayName, switchedBackToB.Repeat.PaidByName);

        // User C joins AFTER the series started.
        var (clientC, userC) = await RegisterFreshAsync("Charlie");
        await InviteAndJoinAsync(Client, shared.Id, clientC);

        // Advance clock to Dec 18 -> Nov 15 & Dec 15 auto-pay by User B; Jan 15 generated unpaid.
        Fixture.Clock.Set(D(2026, 12, 18));
        var page = await Fixture.GetPageAsync(client: spaceA);
        Assert.Equal(3, page.TotalCount);

        var nov = Assert.Single(page.Items, b => b.DueDate == D(2026, 11, 15));
        var dec = Assert.Single(page.Items, b => b.DueDate == D(2026, 12, 15));
        var jan = Assert.Single(page.Items, b => b.DueDate == D(2027, 1, 15));

        var expectedAb = Sorted(Fixture.OwnerId, Fixture.OtherOwnerId);

        Assert.True(nov.Paid);
        Assert.Equal(Fixture.OtherOwnerId, nov.PaidByUserId);
        Assert.Equal(expectedAb, nov.SplitUserIds);
        Assert.Equal(expectedAb, await ReadExpenseSplitsAsync((await Fixture.ReadExpenseForBillAsync(nov.Id))!.Id));

        Assert.True(dec.Paid);
        Assert.Equal(Fixture.OtherOwnerId, dec.PaidByUserId);
        Assert.Equal(expectedAb, dec.SplitUserIds);
        var decExp = (await Fixture.ReadExpenseForBillAsync(dec.Id))!;
        Assert.Equal(Fixture.OtherOwnerId, decExp.PaidByUserId);
        Assert.Equal(expectedAb, await ReadExpenseSplitsAsync(decExp.Id));

        // Later joiner C was NOT retroactively added.
        Assert.False(jan.Paid);
        Assert.Equal(expectedAb, jan.SplitUserIds);
        Assert.Equal(Fixture.OtherOwnerId, jan.Repeat!.PaidByUserId);
        Assert.Equal(UserBDisplayName, jan.Repeat.PaidByName);

        // Edit the latest bill (Jan 15) to split between B and C; next generated bill (Feb 15) inherits [B, C].
        jan.SplitUserIds = [Fixture.OtherOwnerId, userC.Id];
        var editJanResp = await spaceA.PutAsJsonAsync($"{Routes.Bills}/{jan.Id}", jan);
        Assert.Equal(HttpStatusCode.OK, editJanResp.StatusCode);

        Fixture.Clock.Set(D(2027, 1, 20));
        var page2 = await Fixture.GetPageAsync(client: spaceA);
        var feb = Assert.Single(page2.Items, b => b.DueDate == D(2027, 2, 15));
        Assert.Equal(Sorted(Fixture.OtherOwnerId, userC.Id), feb.SplitUserIds);
        Assert.Equal(Sorted(Fixture.OtherOwnerId, userC.Id), await ReadBillSplitsAsync(feb.Id));
    }

    [Fact]
    public async Task Moving_items_updates_splits_Personal_to_shared_shared_to_Personal_and_shared_to_shared()
    {
        var (clientC, userC) = await RegisterFreshAsync("Charlie");
        var home = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        var cottage = await CreateSharedSpaceAsync("Cottage", Client, clientC);
        using var homeA = Fixture.WithSpace(Client, home.Id);
        using var cottageA = Fixture.WithSpace(Client, cottage.Id);

        // 1. Personal -> Shared (default all target members).
        var exp = await Fixture.CreateExpenseAsync("Costco", 120m, D(2026, 12, 5), client: Client);
        var paidBill = await Fixture.CreateBillAsync("Hydro", 100m, paid: true, dueDate: D(2026, 12, 6), client: Client);
        var syncedExpId = (await Fixture.ReadExpenseForBillAsync(paidBill.Id))!.Id;

        exp.TargetSpaceId = home.Id;
        var expToHome = (await (await Client.PutAsJsonAsync($"{Routes.Expenses}/{exp.Id}", exp))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), expToHome.SplitUserIds);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), await ReadExpenseSplitsAsync(exp.Id));

        paidBill.TargetSpaceId = home.Id;
        var billToHome = (await (await Client.PutAsJsonAsync($"{Routes.Bills}/{paidBill.Id}", paidBill))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), billToHome.SplitUserIds);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), await ReadBillSplitsAsync(paidBill.Id));
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), await ReadExpenseSplitsAsync(syncedExpId));

        // Personal -> Shared with explicit custom split.
        var customPersonal = await Fixture.CreateExpenseAsync("Hardware", 40m, D(2026, 12, 7), client: Client);
        customPersonal.TargetSpaceId = home.Id;
        customPersonal.SplitUserIds = [Fixture.OwnerId];
        var customMoved = (await (await Client.PutAsJsonAsync($"{Routes.Expenses}/{customPersonal.Id}", customPersonal))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(new[] { Fixture.OwnerId }, customMoved.SplitUserIds);
        Assert.Equal(new[] { Fixture.OwnerId }, await ReadExpenseSplitsAsync(customPersonal.Id));

        // Personal -> Shared with empty SplitUserIds [] -> 400 EmptySplit.
        var emptyMovePersonal = await Fixture.CreateExpenseAsync("Coffee", 8m, D(2026, 12, 7), client: Client);
        emptyMovePersonal.TargetSpaceId = home.Id;
        emptyMovePersonal.SplitUserIds = [];
        var emptyMoveResp = await Client.PutAsJsonAsync($"{Routes.Expenses}/{emptyMovePersonal.Id}", emptyMovePersonal);
        Assert.Equal(HttpStatusCode.BadRequest, emptyMoveResp.StatusCode);
        Assert.Contains(SpaceMessages.EmptySplit, await emptyMoveResp.Content.ReadAsStringAsync());

        // 2. Shared (Home: A, B) -> Shared (Cottage: A, C) replaces splits with target members.
        expToHome.TargetSpaceId = cottage.Id;
        var expToCottage = (await (await homeA.PutAsJsonAsync($"{Routes.Expenses}/{exp.Id}", expToHome))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(Sorted(Fixture.OwnerId, userC.Id), expToCottage.SplitUserIds);
        Assert.Equal(Sorted(Fixture.OwnerId, userC.Id), await ReadExpenseSplitsAsync(exp.Id));

        billToHome.TargetSpaceId = cottage.Id;
        var billToCottage = (await (await homeA.PutAsJsonAsync($"{Routes.Bills}/{paidBill.Id}", billToHome))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(Sorted(Fixture.OwnerId, userC.Id), billToCottage.SplitUserIds);
        Assert.Equal(Sorted(Fixture.OwnerId, userC.Id), await ReadBillSplitsAsync(paidBill.Id));
        Assert.Equal(Sorted(Fixture.OwnerId, userC.Id), await ReadExpenseSplitsAsync(syncedExpId));

        // 3. Shared (Cottage) -> Personal rejects explicitly new non-empty splits, and clears all splits on normal move.
        var badPersonalMove = new ExpenseDto
        {
            Id = expToCottage.Id,
            Merchant = expToCottage.Merchant,
            Date = expToCottage.Date,
            Total = expToCottage.Total,
            Category = expToCottage.Category,
            Paid = expToCottage.Paid,
            PaidByUserId = expToCottage.PaidByUserId,
            SplitUserIds = [Fixture.OwnerId],
            TargetSpaceId = Fixture.PersonalSpaceId,
            Version = expToCottage.Version,
        };
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await cottageA.PutAsJsonAsync($"{Routes.Expenses}/{exp.Id}", badPersonalMove)).StatusCode);

        expToCottage.TargetSpaceId = Fixture.PersonalSpaceId;
        var expToPersonal = (await (await cottageA.PutAsJsonAsync($"{Routes.Expenses}/{exp.Id}", expToCottage))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Null(expToPersonal.SplitUserIds);
        Assert.Empty(await ReadExpenseSplitsAsync(exp.Id));

        billToCottage.TargetSpaceId = Fixture.PersonalSpaceId;
        var billToPersonal = (await (await cottageA.PutAsJsonAsync($"{Routes.Bills}/{paidBill.Id}", billToCottage))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Null(billToPersonal.SplitUserIds);
        Assert.Empty(await ReadBillSplitsAsync(paidBill.Id));
        Assert.Empty(await ReadExpenseSplitsAsync(syncedExpId));
    }

    [Fact]
    public async Task Bank_import_paying_shared_bill_copies_bill_splits_into_synced_expense()
    {
        Fixture.Clock.Set(D(2026, 12, 15));
        var (clientC, _) = await RegisterFreshAsync("Charlie");
        var home = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient, clientC);
        using var homeA = Fixture.WithSpace(Client, home.Id);

        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        // Unpaid shared bill split between A and B only (not C).
        var billResp = await homeA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Hydro",
            DueDate = D(2026, 12, 14),
            PaymentDue = 85.00m,
            Paid = false,
            SplitUserIds = [Fixture.OwnerId, Fixture.OtherOwnerId],
        });
        Assert.Equal(HttpStatusCode.Created, billResp.StatusCode);
        var sharedBill = (await billResp.Content.ReadFromJsonAsync<BillDto>())!;

        var outcome = await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/14/2026,BILL PAYMENT HYDRO,-85.00",
            "12/14/2026,LOBLAWS 1029 TORONTO ON,-40.00"));

        Assert.Equal(new ImportOutcome(Added: 1, Joined: 0, BillsPaid: 1, Skipped: 0, AlreadyImported: 0), outcome);

        var syncedExp = (await Fixture.ReadExpenseForBillAsync(sharedBill.Id))!;
        Assert.Equal(home.Id, syncedExp.SpaceId);
        Assert.Equal(Fixture.OwnerId, syncedExp.PaidByUserId);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), await ReadExpenseSplitsAsync(syncedExp.Id));

        // Added personal row has zero splits.
        var allExpenses = await Fixture.ReadExpensesAsync();
        var personalAdded = Assert.Single(allExpenses, e => e.BillId is null);
        Assert.Equal(Fixture.PersonalSpaceId, personalAdded.SpaceId);
        Assert.Empty(await ReadExpenseSplitsAsync(personalAdded.Id));
    }

    [Fact]
    public async Task Historical_paid_bill_and_expense_with_departed_member_lock_financial_edits_only()
    {
        var home = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var homeA = Fixture.WithSpace(Client, home.Id);

        // Pending expense paid by A, split [A, B].
        var lockedExpResp = await homeA.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Costco",
            Date = D(2026, 12, 3),
            Total = 60.00m,
            Category = SpendingCategory.Groceries,
            Paid = false,
            PaidByUserId = Fixture.OwnerId,
            SplitUserIds = [Fixture.OwnerId, Fixture.OtherOwnerId],
            Items = [new ExpenseItemDto { Name = "Milk", Amount = 6.00m }],
        });
        Assert.Equal(HttpStatusCode.Created, lockedExpResp.StatusCode);
        var lockedExp = (await lockedExpResp.Content.ReadFromJsonAsync<ExpenseDto>())!;

        // Paid bill paid by B, split [A, B].
        var lockedBillResp = await homeA.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Hydro",
            DueDate = D(2026, 12, 5),
            PaymentDue = 120.00m,
            Paid = true,
            Category = SpendingCategory.Utilities,
            ChargedToCard = false,
            PaidByUserId = Fixture.OtherOwnerId,
            SplitUserIds = [Fixture.OwnerId, Fixture.OtherOwnerId],
        });
        Assert.Equal(HttpStatusCode.Created, lockedBillResp.StatusCode);
        var lockedBill = (await lockedBillResp.Content.ReadFromJsonAsync<BillDto>())!;

        // Expense involving ONLY User A (not User B) -> should stay unlocked after B leaves.
        var soloExpResp = await homeA.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Bookshop",
            Date = D(2026, 12, 4),
            Total = 25.00m,
            Category = SpendingCategory.Other,
            Paid = true,
            PaidByUserId = Fixture.OwnerId,
            SplitUserIds = [Fixture.OwnerId],
        });
        Assert.Equal(HttpStatusCode.Created, soloExpResp.StatusCode);
        var soloExp = (await soloExpResp.Content.ReadFromJsonAsync<ExpenseDto>())!;

        // Settle A -> B $30.00 ($60/2 vs $120/2) so User B is at $0.00 before leaving.
        var settleResp = await homeA.PostAsJsonAsync(
            "/restapi/settlements",
            new CreateSettlementRequest(Fixture.OwnerId, Fixture.OtherOwnerId, 30.00m, D(2026, 12, 6), null));
        Assert.Equal(HttpStatusCode.Created, settleResp.StatusCode);

        // User B leaves the space.
        var leaveResp = await Fixture.OtherClient.PostAsync($"{SpacesRoute}/{home.Id}/leave", content: null);
        Assert.Equal(HttpStatusCode.NoContent, leaveResp.StatusCode);

        // Verify IsLockedByFormerMember on single GET and list GET.
        var fetchedExp = (await homeA.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{lockedExp.Id}"))!;
        Assert.True(fetchedExp.IsLockedByFormerMember);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), fetchedExp.SplitUserIds);

        var expList = await Fixture.GetExpensesAsync("month=2026-12", client: homeA);
        Assert.True(Assert.Single(expList.Items, e => e.Id == lockedExp.Id).IsLockedByFormerMember);
        Assert.False(Assert.Single(expList.Items, e => e.Id == soloExp.Id).IsLockedByFormerMember);

        var fetchedBill = (await homeA.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{lockedBill.Id}"))!;
        Assert.True(fetchedBill.IsLockedByFormerMember);
        Assert.Equal(Fixture.OtherOwnerId, fetchedBill.PaidByUserId);

        var billList = await Fixture.GetPageAsync(client: homeA);
        Assert.True(Assert.Single(billList.Items, b => b.Id == lockedBill.Id).IsLockedByFormerMember);

        // --- Financial edits on locked EXPENSE must return 409 LockedByFormerMember ---
        var badExpAmount = await homeA.PutAsJsonAsync($"{Routes.Expenses}/{fetchedExp.Id}", new ExpenseDto
        {
            Id = fetchedExp.Id,
            Merchant = fetchedExp.Merchant,
            Date = fetchedExp.Date,
            Total = 70.00m,
            Category = fetchedExp.Category,
            Paid = fetchedExp.Paid,
            PaidByUserId = fetchedExp.PaidByUserId,
            SplitUserIds = fetchedExp.SplitUserIds,
            Items = fetchedExp.Items,
            Version = fetchedExp.Version,
        });
        Assert.Equal(HttpStatusCode.Conflict, badExpAmount.StatusCode);
        Assert.Contains(SpaceMessages.LockedByFormerMember, await badExpAmount.Content.ReadAsStringAsync());

        var badExpPayer = await homeA.PutAsJsonAsync($"{Routes.Expenses}/{fetchedExp.Id}", new ExpenseDto
        {
            Id = fetchedExp.Id,
            Merchant = fetchedExp.Merchant,
            Date = fetchedExp.Date,
            Total = fetchedExp.Total,
            Category = fetchedExp.Category,
            Paid = fetchedExp.Paid,
            PaidByUserId = Fixture.OtherOwnerId,
            SplitUserIds = fetchedExp.SplitUserIds,
            Items = fetchedExp.Items,
            Version = fetchedExp.Version,
        });
        Assert.Equal(HttpStatusCode.Conflict, badExpPayer.StatusCode);
        Assert.Contains(SpaceMessages.LockedByFormerMember, await badExpPayer.Content.ReadAsStringAsync());

        var badExpSplit = await homeA.PutAsJsonAsync($"{Routes.Expenses}/{fetchedExp.Id}", new ExpenseDto
        {
            Id = fetchedExp.Id,
            Merchant = fetchedExp.Merchant,
            Date = fetchedExp.Date,
            Total = fetchedExp.Total,
            Category = fetchedExp.Category,
            Paid = fetchedExp.Paid,
            PaidByUserId = fetchedExp.PaidByUserId,
            SplitUserIds = [Fixture.OwnerId],
            Items = fetchedExp.Items,
            Version = fetchedExp.Version,
        });
        Assert.Equal(HttpStatusCode.Conflict, badExpSplit.StatusCode);
        Assert.Contains(SpaceMessages.LockedByFormerMember, await badExpSplit.Content.ReadAsStringAsync());

        var badExpMove = await homeA.PutAsJsonAsync($"{Routes.Expenses}/{fetchedExp.Id}", new ExpenseDto
        {
            Id = fetchedExp.Id,
            Merchant = fetchedExp.Merchant,
            Date = fetchedExp.Date,
            Total = fetchedExp.Total,
            Category = fetchedExp.Category,
            Paid = fetchedExp.Paid,
            PaidByUserId = fetchedExp.PaidByUserId,
            SplitUserIds = fetchedExp.SplitUserIds,
            TargetSpaceId = Fixture.PersonalSpaceId,
            Items = fetchedExp.Items,
            Version = fetchedExp.Version,
        });
        Assert.Equal(HttpStatusCode.Conflict, badExpMove.StatusCode);
        Assert.Contains(SpaceMessages.LockedByFormerMember, await badExpMove.Content.ReadAsStringAsync());

        var badExpDelete = await homeA.DeleteAsync($"{Routes.Expenses}/{fetchedExp.Id}");
        Assert.Equal(HttpStatusCode.Conflict, badExpDelete.StatusCode);
        Assert.Contains(SpaceMessages.LockedByFormerMember, await badExpDelete.Content.ReadAsStringAsync());

        // --- Non-financial edits on locked EXPENSE must succeed (200) ---
        // Echoing back SplitUserIds (including departed User B) works without tripping current-member check.
        fetchedExp.Merchant = "Costco Wholesale";
        fetchedExp.Category = SpendingCategory.Housing;
        fetchedExp.Date = D(2026, 12, 6);
        fetchedExp.Paid = true; // pending -> cleared is non-financial
        fetchedExp.Items = [new ExpenseItemDto { Name = "Paper Towels", Amount = 20.00m }];
        var okExpEcho = await homeA.PutAsJsonAsync($"{Routes.Expenses}/{fetchedExp.Id}", fetchedExp);
        Assert.Equal(HttpStatusCode.OK, okExpEcho.StatusCode);
        var afterExpEcho = (await okExpEcho.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal("Costco Wholesale", afterExpEcho.Merchant);
        Assert.Equal(SpendingCategory.Housing, afterExpEcho.Category);
        Assert.True(afterExpEcho.Paid);
        Assert.True(afterExpEcho.IsLockedByFormerMember);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), afterExpEcho.SplitUserIds);

        // Omitting SplitUserIds & PaidByUserId (null) also works on locked expense.
        afterExpEcho.Merchant = "Costco Canada";
        afterExpEcho.SplitUserIds = null;
        afterExpEcho.PaidByUserId = null;
        var okExpNull = await homeA.PutAsJsonAsync($"{Routes.Expenses}/{afterExpEcho.Id}", afterExpEcho);
        Assert.Equal(HttpStatusCode.OK, okExpNull.StatusCode);
        var afterExpNull = (await okExpNull.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal("Costco Canada", afterExpNull.Merchant);
        Assert.Equal(Fixture.OwnerId, afterExpNull.PaidByUserId);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), afterExpNull.SplitUserIds);

        // PUT /date is also non-financial and succeeds on locked expense.
        var okDateResp = await homeA.PutAsJsonAsync($"{Routes.Expenses}/{afterExpNull.Id}/date", new ExpenseDateDto
        {
            Date = D(2026, 12, 7),
            Version = afterExpNull.Version,
        });
        Assert.Equal(HttpStatusCode.OK, okDateResp.StatusCode);
        var afterDate = (await okDateResp.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(D(2026, 12, 7), afterDate.Date);
        Assert.True(afterDate.IsLockedByFormerMember);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), afterDate.SplitUserIds);

        // --- Financial edits on locked PAID BILL must return 409 LockedByFormerMember ---
        var badBillAmount = await homeA.PutAsJsonAsync($"{Routes.Bills}/{fetchedBill.Id}", new BillDto
        {
            Id = fetchedBill.Id,
            PayeeName = fetchedBill.PayeeName,
            DueDate = fetchedBill.DueDate,
            PaymentDue = 130.00m,
            Paid = true,
            Category = fetchedBill.Category,
            PaidByUserId = fetchedBill.PaidByUserId,
            SplitUserIds = fetchedBill.SplitUserIds,
            Version = fetchedBill.Version,
        });
        Assert.Equal(HttpStatusCode.Conflict, badBillAmount.StatusCode);
        Assert.Contains(SpaceMessages.LockedByFormerMember, await badBillAmount.Content.ReadAsStringAsync());

        var badBillUnpay = await homeA.PutAsJsonAsync($"{Routes.Bills}/{fetchedBill.Id}", new BillDto
        {
            Id = fetchedBill.Id,
            PayeeName = fetchedBill.PayeeName,
            DueDate = fetchedBill.DueDate,
            PaymentDue = fetchedBill.PaymentDue,
            Paid = false,
            Category = fetchedBill.Category,
            PaidByUserId = fetchedBill.PaidByUserId,
            SplitUserIds = fetchedBill.SplitUserIds,
            Version = fetchedBill.Version,
        });
        Assert.Equal(HttpStatusCode.Conflict, badBillUnpay.StatusCode);
        Assert.Contains(SpaceMessages.LockedByFormerMember, await badBillUnpay.Content.ReadAsStringAsync());

        var badBillPayer = await homeA.PutAsJsonAsync($"{Routes.Bills}/{fetchedBill.Id}", new BillDto
        {
            Id = fetchedBill.Id,
            PayeeName = fetchedBill.PayeeName,
            DueDate = fetchedBill.DueDate,
            PaymentDue = fetchedBill.PaymentDue,
            Paid = true,
            Category = fetchedBill.Category,
            PaidByUserId = Fixture.OwnerId,
            SplitUserIds = fetchedBill.SplitUserIds,
            Version = fetchedBill.Version,
        });
        Assert.Equal(HttpStatusCode.Conflict, badBillPayer.StatusCode);
        Assert.Contains(SpaceMessages.LockedByFormerMember, await badBillPayer.Content.ReadAsStringAsync());

        var badBillSplit = await homeA.PutAsJsonAsync($"{Routes.Bills}/{fetchedBill.Id}", new BillDto
        {
            Id = fetchedBill.Id,
            PayeeName = fetchedBill.PayeeName,
            DueDate = fetchedBill.DueDate,
            PaymentDue = fetchedBill.PaymentDue,
            Paid = true,
            Category = fetchedBill.Category,
            PaidByUserId = fetchedBill.PaidByUserId,
            SplitUserIds = [Fixture.OwnerId],
            Version = fetchedBill.Version,
        });
        Assert.Equal(HttpStatusCode.Conflict, badBillSplit.StatusCode);
        Assert.Contains(SpaceMessages.LockedByFormerMember, await badBillSplit.Content.ReadAsStringAsync());

        var badBillMove = await homeA.PutAsJsonAsync($"{Routes.Bills}/{fetchedBill.Id}", new BillDto
        {
            Id = fetchedBill.Id,
            PayeeName = fetchedBill.PayeeName,
            DueDate = fetchedBill.DueDate,
            PaymentDue = fetchedBill.PaymentDue,
            Paid = true,
            Category = fetchedBill.Category,
            PaidByUserId = fetchedBill.PaidByUserId,
            SplitUserIds = fetchedBill.SplitUserIds,
            TargetSpaceId = Fixture.PersonalSpaceId,
            Version = fetchedBill.Version,
        });
        Assert.Equal(HttpStatusCode.Conflict, badBillMove.StatusCode);
        Assert.Contains(SpaceMessages.LockedByFormerMember, await badBillMove.Content.ReadAsStringAsync());

        var badBillDelete = await homeA.DeleteAsync($"{Routes.Bills}/{fetchedBill.Id}");
        Assert.Equal(HttpStatusCode.Conflict, badBillDelete.StatusCode);
        Assert.Contains(SpaceMessages.LockedByFormerMember, await badBillDelete.Content.ReadAsStringAsync());

        // --- Non-financial edits on locked PAID BILL must succeed (200) ---
        fetchedBill.PayeeName = "Toronto Hydro";
        fetchedBill.Category = SpendingCategory.Housing;
        fetchedBill.DueDate = D(2026, 12, 8);
        fetchedBill.ChargedToCard = true;
        var okBillResp = await homeA.PutAsJsonAsync($"{Routes.Bills}/{fetchedBill.Id}", fetchedBill);
        Assert.Equal(HttpStatusCode.OK, okBillResp.StatusCode);
        var afterBill = (await okBillResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal("Toronto Hydro", afterBill.PayeeName);
        Assert.Equal(SpendingCategory.Housing, afterBill.Category);
        Assert.True(afterBill.ChargedToCard);
        Assert.Equal(Fixture.OtherOwnerId, afterBill.PaidByUserId);
        Assert.True(afterBill.IsLockedByFormerMember);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), afterBill.SplitUserIds);

        var syncedBillExp = (await Fixture.ReadExpenseForBillAsync(fetchedBill.Id))!;
        Assert.Equal("Toronto Hydro", syncedBillExp.Merchant);
        Assert.False(syncedBillExp.Paid); // ChargedToCard flipped true -> pending
        Assert.Equal(Fixture.OtherOwnerId, syncedBillExp.PaidByUserId);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), await ReadExpenseSplitsAsync(syncedBillExp.Id));

        // Omitting SplitUserIds & PaidByUserId (null) also works on locked paid bill.
        afterBill.PayeeName = "Toronto Hydro Electric";
        afterBill.SplitUserIds = null;
        afterBill.PaidByUserId = null;
        var okBillNull = await homeA.PutAsJsonAsync($"{Routes.Bills}/{afterBill.Id}", afterBill);
        Assert.Equal(HttpStatusCode.OK, okBillNull.StatusCode);
        var afterBillNull = (await okBillNull.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal("Toronto Hydro Electric", afterBillNull.PayeeName);
        Assert.Equal(Fixture.OtherOwnerId, afterBillNull.PaidByUserId);
        Assert.True(afterBillNull.IsLockedByFormerMember);
        Assert.Equal(Sorted(Fixture.OwnerId, Fixture.OtherOwnerId), afterBillNull.SplitUserIds);

        // Unlocked expense (User A only) still permits financial edits and delete.
        soloExp.Total = 30.00m;
        Assert.Equal(HttpStatusCode.OK, (await homeA.PutAsJsonAsync($"{Routes.Expenses}/{soloExp.Id}", soloExp)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await homeA.DeleteAsync($"{Routes.Expenses}/{soloExp.Id}")).StatusCode);
    }
}
