using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Endpoints;
using BillsMinimalApi.Receipts;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Storing, serving and deleting the photos kept with an expense.
/// </summary>
public class ReceiptPhotoTests : ApiTestBase
{
    public ReceiptPhotoTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private async Task<long[]> UploadAsync(long expenseId, int count, HttpClient? client = null)
    {
        var response = await (client ?? Client).PostAsync(Routes.ExpensePhotos(expenseId), TestPhotos.Jpegs(count));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<long[]>())!;
    }

    private Task<int> PhotoRowsAsync() =>
        Fixture.QueryScalarAsync<int>("SELECT COUNT(*)::int AS \"Value\" FROM \"ReceiptPhotos\"");

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string message)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(message, await response.Content.ReadAsStringAsync());
    }

    // -- Storing ----------------------------------------------------------------

    [Fact]
    public async Task Upload_returns_201_with_the_photo_ids_in_the_order_sent()
    {
        var expense = await Fixture.CreateExpenseAsync();

        var response = await Client.PostAsync(Routes.ExpensePhotos(expense.Id), TestPhotos.Jpegs(3));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"{Routes.Expenses}/{expense.Id}", response.Headers.Location?.ToString());

        var ids = (await response.Content.ReadFromJsonAsync<long[]>())!;
        Assert.Equal(3, ids.Length);

        // Each was filled with its own number, so the bytes say which is which.
        for (var i = 0; i < ids.Length; i++)
        {
            var bytes = await Client.GetByteArrayAsync($"{Routes.ReceiptPhotos}/{ids[i]}");
            Assert.Equal(TestPhotos.Bytes((byte)(i + 1)), bytes);
        }

        var read = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{expense.Id}");
        Assert.Equal(ids, read!.PhotoIds);
    }

    [Fact]
    public async Task A_second_upload_goes_after_the_photos_already_there()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var first = await UploadAsync(expense.Id, 2);

        var all = await UploadAsync(expense.Id, 1);

        Assert.Equal(3, all.Length);
        Assert.Equal(first, all.Take(2));
    }

    [Fact]
    public async Task A_stored_photo_is_owned_by_whoever_uploaded_it()
    {
        var expense = await Fixture.CreateExpenseAsync();
        await UploadAsync(expense.Id, 1);

        var spaceId = await Fixture.QueryScalarAsync<long>("SELECT \"SpaceId\" AS \"Value\" FROM \"ReceiptPhotos\"");

        Assert.Equal(Fixture.PersonalSpaceId, spaceId);
    }

    [Theory]
    [InlineData("image/jpeg")]
    [InlineData("image/png")]
    [InlineData("image/webp")]
    [InlineData("IMAGE/JPEG")]
    public async Task Jpeg_png_and_webp_are_accepted_and_served_back_as_what_they_are(string contentType)
    {
        var expense = await Fixture.CreateExpenseAsync();

        var response = await Client.PostAsync(
            Routes.ExpensePhotos(expense.Id),
            TestPhotos.Form(new[] { (contentType, TestPhotos.Bytes()) }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = Assert.Single((await response.Content.ReadFromJsonAsync<long[]>())!);

        var served = await Client.GetAsync($"{Routes.ReceiptPhotos}/{id}");
        Assert.Equal(contentType.ToLowerInvariant(), served.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_form_with_no_files_is_refused()
    {
        var expense = await Fixture.CreateExpenseAsync();

        // A text field and nothing else. (A multipart body with no parts at
        // all is malformed, and the framework refuses it before the route.)
        var form = new MultipartFormDataContent { { new StringContent("no photo here"), "note" } };

        var response = await Client.PostAsync(Routes.ExpensePhotos(expense.Id), form);

        await AssertRefusedAsync(response, ImageUploadRules.NoPhotosMessage);
    }

    [Fact]
    public async Task Files_under_another_field_name_are_not_photos()
    {
        var expense = await Fixture.CreateExpenseAsync();

        var response = await Client.PostAsync(
            Routes.ExpensePhotos(expense.Id),
            TestPhotos.Form(new[] { (TestPhotos.Jpeg, TestPhotos.Bytes()) }, field: "attachments"));

        await AssertRefusedAsync(response, ImageUploadRules.NoPhotosMessage);
        Assert.Equal(0, await PhotoRowsAsync());
    }

    [Fact]
    public async Task Five_files_in_one_request_are_refused_and_none_is_stored()
    {
        var expense = await Fixture.CreateExpenseAsync();

        var response = await Client.PostAsync(Routes.ExpensePhotos(expense.Id), TestPhotos.Jpegs(5));

        await AssertRefusedAsync(response, ImageUploadRules.TooManyMessage);
        Assert.Equal(0, await PhotoRowsAsync());
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/gif")]
    [InlineData("image/heic")]
    [InlineData("text/html")]
    public async Task Anything_but_jpeg_png_or_webp_is_refused(string contentType)
    {
        var expense = await Fixture.CreateExpenseAsync();

        var response = await Client.PostAsync(
            Routes.ExpensePhotos(expense.Id),
            TestPhotos.Form(new[]
            {
                (TestPhotos.Jpeg, TestPhotos.Bytes()),
                (contentType, TestPhotos.Bytes()),
            }));

        await AssertRefusedAsync(response, ImageUploadRules.WrongTypeMessage);
        Assert.Equal(0, await PhotoRowsAsync());
    }

    [Fact]
    public async Task A_photo_of_exactly_5_MB_is_stored_and_one_byte_more_is_refused()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var atLimit = TestPhotos.Bytes(length: (int)ImageUploadRules.MaxBytes);
        var overLimit = TestPhotos.Bytes(length: (int)ImageUploadRules.MaxBytes + 1);

        var accepted = await Client.PostAsync(
            Routes.ExpensePhotos(expense.Id), TestPhotos.Form(new[] { (TestPhotos.Jpeg, atLimit) }));
        var refused = await Client.PostAsync(
            Routes.ExpensePhotos(expense.Id), TestPhotos.Form(new[] { (TestPhotos.Jpeg, overLimit) }));

        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        await AssertRefusedAsync(refused, ImageUploadRules.TooBigMessage);
        Assert.Equal(1, await PhotoRowsAsync());
    }

    [Fact]
    public async Task An_empty_file_is_refused()
    {
        var expense = await Fixture.CreateExpenseAsync();

        var response = await Client.PostAsync(
            Routes.ExpensePhotos(expense.Id),
            TestPhotos.Form(new[] { (TestPhotos.Jpeg, Array.Empty<byte>()) }));

        await AssertRefusedAsync(response, ImageUploadRules.EmptyMessage);
    }

    [Fact]
    public async Task An_expense_holds_at_most_4_photos_across_uploads()
    {
        var expense = await Fixture.CreateExpenseAsync();
        await UploadAsync(expense.Id, 3);

        var tooMany = await Client.PostAsync(Routes.ExpensePhotos(expense.Id), TestPhotos.Jpegs(2));

        await AssertRefusedAsync(tooMany, ImageUploadRules.ExpenseFullMessage);
        Assert.Equal(3, await PhotoRowsAsync());

        // One more still fits, and then it is full.
        Assert.Equal(4, (await UploadAsync(expense.Id, 1)).Length);

        var full = await Client.PostAsync(Routes.ExpensePhotos(expense.Id), TestPhotos.Jpegs(1));
        await AssertRefusedAsync(full, ImageUploadRules.ExpenseFullMessage);
    }

    [Fact]
    public async Task Uploads_sent_at_once_to_one_expense_each_store_or_are_told_to_try_again()
    {
        var expense = await Fixture.CreateExpenseAsync();

        // Whether these serialise or collide on (ExpenseId, Position) is up to
        // the timing; either way each answers 201 or 409 and nothing is lost
        // or doubled.
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            Client.PostAsync(Routes.ExpensePhotos(expense.Id), TestPhotos.Jpegs(1))));

        Assert.All(responses, r => Assert.True(
            r.StatusCode is HttpStatusCode.Created or HttpStatusCode.Conflict,
            $"Expected 201 or 409 but got {(int)r.StatusCode}."));

        var created = responses.Where(r => r.StatusCode == HttpStatusCode.Created).ToList();
        Assert.NotEmpty(created);

        foreach (var conflict in responses.Where(r => r.StatusCode == HttpStatusCode.Conflict))
        {
            Assert.Contains(
                "The expense changed while its photos were being stored — try again.",
                await conflict.Content.ReadAsStringAsync());
        }

        // Each 201 lists every photo the expense had when it answered, not just
        // its own, so the photos stored are counted by the 201s: one each. No
        // 201 can have listed more than ended up stored.
        var rows = await Fixture.QueryScalarAsync<int>(
            $"SELECT COUNT(*)::int AS \"Value\" FROM \"ReceiptPhotos\" WHERE \"ExpenseId\" = {expense.Id}");
        var lists = new List<long[]>();
        foreach (var response in created)
        {
            lists.Add((await response.Content.ReadFromJsonAsync<long[]>())!);
        }

        Assert.Equal(created.Count, rows);
        Assert.InRange(rows, 1, ImageUploadRules.MaxPhotos);
        Assert.True(lists.SelectMany(l => l).Distinct().Count() <= rows);

        // No (ExpenseId, Position) is held twice.
        Assert.Equal(rows, await Fixture.QueryScalarAsync<int>(
            $"SELECT COUNT(DISTINCT \"Position\")::int AS \"Value\" FROM \"ReceiptPhotos\" WHERE \"ExpenseId\" = {expense.Id}"));
    }

    [Fact]
    public async Task Deleting_a_photo_makes_room_for_another_and_positions_stay_within_1_to_4()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var ids = await UploadAsync(expense.Id, 4);

        await Client.DeleteAsync($"{Routes.ReceiptPhotos}/{ids[0]}");
        var after = await UploadAsync(expense.Id, 1);

        Assert.Equal(4, after.Length);
        Assert.Equal(4, await Fixture.QueryScalarAsync<int>(
            "SELECT MAX(\"Position\")::int AS \"Value\" FROM \"ReceiptPhotos\""));
        Assert.Equal(1, await Fixture.QueryScalarAsync<int>(
            "SELECT MIN(\"Position\")::int AS \"Value\" FROM \"ReceiptPhotos\""));

        // The new photo takes the freed position 1 although it has the highest
        // id, so receipt order (Position) and id order differ: it comes first.
        Assert.DoesNotContain(after[0], ids);
        Assert.Equal(ids[1..], after[1..]);
    }

    [Fact]
    public async Task Photos_cannot_go_on_an_expense_a_bill_recorded()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paid: true);
        var recorded = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;

        var response = await Client.PostAsync(Routes.ExpensePhotos(recorded.Id), TestPhotos.Jpegs(1));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(
            "Photos go on purchases, not on expenses a bill recorded.",
            await response.Content.ReadAsStringAsync());
        Assert.Equal(0, await PhotoRowsAsync());
    }

    [Fact]
    public async Task Uploading_to_an_expense_that_does_not_exist_is_404()
    {
        var response = await Client.PostAsync(Routes.ExpensePhotos(999_999), TestPhotos.Jpegs(1));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // -- Serving ----------------------------------------------------------------

    [Fact]
    public async Task Get_serves_the_bytes_with_their_type_and_tells_the_browser_to_check_again()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var id = Assert.Single(await UploadAsync(expense.Id, 1));

        var response = await Client.GetAsync($"{Routes.ReceiptPhotos}/{id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(TestPhotos.Bytes(1), await response.Content.ReadAsByteArrayAsync());

        var cache = response.Headers.CacheControl;
        Assert.NotNull(cache);
        Assert.True(cache.Private);
        Assert.True(cache.NoCache);
        Assert.Null(cache.MaxAge);
    }

    [Fact]
    public async Task Get_returns_404_for_a_photo_that_does_not_exist()
    {
        var response = await Client.GetAsync($"{Routes.ReceiptPhotos}/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // -- Deleting ---------------------------------------------------------------

    [Fact]
    public async Task Delete_removes_one_photo_and_leaves_the_others()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var ids = await UploadAsync(expense.Id, 3);

        var response = await Client.DeleteAsync($"{Routes.ReceiptPhotos}/{ids[1]}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"{Routes.ReceiptPhotos}/{ids[1]}")).StatusCode);

        var read = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{expense.Id}");
        Assert.Equal(new[] { ids[0], ids[2] }, read!.PhotoIds);
    }

    [Fact]
    public async Task Deleting_a_photo_twice_is_404_the_second_time()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var id = Assert.Single(await UploadAsync(expense.Id, 1));

        await Client.DeleteAsync($"{Routes.ReceiptPhotos}/{id}");
        var again = await Client.DeleteAsync($"{Routes.ReceiptPhotos}/{id}");

        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task A_photo_goes_with_its_expense()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var id = Assert.Single(await UploadAsync(expense.Id, 1));

        await Client.DeleteAsync($"{Routes.Expenses}/{expense.Id}");

        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"{Routes.ReceiptPhotos}/{id}")).StatusCode);
        Assert.Equal(0, await PhotoRowsAsync());
    }

    // -- Ownership --------------------------------------------------------------

    public static TheoryData<string, string> AnonymousRequests() => new()
    {
        { "POST", Routes.ExpensePhotos(1) },
        { "GET", $"{Routes.ReceiptPhotos}/1" },
        { "DELETE", $"{Routes.ReceiptPhotos}/1" },
    };

    [Theory]
    [MemberData(nameof(AnonymousRequests))]
    public async Task Every_photo_route_rejects_a_request_with_no_token(string method, string url)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);

        if (method == "POST")
        {
            request.Content = TestPhotos.Jpegs(1);
        }

        var response = await Fixture.AnonymousClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Another_users_expense_takes_no_photos_from_me()
    {
        var theirs = await Fixture.CreateExpenseAsync("Their Store", client: Fixture.OtherClient);

        var response = await Client.PostAsync(Routes.ExpensePhotos(theirs.Id), TestPhotos.Jpegs(1));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await PhotoRowsAsync());
    }

    [Fact]
    public async Task Another_users_photo_is_404_to_read_and_to_delete_and_survives_both()
    {
        var theirs = await Fixture.CreateExpenseAsync("Their Store", client: Fixture.OtherClient);
        var id = Assert.Single(await UploadAsync(theirs.Id, 1, Fixture.OtherClient));

        var get = await Client.GetAsync($"{Routes.ReceiptPhotos}/{id}");
        var delete = await Client.DeleteAsync($"{Routes.ReceiptPhotos}/{id}");

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Fixture.OtherClient.GetAsync($"{Routes.ReceiptPhotos}/{id}")).StatusCode);
    }
}
