using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// <c>photoIds</c> on an expense: there on every read, in receipt order, never
/// taken from a client — and the photos themselves gone when the expense goes.
/// The photos are arranged straight in the database here; the routes that
/// store and serve them have tests of their own.
/// </summary>
public class ExpensePhotoIdsTests : ApiTestBase
{
    public ExpensePhotoIdsTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private static readonly byte[] First = { 1, 2, 3 };

    private static readonly byte[] Second = { 4, 5, 6 };

    private Task<int> PhotoRowsAsync() =>
        Fixture.QueryScalarAsync<int>("SELECT COUNT(*)::int AS \"Value\" FROM \"ReceiptPhotos\"");

    [Fact]
    public async Task An_expense_with_no_photos_reads_with_an_empty_list()
    {
        var created = await Fixture.CreateExpenseAsync();

        var single = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{created.Id}");
        var listed = Assert.Single((await Fixture.GetExpensesAsync("month=2026-11")).Items);

        Assert.Empty(created.PhotoIds);
        Assert.Empty(single!.PhotoIds);
        Assert.Empty(listed.PhotoIds);
    }

    [Fact]
    public async Task A_single_read_lists_the_photos_in_receipt_order()
    {
        var created = await Fixture.CreateExpenseAsync();
        var ids = await Fixture.SavePhotosAsync(created.Id, null, First, Second);

        var read = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{created.Id}");

        Assert.Equal(ids, read!.PhotoIds);
    }

    [Fact]
    public async Task The_month_list_gives_each_expense_its_own_photos()
    {
        var with = await Fixture.CreateExpenseAsync("With Photos");
        var without = await Fixture.CreateExpenseAsync("Without Photos");
        var ids = await Fixture.SavePhotosAsync(with.Id, null, First, Second);

        var list = await Fixture.GetExpensesAsync("month=2026-11");

        Assert.Equal(ids, list.Items.Single(e => e.Id == with.Id).PhotoIds);
        Assert.Empty(list.Items.Single(e => e.Id == without.Id).PhotoIds);
    }

    [Fact]
    public async Task Search_results_carry_photo_ids_too()
    {
        var created = await Fixture.CreateExpenseAsync("Hardware Barn");
        var ids = await Fixture.SavePhotosAsync(created.Id, null, First);

        var found = Assert.Single((await Fixture.GetExpensesAsync("search=hardware")).Items);

        Assert.Equal(ids, found.PhotoIds);
    }

    [Fact]
    public async Task Post_ignores_photo_ids_from_the_client()
    {
        var other = await Fixture.CreateExpenseAsync("Has A Photo");
        var ids = await Fixture.SavePhotosAsync(other.Id, null, First);

        var response = await Client.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Borrower",
            Date = new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc),
            Total = 5m,
            PhotoIds = ids,
        });

        response.EnsureSuccessStatusCode();
        var created = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;

        Assert.Empty(created.PhotoIds);
        Assert.Equal(1, await PhotoRowsAsync());
        Assert.Equal(other.Id, await Fixture.QueryScalarAsync<long>(
            "SELECT \"ExpenseId\" AS \"Value\" FROM \"ReceiptPhotos\""));
    }

    [Fact]
    public async Task Put_ignores_photo_ids_from_the_client_and_answers_with_the_real_ones()
    {
        var created = await Fixture.CreateExpenseAsync();
        var ids = await Fixture.SavePhotosAsync(created.Id, null, First, Second);

        created.Merchant = "Renamed";
        created.PhotoIds = Array.Empty<long>();
        var response = await Client.PutAsJsonAsync($"{Routes.Expenses}/{created.Id}", created);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;

        Assert.Equal("Renamed", updated.Merchant);
        Assert.Equal(ids, updated.PhotoIds);
        Assert.Equal(2, await PhotoRowsAsync());
    }

    [Fact]
    public async Task Deleting_an_expense_deletes_its_photos()
    {
        var doomed = await Fixture.CreateExpenseAsync("Doomed");
        var kept = await Fixture.CreateExpenseAsync("Kept");
        await Fixture.SavePhotosAsync(doomed.Id, null, First, Second);
        var keptIds = await Fixture.SavePhotosAsync(kept.Id, null, First);

        var response = await Client.DeleteAsync($"{Routes.Expenses}/{doomed.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(1, await PhotoRowsAsync());
        Assert.Equal(keptIds[0], await Fixture.QueryScalarAsync<long>(
            "SELECT \"Id\" AS \"Value\" FROM \"ReceiptPhotos\""));
    }

    [Fact]
    public async Task Another_users_photos_never_show_on_my_expenses()
    {
        // Cannot happen through the API — a photo is stamped with its
        // uploader — so it is arranged directly: the ownership filter on
        // ReceiptPhotos, not the one on Expenses, is what is being asked.
        var mine = await Fixture.CreateExpenseAsync();
        await Fixture.SavePhotosAsync(mine.Id, Fixture.OtherOwnerId, First);

        var read = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{mine.Id}");

        Assert.Empty(read!.PhotoIds);
    }
}
