using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Receipts;

namespace BillsMinimalApi.Tests;

/// <summary>
/// <c>POST /restapi/receipts/read</c> with the model faked: what the route
/// makes of a reading, what it does when there is none, and that it stores
/// nothing either way.
/// </summary>
public class ReceiptReadTests : ApiTestBase
{
    public ReceiptReadTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private FakeReceiptReader Reader => Fixture.ReceiptReader;

    private static readonly DateTime December3 = new(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc);

    private async Task<ReceiptReading> ReadAsync(int photos = 1, HttpClient? client = null)
    {
        var response = await (client ?? Client).PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(photos));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ReceiptReading>())!;
    }

    // -- A reading ----------------------------------------------------------------

    [Fact]
    public async Task A_reading_comes_back_mapped()
    {
        Reader.Returns(new RawReceiptReading
        {
            Merchant = "  Corner Grocery  ",
            Date = "2026-12-03",
            Total = 47.494m,
            Category = "Groceries",
            Items = new()
            {
                new() { Name = "Bananas", Amount = 1.20m },
                new() { Name = null, Amount = 9.99m },
                new() { Name = "Coupon", Amount = -1.005m },
            },
            Note = "One line was unreadable.",
        });

        var reading = await ReadAsync();

        Assert.True(reading.Readable);
        Assert.Equal("Corner Grocery", reading.Merchant);
        Assert.Equal(December3, reading.Date);
        Assert.Equal(47.49m, reading.Total);
        Assert.Equal(SpendingCategory.Groceries, reading.Category);
        Assert.Equal(new[] { "Bananas", "Coupon" }, reading.Items.Select(i => i.Name));
        Assert.Equal(-1.01m, reading.Items[1].Amount);
        Assert.Equal("One line was unreadable.", reading.Note);
        Assert.Empty(reading.PossibleDuplicates);
    }

    [Fact]
    public async Task The_category_crosses_the_wire_as_a_number()
    {
        Reader.Returns(new RawReceiptReading { Merchant = "Cafe", Total = 5m, Category = "Dining" });

        var response = await Client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
        var json = await response.Content.ReadAsStringAsync();

        Assert.Contains($"\"category\":{(int)SpendingCategory.Dining}", json);
    }

    [Fact]
    public async Task Amounts_are_written_with_two_decimals()
    {
        Reader.Returns(new RawReceiptReading
        {
            Merchant = "Cafe",
            Total = 83.6m,
            Items = new() { new() { Name = "Refund", Amount = -3.0m } },
        });

        var response = await Client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
        var json = await response.Content.ReadAsStringAsync();

        Assert.Contains("\"total\":83.60", json);
        Assert.Contains("\"amount\":-3.00", json);
    }

    [Theory]
    [InlineData("Pets")]
    [InlineData("Gas & Transport")]
    [InlineData(null)]
    public async Task A_category_that_is_not_one_of_the_13_becomes_Other(string? category)
    {
        Reader.Returns(new RawReceiptReading { Merchant = "Somewhere", Total = 5m, Category = category });

        var reading = await ReadAsync();

        Assert.Equal(SpendingCategory.Other, reading.Category);
    }

    [Fact]
    public async Task The_reader_is_handed_every_photo_in_the_order_sent()
    {
        await ReadAsync(photos: 3);

        var images = Assert.Single(Reader.Calls);
        Assert.Equal(3, images.Count);

        for (var i = 0; i < images.Count; i++)
        {
            Assert.Equal("image/jpeg", images[i].ContentType);
            Assert.Equal(TestPhotos.Bytes((byte)(i + 1)), images[i].Bytes);
        }
    }

    [Fact]
    public async Task Reading_stores_nothing()
    {
        await ReadAsync(photos: 2);

        Assert.Empty(await Fixture.ReadExpensesAsync());
        Assert.Equal(0, await Fixture.QueryScalarAsync<int>(
            "SELECT COUNT(*)::int AS \"Value\" FROM \"ReceiptPhotos\""));
    }

    [Fact]
    public async Task An_unclear_date_order_is_settled_against_the_servers_clock_and_duplicates_use_the_result()
    {
        // The latest date on or before today whose day is 12 or below and
        // differs from its month. Its swapped reading is then either after
        // today or earlier than it, so the answer is always this date.
        var d = DateTime.UtcNow.Date;

        while (d.Day > 12 || d.Day == d.Month)
        {
            d = d.AddDays(-1);
        }

        d = DateTime.SpecifyKind(d, DateTimeKind.Utc);

        await Fixture.SaveExpensesAsync(Fixture.Purchase("Already saved", d, total: 20.50m));

        var swapped = new DateTime(d.Year, d.Day, d.Month, 0, 0, 0, DateTimeKind.Utc);

        Reader.Returns(new RawReceiptReading
        {
            Merchant = "Corner Grocery",
            Date = swapped.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateOrderClear = false,
            Total = 20.50m,
        });

        var reading = await ReadAsync();

        Assert.Equal(d, reading.Date);
        Assert.Equal(new[] { "Already saved" }, reading.PossibleDuplicates.Select(p => p.Merchant));

        // The server names the reading it did not choose, but only when that
        // one is also on or before today: otherwise there was no real choice.
        if (swapped <= DateTime.UtcNow.Date)
        {
            Assert.Contains("The date could also be ", reading.Note);
        }
        else
        {
            Assert.DoesNotContain("The date could also be ", reading.Note ?? string.Empty);
        }
    }

    // -- No reading ---------------------------------------------------------------

    [Theory]
    [InlineData("Receipt reading isn't set up on this server.")]
    [InlineData("Reading the receipt took too long.")]
    public async Task A_reader_that_fails_is_a_200_that_says_why(string reason)
    {
        Reader.Fails(reason);

        var reading = await ReadAsync();

        Assert.False(reading.Readable);
        Assert.Equal(reason, reading.Note);
        Assert.Null(reading.Merchant);
        Assert.Null(reading.Date);
        Assert.Null(reading.Total);
        Assert.Equal(SpendingCategory.Other, reading.Category);
        Assert.Empty(reading.Items);
        Assert.Empty(reading.PossibleDuplicates);
    }

    [Fact]
    public async Task A_reader_that_throws_is_still_a_200()
    {
        Reader.Respond = _ => throw new InvalidOperationException("the model fell over");

        var reading = await ReadAsync();

        Assert.False(reading.Readable);
        Assert.Equal(ReceiptReadings.CouldNotRead, reading.Note);
    }

    [Fact]
    public async Task A_reading_with_nothing_useful_in_it_is_not_readable()
    {
        Reader.Returns(new RawReceiptReading { Date = "2026-12-03", Note = "This is a photo of a cat." });

        var reading = await ReadAsync();

        Assert.False(reading.Readable);
        Assert.Equal("This is a photo of a cat.", reading.Note);
    }

    // -- Possible duplicates ------------------------------------------------------

    [Fact]
    public async Task Expenses_with_the_same_total_within_three_days_either_side_are_possible_duplicates()
    {
        // The default reading: Corner Grocery, 3 December, 47.49.
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Three before", December3.AddDays(-3), total: 47.49m),
            Fixture.Purchase("Same day", December3, total: 47.49m),
            Fixture.Purchase("Three after", December3.AddDays(3), total: 47.49m));

        var reading = await ReadAsync();

        // Newest first.
        Assert.Equal(
            new[] { "Three after", "Same day", "Three before" },
            reading.PossibleDuplicates.Select(d => d.Merchant));

        var first = reading.PossibleDuplicates[0];
        Assert.True(first.Id > 0);
        Assert.Equal(December3.AddDays(3), first.Date);
        Assert.Equal(47.49m, first.Total);
    }

    [Fact]
    public async Task Nothing_outside_the_window_or_with_another_total_is_a_duplicate()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Four before", December3.AddDays(-4), total: 47.49m),
            Fixture.Purchase("Four after", December3.AddDays(4), total: 47.49m),
            Fixture.Purchase("A cent less", December3, total: 47.48m),
            Fixture.Purchase("A cent more", December3, total: 47.50m));

        var reading = await ReadAsync();

        Assert.Empty(reading.PossibleDuplicates);
    }

    [Fact]
    public async Task At_most_three_duplicates_come_back_the_newest_ones()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Dec 1", December3.AddDays(-2), total: 47.49m),
            Fixture.Purchase("Dec 2", December3.AddDays(-1), total: 47.49m),
            Fixture.Purchase("Dec 3", December3, total: 47.49m),
            Fixture.Purchase("Dec 4", December3.AddDays(1), total: 47.49m));

        var reading = await ReadAsync();

        Assert.Equal(new[] { "Dec 4", "Dec 3", "Dec 2" }, reading.PossibleDuplicates.Select(d => d.Merchant));
    }

    [Fact]
    public async Task Another_users_expense_is_never_a_duplicate_of_mine()
    {
        await Fixture.SaveExpensesAsync(
            Fixture.Purchase("Theirs", December3, total: 47.49m, ownerId: Fixture.OtherOwnerId));

        var reading = await ReadAsync();

        Assert.Empty(reading.PossibleDuplicates);
    }

    [Theory]
    [InlineData(null, "47.49")]
    [InlineData("2026-12-03", null)]
    public async Task Without_both_a_date_and_a_total_nothing_is_looked_for(string? date, string? total)
    {
        await Fixture.SaveExpensesAsync(Fixture.Purchase("Same day", December3, total: 47.49m));

        Reader.Returns(new RawReceiptReading
        {
            Merchant = "Corner Grocery",
            Date = date,
            Total = total is null ? null : decimal.Parse(total, CultureInfo.InvariantCulture),
        });

        var reading = await ReadAsync();

        Assert.True(reading.Readable);
        Assert.Empty(reading.PossibleDuplicates);
    }

    // -- The upload rules, here too -----------------------------------------------

    private async Task AssertRefusedAsync(HttpContent form, string message)
    {
        var response = await Client.PostAsync(Routes.ReceiptRead, form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(message, await response.Content.ReadAsStringAsync());

        // Refused before the model was asked anything.
        Assert.Empty(Reader.Calls);
    }

    [Fact]
    public Task A_form_with_no_photos_is_refused() =>
        AssertRefusedAsync(
            new MultipartFormDataContent { { new StringContent("no photo here"), "note" } },
            ImageUploadRules.NoPhotosMessage);

    [Fact]
    public Task Five_photos_are_refused() =>
        AssertRefusedAsync(TestPhotos.Jpegs(5), ImageUploadRules.TooManyMessage);

    [Fact]
    public Task Four_photos_are_read() => ReadAsync(photos: 4);

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/gif")]
    public Task Anything_but_jpeg_png_or_webp_is_refused(string contentType) =>
        AssertRefusedAsync(
            TestPhotos.Form(new[] { (contentType, TestPhotos.Bytes()) }),
            ImageUploadRules.WrongTypeMessage);

    [Fact]
    public Task A_photo_over_5_MB_is_refused() =>
        AssertRefusedAsync(
            TestPhotos.Form(new[] { (TestPhotos.Jpeg, TestPhotos.Bytes(length: (int)ImageUploadRules.MaxBytes + 1)) }),
            ImageUploadRules.TooBigMessage);

    // -- Who may ------------------------------------------------------------------

    [Fact]
    public async Task Reading_needs_a_token()
    {
        var response = await Fixture.AnonymousClient.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(Reader.Calls);
    }
}
