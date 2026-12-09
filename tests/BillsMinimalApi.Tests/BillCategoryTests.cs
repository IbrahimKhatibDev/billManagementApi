using System.Net;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Dtos;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Bills carry a spending category and a "this pays off a credit card" flag,
/// because paid bills now count as spending and card payments must not.
/// </summary>
public class BillCategoryTests : ApiTestBase
{
    public BillCategoryTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task Post_stores_the_category_and_the_card_flag_and_get_returns_them()
    {
        var response = await Client.PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = "Visa",
            DueDate = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc),
            PaymentDue = 1240m,
            Category = SpendingCategory.Utilities,
            IsCardPayment = true,
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<BillDto>())!;

        var read = await Client.GetFromJsonAsync<BillDto>($"{Routes.Bills}/{created.Id}");

        Assert.Equal(SpendingCategory.Utilities, read!.Category);
        Assert.True(read.IsCardPayment);
    }

    [Fact]
    public async Task A_bill_posted_without_a_category_is_Other()
    {
        // Raw JSON with no category field at all — what an older client sends.
        var response = await Client.PostAsJsonAsync(Routes.Bills, new
        {
            payeeName = "Acme Corp",
            dueDate = "2026-03-15",
            paymentDue = 42.50m,
        });

        response.EnsureSuccessStatusCode();
        var created = (await response.Content.ReadFromJsonAsync<BillDto>())!;

        Assert.Equal(SpendingCategory.Other, created.Category);
        Assert.False(created.IsCardPayment);
    }

    [Fact]
    public async Task Post_with_an_undefined_category_returns_400()
    {
        var response = await Client.PostAsJsonAsync(Routes.Bills, new
        {
            payeeName = "Acme Corp",
            dueDate = "2026-03-15",
            paymentDue = 42.50m,
            category = 99,
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(
            "Category",
            await response.Content.ReadAsStringAsync(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Put_changes_the_category()
    {
        var created = await Fixture.CreateBillAsync("PG&E", paymentDue: 88m);
        created.Category = SpendingCategory.Utilities;

        var response = await Client.PutAsJsonAsync($"{Routes.Bills}/{created.Id}", created);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = (await response.Content.ReadFromJsonAsync<BillDto>())!;
        Assert.Equal(SpendingCategory.Utilities, updated.Category);
    }

    [Fact]
    public async Task The_category_is_stored_as_its_name_not_its_number()
    {
        var created = await Fixture.CreateBillAsync("Netflix", paymentDue: 15.49m);
        created.Category = SpendingCategory.Subscriptions;
        await Client.PutAsJsonAsync($"{Routes.Bills}/{created.Id}", created);

        var stored = await Fixture.QueryScalarAsync<string>(
            $"SELECT \"Category\" AS \"Value\" FROM \"Bills\" WHERE \"Id\" = {created.Id}");

        Assert.Equal("Subscriptions", stored);
    }
}
