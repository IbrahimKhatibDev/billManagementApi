using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Cross-space bank CSV import recognition: reading and importing recognise
/// unpaid bills and caller-paid expenses across all spaces the caller belongs
/// to, ignore <c>X-Space-Id</c>, always add new rows to Personal, and refuse
/// stale matches after leaving a space.
/// </summary>
public sealed class ImportSpacesTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private const string SpacesRoute = "/restapi/spaces";
    private const string InvitesRoute = "/restapi/invites";

    private static DateTime D(int year, int month, int day) =>
        new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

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

    [Fact]
    public async Task Import_read_recognises_expense_paid_by_caller_in_shared_space_and_ignores_expense_paid_by_other_member()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var homeA = Fixture.WithSpace(Client, shared.Id);
        using var homeB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        // User A paid for Tim Hortons in Home; User B paid for Metro in Home; User A paid for Coffee in Personal.
        var myShared = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining, client: homeA);
        await Fixture.CreateExpenseAsync("Metro", 45.00m, D(2026, 12, 4), SpendingCategory.Groceries, client: homeB);
        var myPersonal = await Fixture.CreateExpenseAsync("Cafe", 6.25m, D(2026, 12, 5), SpendingCategory.Dining, client: Client);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/03/2026,TIM HORTONS #1234 TORONTO ON,-4.35",
            "12/04/2026,METRO #42 TORONTO ON,-45.00",
            "12/05/2026,CAFE TORONTO ON,-6.25"));

        Assert.Equal(3, reading.Rows.Count);

        var sharedRow = reading.Rows[0];
        Assert.Equal(ImportGroup.Recorded, sharedRow.Group);
        Assert.Equal(ImportDecision.Join, sharedRow.Decision);
        Assert.Equal(myShared.Id, sharedRow.ExpenseId);
        Assert.Equal(myShared.Version, sharedRow.MatchVersion);
        Assert.Equal("Home", sharedRow.SpaceName);
        Assert.Equal("joined to Tim Hortons · Home", sharedRow.Reason);

        var otherMembersRow = reading.Rows[1];
        Assert.Equal(ImportGroup.New, otherMembersRow.Group);
        Assert.Equal(ImportDecision.Add, otherMembersRow.Decision);
        Assert.Null(otherMembersRow.ExpenseId);
        Assert.Null(otherMembersRow.SpaceName);

        var personalRow = reading.Rows[2];
        Assert.Equal(ImportGroup.Recorded, personalRow.Group);
        Assert.Equal(ImportDecision.Join, personalRow.Decision);
        Assert.Equal(myPersonal.Id, personalRow.ExpenseId);
        Assert.Null(personalRow.SpaceName);
        Assert.Equal("joined to Cafe", personalRow.Reason);
    }

    [Fact]
    public async Task Import_read_recognises_unpaid_bill_in_shared_space_after_catching_up_shared_repeating_series()
    {
        Fixture.Clock.Set(D(2026, 11, 10));
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var homeB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        // User B starts a monthly repeating bill in Home anchored on the 14th.
        var november = await Fixture.CreateRepeatingBillAsync(
            "Hydro", D(2026, 11, 14), paymentDue: 120m, paid: true, client: homeB);
        var series = await Fixture.ReadSeriesOfAsync(november.Id);

        // Move the clock forward to Dec 10 without anyone visiting Home yet.
        Fixture.Clock.Set(D(2026, 12, 10));

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/14/2026,BILL PAYMENT HYDRO,-120.00",
            "12/15/2026,LOBLAWS 1029 TORONTO ON,-54.20"));

        var generatedBills = await Fixture.ReadSeriesBillsAsync(series.Id);
        var decemberBill = Assert.Single(generatedBills, b => b.DueDate == D(2026, 12, 14));
        Assert.Equal(shared.Id, decemberBill.SpaceId);
        Assert.False(decemberBill.Paid);

        var payRow = reading.Rows[0];
        Assert.Equal(ImportGroup.Recorded, payRow.Group);
        Assert.Equal(ImportDecision.PayBill, payRow.Decision);
        Assert.Equal(decemberBill.Id, payRow.BillId);
        Assert.Equal(decemberBill.Version, payRow.MatchVersion);
        Assert.Equal("Home", payRow.SpaceName);
        Assert.Equal("pays Hydro · Home (due Dec 14)", payRow.Reason);
    }

    [Fact]
    public async Task Import_apply_adds_new_rows_to_Personal_joins_shared_expense_and_pays_shared_bill_with_caller_as_payer()
    {
        Fixture.Clock.Set(D(2026, 12, 15));
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var homeA = Fixture.WithSpace(Client, shared.Id);
        using var homeB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        var sharedExpense = await Fixture.CreateExpenseAsync(
            "Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining, client: homeA);
        var sharedBill = await Fixture.CreateBillAsync(
            "Hydro", 85m, paid: false, dueDate: D(2026, 12, 14), client: homeB);

        var outcome = await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/03/2026,TIM HORTONS #1234 TORONTO ON,-4.35",
            "12/04/2026,LOBLAWS 1029 TORONTO ON,-84.12",
            "12/14/2026,BILL PAYMENT HYDRO,-85.00"));

        Assert.Equal(new ImportOutcome(Added: 1, Joined: 1, BillsPaid: 1, Skipped: 0, AlreadyImported: 0), outcome);

        var allExpenses = await Fixture.ReadExpensesAsync();

        // New row always lands in caller's Personal space.
        var added = Assert.Single(allExpenses, e => e.Merchant == "Loblaws Toronto");
        Assert.Equal(Fixture.PersonalSpaceId, added.SpaceId);
        Assert.Equal(Fixture.OwnerId, added.PaidByUserId);

        // Joined expense stays in the shared space untouched.
        var joined = Assert.Single(allExpenses, e => e.Id == sharedExpense.Id);
        Assert.Equal(shared.Id, joined.SpaceId);
        Assert.Equal(Fixture.OwnerId, joined.PaidByUserId);

        // Shared bill is marked paid by caller, and its reconciled expense lives in Home paid by caller.
        var paidBill = (await Fixture.ReadEntityAsync(sharedBill.Id))!;
        Assert.True(paidBill.Paid);
        Assert.Equal(shared.Id, paidBill.SpaceId);
        Assert.Equal(Fixture.OwnerId, paidBill.PaidByUserId);

        var billExpense = (await Fixture.ReadExpenseForBillAsync(sharedBill.Id))!;
        Assert.Equal(shared.Id, billExpense.SpaceId);
        Assert.Equal(Fixture.OwnerId, billExpense.PaidByUserId);
        Assert.Equal(D(2026, 12, 14), billExpense.Date);
        Assert.True(billExpense.Paid);

        // User B sees the paid bill and its expense in Home, and never sees User A's Personal Loblaws row.
        var homeExpensesForB = await Fixture.GetExpensesAsync("month=2026-12", client: homeB);
        Assert.Equal(2, homeExpensesForB.Items.Count);
        Assert.DoesNotContain(homeExpensesForB.Items, e => e.Merchant == "Loblaws Toronto");
    }

    [Fact]
    public async Task Import_ignores_X_Space_Id_header_and_still_adds_new_rows_to_Personal()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var homeHeaderClient = Fixture.WithSpace(Client, shared.Id);
        using var foreignHeaderClient = Fixture.WithSpace(Client, Fixture.OtherPersonalSpaceId);

        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        var outcome = await BankFiles.ReadAndImportAsync(homeHeaderClient, account.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/04/2026,LOBLAWS 1029 TORONTO ON,-84.12",
            "12/05/2026,SHOPPERS DRUG MART,-23.40"));

        Assert.Equal(new ImportOutcome(Added: 2, Joined: 0, BillsPaid: 0, Skipped: 0, AlreadyImported: 0), outcome);

        var allExpenses = await Fixture.ReadExpensesAsync();
        Assert.Equal(2, allExpenses.Count);
        Assert.All(allExpenses, e =>
        {
            Assert.Equal(Fixture.PersonalSpaceId, e.SpaceId);
            Assert.Equal(Fixture.OwnerId, e.PaidByUserId);
        });

        // Even an X-Space-Id pointing to a space the caller does not belong to is ignored on import routes.
        var foreignRead = await BankFiles.PostReadAsync(foreignHeaderClient, account.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/06/2026,COFFEE SHOP,-5.00",
            "12/07/2026,BAKERY,-8.50"));
        Assert.Equal(HttpStatusCode.OK, foreignRead.StatusCode);
    }

    [Fact]
    public async Task Import_refuses_join_or_pay_bill_after_user_leaves_shared_space()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var homeA = Fixture.WithSpace(Client, shared.Id);
        using var homeB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        var sharedExpense = await Fixture.CreateExpenseAsync(
            "Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining, client: homeA);
        var sharedBill = await Fixture.CreateBillAsync(
            "Hydro", 85m, paid: false, dueDate: D(2026, 12, 14), client: homeB);

        // Read both files while User A is still in Home.
        var joinReading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/03/2026,TIM HORTONS #1234 TORONTO ON,-4.35",
            "12/04/2026,LOBLAWS 1029 TORONTO ON,-84.12"));
        Assert.Equal(ImportDecision.Join, joinReading.Rows[0].Decision);
        Assert.Equal(sharedExpense.Id, joinReading.Rows[0].ExpenseId);
        Assert.Equal("Home", joinReading.Rows[0].SpaceName);

        var payBillReading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/14/2026,BILL PAYMENT HYDRO,-85.00",
            "12/15/2026,SHOPPERS DRUG MART,-23.40"));
        Assert.Equal(ImportDecision.PayBill, payBillReading.Rows[0].Decision);
        Assert.Equal(sharedBill.Id, payBillReading.Rows[0].BillId);
        Assert.Equal("Home", payBillReading.Rows[0].SpaceName);

        // Settle User A's share of the shared expense to $0.00 before leaving Home.
        var balances = (await homeA.GetFromJsonAsync<BalancesResponse>("/restapi/balances"))!;
        var transfer = Assert.Single(balances.Suggestions);
        var settleResponse = await homeA.PostAsJsonAsync(
            "/restapi/settlements",
            new CreateSettlementRequest(transfer.FromUserId, transfer.ToUserId, transfer.Amount, null, null));
        Assert.Equal(HttpStatusCode.Created, settleResponse.StatusCode);

        // User A leaves Home (User B remains, so Home and its bills/expenses stay in the DB).
        var leaveResponse = await Client.PostAsJsonAsync($"{SpacesRoute}/{shared.Id}/leave", new LeaveSpaceRequest(false));
        Assert.Equal(HttpStatusCode.NoContent, leaveResponse.StatusCode);

        // Submitting the Join request fails with 409 and saves zero rows.
        var joinResponse = await BankFiles.PostImportAsync(Client, BankFiles.Request(account.Id, joinReading));
        Assert.Equal(HttpStatusCode.Conflict, joinResponse.StatusCode);
        Assert.Equal(ImportMessages.Changed, await joinResponse.Content.ReadFromJsonAsync<string>());
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.DoesNotContain(await Fixture.ReadExpensesAsync(), e => e.Merchant == "Loblaws Toronto");

        // Submitting the PayBill request fails with 409 and saves zero rows.
        var payBillResponse = await BankFiles.PostImportAsync(Client, BankFiles.Request(account.Id, payBillReading));
        Assert.Equal(HttpStatusCode.Conflict, payBillResponse.StatusCode);
        Assert.Equal(ImportMessages.Changed, await payBillResponse.Content.ReadFromJsonAsync<string>());
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.False((await Fixture.ReadEntityAsync(sharedBill.Id))!.Paid);
        Assert.DoesNotContain(await Fixture.ReadExpensesAsync(), e => e.Merchant == "Shoppers Drug Mart");
    }

    [Fact]
    public async Task Import_learns_from_own_shared_expenses_not_other_members_and_joins_card_charge_to_shared_bill()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var homeA = Fixture.WithSpace(Client, shared.Id);
        using var homeB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        var card = await Fixture.CreateAccountAsync("TD Visa", AccountKind.CreditCard);

        // User A recorded a Dining expense in Home; User B recorded a Groceries expense in Home.
        await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 11, 10), SpendingCategory.Dining, client: homeA);
        await Fixture.CreateExpenseAsync("Costco", 150.00m, D(2026, 11, 11), SpendingCategory.Groceries, client: homeB);

        // User A also marked a Home bill paid (not charged to a card yet); card import should join and charge it to card.
        var paidBill = await Fixture.CreateBillAsync(
            "Netflix", 16.99m, paid: true, dueDate: D(2026, 12, 10), client: homeA);
        await Fixture.ExecuteSqlAsync(
            $"UPDATE \"Expenses\" SET \"Date\" = '2026-12-10T00:00:00Z' WHERE \"BillId\" = {paidBill.Id}");
        var paidBillExpense = (await Fixture.ReadExpenseForBillAsync(paidBill.Id))!;

        var reading = await BankFiles.ReadAsync(Client, card.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/10/2026,TIM HORTONS #999,5.50",
            "12/10/2026,COSTCO WHOLESALE,120.00",
            "12/10/2026,NETFLIX.COM,16.99"));

        // Learned Dining from User A's own Home expense; did NOT learn Groceries from User B's Home expense.
        Assert.Equal(SpendingCategory.Dining, reading.Rows[0].Category);
        Assert.Equal(SpendingCategory.Other, reading.Rows[1].Category);

        // Card row joins User A's paid Home bill expense and marks it as charging the bill to a card.
        var billJoin = reading.Rows[2];
        Assert.Equal(ImportDecision.Join, billJoin.Decision);
        Assert.Equal(paidBillExpense.Id, billJoin.ExpenseId);
        Assert.Equal("Home", billJoin.SpaceName);
        Assert.Equal("joined to Netflix · Home · bill becomes charged to a card", billJoin.Reason);

        var outcome = await BankFiles.ImportAsync(Client, BankFiles.Request(card.Id, reading));
        Assert.Equal(new ImportOutcome(Added: 2, Joined: 1, BillsPaid: 0, Skipped: 0, AlreadyImported: 0), outcome);

        var updatedBill = (await Fixture.ReadEntityAsync(paidBill.Id))!;
        Assert.True(updatedBill.ChargedToCard);
        var updatedExpense = (await Fixture.ReadExpenseForBillAsync(paidBill.Id))!;
        Assert.False(updatedExpense.Paid);
        Assert.Equal(shared.Id, updatedExpense.SpaceId);
    }
}
