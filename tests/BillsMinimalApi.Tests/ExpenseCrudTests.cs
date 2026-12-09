using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Endpoints;

namespace BillsMinimalApi.Tests;

public class ExpenseCrudTests : ApiTestBase
{
    public ExpenseCrudTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private static List<ExpenseItemDto> Items(params (string Name, decimal Amount)[] items) =>
        items.Select(i => new ExpenseItemDto { Name = i.Name, Amount = i.Amount }).ToList();

    [Fact]
    public async Task Post_returns_201_with_a_location_and_the_items_in_order()
    {
        var response = await Client.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Corner Grocery",
            Date = new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc),
            Total = 12.40m,
            Category = SpendingCategory.Groceries,
            Paid = true,
            Items = Items(("Bananas", 1.20m), ("Milk", 4.50m), ("Coupon", -1.00m)),
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;

        Assert.True(created.Id > 0);
        Assert.Equal($"{Routes.Expenses}/{created.Id}", response.Headers.Location?.ToString());
        Assert.Equal(new[] { "Bananas", "Milk", "Coupon" }, created.Items.Select(i => i.Name));
        Assert.Equal(-1.00m, created.Items[2].Amount);
        Assert.Equal(1, created.Version);
        Assert.Null(created.BillId);
    }

    [Fact]
    public async Task Get_returns_the_expense_with_its_items()
    {
        var created = await Fixture.CreateExpenseAsync(items: Items(("Eggs", 5.99m)));

        var read = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{created.Id}");

        Assert.Equal("Corner Grocery", read!.Merchant);
        Assert.Equal("Eggs", Assert.Single(read.Items).Name);
    }

    [Fact]
    public async Task The_date_is_stored_as_midnight_utc()
    {
        var created = await Fixture.CreateExpenseAsync(
            date: new DateTime(2026, 11, 3, 15, 30, 0, DateTimeKind.Unspecified));

        Assert.Equal(new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc), created.Date);
        Assert.Equal(DateTimeKind.Utc, created.Date!.Value.Kind);
    }

    [Fact]
    public async Task Put_replaces_the_whole_item_list_and_bumps_the_version()
    {
        var created = await Fixture.CreateExpenseAsync(items: Items(("Eggs", 5.99m), ("Milk", 4.50m)));

        created.Merchant = "Green Market";
        created.Paid = false;
        created.Items = Items(("Bread", 3.25m));

        var response = await Client.PutAsJsonAsync($"{Routes.Expenses}/{created.Id}", created);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;

        Assert.Equal("Green Market", updated.Merchant);
        Assert.False(updated.Paid);
        Assert.Equal("Bread", Assert.Single(updated.Items).Name);
        Assert.Equal(2, updated.Version);

        var itemRows = await Fixture.QueryScalarAsync<int>(
            "SELECT COUNT(*)::int AS \"Value\" FROM \"ExpenseItems\"");
        Assert.Equal(1, itemRows);
    }

    [Fact]
    public async Task Put_with_a_stale_version_returns_409_and_does_not_land()
    {
        var created = await Fixture.CreateExpenseAsync();

        var winner = await Client.PutAsJsonAsync($"{Routes.Expenses}/{created.Id}", new ExpenseDto
        {
            Id = created.Id,
            Merchant = "First writer",
            Date = created.Date,
            Total = created.Total,
            Category = created.Category,
            Paid = true,
            Version = created.Version,
        });
        Assert.Equal(HttpStatusCode.OK, winner.StatusCode);

        created.Merchant = "Second writer";
        var loser = await Client.PutAsJsonAsync($"{Routes.Expenses}/{created.Id}", created);

        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        var stored = await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{created.Id}");
        Assert.Equal("First writer", stored!.Merchant);
    }

    [Fact]
    public async Task Put_returns_400_when_the_route_id_and_the_body_id_disagree()
    {
        var created = await Fixture.CreateExpenseAsync();

        var response = await Client.PutAsJsonAsync($"{Routes.Expenses}/{created.Id + 1}", created);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Delete_removes_the_expense_and_its_items()
    {
        var created = await Fixture.CreateExpenseAsync(items: Items(("Eggs", 5.99m)));

        var response = await Client.DeleteAsync($"{Routes.Expenses}/{created.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await Client.GetAsync($"{Routes.Expenses}/{created.Id}")).StatusCode);
        Assert.Equal(0, await Fixture.QueryScalarAsync<int>(
            "SELECT COUNT(*)::int AS \"Value\" FROM \"ExpenseItems\""));
    }

    [Fact]
    public async Task An_expense_recorded_by_a_bill_cannot_be_edited_or_deleted_directly()
    {
        var bill = await Fixture.CreateBillAsync("PG&E", paid: true);
        var recorded = (await Fixture.ReadExpenseForBillAsync(bill.Id))!;
        var dto = (await Client.GetFromJsonAsync<ExpenseDto>($"{Routes.Expenses}/{recorded.Id}"))!;

        Assert.Equal(bill.Id, dto.BillId);

        dto.Merchant = "Something else";
        var put = await Client.PutAsJsonAsync($"{Routes.Expenses}/{dto.Id}", dto);
        var delete = await Client.DeleteAsync($"{Routes.Expenses}/{dto.Id}");

        Assert.Equal(HttpStatusCode.Conflict, put.StatusCode);
        Assert.Contains("change the bill instead", await put.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.NotNull(await Fixture.ReadExpenseForBillAsync(bill.Id));
    }

    [Fact]
    public async Task Post_ignores_a_bill_id_from_the_client()
    {
        var bill = await Fixture.CreateBillAsync("PG&E");

        var response = await Client.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Sneaky",
            Date = new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc),
            Total = 5m,
            BillId = bill.Id,
        });

        response.EnsureSuccessStatusCode();
        var created = (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;
        Assert.Null(created.BillId);
    }
}
