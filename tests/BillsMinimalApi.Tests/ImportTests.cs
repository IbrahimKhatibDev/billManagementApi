using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Endpoints;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Import: one transaction that adds, joins, pays bills and skips, and stores
/// a bank row for each, so nothing is imported twice.
/// </summary>
public sealed class ImportTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private async Task<string?> MessageOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<string>();

    private Task<BankAccountDto> ChequingAsync() => Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

    private Task<BankAccountDto> CardAsync() => Fixture.CreateAccountAsync("TD Visa", AccountKind.CreditCard);

    [Fact]
    public async Task Import_adds_joins_pays_bills_and_skips()
    {
        Fixture.Clock.Set(D(2026, 12, 15));
        var account = await ChequingAsync();
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));
        var tim = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining);

        var outcome = await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);

        Assert.Equal(new ImportOutcome(Added: 1, Joined: 1, BillsPaid: 1, Skipped: 2, AlreadyImported: 0), outcome);

        var expenses = await Fixture.ReadExpensesAsync();

        // Joined from chequing: your entry is left exactly as it was.
        var joined = expenses.Single(e => e.Id == tim.Id);
        Assert.Equal(1, joined.Version);
        Assert.True(joined.Paid);
        Assert.Equal(SpendingCategory.Dining, joined.Category);

        var added = expenses.Single(e => e.Merchant == "Loblaws Toronto");
        Assert.Equal(84.12m, added.Total);
        Assert.Equal(D(2026, 12, 4), added.Date);
        Assert.Equal(SpendingCategory.Other, added.Category);
        Assert.True(added.Paid);
        Assert.Equal(Fixture.PersonalSpaceId, added.SpaceId);
        Assert.Equal(Fixture.OwnerId, added.PaidByUserId);

        // Paid through the bill's own rules: its spending is dated the bank row's day.
        Assert.True((await Fixture.ReadEntityAsync(rogers.Id))!.Paid);
        var billSpending = (await Fixture.ReadExpenseForBillAsync(rogers.Id))!;
        Assert.Equal(D(2026, 12, 14), billSpending.Date);
        Assert.True(billSpending.Paid);

        var rows = await Fixture.ReadBankRowsAsync();
        Assert.Equal(
            new[] { BankRowOutcome.Skipped, BankRowOutcome.Joined, BankRowOutcome.Added, BankRowOutcome.Skipped, BankRowOutcome.PaidBill },
            rows.Select(r => r.Outcome));
        Assert.Equal(tim.Id, rows[1].ExpenseId);
        Assert.Equal(added.Id, rows[2].ExpenseId);
        Assert.Equal(rogers.Id, rows[4].BillId);
        Assert.Equal("LOBLAWS TORONTO", rows[2].Key);
        Assert.Equal(-2150m, rows[0].Amount);
        Assert.All(rows, r => Assert.Equal(account.Id, r.AccountId));
        Assert.All(rows, r => Assert.Equal(64, r.Fingerprint.Length));

        Assert.Equal("Date,Description,Amount", (await Fixture.ReadAccountAsync(account.Id))!.ReadLayout()!.Signature);
    }

    [Fact]
    public async Task The_saved_layout_reads_the_next_file_with_the_same_header_without_asking()
    {
        var account = await ChequingAsync();
        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);

        var again = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);
        var otherHeader = await BankFiles.ReadAsync(
            Client, account.Id, BankFiles.Csv("Date,Details,Amount", "12/20/2026,COFFEE,-4.35", "12/21/2026,TEA,-3.10"));
        var listed = (await Client.GetFromJsonAsync<List<BankAccountDto>>(Routes.BankAccounts))!;

        Assert.False(again.NeedsConfirming);
        Assert.Empty(again.Rows);
        Assert.Equal(5, again.AlreadyImported);
        Assert.True(otherHeader.NeedsConfirming);
        Assert.True(Assert.Single(listed).HasLayout);
    }

    [Fact]
    public async Task An_overlapping_file_adds_nothing_twice()
    {
        var account = await ChequingAsync();
        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/04/2026,LOBLAWS 1029 TORONTO ON,-84.12",
            "12/14/2026,BILL PAYMENT ROGERS,-85.00",
            "12/16/2026,SHOPPERS DRUG MART 0921 TORONTO ON,-23.40"));

        Assert.Equal(2, reading.AlreadyImported);
        Assert.Equal(4, Assert.Single(reading.Rows).Line);

        var outcome = await BankFiles.ImportAsync(Client, BankFiles.Request(account.Id, reading));

        Assert.Equal(new ImportOutcome(1, 0, 0, 0, 0), outcome);
        Assert.Equal(4, (await Fixture.ReadExpensesAsync()).Count);
    }

    [Fact]
    public async Task Skipped_rows_do_not_come_back()
    {
        var account = await ChequingAsync();

        var outcome = await BankFiles.ReadAndImportAsync(
            Client, account.Id, BankFiles.Chequing, toggle: r => r.Description.StartsWith("LOBLAWS", StringComparison.Ordinal));

        var again = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        Assert.Equal(new ImportOutcome(2, 0, 0, 3, 0), outcome);
        Assert.Empty(again.Rows);
        Assert.Equal(5, again.AlreadyImported);
        Assert.DoesNotContain(await Fixture.ReadExpensesAsync(), e => e.Merchant.StartsWith("Loblaws", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ticked_money_in_from_chequing_is_added_as_a_refund()
    {
        var account = await ChequingAsync();

        await BankFiles.ReadAndImportAsync(
            Client, account.Id, BankFiles.Chequing, toggle: r => r.Description.StartsWith("PAYROLL", StringComparison.Ordinal));

        var refund = (await Fixture.ReadExpensesAsync()).Single(e => e.Total < 0);
        Assert.Equal(-2150m, refund.Total);
        Assert.Equal("Payroll Deposit Maple Corp", refund.Merchant);
        Assert.True(refund.Paid);
    }

    [Fact]
    public async Task A_card_join_turns_a_paid_expense_pending()
    {
        var account = await CardAsync();
        var tim = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Card);
        Assert.Equal("joined to Tim Hortons · becomes pending", reading.Rows[0].Reason);

        await BankFiles.ImportAsync(Client, BankFiles.Request(account.Id, reading));

        var joined = (await Fixture.ReadExpensesAsync()).Single(e => e.Id == tim.Id);
        Assert.False(joined.Paid);
        Assert.Equal(2, joined.Version);
    }

    [Fact]
    public async Task A_card_join_to_a_bills_spending_charges_the_bill_to_the_card()
    {
        var account = await CardAsync();
        var netflix = await Fixture.CreateBillAsync("Netflix", 16.99m, paid: true, dueDate: D(2026, 12, 20));
        await Fixture.ExecuteSqlAsync(
            $"UPDATE \"Expenses\" SET \"Date\" = '2026-12-20T00:00:00Z' WHERE \"BillId\" = {netflix.Id}");

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Card);
        Assert.Equal(
            "joined to Netflix · bill becomes charged to a card",
            reading.Rows.Single(r => r.Description == "NETFLIX.COM").Reason);

        await BankFiles.ImportAsync(Client, BankFiles.Request(account.Id, reading));

        var bill = (await Fixture.ReadEntityAsync(netflix.Id))!;
        Assert.True(bill.ChargedToCard);
        Assert.Equal(netflix.Version + 1, bill.Version);
        Assert.False((await Fixture.ReadExpenseForBillAsync(netflix.Id))!.Paid);
    }

    [Fact]
    public async Task A_bill_paid_from_a_card_is_charged_to_the_card()
    {
        Fixture.Clock.Set(D(2026, 12, 22));
        var account = await CardAsync();
        var spotify = await Fixture.CreateBillAsync("Spotify", 11.99m, dueDate: D(2026, 12, 21));

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Card);
        Assert.Equal(
            "pays Spotify (due Dec 21) · charged to a card",
            reading.Rows.Single(r => r.Description == "SPOTIFY").Reason);

        await BankFiles.ImportAsync(Client, BankFiles.Request(account.Id, reading));

        var bill = (await Fixture.ReadEntityAsync(spotify.Id))!;
        Assert.True(bill.Paid);
        Assert.True(bill.ChargedToCard);

        var spending = (await Fixture.ReadExpenseForBillAsync(spotify.Id))!;
        Assert.False(spending.Paid);
        Assert.Equal(D(2026, 12, 21), spending.Date);
    }

    [Fact]
    public async Task Paying_a_card_payment_bill_records_no_spending()
    {
        var account = await ChequingAsync();
        var created = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "TD Visa",
            DueDate = D(2026, 12, 6),
            PaymentDue = 500m,
            IsCardPayment = true,
        });
        created.EnsureSuccessStatusCode();
        var visa = (await created.Content.ReadFromJsonAsync<BillDto>())!;

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/05/2026,TD VISA PAYMENT,-500.00",
            "12/06/2026,COFFEE,-4.35"));
        Assert.Equal("pays TD Visa (due Dec 6)", reading.Rows[0].Reason);

        var outcome = await BankFiles.ImportAsync(Client, BankFiles.Request(account.Id, reading));

        Assert.Equal(1, outcome.BillsPaid);
        Assert.True((await Fixture.ReadEntityAsync(visa.Id))!.Paid);
        Assert.Null(await Fixture.ReadExpenseForBillAsync(visa.Id));
    }

    [Fact]
    public async Task A_refund_is_stored_negative_and_lowers_spending()
    {
        var account = await CardAsync();
        await Fixture.CreateExpenseAsync("Corner Grocery", 100m, D(2026, 12, 1));

        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Card);

        var refund = (await Fixture.ReadExpensesAsync()).Single(e => e.Total < 0);
        Assert.Equal(-42.99m, refund.Total);
        Assert.Equal("Bookshop Toronto", refund.Merchant);
        Assert.False(refund.Paid);

        // 100 + 4.35 - 42.99 + 16.99 + 11.99
        var summary = await Fixture.GetExpenseSummaryAsync("month=2026-12");
        Assert.Equal(90.34m, summary.Spent);
    }

    [Fact]
    public async Task Your_corrections_carry_to_the_next_file()
    {
        var account = await ChequingAsync();
        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);

        var loblaws = (await Fixture.ReadExpensesAsync()).Single(e => e.Merchant == "Loblaws Toronto");
        var dto = (await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{loblaws.Id}"))!;
        dto.Merchant = "Loblaws";
        dto.Category = SpendingCategory.Groceries;
        (await Client.PutAsJsonAsync($"{Routes.Expenses}/{loblaws.Id}", dto)).EnsureSuccessStatusCode();

        var reading = await BankFiles.ReadAsync(
            Client, account.Id, BankFiles.Csv("Date,Description,Amount", "12/18/2026,LOBLAWS 1031 TORONTO ON,-61.20"));

        var row = Assert.Single(reading.Rows);
        Assert.Equal("Loblaws", row.StoreName);
        Assert.Equal(SpendingCategory.Groceries, row.Category);
    }

    [Fact]
    public async Task A_store_you_recorded_lends_its_category()
    {
        var account = await ChequingAsync();
        await Fixture.CreateExpenseAsync("Tim Hortons", 2.10m, D(2026, 11, 2), SpendingCategory.Dining);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        var tim = reading.Rows[1];
        Assert.Equal(ImportGroup.New, tim.Group);
        Assert.Equal("Tim Hortons Toronto", tim.StoreName);
        Assert.Equal(SpendingCategory.Dining, tim.Category);
    }

    [Fact]
    public async Task Two_imports_of_one_file_at_once_save_it_once()
    {
        var account = await ChequingAsync();
        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);
        var request = BankFiles.Request(account.Id, reading);

        var outcomes = await Task.WhenAll(
            BankFiles.ImportAsync(Client, request),
            BankFiles.ImportAsync(Client, request));

        Assert.Single(outcomes, o => o == new ImportOutcome(3, 0, 0, 2, 0));
        Assert.Single(outcomes, o => o == new ImportOutcome(0, 0, 0, 0, 5));
        Assert.Equal(5, (await Fixture.ReadBankRowsAsync()).Count);
        Assert.Equal(3, (await Fixture.ReadExpensesAsync()).Count);
    }

    [Fact]
    public async Task A_changed_expense_is_refused_and_nothing_is_saved()
    {
        var account = await ChequingAsync();
        var tim = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining);
        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        tim.Category = SpendingCategory.Groceries;
        (await Client.PutAsJsonAsync($"{Routes.Expenses}/{tim.Id}", tim)).EnsureSuccessStatusCode();

        var response = await BankFiles.PostImportAsync(Client, BankFiles.Request(account.Id, reading));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ImportMessages.Changed, await MessageOf(response));
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.Single(await Fixture.ReadExpensesAsync());
        Assert.Null((await Fixture.ReadAccountAsync(account.Id))!.Layout);
    }

    [Fact]
    public async Task A_bill_paid_meanwhile_is_refused_and_nothing_is_saved()
    {
        var account = await ChequingAsync();
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));
        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        rogers.Paid = true;
        (await Client.PutAsJsonAsync($"{Routes.Bills}/{rogers.Id}", rogers)).EnsureSuccessStatusCode();

        var response = await BankFiles.PostImportAsync(Client, BankFiles.Request(account.Id, reading));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ImportMessages.Changed, await MessageOf(response));
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.Single(await Fixture.ReadExpensesAsync());
    }

    [Fact]
    public async Task Another_users_expenses_bills_and_accounts_change_nothing()
    {
        var account = await ChequingAsync();
        var theirExpense = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), client: Fixture.OtherClient);
        var theirBill = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14), client: Fixture.OtherClient);
        var theirAccount = await Fixture.CreateAccountAsync("Their Visa", client: Fixture.OtherClient);

        ImportRequest One(long accountId, ImportDecision decision, long? expenseId = null, long? billId = null) => new()
        {
            AccountId = accountId,
            Rows = new List<ImportRowDecision>
            {
                new()
                {
                    Date = D(2026, 12, 3),
                    Amount = 4.35m,
                    Description = "TIM HORTONS",
                    Occurrence = 1,
                    Decision = decision,
                    ExpenseId = expenseId,
                    BillId = billId,
                    Version = expenseId is null && billId is null ? null : 1,
                },
            },
        };

        var join = await BankFiles.PostImportAsync(Client, One(account.Id, ImportDecision.Join, expenseId: theirExpense.Id));
        var pay = await BankFiles.PostImportAsync(Client, One(account.Id, ImportDecision.PayBill, billId: theirBill.Id));
        var intoTheirs = await BankFiles.PostImportAsync(Client, One(theirAccount.Id, ImportDecision.Skip));

        Assert.Equal(HttpStatusCode.Conflict, join.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, pay.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, intoTheirs.StatusCode);
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.False((await Fixture.ReadEntityAsync(theirBill.Id))!.Paid);
        Assert.Equal(1, (await Fixture.ReadExpensesAsync()).Single(e => e.Id == theirExpense.Id).Version);
    }

    private static ImportRowDecision Decided(
        ImportDecision decision,
        string description,
        decimal amount,
        DateTime date,
        long? expenseId = null,
        long? billId = null,
        int? version = null) => new()
    {
        Date = date,
        Amount = amount,
        Description = description,
        Occurrence = 1,
        Decision = decision,
        ExpenseId = expenseId,
        BillId = billId,
        Version = version,
    };

    private static ImportRequest Asking(long accountId, params ImportRowDecision[] rows) =>
        new() { AccountId = accountId, Rows = rows.ToList() };

    private async Task AssertChangedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ImportMessages.Changed, await MessageOf(response));
    }

    [Fact]
    public async Task A_join_to_an_expense_a_bank_row_already_joined_is_refused()
    {
        var account = await ChequingAsync();
        var tim = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining);
        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);
        var rowsBefore = (await Fixture.ReadBankRowsAsync()).Count;
        var version = (await Fixture.ReadExpensesAsync()).Single(e => e.Id == tim.Id).Version;

        var response = await BankFiles.PostImportAsync(Client, Asking(account.Id,
            Decided(ImportDecision.Join, "TIM HORTONS ANOTHER", 4.35m, D(2026, 12, 3), expenseId: tim.Id, version: version)));

        await AssertChangedAsync(response);
        Assert.Equal(rowsBefore, (await Fixture.ReadBankRowsAsync()).Count);
        Assert.Equal(version, (await Fixture.ReadExpensesAsync()).Single(e => e.Id == tim.Id).Version);
    }

    [Fact]
    public async Task One_expense_or_bill_claimed_by_two_rows_of_one_request_is_refused()
    {
        var account = await ChequingAsync();
        var tim = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining);
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));

        var twiceJoined = await BankFiles.PostImportAsync(Client, Asking(account.Id,
            Decided(ImportDecision.Join, "TIM ONE", 4.35m, D(2026, 12, 3), expenseId: tim.Id, version: tim.Version),
            Decided(ImportDecision.Join, "TIM TWO", 4.35m, D(2026, 12, 3), expenseId: tim.Id, version: tim.Version)));

        var twicePaid = await BankFiles.PostImportAsync(Client, Asking(account.Id,
            Decided(ImportDecision.PayBill, "ROGERS ONE", 85m, D(2026, 12, 14), billId: rogers.Id, version: rogers.Version),
            Decided(ImportDecision.PayBill, "ROGERS TWO", 85m, D(2026, 12, 14), billId: rogers.Id, version: rogers.Version)));

        await AssertChangedAsync(twiceJoined);
        await AssertChangedAsync(twicePaid);
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.Single(await Fixture.ReadExpensesAsync());
        Assert.False((await Fixture.ReadEntityAsync(rogers.Id))!.Paid);
        Assert.Equal(rogers.Version, (await Fixture.ReadEntityAsync(rogers.Id))!.Version);
    }

    [Fact]
    public async Task A_stale_version_on_a_bill_still_unpaid_is_refused()
    {
        var account = await ChequingAsync();
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));

        // Another edit moves the version, and leaves the bill unpaid.
        rogers.Category = SpendingCategory.Utilities;
        (await Client.PutAsJsonAsync($"{Routes.Bills}/{rogers.Id}", rogers)).EnsureSuccessStatusCode();
        var edited = (await Fixture.ReadEntityAsync(rogers.Id))!;
        Assert.False(edited.Paid);
        Assert.NotEqual(rogers.Version, edited.Version);

        var response = await BankFiles.PostImportAsync(Client, Asking(account.Id,
            Decided(ImportDecision.PayBill, "ROGERS", 85m, D(2026, 12, 14), billId: rogers.Id, version: rogers.Version)));

        await AssertChangedAsync(response);
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.Empty(await Fixture.ReadExpensesAsync());
        var after = (await Fixture.ReadEntityAsync(rogers.Id))!;
        Assert.False(after.Paid);
        Assert.Equal(edited.Version, after.Version);
    }

    [Fact]
    public async Task A_row_whose_amount_differs_from_the_match_is_refused()
    {
        var account = await ChequingAsync();
        var tim = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining);
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));

        var join = await BankFiles.PostImportAsync(Client, Asking(account.Id,
            Decided(ImportDecision.Join, "TIM HORTONS", 5m, D(2026, 12, 3), expenseId: tim.Id, version: tim.Version)));
        var pay = await BankFiles.PostImportAsync(Client, Asking(account.Id,
            Decided(ImportDecision.PayBill, "ROGERS", 80m, D(2026, 12, 14), billId: rogers.Id, version: rogers.Version)));

        await AssertChangedAsync(join);
        await AssertChangedAsync(pay);
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.Single(await Fixture.ReadExpensesAsync());
        Assert.False((await Fixture.ReadEntityAsync(rogers.Id))!.Paid);
    }

    [Fact]
    public async Task A_join_to_the_spending_of_a_bill_an_import_paid_is_refused()
    {
        Fixture.Clock.Set(D(2026, 12, 15));
        var account = await ChequingAsync();
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));
        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);
        var spending = (await Fixture.ReadExpenseForBillAsync(rogers.Id))!;
        var rowsBefore = (await Fixture.ReadBankRowsAsync()).Count;

        var response = await BankFiles.PostImportAsync(Client, Asking(account.Id,
            Decided(ImportDecision.Join, "ROGERS AGAIN", 85m, D(2026, 12, 14), expenseId: spending.Id, version: spending.Version)));

        await AssertChangedAsync(response);
        Assert.Equal(rowsBefore, (await Fixture.ReadBankRowsAsync()).Count);
        Assert.Equal(spending.Version, (await Fixture.ReadExpenseForBillAsync(rogers.Id))!.Version);
    }

    [Fact]
    public async Task A_bill_an_import_paid_takes_the_bank_rows_date()
    {
        Fixture.Clock.Set(D(2026, 12, 20));
        var account = await ChequingAsync();
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));

        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);

        var spending = (await Fixture.ReadExpenseForBillAsync(rogers.Id))!;
        Assert.Equal(D(2026, 12, 14), spending.Date);
    }

    [Fact]
    public async Task A_bill_an_import_paid_from_a_card_takes_the_bank_rows_date_and_is_pending()
    {
        Fixture.Clock.Set(D(2026, 12, 28));
        var account = await CardAsync();
        var netflix = await Fixture.CreateBillAsync("Netflix", 16.99m, dueDate: D(2026, 12, 22));

        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Card);

        var spending = (await Fixture.ReadExpenseForBillAsync(netflix.Id))!;
        Assert.Equal(D(2026, 12, 20), spending.Date);
        Assert.False(spending.Paid);
    }

    [Fact]
    public async Task Rows_the_preview_would_never_send_are_refused()
    {
        var account = await ChequingAsync();

        ImportRowDecision Row(Action<ImportRowDecision>? change = null)
        {
            var row = new ImportRowDecision
            {
                Date = D(2026, 12, 3),
                Amount = 4.35m,
                Description = "COFFEE",
                Occurrence = 1,
                Decision = ImportDecision.Add,
                StoreName = "Coffee",
                Category = SpendingCategory.Dining,
            };

            change?.Invoke(row);
            return row;
        }

        var bad = new[]
        {
            Row(r => r.Amount = 0m),
            Row(r => r.Amount = 4.355m),
            Row(r => r.Description = " "),
            Row(r => r.Occurrence = 0),
            Row(r => r.StoreName = " "),
            Row(r => r.StoreName = new string('a', 256)),
            Row(r => r.Category = (SpendingCategory)99),
            Row(r => r.Decision = ImportDecision.Join),
            Row(r => r.Decision = ImportDecision.PayBill),
        };

        foreach (var row in bad)
        {
            var response = await BankFiles.PostImportAsync(
                Client, new ImportRequest { AccountId = account.Id, Rows = new List<ImportRowDecision> { row } });

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(ImportMessages.BadRows, await MessageOf(response));
        }

        var tooMany = await BankFiles.PostImportAsync(Client, new ImportRequest
        {
            AccountId = account.Id,
            Rows = Enumerable.Range(1, ImportLimits.MaxRows + 1).Select(n => Row(r => r.Occurrence = n)).ToList(),
        });

        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Equal(ImportMessages.TooLarge, await MessageOf(tooMany));
        Assert.Empty(await Fixture.ReadBankRowsAsync());
    }

    [Fact]
    public async Task A_layout_too_big_to_save_is_refused()
    {
        var account = await ChequingAsync();

        ImportLayout Layout(int columnCount, string signature) => new()
        {
            HasHeader = true,
            ColumnCount = columnCount,
            DateColumn = 0,
            DescriptionColumns = new List<int> { 1 },
            AmountColumn = 2,
            Signature = signature,
        };

        foreach (var layout in new[]
                 {
                     Layout(3, new string('a', ImportLimits.MaxSignatureLength + 1)),
                     Layout(ImportLimits.MaxColumns + 1, "a"),
                 })
        {
            var response = await BankFiles.PostImportAsync(
                Client, new ImportRequest { AccountId = account.Id, Layout = layout, Rows = new List<ImportRowDecision>() });

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(ImportMessages.BadRows, await MessageOf(response));
        }

        var fine = await BankFiles.PostImportAsync(Client, new ImportRequest
        {
            AccountId = account.Id,
            Layout = Layout(ImportLimits.MaxColumns, new string('a', ImportLimits.MaxSignatureLength)),
            Rows = new List<ImportRowDecision>(),
        });

        Assert.Equal(HttpStatusCode.OK, fine.StatusCode);
    }

    [Fact]
    public async Task Logs_hold_counts_and_never_what_the_file_said()
    {
        var account = await ChequingAsync();
        await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));

        await BankFiles.ReadAndImportAsync(Client, account.Id, BankFiles.Chequing);

        var logged = Fixture.Logs.Entries(ImportEndpoints.LogCategory);
        Assert.Equal(2, logged.Count);
        Assert.Contains(logged, e => e.Message.StartsWith("Import read: 5 rows", StringComparison.Ordinal));
        Assert.Contains(logged, e => e.Message.StartsWith("Import saved: 2 added", StringComparison.Ordinal));

        foreach (var secret in new[]
                 {
                     "TIM HORTONS", "Tim Hortons", "LOBLAWS", "Loblaws", "ROGERS", "Rogers", "PAYROLL",
                     "84.12", "2150", "statement.csv",
                 })
        {
            Assert.DoesNotContain(Fixture.Logs.All(), e => e.Message.Contains(secret, StringComparison.Ordinal));
        }
    }
}
