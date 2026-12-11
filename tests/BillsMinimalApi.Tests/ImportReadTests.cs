using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Reading a file: it is sorted against your bills, spending and history, and
/// nothing is stored.
/// </summary>
public sealed class ImportReadTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private async Task<string?> MessageOf(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<string>();

    [Fact]
    public async Task The_spending_of_a_bill_an_import_paid_is_not_offered_to_a_later_file()
    {
        Fixture.Clock.Set(D(2026, 12, 15));
        var chequing = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var card = await Fixture.CreateAccountAsync("TD Visa", AccountKind.CreditCard);
        await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));
        await BankFiles.ReadAndImportAsync(Client, chequing.Id, BankFiles.Chequing);

        var reading = await BankFiles.ReadAsync(Client, card.Id, BankFiles.Csv(
            "Date,Description,Amount",
            "12/15/2026,HARDWARE DEPOT TORONTO ON,85.00"));

        var row = Assert.Single(reading.Rows);
        Assert.Equal(ImportGroup.New, row.Group);
        Assert.Equal(ImportDecision.Add, row.Decision);
        Assert.Null(row.ExpenseId);
    }

    [Fact]
    public async Task A_file_is_sorted_against_your_bills_and_spending()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));
        var tim = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        Assert.Equal(new[] { 2, 3, 4, 5, 6 }, reading.Rows.Select(r => r.Line));
        Assert.Equal(
            new[] { ImportGroup.LeftOut, ImportGroup.Recorded, ImportGroup.New, ImportGroup.LeftOut, ImportGroup.Recorded },
            reading.Rows.Select(r => r.Group));
        Assert.Equal(
            new[] { ImportReasons.MoneyIn, "joined to Tim Hortons", string.Empty, ImportReasons.Transfer, "pays Rogers (due Dec 14)" },
            reading.Rows.Select(r => r.Reason));

        Assert.Equal(-2150m, reading.Rows[0].Amount);

        var joined = reading.Rows[1];
        Assert.Equal(ImportDecision.Join, joined.Decision);
        Assert.Equal(tim.Id, joined.ExpenseId);
        Assert.Equal(tim.Version, joined.MatchVersion);

        var added = reading.Rows[2];
        Assert.Equal(ImportDecision.Add, added.Decision);
        Assert.Equal(84.12m, added.Amount);
        Assert.Equal("Loblaws Toronto", added.StoreName);
        Assert.Equal(SpendingCategory.Other, added.Category);
        Assert.True(added.Paid);

        var paying = reading.Rows[4];
        Assert.Equal(ImportDecision.PayBill, paying.Decision);
        Assert.Equal(rogers.Id, paying.BillId);
        Assert.Equal(rogers.Version, paying.MatchVersion);

        Assert.Equal(0, reading.AlreadyImported);
        Assert.Empty(reading.Unreadable);
    }

    [Fact]
    public async Task The_first_file_of_an_account_is_shown_for_confirming()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        Assert.True(reading.NeedsConfirming);
        Assert.Equal("Date,Description,Amount", reading.Layout.Signature);
        Assert.Equal(2, reading.Layout.AmountColumn);
        Assert.True(reading.Layout.MoneyOutIsNegative);
        Assert.Equal(DateOrder.MonthDayYear, reading.Layout.DateOrder);
        Assert.Equal(new[] { "Date", "Description", "Amount" }, reading.Columns.Select(c => c.Header));
        Assert.Equal("12/01/2026", reading.Columns[0].Sample);
        Assert.Equal(5, reading.Sample.Count);
        Assert.Equal(D(2026, 12, 3), reading.Sample[1].Date);
        Assert.Equal("TIM HORTONS #1234 TORONTO ON", reading.Sample[1].Description);
        Assert.Equal(4.35m, reading.Sample[1].Amount);
    }

    [Fact]
    public async Task Reading_stores_nothing()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var rogers = await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14));
        await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3));

        await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        Assert.Empty(await Fixture.ReadBankRowsAsync());
        Assert.Single(await Fixture.ReadExpensesAsync());
        Assert.False((await Fixture.ReadEntityAsync(rogers.Id))!.Paid);
        Assert.Null((await Fixture.ReadAccountAsync(account.Id))!.Layout);
    }

    [Fact]
    public async Task Reading_brings_repeating_bills_up_to_date_first()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var november = await Fixture.CreateRepeatingBillAsync("Rogers", D(2026, 11, 14), paymentDue: 85m);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        // Catch-up made December's bill, which only then could the row pay.
        var series = await Fixture.ReadSeriesOfAsync(november.Id);
        var december = (await Fixture.ReadSeriesBillsAsync(series.Id)).Single(b => b.DueDate == D(2026, 12, 14));

        Assert.Equal(december.Id, reading.Rows[4].BillId);
    }

    [Fact]
    public async Task A_layout_sent_with_the_file_is_used()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var first = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);
        var dayFirst = first.Layout.WithRoles(first.Layout.Roles(), DateOrder.DayMonthYear, moneyOutIsNegative: true)!;

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing, dayFirst);

        Assert.True(reading.NeedsConfirming);
        Assert.Equal(DateOrder.DayMonthYear, reading.Layout.DateOrder);
        Assert.Equal(D(2026, 1, 12), reading.Rows[0].Date);

        // 12/14/2026 has no 14th month.
        Assert.Equal(new[] { 6 }, reading.Unreadable);
    }

    [Fact]
    public async Task Another_users_spending_and_bills_are_never_matched()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), client: Fixture.OtherClient);
        await Fixture.CreateBillAsync("Rogers", 85m, dueDate: D(2026, 12, 14), client: Fixture.OtherClient);

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        Assert.Equal(ImportGroup.New, reading.Rows[1].Group);
        Assert.Equal(ImportGroup.New, reading.Rows[4].Group);
    }

    [Fact]
    public async Task Another_users_account_is_not_found()
    {
        var theirs = await Fixture.CreateAccountAsync("Their Visa", client: Fixture.OtherClient);

        var response = await BankFiles.PostReadAsync(Client, theirs.Id, BankFiles.Chequing);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Signed_out_reads_are_refused()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        var response = await BankFiles.PostReadAsync(Fixture.AnonymousClient, account.Id, BankFiles.Chequing);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_file_that_is_not_a_bank_export_is_refused()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        var picture = await Client.PostAsync(
            Routes.ImportRead, BankFiles.Form(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00, 0x1A }, account.Id));
        var noDates = await BankFiles.PostReadAsync(Client, account.Id, BankFiles.Csv("Name,Amount", "COFFEE,4.35", "TEA,3.10"));

        Assert.Equal(HttpStatusCode.BadRequest, picture.StatusCode);
        Assert.Equal(ImportMessages.NoTable, await MessageOf(picture));
        Assert.Equal(HttpStatusCode.BadRequest, noDates.StatusCode);
        Assert.Equal(ImportMessages.NoTable, await MessageOf(noDates));
    }

    [Fact]
    public async Task A_file_over_1_MB_is_too_large()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var bytes = Enumerable.Repeat((byte)'a', (int)ImportLimits.MaxBytes + 1).ToArray();

        var response = await Client.PostAsync(Routes.ImportRead, BankFiles.Form(bytes, account.Id));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.TooLarge, await MessageOf(response));
    }

    [Fact]
    public async Task A_file_of_more_than_5000_rows_is_too_large()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var csv = new StringBuilder("Date,Description,Amount\n");

        for (var i = 0; i <= ImportLimits.MaxRows; i++)
        {
            csv.Append("12/01/2026,COFFEE,-4.35\n");
        }

        var response = await BankFiles.PostReadAsync(Client, account.Id, csv.ToString());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.TooLarge, await MessageOf(response));
    }

    // The route's cap: the file's limit plus room for the form around it.
    private const long RequestCap = ImportLimits.MaxBytes + 64 * 1024;

    /// <summary>A form built field by field, so a test can leave one out or
    /// send it malformed.</summary>
    private static MultipartFormDataContent FormOf(byte[]? file, string? accountId, string? layoutJson = null)
    {
        var form = new MultipartFormDataContent();

        if (file is not null)
        {
            form.Add(new ByteArrayContent(file), "file", "statement.csv");
        }

        if (accountId is not null)
        {
            form.Add(new StringContent(accountId), "accountId");
        }

        if (layoutJson is not null)
        {
            form.Add(new StringContent(layoutJson), "layout");
        }

        return form;
    }

    [Fact]
    public async Task A_body_over_the_cap_is_too_large_before_it_is_read()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var bytes = Enumerable.Repeat((byte)'a', (int)RequestCap).ToArray();

        var response = await Client.PostAsync(Routes.ImportRead, BankFiles.Form(bytes, account.Id));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.TooLarge, await MessageOf(response));
    }

    [Fact]
    public async Task A_declared_length_over_the_cap_is_refused_without_reading_the_body()
    {
        // A body that would be refused as no table if it were read, so
        // TooLarge can only come from the declared length.
        var body = new StringContent("not a form");
        body.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=xyz");
        body.Headers.ContentLength = RequestCap + 1;

        var response = await Client.PostAsync(Routes.ImportRead, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.TooLarge, await MessageOf(response));
    }

    [Fact]
    public async Task A_malformed_multipart_body_is_a_bad_request_not_an_error()
    {
        // A section with no Content-Disposition: the form reader cannot name it.
        var body = new StringContent("--xyz\r\nContent-Type: text/plain\r\n\r\nDate,Description\r\n--xyz--\r\n");
        body.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=xyz");

        var response = await Client.PostAsync(Routes.ImportRead, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.NoTable, await MessageOf(response));
    }

    [Fact]
    public async Task A_body_that_is_not_a_form_is_a_bad_request()
    {
        var response = await Client.PostAsJsonAsync(Routes.ImportRead, new { accountId = 1 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.NoTable, await MessageOf(response));
    }

    [Fact]
    public async Task A_layout_that_does_not_fit_the_file_is_refused()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var first = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);
        first.Layout.ColumnCount = 5;

        var response = await BankFiles.PostReadAsync(Client, account.Id, BankFiles.Chequing, first.Layout);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.NoTable, await MessageOf(response));
    }

    [Fact]
    public async Task A_layout_that_is_not_json_is_a_bad_request()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var bytes = Encoding.UTF8.GetBytes(BankFiles.Chequing);

        var response = await Client.PostAsync(
            Routes.ImportRead, FormOf(bytes, account.Id.ToString(), "{not json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.NoTable, await MessageOf(response));
    }

    [Fact]
    public async Task A_missing_file_is_a_bad_request()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        var response = await Client.PostAsync(Routes.ImportRead, FormOf(null, account.Id.ToString()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.NoTable, await MessageOf(response));
    }

    [Fact]
    public async Task An_empty_file_is_a_bad_request()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);

        var response = await Client.PostAsync(Routes.ImportRead, FormOf(Array.Empty<byte>(), account.Id.ToString()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(ImportMessages.NoTable, await MessageOf(response));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-1")]
    public async Task An_account_id_that_is_not_a_number_is_not_found(string accountId)
    {
        var bytes = Encoding.UTF8.GetBytes(BankFiles.Chequing);

        var response = await Client.PostAsync(Routes.ImportRead, FormOf(bytes, accountId));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_paid_bill_is_not_offered_as_a_match()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        await Fixture.CreateBillAsync("Rogers", 85m, paid: true, dueDate: D(2026, 12, 14));

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        Assert.NotEqual(ImportDecision.PayBill, reading.Rows[4].Decision);
        Assert.Null(reading.Rows[4].BillId);
    }

    [Fact]
    public async Task An_expense_a_bank_row_already_points_at_is_not_offered_as_a_match()
    {
        var account = await Fixture.CreateAccountAsync("Chequing", AccountKind.Chequing);
        var tim = await Fixture.CreateExpenseAsync("Tim Hortons", 4.35m, D(2026, 12, 3), SpendingCategory.Dining);

        await Fixture.SaveBankRowsAsync(new BankRow
        {
            OwnerId = Fixture.OwnerId,
            AccountId = account.Id,
            Date = D(2026, 11, 30),
            Amount = 4.35m,
            Description = "TIM HORTONS #1234 TORONTO ON",
            Key = "TIM HORTONS TORONTO",
            Fingerprint = new string('c', 64),
            Outcome = BankRowOutcome.Added,
            ExpenseId = tim.Id,
        });

        var reading = await BankFiles.ReadAsync(Client, account.Id, BankFiles.Chequing);

        Assert.NotEqual(ImportDecision.Join, reading.Rows[1].Decision);
        Assert.NotEqual(tim.Id, reading.Rows[1].ExpenseId);
        Assert.Equal(ImportGroup.New, reading.Rows[1].Group);
    }
}
