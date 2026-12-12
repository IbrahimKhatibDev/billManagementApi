using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Endpoints;
using BillsMinimalApi.Repeating;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Shared-space bill and expense visibility, card-payment refusal, payer
/// stamping, transactional space moves, and concurrent repeating-bill catch-up.
/// </summary>
public sealed class SharedSpaceBillsAndMoveTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private const string SpacesRoute = "/restapi/spaces";
    private const string InvitesRoute = "/restapi/invites";

    private static DateTime D(int year, int month, int day) =>
        new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static string UserADisplayName => DisplayNames.FromEmail(PostgresApiFixture.UserEmail);

    private static string UserBDisplayName => DisplayNames.FromEmail(PostgresApiFixture.OtherUserEmail);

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

    private async Task<long[]> UploadPhotosAsync(HttpClient client, long expenseId, int count = 1)
    {
        using var form = TestPhotos.Jpegs(count);
        var response = await client.PostAsync(Routes.ExpensePhotos(expenseId), form);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<long[]>())!;
    }

    [Fact]
    public async Task Two_members_of_shared_space_see_and_edit_same_bills_expenses_summary_and_photos_while_Personal_stays_isolated()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, shared.Id);
        using var spaceB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        // Personal items stay private to each member.
        var personalBillA = await Fixture.CreateBillAsync("A Private Bill", 40m, paid: false, dueDate: D(2026, 11, 10), client: Client);
        var personalExpA = await Fixture.CreateExpenseAsync("A Private Coffee", 6.50m, date: D(2026, 11, 5), client: Client);
        var personalBillB = await Fixture.CreateBillAsync("B Private Bill", 55m, paid: false, dueDate: D(2026, 11, 12), client: Fixture.OtherClient);
        var personalExpB = await Fixture.CreateExpenseAsync("B Private Lunch", 14.00m, date: D(2026, 11, 6), client: Fixture.OtherClient);

        // Shared items created by User A.
        var sharedUnpaid = await Fixture.CreateBillAsync("Shared Hydro", 120m, paid: false, dueDate: D(2026, 11, 15), client: spaceA);
        var sharedPaid = await Fixture.CreateBillAsync("Shared Internet", 80m, paid: true, dueDate: D(2026, 11, 8), client: spaceA);
        var sharedExp = await Fixture.CreateExpenseAsync("Shared Groceries", 95m, date: D(2026, 11, 7), client: spaceA);
        var photoIds = await UploadPhotosAsync(spaceA, sharedExp.Id, count: 1);
        var photoId = Assert.Single(photoIds);

        // User B sees the exact same shared bills, expenses, summaries, and photos.
        var billsForB = await Fixture.GetPageAsync(client: spaceB);
        Assert.Equal(2, billsForB.TotalCount);
        var bUnpaid = Assert.Single(billsForB.Items, b => b.Id == sharedUnpaid.Id);
        var bPaid = Assert.Single(billsForB.Items, b => b.Id == sharedPaid.Id);
        Assert.Null(bUnpaid.PaidByUserId);
        Assert.Null(bUnpaid.PaidByName);
        Assert.Equal(Fixture.OwnerId, bPaid.PaidByUserId);
        Assert.Equal(UserADisplayName, bPaid.PaidByName);

        var expensesForB = await Fixture.GetExpensesAsync("month=2026-11", client: spaceB);
        var bGrocery = Assert.Single(expensesForB.Items, e => e.Id == sharedExp.Id);
        Assert.Equal(Fixture.OwnerId, bGrocery.PaidByUserId);
        Assert.Equal(UserADisplayName, bGrocery.PaidByName);
        Assert.Equal(new[] { photoId }, bGrocery.PhotoIds);

        var billSummaryA = await Fixture.GetSummaryAsync(client: spaceA);
        var billSummaryB = await Fixture.GetSummaryAsync(client: spaceB);
        Assert.Equal(billSummaryA.TotalBilled, billSummaryB.TotalBilled);
        Assert.Equal(200m, billSummaryB.TotalBilled);
        Assert.Equal(80m, billSummaryB.PaidAmount);
        Assert.Equal(120m, billSummaryB.OutstandingAmount);

        var expSummaryA = await Fixture.GetExpenseSummaryAsync("month=2026-11", client: spaceA);
        var expSummaryB = await Fixture.GetExpenseSummaryAsync("month=2026-11", client: spaceB);
        Assert.Equal(expSummaryA.Spent, expSummaryB.Spent);
        Assert.Equal(95m, expSummaryB.Spent);

        var photoFromShared = await spaceB.GetAsync($"{Routes.ReceiptPhotos}/{photoId}");
        Assert.Equal(HttpStatusCode.OK, photoFromShared.StatusCode);
        Assert.Equal(TestPhotos.Bytes(1), await photoFromShared.Content.ReadAsByteArrayAsync());

        // Photo is not accessible from User B's Personal space.
        var photoFromPersonalB = await Fixture.OtherClient.GetAsync($"{Routes.ReceiptPhotos}/{photoId}");
        Assert.Equal(HttpStatusCode.NotFound, photoFromPersonalB.StatusCode);

        // User B edits the shared unpaid bill and shared expense; User A sees the edits
        // and the expense preserves User A as payer.
        bUnpaid.PaymentDue = 135m;
        var editBillResp = await spaceB.PutAsJsonAsync($"{Routes.Bills}/{bUnpaid.Id}", bUnpaid);
        Assert.Equal(HttpStatusCode.OK, editBillResp.StatusCode);

        bGrocery.Merchant = "Shared Market";
        var editExpResp = await spaceB.PutAsJsonAsync($"{Routes.Expenses}/{bGrocery.Id}", bGrocery);
        Assert.Equal(HttpStatusCode.OK, editExpResp.StatusCode);
        var editedExp = (await editExpResp.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(Fixture.OwnerId, editedExp.PaidByUserId);
        Assert.Equal(UserADisplayName, editedExp.PaidByName);
        Assert.Equal(new[] { photoId }, editedExp.PhotoIds);

        var refetchedBillA = (await spaceA.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{bUnpaid.Id}"))!;
        Assert.Equal(135m, refetchedBillA.PaymentDue);

        var refetchedExpA = (await spaceA.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{bGrocery.Id}"))!;
        Assert.Equal("Shared Market", refetchedExpA.Merchant);
        Assert.Equal(Fixture.OwnerId, refetchedExpA.PaidByUserId);

        // Personal spaces remain strictly isolated.
        var personalBillsA = await Fixture.GetPageAsync(client: Client);
        Assert.Equal(personalBillA.Id, Assert.Single(personalBillsA.Items).Id);
        var personalExpsA = await Fixture.GetExpensesAsync("month=2026-11", client: Client);
        Assert.Equal(personalExpA.Id, Assert.Single(personalExpsA.Items).Id);

        var personalBillsB = await Fixture.GetPageAsync(client: Fixture.OtherClient);
        Assert.Equal(personalBillB.Id, Assert.Single(personalBillsB.Items).Id);
        var personalExpsB = await Fixture.GetExpensesAsync("month=2026-11", client: Fixture.OtherClient);
        Assert.Equal(personalExpB.Id, Assert.Single(personalExpsB.Items).Id);
    }

    [Fact]
    public async Task Shared_space_refuses_IsCardPayment_on_create_edit_and_move_with_400()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client);
        using var spaceClient = Fixture.WithSpace(Client, shared.Id);

        // Create card payment bill in shared space -> 400.
        var createResp = await spaceClient.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Visa Payment",
            DueDate = D(2026, 11, 20),
            PaymentDue = 400m,
            IsCardPayment = true,
        });
        Assert.Equal(HttpStatusCode.BadRequest, createResp.StatusCode);
        Assert.Contains(SpaceMessages.NoCardPaymentInShared, await createResp.Content.ReadAsStringAsync());

        // Create repeating card payment bill in shared space -> 400.
        var createRepeatResp = await spaceClient.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Monthly Visa",
            DueDate = D(2026, 11, 20),
            PaymentDue = 400m,
            IsCardPayment = true,
            Repeat = new BillRepeat { Unit = RepeatUnit.Month, Every = 1 },
        });
        Assert.Equal(HttpStatusCode.BadRequest, createRepeatResp.StatusCode);
        Assert.Contains(SpaceMessages.NoCardPaymentInShared, await createRepeatResp.Content.ReadAsStringAsync());

        // Edit normal shared bill to IsCardPayment = true -> 400.
        var sharedBill = await Fixture.CreateBillAsync("Hydro", 90m, client: spaceClient);
        sharedBill.IsCardPayment = true;
        var editResp = await spaceClient.PutAsJsonAsync($"{Routes.Bills}/{sharedBill.Id}", sharedBill);
        Assert.Equal(HttpStatusCode.BadRequest, editResp.StatusCode);
        Assert.Contains(SpaceMessages.NoCardPaymentInShared, await editResp.Content.ReadAsStringAsync());
        Assert.False((await Fixture.ReadEntityAsync(sharedBill.Id))!.IsCardPayment);

        // Move a Personal card-payment bill into shared space -> 400.
        var personalCardResp = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "TD Visa",
            DueDate = D(2026, 11, 25),
            PaymentDue = 550m,
            IsCardPayment = true,
        });
        Assert.Equal(HttpStatusCode.Created, personalCardResp.StatusCode);
        var personalCard = (await personalCardResp.Content.ReadFromJsonAsync<BillDto>())!;
        personalCard.TargetSpaceId = shared.Id;

        var moveCardResp = await Client.PutAsJsonAsync($"{Routes.Bills}/{personalCard.Id}", personalCard);
        Assert.Equal(HttpStatusCode.BadRequest, moveCardResp.StatusCode);
        Assert.Contains(SpaceMessages.NoCardPaymentInShared, await moveCardResp.Content.ReadAsStringAsync());
        Assert.Equal(Fixture.PersonalSpaceId, (await Fixture.ReadEntityAsync(personalCard.Id))!.SpaceId);

        // Move a normal Personal bill into shared space while simultaneously setting IsCardPayment = true -> 400.
        var personalNormal = await Fixture.CreateBillAsync("Phone", 60m, client: Client);
        personalNormal.IsCardPayment = true;
        personalNormal.TargetSpaceId = shared.Id;
        var moveAndFlagResp = await Client.PutAsJsonAsync($"{Routes.Bills}/{personalNormal.Id}", personalNormal);
        Assert.Equal(HttpStatusCode.BadRequest, moveAndFlagResp.StatusCode);
        Assert.Contains(SpaceMessages.NoCardPaymentInShared, await moveAndFlagResp.Content.ReadAsStringAsync());
        Assert.Equal(Fixture.PersonalSpaceId, (await Fixture.ReadEntityAsync(personalNormal.Id))!.SpaceId);
    }

    [Fact]
    public async Task PaidByUserId_is_stamped_on_expense_create_bill_mark_paid_and_autopay_and_cleared_on_bill_unpay()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, shared.Id);
        using var spaceB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        // Expense create by User B stamps User B and ignores client-supplied PaidByUserId.
        var expCreateResp = await spaceB.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Hardware Store",
            Date = D(2026, 12, 5),
            Total = 42.50m,
            Category = SpendingCategory.Housing,
            Paid = true,
            PaidByUserId = Fixture.OwnerId,
            PaidByName = "Spoofed",
        });
        Assert.Equal(HttpStatusCode.Created, expCreateResp.StatusCode);
        var createdExp = (await expCreateResp.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(Fixture.OtherOwnerId, createdExp.PaidByUserId);
        Assert.Equal(UserBDisplayName, createdExp.PaidByName);

        // Unpaid bill starts with null payer; marking paid as User B stamps User B on bill + synced expense.
        var bill = await Fixture.CreateBillAsync("Water", 65m, paid: false, dueDate: D(2026, 12, 10), client: spaceA);
        Assert.Null(bill.PaidByUserId);
        Assert.Null(bill.PaidByName);

        bill.Paid = true;
        var markPaidResp = await spaceB.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);
        Assert.Equal(HttpStatusCode.OK, markPaidResp.StatusCode);
        var paidBill = (await markPaidResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(Fixture.OtherOwnerId, paidBill.PaidByUserId);
        Assert.Equal(UserBDisplayName, paidBill.PaidByName);

        var syncedExp = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.Equal(Fixture.OtherOwnerId, syncedExp.PaidByUserId);

        // User A editing the still-paid bill preserves User B as payer.
        paidBill.PaymentDue = 70m;
        var editWhilePaidResp = await spaceA.PutAsJsonAsync($"{Routes.Bills}/{paidBill.Id}", paidBill);
        Assert.Equal(HttpStatusCode.OK, editWhilePaidResp.StatusCode);
        var stillPaid = (await editWhilePaidResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(Fixture.OtherOwnerId, stillPaid.PaidByUserId);
        Assert.Equal(UserBDisplayName, stillPaid.PaidByName);
        Assert.Equal(Fixture.OtherOwnerId, (await Fixture.ReadExpenseForBillAsync(bill.Id))!.PaidByUserId);

        // Unpaying clears PaidByUserId and removes synced expense.
        stillPaid.Paid = false;
        var unpayResp = await spaceA.PutAsJsonAsync($"{Routes.Bills}/{stillPaid.Id}", stillPaid);
        Assert.Equal(HttpStatusCode.OK, unpayResp.StatusCode);
        var unpaidBill = (await unpayResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Null(unpaidBill.PaidByUserId);
        Assert.Null(unpaidBill.PaidByName);
        Assert.Null((await Fixture.ReadEntityAsync(bill.Id))!.PaidByUserId);
        Assert.Null(await Fixture.ReadExpenseForBillAsync(bill.Id));

        // Autopay repeating bill created by User A stamps User A on catch-up even when User B triggers catch-up.
        Fixture.Clock.Set(D(2026, 12, 10));
        var autoBill = await Fixture.CreateRepeatingBillAsync(
            "Internet",
            D(2026, 12, 15),
            paysItself: true,
            paymentDue: 75m,
            client: spaceA);
        Assert.Equal(Fixture.OwnerId, (await Fixture.ReadSeriesOfAsync(autoBill.Id)).PaidByUserId);

        Fixture.Clock.Set(D(2026, 12, 18));
        var pageAfterCatchUp = await Fixture.GetPageAsync(client: spaceB);
        var paidAuto = Assert.Single(pageAfterCatchUp.Items, b => b.Id == autoBill.Id);
        Assert.True(paidAuto.Paid);
        Assert.Equal(Fixture.OwnerId, paidAuto.PaidByUserId);
        Assert.Equal(UserADisplayName, paidAuto.PaidByName);

        var autoExp = (await Fixture.ReadExpenseForBillAsync(autoBill.Id))!;
        Assert.Equal(Fixture.OwnerId, autoExp.PaidByUserId);

        // Turning PaysItself off clears series.PaidByUserId; turning it on as User B stamps User B.
        var turnOffResp = await spaceB.PutAsJsonAsync(Routes.Repeat(autoBill.Id), new RepeatRequest
        {
            Unit = RepeatUnit.Month,
            Every = 1,
            PaysItself = false,
            Version = paidAuto.Repeat!.Version,
        });
        Assert.Equal(HttpStatusCode.OK, turnOffResp.StatusCode);
        var afterOff = (await turnOffResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Null((await Fixture.ReadSeriesOfAsync(autoBill.Id)).PaidByUserId);

        var turnOnResp = await spaceB.PutAsJsonAsync(Routes.Repeat(autoBill.Id), new RepeatRequest
        {
            Unit = RepeatUnit.Month,
            Every = 1,
            PaysItself = true,
            Version = afterOff.Repeat!.Version,
        });
        Assert.Equal(HttpStatusCode.OK, turnOnResp.StatusCode);
        Assert.Equal(Fixture.OtherOwnerId, (await Fixture.ReadSeriesOfAsync(autoBill.Id)).PaidByUserId);
    }

    [Fact]
    public async Task Moving_expense_Personal_to_shared_and_back_by_payer_succeeds_and_moves_receipt_photos_with_it()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, shared.Id);
        using var spaceB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        var expense = await Fixture.CreateExpenseAsync("Costco", 145.20m, date: D(2026, 11, 14), client: Client);
        var photoIds = await UploadPhotosAsync(Client, expense.Id, count: 2);
        Assert.Equal(2, photoIds.Length);

        // Move Personal -> Shared.
        expense.TargetSpaceId = shared.Id;
        var toSharedResp = await Client.PutAsJsonAsync($"{Routes.Expenses}/{expense.Id}", expense);
        Assert.Equal(HttpStatusCode.OK, toSharedResp.StatusCode);
        var movedToShared = (await toSharedResp.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(expense.Version + 1, movedToShared.Version);
        Assert.Equal(Fixture.OwnerId, movedToShared.PaidByUserId);
        Assert.Equal(UserADisplayName, movedToShared.PaidByName);
        Assert.Equal(photoIds, movedToShared.PhotoIds);

        // Old space (Personal) gets 404 for expense and both receipt photos.
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"{Routes.Expenses}/{expense.Id}")).StatusCode);
        foreach (var pid in photoIds)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"{Routes.ReceiptPhotos}/{pid}")).StatusCode);
        }

        // Target space (Shared) gets 200 for expense and both photos (for both members).
        var sharedFetched = (await spaceB.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{expense.Id}"))!;
        Assert.Equal(photoIds, sharedFetched.PhotoIds);
        Assert.Equal(Fixture.OwnerId, sharedFetched.PaidByUserId);
        for (var i = 0; i < photoIds.Length; i++)
        {
            var photoResp = await spaceB.GetAsync($"{Routes.ReceiptPhotos}/{photoIds[i]}");
            Assert.Equal(HttpStatusCode.OK, photoResp.StatusCode);
            Assert.Equal(TestPhotos.Bytes((byte)(i + 1)), await photoResp.Content.ReadAsByteArrayAsync());
        }

        // Stale Version on move -> 409 and nothing moves.
        movedToShared.Version = 1;
        movedToShared.TargetSpaceId = Fixture.PersonalSpaceId;
        var staleMoveResp = await spaceA.PutAsJsonAsync($"{Routes.Expenses}/{expense.Id}", movedToShared);
        Assert.Equal(HttpStatusCode.Conflict, staleMoveResp.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await spaceA.GetAsync($"{Routes.ReceiptPhotos}/{photoIds[0]}")).StatusCode);

        // Move Shared -> Personal by payer succeeds and moves photos back.
        sharedFetched.TargetSpaceId = Fixture.PersonalSpaceId;
        var backResp = await spaceA.PutAsJsonAsync($"{Routes.Expenses}/{expense.Id}", sharedFetched);
        Assert.Equal(HttpStatusCode.OK, backResp.StatusCode);
        var movedBack = (await backResp.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Equal(photoIds, movedBack.PhotoIds);

        // Shared space now gets 404 on expense and both photos.
        Assert.Equal(HttpStatusCode.NotFound, (await spaceA.GetAsync($"{Routes.Expenses}/{expense.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await spaceB.GetAsync($"{Routes.Expenses}/{expense.Id}")).StatusCode);
        foreach (var pid in photoIds)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await spaceA.GetAsync($"{Routes.ReceiptPhotos}/{pid}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await spaceB.GetAsync($"{Routes.ReceiptPhotos}/{pid}")).StatusCode);
        }

        // Personal gets 200 on expense and both photos.
        var personalFetched = (await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{expense.Id}"))!;
        Assert.Equal(photoIds, personalFetched.PhotoIds);
        foreach (var pid in photoIds)
        {
            Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync($"{Routes.ReceiptPhotos}/{pid}")).StatusCode);
        }
    }

    [Fact]
    public async Task Moving_expense_out_of_shared_space_by_non_payer_returns_403_OnlyPayerCanMoveOut()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        var otherShared = await CreateSharedSpaceAsync("Cottage", Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, shared.Id);
        using var spaceB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        var expense = await Fixture.CreateExpenseAsync("IKEA", 210m, date: D(2026, 11, 20), client: spaceA);
        var photoIds = await UploadPhotosAsync(spaceA, expense.Id, count: 1);

        // Non-payer trying to move to Personal -> 403.
        expense.TargetSpaceId = Fixture.OtherPersonalSpaceId;
        var toPersonalResp = await spaceB.PutAsJsonAsync($"{Routes.Expenses}/{expense.Id}", expense);
        Assert.Equal(HttpStatusCode.Forbidden, toPersonalResp.StatusCode);
        Assert.Contains(SpaceMessages.OnlyPayerCanMoveOut, await toPersonalResp.Content.ReadAsStringAsync());

        // Non-payer trying to move to another shared space -> 403.
        expense.TargetSpaceId = otherShared.Id;
        var toOtherSharedResp = await spaceB.PutAsJsonAsync($"{Routes.Expenses}/{expense.Id}", expense);
        Assert.Equal(HttpStatusCode.Forbidden, toOtherSharedResp.StatusCode);
        Assert.Contains(SpaceMessages.OnlyPayerCanMoveOut, await toOtherSharedResp.Content.ReadAsStringAsync());

        // Expense and photo are still in the original shared space.
        Assert.Equal(HttpStatusCode.OK, (await spaceA.GetAsync($"{Routes.Expenses}/{expense.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await spaceA.GetAsync($"{Routes.ReceiptPhotos}/{photoIds[0]}")).StatusCode);

        // Non-payer editing in place (TargetSpaceId == currentSpace.Id) is still allowed.
        expense.Merchant = "IKEA Canada";
        expense.TargetSpaceId = shared.Id;
        var inPlaceResp = await spaceB.PutAsJsonAsync($"{Routes.Expenses}/{expense.Id}", expense);
        Assert.Equal(HttpStatusCode.OK, inPlaceResp.StatusCode);
    }

    [Fact]
    public async Task Moving_paid_bill_moves_its_synced_expense_with_it()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, shared.Id);
        using var spaceB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        var bill = await Fixture.CreateBillAsync("Hydro", 132.45m, paid: true, dueDate: D(2026, 11, 18), client: Client);
        var syncedExpense = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.Equal(Fixture.PersonalSpaceId, syncedExpense.SpaceId);

        // Move Personal -> Shared.
        bill.TargetSpaceId = shared.Id;
        var toSharedResp = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);
        Assert.Equal(HttpStatusCode.OK, toSharedResp.StatusCode);
        var movedBill = (await toSharedResp.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(Fixture.OwnerId, movedBill.PaidByUserId);
        Assert.Equal(UserADisplayName, movedBill.PaidByName);

        // Old space (Personal) gets 404 for both bill and its synced expense.
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"{Routes.Bills}/{bill.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"{Routes.Expenses}/{syncedExpense.Id}")).StatusCode);

        // Target space (Shared) gets 200 for both bill and synced expense.
        var sharedBill = (await spaceB.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{bill.Id}"))!;
        Assert.Equal(Fixture.OwnerId, sharedBill.PaidByUserId);
        var sharedSynced = (await spaceB.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{syncedExpense.Id}"))!;
        Assert.Equal(bill.Id, sharedSynced.BillId);
        Assert.Equal(Fixture.OwnerId, sharedSynced.PaidByUserId);
        Assert.Equal(UserADisplayName, sharedSynced.PaidByName);

        // Stale Version on move -> 409 and neither bill nor synced expense moves.
        var stale = new BillDto
        {
            Id = sharedBill.Id,
            PayeeName = sharedBill.PayeeName,
            DueDate = sharedBill.DueDate,
            PaymentDue = sharedBill.PaymentDue,
            Paid = sharedBill.Paid,
            Category = sharedBill.Category,
            Version = 1,
            TargetSpaceId = Fixture.PersonalSpaceId,
        };
        var staleResp = await spaceA.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", stale);
        Assert.Equal(HttpStatusCode.Conflict, staleResp.StatusCode);
        Assert.Equal(shared.Id, (await Fixture.ReadEntityAsync(bill.Id))!.SpaceId);
        Assert.Equal(shared.Id, (await Fixture.ReadExpenseForBillAsync(bill.Id))!.SpaceId);

        // Move Shared -> Personal by payer moves both bill and synced expense back.
        sharedBill.TargetSpaceId = Fixture.PersonalSpaceId;
        var backResp = await spaceA.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", sharedBill);
        Assert.Equal(HttpStatusCode.OK, backResp.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await spaceB.GetAsync($"{Routes.Bills}/{bill.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await spaceB.GetAsync($"{Routes.Expenses}/{syncedExpense.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync($"{Routes.Bills}/{bill.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync($"{Routes.Expenses}/{syncedExpense.Id}")).StatusCode);
    }

    [Fact]
    public async Task Moving_unpaid_bill_out_of_shared_space_is_allowed_by_any_member_and_paid_bill_only_by_payer()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, shared.Id);
        using var spaceB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        // Unpaid bill created by User A can be moved out by User B.
        var unpaid = await Fixture.CreateBillAsync("Gas", 85m, paid: false, dueDate: D(2026, 11, 22), client: spaceA);
        unpaid.TargetSpaceId = Fixture.OtherPersonalSpaceId;
        var moveUnpaidResp = await spaceB.PutAsJsonAsync($"{Routes.Bills}/{unpaid.Id}", unpaid);
        Assert.Equal(HttpStatusCode.OK, moveUnpaidResp.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await spaceA.GetAsync($"{Routes.Bills}/{unpaid.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Fixture.OtherClient.GetAsync($"{Routes.Bills}/{unpaid.Id}")).StatusCode);

        // Paid bill paid by User A cannot be moved out by User B.
        var paid = await Fixture.CreateBillAsync("Rent", 1800m, paid: true, dueDate: D(2026, 11, 1), client: spaceA);
        paid.TargetSpaceId = Fixture.OtherPersonalSpaceId;
        var nonPayerMoveResp = await spaceB.PutAsJsonAsync($"{Routes.Bills}/{paid.Id}", paid);
        Assert.Equal(HttpStatusCode.Forbidden, nonPayerMoveResp.StatusCode);
        Assert.Contains(SpaceMessages.OnlyPayerCanMoveOut, await nonPayerMoveResp.Content.ReadAsStringAsync());

        // Non-payer cannot bypass the guard by unpaying + moving in the same PUT.
        paid.Paid = false;
        paid.TargetSpaceId = Fixture.OtherPersonalSpaceId;
        var unpayAndMoveResp = await spaceB.PutAsJsonAsync($"{Routes.Bills}/{paid.Id}", paid);
        Assert.Equal(HttpStatusCode.Forbidden, unpayAndMoveResp.StatusCode);
        Assert.Contains(SpaceMessages.OnlyPayerCanMoveOut, await unpayAndMoveResp.Content.ReadAsStringAsync());

        var stillInShared = (await Fixture.ReadEntityAsync(paid.Id))!;
        Assert.Equal(shared.Id, stillInShared.SpaceId);
        Assert.True(stillInShared.Paid);
        Assert.Equal(Fixture.OwnerId, stillInShared.PaidByUserId);

        // Payer (User A) CAN move the paid bill out to Personal.
        var freshPaid = (await spaceA.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{paid.Id}"))!;
        freshPaid.TargetSpaceId = Fixture.PersonalSpaceId;
        var payerMoveResp = await spaceA.PutAsJsonAsync($"{Routes.Bills}/{paid.Id}", freshPaid);
        Assert.Equal(HttpStatusCode.OK, payerMoveResp.StatusCode);
        Assert.Equal(Fixture.PersonalSpaceId, (await Fixture.ReadEntityAsync(paid.Id))!.SpaceId);
    }

    [Fact]
    public async Task Moving_repeating_bill_returns_400_CannotMoveRepeating_and_moving_bill_expense_returns_409_FromBillMessage()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client);

        // Repeating bill cannot move -> 400 CannotMoveRepeating.
        Fixture.Clock.Set(D(2026, 11, 10));
        var repeating = await Fixture.CreateRepeatingBillAsync("Netflix", D(2026, 11, 15), client: Client);
        repeating.TargetSpaceId = shared.Id;

        var moveRepeatingResp = await Client.PutAsJsonAsync($"{Routes.Bills}/{repeating.Id}", repeating);
        Assert.Equal(HttpStatusCode.BadRequest, moveRepeatingResp.StatusCode);
        Assert.Contains(SpaceMessages.CannotMoveRepeating, await moveRepeatingResp.Content.ReadAsStringAsync());
        Assert.Equal(Fixture.PersonalSpaceId, (await Fixture.ReadEntityAsync(repeating.Id))!.SpaceId);

        // Expense recorded by paying a bill cannot move directly -> 409 FromBillMessage.
        var paidBill = await Fixture.CreateBillAsync("Hydro", 110m, paid: true, dueDate: D(2026, 11, 12), client: Client);
        var synced = (await Fixture.ReadExpenseForBillAsync(paidBill.Id))!;
        var syncedDto = (await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{synced.Id}"))!;
        syncedDto.TargetSpaceId = shared.Id;

        var moveBillExpResp = await Client.PutAsJsonAsync($"{Routes.Expenses}/{synced.Id}", syncedDto);
        Assert.Equal(HttpStatusCode.Conflict, moveBillExpResp.StatusCode);
        Assert.Contains(ExpenseEndpoints.FromBillMessage, await moveBillExpResp.Content.ReadAsStringAsync());
        Assert.Equal(Fixture.PersonalSpaceId, (await Fixture.ReadExpenseForBillAsync(paidBill.Id))!.SpaceId);
    }

    [Fact]
    public async Task Moving_to_non_member_space_returns_404()
    {
        var bOnly = await CreateSharedSpaceAsync("B Only", Fixture.OtherClient);
        var bill = await Fixture.CreateBillAsync("Phone", 65m, paid: false, client: Client);
        var expense = await Fixture.CreateExpenseAsync("Bookshop", 30m, date: D(2026, 11, 10), client: Client);

        foreach (var forbiddenTarget in new[] { bOnly.Id, Fixture.OtherPersonalSpaceId, 999_999_999L })
        {
            bill.TargetSpaceId = forbiddenTarget;
            var billResp = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);
            Assert.Equal(HttpStatusCode.NotFound, billResp.StatusCode);

            expense.TargetSpaceId = forbiddenTarget;
            var expResp = await Client.PutAsJsonAsync($"{Routes.Expenses}/{expense.Id}", expense);
            Assert.Equal(HttpStatusCode.NotFound, expResp.StatusCode);
        }

        Assert.Equal(Fixture.PersonalSpaceId, (await Fixture.ReadEntityAsync(bill.Id))!.SpaceId);
        Assert.Equal(Fixture.PersonalSpaceId, Assert.Single(await Fixture.ReadExpensesAsync()).SpaceId);
    }

    [Fact]
    public async Task Concurrent_catch_up_by_two_members_creates_one_bill()
    {
        var shared = await CreateSharedSpaceAsync("Home", Client, Fixture.OtherClient);
        using var spaceA = Fixture.WithSpace(Client, shared.Id);
        using var spaceB = Fixture.WithSpace(Fixture.OtherClient, shared.Id);

        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync(
            "Internet",
            D(2026, 12, 15),
            paysItself: true,
            paymentDue: 75m,
            client: spaceA);
        var seriesId = (await Fixture.ReadSeriesOfAsync(first.Id)).Id;

        // Advance clock so Dec 15 autopays and Jan 15 is generated (1 new bill + 1 expense).
        Fixture.Clock.Set(D(2026, 12, 18));

        var requests = new[]
        {
            spaceA.GetAsync(Routes.Bills),
            spaceB.GetAsync(Routes.Bills),
            spaceA.GetAsync(Routes.Bills),
            spaceB.GetAsync(Routes.Bills),
            spaceA.GetAsync(Routes.Bills),
            spaceB.GetAsync(Routes.Bills),
        };
        var responses = await Task.WhenAll(requests);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        var seriesBills = await Fixture.ReadSeriesBillsAsync(seriesId);
        Assert.Equal(2, seriesBills.Count);
        Assert.Equal(new[] { D(2026, 12, 15), D(2027, 1, 15) }, seriesBills.Select(b => b.DueDate));
        Assert.True(seriesBills[0].Paid);
        Assert.Equal(Fixture.OwnerId, seriesBills[0].PaidByUserId);
        Assert.False(seriesBills[1].Paid);
        Assert.Null(seriesBills[1].PaidByUserId);

        var expenses = await Fixture.ReadExpensesAsync();
        var expense = Assert.Single(expenses);
        Assert.Equal(shared.Id, expense.SpaceId);
        Assert.Equal(first.Id, expense.BillId);
        Assert.Equal(Fixture.OwnerId, expense.PaidByUserId);

        // No swallowed unique-index / concurrency errors means the per-space advisory lock serialized catch-up cleanly.
        Assert.Empty(Fixture.Logs.From<CatchUpFilter>());
    }
}
