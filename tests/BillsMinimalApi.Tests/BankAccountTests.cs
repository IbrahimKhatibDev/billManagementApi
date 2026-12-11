using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Bank accounts: a name of your choosing, unique among yours ignoring case,
/// and whether it is chequing or a card. Deleting one deletes its imported-row
/// records and nothing else.
/// </summary>
public sealed class BankAccountTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private async Task<string?> MessageOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<string>();

    [Fact]
    public async Task An_account_is_created_with_its_name_trimmed_and_no_layout()
    {
        var response = await Client.PostAsJsonAsync(
            Routes.BankAccounts, new BankAccountDto { Name = "  TD Visa  ", Kind = AccountKind.CreditCard });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var account = (await response.Content.ReadFromJsonAsync<BankAccountDto>())!;

        Assert.Equal("TD Visa", account.Name);
        Assert.Equal(AccountKind.CreditCard, account.Kind);
        Assert.False(account.HasLayout);
        Assert.Equal(1, account.Version);

        var stored = (await Fixture.ReadAccountAsync(account.Id))!;
        Assert.Equal(Fixture.OwnerId, stored.OwnerId);
        Assert.Null(stored.Layout);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_empty_name_is_refused(string name)
    {
        var response = await Client.PostAsJsonAsync(Routes.BankAccounts, new BankAccountDto { Name = name });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.BadName, await MessageOf(response));
    }

    [Fact]
    public async Task A_name_of_61_characters_is_refused_and_60_is_kept()
    {
        var tooLong = await Client.PostAsJsonAsync(Routes.BankAccounts, new BankAccountDto { Name = new string('a', 61) });
        var longest = await Client.PostAsJsonAsync(Routes.BankAccounts, new BankAccountDto { Name = new string('a', 60) });

        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.Created, longest.StatusCode);
    }

    [Fact]
    public async Task A_kind_that_is_not_chequing_or_a_card_is_refused()
    {
        var response = await Client.PostAsJsonAsync(Routes.BankAccounts, new { name = "Savings", kind = 7 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.BadKind, await MessageOf(response));
    }

    [Fact]
    public async Task A_name_you_already_use_is_taken_ignoring_case()
    {
        await Fixture.CreateAccountAsync("TD Visa");

        var response = await Client.PostAsJsonAsync(
            Routes.BankAccounts, new BankAccountDto { Name = "td visa", Kind = AccountKind.Chequing });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ImportMessages.NameTaken, await MessageOf(response));
    }

    [Fact]
    public async Task Another_user_may_use_the_same_name()
    {
        await Fixture.CreateAccountAsync("TD Visa", client: Fixture.OtherClient);

        var mine = await Fixture.CreateAccountAsync("TD Visa");

        Assert.Equal("TD Visa", mine.Name);
    }

    [Fact]
    public async Task Accounts_are_listed_by_name()
    {
        await Fixture.CreateAccountAsync("TD Visa");
        await Fixture.CreateAccountAsync("chequing", AccountKind.Chequing);
        await Fixture.CreateAccountAsync("Amex");

        var accounts = (await Client.GetFromJsonAsync<List<BankAccountDto>>(Routes.BankAccounts))!;

        Assert.Equal(new[] { "Amex", "chequing", "TD Visa" }, accounts.Select(a => a.Name));
    }

    [Fact]
    public async Task An_account_can_be_renamed_and_its_kind_changed()
    {
        var account = await Fixture.CreateAccountAsync("TD Visa");

        var response = await Client.PutAsJsonAsync(
            $"{Routes.BankAccounts}/{account.Id}",
            new BankAccountDto { Name = "Everyday", Kind = AccountKind.Chequing, Version = account.Version });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var changed = (await response.Content.ReadFromJsonAsync<BankAccountDto>())!;

        Assert.Equal("Everyday", changed.Name);
        Assert.Equal(AccountKind.Chequing, changed.Kind);
        Assert.Equal(2, changed.Version);
    }

    [Fact]
    public async Task An_account_keeps_its_own_name_in_another_case()
    {
        var account = await Fixture.CreateAccountAsync("TD Visa");

        var response = await Client.PutAsJsonAsync(
            $"{Routes.BankAccounts}/{account.Id}",
            new BankAccountDto { Name = "TD VISA", Kind = account.Kind, Version = account.Version });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Renaming_to_a_name_you_already_use_is_taken()
    {
        await Fixture.CreateAccountAsync("Amex");
        var account = await Fixture.CreateAccountAsync("TD Visa");

        var response = await Client.PutAsJsonAsync(
            $"{Routes.BankAccounts}/{account.Id}",
            new BankAccountDto { Name = "AMEX", Kind = account.Kind, Version = account.Version });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ImportMessages.NameTaken, await MessageOf(response));
    }

    [Fact]
    public async Task A_stale_version_is_refused()
    {
        var account = await Fixture.CreateAccountAsync("TD Visa");
        var stale = new BankAccountDto { Name = "Visa", Kind = account.Kind, Version = account.Version };

        (await Client.PutAsJsonAsync($"{Routes.BankAccounts}/{account.Id}", stale)).EnsureSuccessStatusCode();
        var response = await Client.PutAsJsonAsync($"{Routes.BankAccounts}/{account.Id}", stale);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(BillMessages.Changed, await MessageOf(response));
    }

    [Fact]
    public async Task Deleting_an_account_deletes_its_rows_and_keeps_expenses_and_paid_bills()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var expense = await Fixture.CreateExpenseAsync("Loblaws", 84.12m, D(2026, 12, 4));
        var bill = await Fixture.CreateBillAsync("Rogers", 85m, paid: true, dueDate: D(2026, 12, 14));

        await Fixture.SaveBankRowsAsync(
            new BankRow
            {
                OwnerId = Fixture.OwnerId,
                AccountId = account.Id,
                Date = D(2026, 12, 4),
                Amount = 84.12m,
                Description = "LOBLAWS 1029 TORONTO ON",
                Key = "LOBLAWS TORONTO",
                Fingerprint = new string('a', 64),
                Outcome = BankRowOutcome.Added,
                ExpenseId = expense.Id,
            },
            new BankRow
            {
                OwnerId = Fixture.OwnerId,
                AccountId = account.Id,
                Date = D(2026, 12, 14),
                Amount = 85m,
                Description = "BILL PAYMENT ROGERS",
                Key = "BILL PAYMENT",
                Fingerprint = new string('b', 64),
                Outcome = BankRowOutcome.PaidBill,
                BillId = bill.Id,
            });

        var response = await Client.DeleteAsync($"{Routes.BankAccounts}/{account.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(await Fixture.ReadAccountAsync(account.Id));
        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.Contains(await Fixture.ReadExpensesAsync(), e => e.Id == expense.Id);
        Assert.True((await Fixture.ReadEntityAsync(bill.Id))!.Paid);
        Assert.NotNull(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Deleting_an_expense_leaves_its_bank_row_without_one()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var expense = await Fixture.CreateExpenseAsync("Loblaws", 84.12m, D(2026, 12, 4));

        await Fixture.SaveBankRowsAsync(new BankRow
        {
            OwnerId = Fixture.OwnerId,
            AccountId = account.Id,
            Date = D(2026, 12, 4),
            Amount = 84.12m,
            Description = "LOBLAWS 1029 TORONTO ON",
            Key = "LOBLAWS TORONTO",
            Fingerprint = new string('a', 64),
            Outcome = BankRowOutcome.Added,
            ExpenseId = expense.Id,
        });

        (await Client.DeleteAsync($"{Routes.Expenses}/{expense.Id}")).EnsureSuccessStatusCode();

        var row = Assert.Single(await Fixture.ReadBankRowsAsync());
        Assert.Null(row.ExpenseId);
        Assert.Equal(BankRowOutcome.Added, row.Outcome);
    }

    [Fact]
    public async Task Another_users_account_is_not_listed_and_cannot_be_changed_or_deleted()
    {
        var theirs = await Fixture.CreateAccountAsync("Their Visa", client: Fixture.OtherClient);

        var listed = (await Client.GetFromJsonAsync<List<BankAccountDto>>(Routes.BankAccounts))!;
        var put = await Client.PutAsJsonAsync(
            $"{Routes.BankAccounts}/{theirs.Id}",
            new BankAccountDto { Name = "Mine now", Kind = AccountKind.Chequing, Version = theirs.Version });
        var delete = await Client.DeleteAsync($"{Routes.BankAccounts}/{theirs.Id}");

        Assert.Empty(listed);
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal("Their Visa", (await Fixture.ReadAccountAsync(theirs.Id))!.Name);
    }
}
