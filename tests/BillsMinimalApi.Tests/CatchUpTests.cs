using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Repeating;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Catch-up: any GET on bills or spending first brings the user's series up to
/// date. The clock is set per test, so "today" is a day each test names.
/// </summary>
public sealed class CatchUpTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private async Task<long> SeriesIdOfAsync(long billId) => (await Fixture.ReadSeriesOfAsync(billId)).Id;

    /// <summary>Any read catches up; the bill list is the one used here.</summary>
    private Task ReadAsync(HttpClient? client = null) => Fixture.GetPageAsync(client: client);

    private async Task<BillDto> GetAsync(long id) =>
        (await Client.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{id}"))!;

    [Fact]
    public async Task Missed_bills_and_the_next_one_are_made_on_the_next_read()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 9, 23), paymentDue: 1850m);
        var seriesId = await SeriesIdOfAsync(first.Id);

        await ReadAsync();

        var bills = await Fixture.ReadSeriesBillsAsync(seriesId);
        Assert.Equal(
            new[] { D(2026, 9, 23), D(2026, 10, 23), D(2026, 11, 23), D(2026, 12, 23) },
            bills.Select(b => b.DueDate));
        Assert.All(bills, b =>
        {
            Assert.Equal("Rent", b.PayeeName);
            Assert.Equal(1850m, b.PaymentDue);
            Assert.False(b.Paid);
        });
        Assert.Equal(D(2026, 12, 23), (await Fixture.ReadSeriesOfAsync(first.Id)).LastDueDate);
    }

    [Fact]
    public async Task A_second_read_makes_nothing_more()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 9, 23));

        await ReadAsync();
        await ReadAsync();

        Assert.Equal(4, (await Fixture.ReadSeriesBillsAsync(await SeriesIdOfAsync(first.Id))).Count);
    }

    [Fact]
    public async Task The_next_bill_appears_when_the_upcoming_one_falls_due()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Phone", D(2026, 12, 20));
        var seriesId = await SeriesIdOfAsync(first.Id);

        await ReadAsync();
        Assert.Single(await Fixture.ReadSeriesBillsAsync(seriesId));

        Fixture.Clock.Set(D(2026, 12, 20));
        await ReadAsync();

        Assert.Equal(
            new[] { D(2026, 12, 20), D(2027, 1, 20) },
            (await Fixture.ReadSeriesBillsAsync(seriesId)).Select(b => b.DueDate));
    }

    [Fact]
    public async Task A_bill_that_pays_itself_is_paid_on_its_due_date_with_spending_dated_then()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var bill = await Fixture.CreateRepeatingBillAsync("Internet", D(2026, 12, 15), paysItself: true, paymentDue: 75m);
        var seriesId = await SeriesIdOfAsync(bill.Id);

        Fixture.Clock.Set(D(2026, 12, 18));
        await ReadAsync();

        var bills = await Fixture.ReadSeriesBillsAsync(seriesId);
        Assert.True(bills[0].Paid);
        Assert.False(bills[1].Paid);
        Assert.Equal(D(2027, 1, 15), bills[1].DueDate);

        var expense = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.Equal(D(2026, 12, 15), expense.Date);
        Assert.True(expense.Paid);
        Assert.Equal(75m, expense.Total);
    }

    [Fact]
    public async Task An_autopaid_bill_you_unpay_stays_unpaid()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var bill = await Fixture.CreateRepeatingBillAsync("Internet", D(2026, 12, 15), paysItself: true);
        Fixture.Clock.Set(D(2026, 12, 18));
        await ReadAsync();

        var paid = await GetAsync(bill.Id);
        paid.Paid = false;
        (await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", paid)).EnsureSuccessStatusCode();

        // A later day, so catch-up really runs again: AutoPaidThrough (18th) is
        // before today, and only its guard keeps the bill unpaid.
        Fixture.Clock.Set(D(2026, 12, 19));
        await ReadAsync();

        Assert.False((await Fixture.ReadEntityAsync(bill.Id))!.Paid);
    }

    [Fact]
    public async Task Backfill_in_a_series_that_pays_itself_creates_paid_bills_and_leaves_the_late_start_alone()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Netflix", D(2026, 9, 23), paysItself: true, paymentDue: 16.99m);
        var seriesId = await SeriesIdOfAsync(first.Id);

        await ReadAsync();

        var bills = await Fixture.ReadSeriesBillsAsync(seriesId);
        Assert.Equal(new[] { false, true, true, false }, bills.Select(b => b.Paid));
        Assert.Equal(D(2026, 10, 23), (await Fixture.ReadExpenseForBillAsync(bills[1].Id))!.Date);
        Assert.Equal(D(2026, 11, 23), (await Fixture.ReadExpenseForBillAsync(bills[2].Id))!.Date);
        Assert.Null(await Fixture.ReadExpenseForBillAsync(bills[0].Id));
    }

    [Fact]
    public async Task Turning_pays_itself_on_later_leaves_late_bills_alone()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Hydro", D(2026, 9, 23));
        var seriesId = await SeriesIdOfAsync(first.Id);
        await ReadAsync();

        var current = await GetAsync(first.Id);
        var turnedOn = await Client.PutAsJsonAsync(Routes.Repeat(first.Id), new RepeatRequest
        {
            Unit = RepeatUnit.Month,
            Every = 1,
            PaysItself = true,
            Version = current.Repeat!.Version,
        });
        turnedOn.EnsureSuccessStatusCode();

        Fixture.Clock.Set(D(2026, 12, 23));
        await ReadAsync();

        var bills = await Fixture.ReadSeriesBillsAsync(seriesId);
        Assert.Equal(
            new[] { D(2026, 9, 23), D(2026, 10, 23), D(2026, 11, 23), D(2026, 12, 23), D(2027, 1, 23) },
            bills.Select(b => b.DueDate));
        Assert.Equal(new[] { false, false, false, true, false }, bills.Select(b => b.Paid));
    }

    [Fact]
    public async Task A_deleted_bill_does_not_come_back()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Gym", D(2026, 11, 20));
        var seriesId = await SeriesIdOfAsync(first.Id);
        await ReadAsync();

        var december = (await Fixture.ReadSeriesBillsAsync(seriesId)).Single(b => b.DueDate == D(2026, 12, 20));
        (await Client.DeleteAsync($"{Routes.Bills}/{december.Id}")).EnsureSuccessStatusCode();

        Fixture.Clock.Set(D(2026, 12, 21));
        await ReadAsync();

        Assert.Equal(
            new[] { D(2026, 11, 20), D(2027, 1, 20) },
            (await Fixture.ReadSeriesBillsAsync(seriesId)).Select(b => b.DueDate));
    }

    [Fact]
    public async Task New_bills_copy_the_most_recent_one()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 11, 20), paymentDue: 1850m);
        var seriesId = await SeriesIdOfAsync(first.Id);
        await ReadAsync();

        var december = (await Fixture.ReadSeriesBillsAsync(seriesId)).Single(b => b.DueDate == D(2026, 12, 20));
        var dto = await GetAsync(december.Id);
        dto.PayeeName = "Rent (new lease)";
        dto.PaymentDue = 1925m;
        dto.Category = SpendingCategory.Housing;
        (await Client.PutAsJsonAsync($"{Routes.Bills}/{dto.Id}", dto)).EnsureSuccessStatusCode();

        Fixture.Clock.Set(D(2026, 12, 21));
        await ReadAsync();

        var january = (await Fixture.ReadSeriesBillsAsync(seriesId)).Single(b => b.DueDate == D(2027, 1, 20));
        Assert.Equal("Rent (new lease)", january.PayeeName);
        Assert.Equal(1925m, january.PaymentDue);
        Assert.Equal(SpendingCategory.Housing, january.Category);
    }

    [Fact]
    public async Task A_date_already_holding_a_moved_bill_is_skipped()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 11, 20));
        var seriesId = await SeriesIdOfAsync(first.Id);
        await ReadAsync();

        // November is not the latest bill, so moving it onto 20 January moves
        // only it — and 20 January is the series' next date.
        var november = await GetAsync(first.Id);
        november.DueDate = D(2027, 1, 20);
        (await Client.PutAsJsonAsync($"{Routes.Bills}/{november.Id}", november)).EnsureSuccessStatusCode();

        Fixture.Clock.Set(D(2026, 12, 21));
        await ReadAsync();

        Assert.Equal(
            new[] { D(2026, 12, 20), D(2027, 1, 20) },
            (await Fixture.ReadSeriesBillsAsync(seriesId)).Select(b => b.DueDate));
        Assert.Equal(D(2027, 1, 20), (await Fixture.ReadSeriesOfAsync(first.Id)).LastDueDate);

        Fixture.Clock.Set(D(2027, 1, 21));
        await ReadAsync();

        Assert.Contains(D(2027, 2, 20), (await Fixture.ReadSeriesBillsAsync(seriesId)).Select(b => b.DueDate));
    }

    [Fact]
    public async Task Parallel_reads_make_each_bill_once()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 9, 23));

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Client.GetAsync(Routes.Bills)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(4, (await Fixture.ReadSeriesBillsAsync(await SeriesIdOfAsync(first.Id))).Count);

        // Without the lock the losers fail on the unique index or the series
        // token, are logged, and still answer 200 — so the count alone cannot
        // tell. Nothing logged means every catch-up ran cleanly, one at a time.
        Assert.Empty(Fixture.Logs.From<CatchUpFilter>());
    }

    [Fact]
    public async Task One_users_read_never_touches_another_users_series()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var theirs = await Fixture.CreateRepeatingBillAsync("Theirs", D(2026, 9, 23), client: Fixture.OtherClient);
        var seriesId = await SeriesIdOfAsync(theirs.Id);

        await ReadAsync();
        Assert.Single(await Fixture.ReadSeriesBillsAsync(seriesId));

        await ReadAsync(Fixture.OtherClient);
        Assert.Equal(4, (await Fixture.ReadSeriesBillsAsync(seriesId)).Count);
    }

    [Fact]
    public async Task A_card_charged_bill_that_pays_itself_stays_pending_until_cleared()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var bill = await Fixture.CreateRepeatingBillAsync("Spotify", D(2026, 12, 15), paysItself: true, chargedToCard: true);

        Fixture.Clock.Set(D(2026, 12, 16));
        await ReadAsync();

        var expense = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        Assert.False(expense.Paid);

        var cleared = await Client.PostAsJsonAsync(Routes.ExpensesPaid, new MarkPaidRequest { Ids = { expense.Id } });
        cleared.EnsureSuccessStatusCode();
        await ReadAsync();

        Assert.True((await Fixture.ReadExpenseForBillAsync(bill.Id))!.Paid);
    }

    [Fact]
    public async Task Reading_spending_catches_up_too()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 9, 23));

        await Fixture.GetExpensesAsync();

        Assert.Equal(4, (await Fixture.ReadSeriesBillsAsync(await SeriesIdOfAsync(first.Id))).Count);
    }

    [Fact]
    public async Task A_stopped_series_makes_nothing()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 9, 23));
        (await Client.DeleteAsync(Routes.Repeat(first.Id))).EnsureSuccessStatusCode();

        await ReadAsync();

        Assert.Single(await Fixture.ReadSeriesBillsAsync(await SeriesIdOfAsync(first.Id)));
    }

    [Fact]
    public async Task A_series_with_no_bills_left_is_stopped()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var first = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 9, 23));
        var seriesId = await SeriesIdOfAsync(first.Id);
        await Fixture.ExecuteSqlAsync($"DELETE FROM \"Bills\" WHERE \"SeriesId\" = {seriesId}");

        await ReadAsync();

        var stopped = await Fixture.QueryScalarAsync<bool>(
            $"SELECT \"Stopped\" AS \"Value\" FROM \"BillSeries\" WHERE \"Id\" = {seriesId}");
        Assert.True(stopped);
        Assert.Empty(await Fixture.ReadSeriesBillsAsync(seriesId));
    }

    [Fact]
    public async Task A_bill_open_before_it_paid_itself_cannot_be_saved_over()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var bill = await Fixture.CreateRepeatingBillAsync("Internet", D(2026, 12, 15), paysItself: true);
        var stale = await GetAsync(bill.Id);

        Fixture.Clock.Set(D(2026, 12, 16));
        await ReadAsync();

        stale.Paid = false;
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", stale);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(BillMessages.Changed, await response.Content.ReadFromJsonAsync<string>());
        Assert.True((await Fixture.ReadEntityAsync(bill.Id))!.Paid);
    }

    [Fact]
    public async Task A_read_still_answers_when_catch_up_fails()
    {
        // The year after 9999 does not exist, so building the bill after
        // 10 December 9999 throws inside catch-up; the schema's checks leave no
        // gentler way to fail it. Creating the bill needs its next date to
        // exist, so it is made a month earlier and the clock moved on.
        Fixture.Clock.Set(new DateTime(9999, 11, 20, 0, 0, 0, DateTimeKind.Utc));
        var bill = await Fixture.CreateRepeatingBillAsync("Zebra Holdings", new DateTime(9999, 11, 10, 0, 0, 0, DateTimeKind.Utc));

        Fixture.Clock.Set(new DateTime(9999, 12, 20, 0, 0, 0, DateTimeKind.Utc));
        var response = await Client.GetAsync(Routes.Bills);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains($"\"id\":{bill.Id}", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        var logged = Assert.Single(Fixture.Logs.From<CatchUpFilter>());
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Error, logged.Level);
        Assert.Equal("Catching up repeating bills failed; answering the read without it.", logged.Message);
        Assert.DoesNotContain(Fixture.Logs.All(), e =>
            e.Message.Contains("Zebra", StringComparison.OrdinalIgnoreCase)
            || e.Exception?.Message.Contains("Zebra", StringComparison.OrdinalIgnoreCase) == true);
    }
}
