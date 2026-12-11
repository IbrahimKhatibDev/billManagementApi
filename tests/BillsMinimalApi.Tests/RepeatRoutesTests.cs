using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Starting, changing and stopping a series through the routes. Every test puts
/// the app on 10 December 2026 and keeps its series ahead of that day or
/// stopped, so catch-up — which runs before any GET — has nothing to do.
/// </summary>
public sealed class RepeatRoutesTests(PostgresApiFixture fixture) : ApiTestBase(fixture)
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Today = D(2026, 12, 10);

    private async Task<BillDto> GetAsync(long id) =>
        (await Client.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{id}"))!;

    private Task<HttpResponseMessage> PutRepeatAsync(long id, RepeatUnit unit, int every, bool paysItself = false, int? version = null) =>
        Client.PutAsJsonAsync(Routes.Repeat(id), new RepeatRequest
        {
            Unit = unit,
            Every = every,
            PaysItself = paysItself,
            Version = version,
        });

    [Fact]
    public async Task Posting_a_bill_with_a_schedule_starts_a_series()
    {
        Fixture.Clock.Set(Today);

        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1), paysItself: true);

        Assert.NotNull(bill.Repeat);
        Assert.Equal(RepeatUnit.Month, bill.Repeat!.Unit);
        Assert.Equal(1, bill.Repeat.Every);
        Assert.True(bill.Repeat.PaysItself);
        Assert.Equal(D(2027, 2, 1), bill.Repeat.NextDueDate);
        Assert.Equal(1, bill.Repeat.Version);

        var series = await Fixture.ReadSeriesOfAsync(bill.Id);
        Assert.Equal(1, series.AnchorDay);
        Assert.Equal(D(2027, 1, 1), series.LastDueDate);
        Assert.Equal(D(2026, 12, 9), series.AutoPaidThrough);
        Assert.Equal(Fixture.PersonalSpaceId, series.SpaceId);
        Assert.Equal(Fixture.OwnerId, series.PaidByUserId);
    }

    [Fact]
    public async Task An_invalid_schedule_is_refused()
    {
        Fixture.Clock.Set(Today);

        var posted = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Gym",
            DueDate = D(2027, 1, 1),
            PaymentDue = 25m,
            Repeat = new BillRepeat { Unit = RepeatUnit.Week, Every = 5 },
        });

        Assert.Equal(HttpStatusCode.BadRequest, posted.StatusCode);
        Assert.Equal(BillMessages.InvalidSchedule, await posted.Content.ReadFromJsonAsync<string>());

        var plain = await Fixture.CreateBillAsync("Gym", dueDate: D(2027, 1, 1));
        var put = await PutRepeatAsync(plain.Id, RepeatUnit.Month, 13);

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Equal(BillMessages.InvalidSchedule, await put.Content.ReadFromJsonAsync<string>());
    }

    [Fact]
    public async Task A_series_cannot_start_more_than_a_year_back()
    {
        Fixture.Clock.Set(Today);

        var tooOld = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Rent",
            DueDate = D(2025, 12, 9),
            PaymentDue = 1850m,
            Repeat = new BillRepeat { Unit = RepeatUnit.Month, Every = 1 },
        });

        Assert.Equal(HttpStatusCode.BadRequest, tooOld.StatusCode);
        Assert.Equal(BillMessages.TooOld, await tooOld.Content.ReadFromJsonAsync<string>());

        var plain = await Fixture.CreateBillAsync("Rent", dueDate: D(2025, 12, 9));
        var put = await PutRepeatAsync(plain.Id, RepeatUnit.Month, 1);

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Equal(BillMessages.TooOld, await put.Content.ReadFromJsonAsync<string>());

        var justInTime = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Rent",
            DueDate = D(2025, 12, 10),
            PaymentDue = 1850m,
            Repeat = new BillRepeat { Unit = RepeatUnit.Month, Every = 1 },
        });

        Assert.Equal(HttpStatusCode.Created, justInTime.StatusCode);
    }

    // A series whose next date would fall after 31 December 9999 cannot be
    // mapped, and a stored row that cannot be mapped breaks every read of the
    // bills. So each route refuses one before it saves anything.

    [Fact]
    public async Task Posting_a_series_whose_next_date_cannot_exist_is_refused()
    {
        Fixture.Clock.Set(Today);

        var response = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Rent",
            DueDate = D(9999, 12, 10),
            PaymentDue = 1850m,
            Repeat = new BillRepeat { Unit = RepeatUnit.Month, Every = 1 },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(BillMessages.TooFarAhead, await response.Content.ReadFromJsonAsync<string>());
        Assert.Equal(0, await Fixture.QueryScalarAsync<int>("SELECT COUNT(*)::int AS \"Value\" FROM \"Bills\""));
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync(Routes.Bills)).StatusCode);
    }

    [Fact]
    public async Task Making_a_bill_repeat_when_its_next_date_cannot_exist_is_refused()
    {
        Fixture.Clock.Set(Today);
        var plain = await Fixture.CreateBillAsync("Rent", dueDate: D(9999, 12, 10));

        var response = await PutRepeatAsync(plain.Id, RepeatUnit.Month, 1);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(BillMessages.TooFarAhead, await response.Content.ReadFromJsonAsync<string>());
        Assert.Equal(0, await Fixture.QueryScalarAsync<int>("SELECT COUNT(*)::int AS \"Value\" FROM \"BillSeries\""));
        Assert.Null((await GetAsync(plain.Id)).Repeat);
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync(Routes.Bills)).StatusCode);
    }

    [Fact]
    public async Task Changing_a_running_series_to_one_whose_next_date_cannot_exist_is_refused()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(9999, 6, 10), unit: RepeatUnit.Month, every: 1);

        // From June, every 12 months would land in June 10000.
        var response = await PutRepeatAsync(bill.Id, RepeatUnit.Month, 12, version: bill.Repeat!.Version);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(BillMessages.TooFarAhead, await response.Content.ReadFromJsonAsync<string>());

        var after = await GetAsync(bill.Id);
        Assert.Equal(1, after.Repeat!.Every);
        Assert.Equal(bill.Repeat.Version, after.Repeat.Version);
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync(Routes.Bills)).StatusCode);
    }

    [Fact]
    public async Task Moving_the_latest_bill_to_a_date_whose_next_cannot_exist_is_refused()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));
        var before = await Fixture.ReadSeriesOfAsync(bill.Id);

        bill.DueDate = D(9999, 12, 10);
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(BillMessages.TooFarAhead, await response.Content.ReadFromJsonAsync<string>());

        var stored = (await Fixture.ReadEntityAsync(bill.Id))!;
        Assert.Equal(D(2027, 1, 1), stored.DueDate);
        Assert.Equal(bill.Version, stored.Version);

        var series = await Fixture.ReadSeriesOfAsync(bill.Id);
        Assert.Equal(D(2027, 1, 1), series.LastDueDate);
        Assert.Equal(before.AnchorDay, series.AnchorDay);
        Assert.Equal(before.Version, series.Version);
        Assert.Equal(HttpStatusCode.OK, (await Client.GetAsync(Routes.Bills)).StatusCode);
    }

    [Fact]
    public async Task Putting_a_schedule_on_a_bill_starts_a_series()
    {
        Fixture.Clock.Set(Today);
        var plain = await Fixture.CreateBillAsync("Gym", dueDate: D(2027, 1, 15));

        var response = await PutRepeatAsync(plain.Id, RepeatUnit.Week, 2);

        response.EnsureSuccessStatusCode();
        var bill = (await response.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(RepeatUnit.Week, bill.Repeat!.Unit);
        Assert.Equal(2, bill.Repeat.Every);
        Assert.Equal(D(2027, 1, 29), bill.Repeat.NextDueDate);
        Assert.Equal(plain.Version + 1, bill.Version);
    }

    [Fact]
    public async Task Changing_a_series_needs_its_current_version()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));

        var stale = await PutRepeatAsync(bill.Id, RepeatUnit.Month, 3, version: 999);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(BillMessages.Changed, await stale.Content.ReadFromJsonAsync<string>());

        var missing = await PutRepeatAsync(bill.Id, RepeatUnit.Month, 3, version: null);
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);

        var current = await PutRepeatAsync(bill.Id, RepeatUnit.Month, 3, paysItself: true, version: bill.Repeat!.Version);
        current.EnsureSuccessStatusCode();

        var changed = (await current.Content.ReadFromJsonAsync<BillDto>())!.Repeat!;
        Assert.Equal(3, changed.Every);
        Assert.True(changed.PaysItself);
        Assert.Equal(D(2027, 4, 1), changed.NextDueDate);
        Assert.Equal(bill.Repeat.Version + 1, changed.Version);
    }

    [Fact]
    public async Task Stopping_removes_the_unpaid_bills_ahead_and_keeps_the_rest()
    {
        Fixture.Clock.Set(Today);
        var paid = await Fixture.CreateRepeatingBillAsync("Rent", D(2026, 11, 1), paid: true);
        var seriesId = (await Fixture.ReadSeriesOfAsync(paid.Id)).Id;

        var late = await Fixture.CreateBillAsync("Rent", dueDate: D(2026, 12, 1));
        var ahead = await Fixture.CreateBillAsync("Rent", dueDate: D(2027, 1, 1));
        await Fixture.AddToSeriesAsync(late.Id, seriesId);
        await Fixture.AddToSeriesAsync(ahead.Id, seriesId);
        await Fixture.SetLastDueDateAsync(seriesId, D(2027, 1, 1));

        var response = await Client.DeleteAsync(Routes.Repeat(late.Id));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.True((await Fixture.ReadSeriesOfAsync(paid.Id)).Stopped);
        Assert.Equal(
            new[] { paid.Id, late.Id },
            (await Fixture.ReadSeriesBillsAsync(seriesId)).Select(b => b.Id));
        Assert.Null((await GetAsync(paid.Id)).Repeat);
    }

    [Fact]
    public async Task Stopping_twice_is_fine()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1), paid: true);

        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync(Routes.Repeat(bill.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync(Routes.Repeat(bill.Id))).StatusCode);
    }

    [Fact]
    public async Task A_bill_from_a_stopped_series_can_repeat_again()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1), paid: true);
        var first = await Fixture.ReadSeriesOfAsync(bill.Id);
        await Client.DeleteAsync(Routes.Repeat(bill.Id));

        var response = await PutRepeatAsync(bill.Id, RepeatUnit.Month, 1);

        response.EnsureSuccessStatusCode();
        Assert.NotNull((await response.Content.ReadFromJsonAsync<BillDto>())!.Repeat);
        Assert.NotEqual(first.Id, (await Fixture.ReadSeriesOfAsync(bill.Id)).Id);
    }

    [Fact]
    public async Task Moving_the_latest_bill_moves_the_series()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));

        bill.DueDate = D(2027, 1, 5);
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);

        response.EnsureSuccessStatusCode();
        var series = await Fixture.ReadSeriesOfAsync(bill.Id);
        Assert.Equal(D(2027, 1, 5), series.LastDueDate);
        Assert.Equal(5, series.AnchorDay);
        Assert.Equal(D(2027, 2, 5), (await GetAsync(bill.Id)).Repeat!.NextDueDate);
    }

    [Fact]
    public async Task Moving_an_older_bill_moves_only_that_bill()
    {
        Fixture.Clock.Set(Today);
        var latest = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));
        var seriesId = (await Fixture.ReadSeriesOfAsync(latest.Id)).Id;
        var older = await Fixture.CreateBillAsync("Rent", dueDate: D(2026, 12, 20));
        await Fixture.AddToSeriesAsync(older.Id, seriesId);

        older.DueDate = D(2026, 12, 22);
        (await Client.PutAsJsonAsync($"{Routes.Bills}/{older.Id}", older)).EnsureSuccessStatusCode();

        var series = await Fixture.ReadSeriesOfAsync(latest.Id);
        Assert.Equal(D(2027, 1, 1), series.LastDueDate);
        Assert.Equal(1, series.AnchorDay);
    }

    [Fact]
    public async Task Two_bills_of_a_series_cannot_share_a_date()
    {
        Fixture.Clock.Set(Today);
        var latest = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));
        var seriesId = (await Fixture.ReadSeriesOfAsync(latest.Id)).Id;
        var older = await Fixture.CreateBillAsync("Rent", dueDate: D(2026, 12, 20));
        await Fixture.AddToSeriesAsync(older.Id, seriesId);

        older.DueDate = D(2027, 1, 1);
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{older.Id}", older);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(BillMessages.DateTaken, await response.Content.ReadFromJsonAsync<string>());
    }

    [Fact]
    public async Task Moving_the_latest_bill_more_than_a_year_back_is_refused()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));

        bill.DueDate = D(2025, 12, 9);
        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{bill.Id}", bill);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(BillMessages.TooOld, await response.Content.ReadFromJsonAsync<string>());
    }

    [Fact]
    public async Task Deleting_the_last_bill_of_a_series_stops_it()
    {
        Fixture.Clock.Set(Today);
        var bill = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));
        var seriesId = (await Fixture.ReadSeriesOfAsync(bill.Id)).Id;

        (await Client.DeleteAsync($"{Routes.Bills}/{bill.Id}")).EnsureSuccessStatusCode();

        var stopped = await Fixture.QueryScalarAsync<bool>(
            $"SELECT \"Stopped\" AS \"Value\" FROM \"BillSeries\" WHERE \"Id\" = {seriesId}");
        Assert.True(stopped);
    }

    [Fact]
    public async Task Deleting_one_of_several_bills_keeps_the_series()
    {
        Fixture.Clock.Set(Today);
        var latest = await Fixture.CreateRepeatingBillAsync("Rent", D(2027, 1, 1));
        var seriesId = (await Fixture.ReadSeriesOfAsync(latest.Id)).Id;
        var older = await Fixture.CreateBillAsync("Rent", dueDate: D(2026, 12, 20));
        await Fixture.AddToSeriesAsync(older.Id, seriesId);

        (await Client.DeleteAsync($"{Routes.Bills}/{older.Id}")).EnsureSuccessStatusCode();

        Assert.False((await Fixture.ReadSeriesOfAsync(latest.Id)).Stopped);
    }

    [Fact]
    public async Task Someone_elses_bill_cannot_be_made_to_repeat_or_stopped()
    {
        Fixture.Clock.Set(Today);
        var theirs = await Fixture.CreateBillAsync("Theirs", dueDate: D(2027, 1, 1), client: Fixture.OtherClient);

        Assert.Equal(HttpStatusCode.NotFound, (await PutRepeatAsync(theirs.Id, RepeatUnit.Month, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.DeleteAsync(Routes.Repeat(theirs.Id))).StatusCode);
    }
}
