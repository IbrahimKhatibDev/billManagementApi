using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BillsMinimalApi.Dtos;
using Microsoft.AspNetCore.Mvc.Testing;

namespace BillsMinimalApi.Tests;

/// <summary>
/// The receipt-read budget, against a host of this class's own with a limit
/// small enough to reach — the arrangement <see cref="RateLimitTests"/> uses,
/// for the reason given there.
/// <para>
/// Unlike the limits tested there, this one is counted per signed-in user, so
/// the tests sign in: the two accounts the fixture registered live in the
/// database both hosts share, and this host mints tokens of its own for them.
/// </para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ReceiptReadLimitTests : IAsyncLifetime
{
    private const int ReadLimit = 2;

    private readonly PostgresApiFixture _fixture;

    private WebApplicationFactory<Program>? _factory;

    public ReceiptReadLimitTests(PostgresApiFixture fixture) => _fixture = fixture;

    public Task InitializeAsync()
    {
        // Per test, so each starts with a full budget — see RateLimitTests.
        Environment.SetEnvironmentVariable(
            "RateLimiting__ReceiptReads__PermitLimit", ReadLimit.ToString(CultureInfo.InvariantCulture));

        _fixture.ReceiptReader.Reset();
        _factory = PostgresApiFixture.WithReceiptReader(new WebApplicationFactory<Program>(), _fixture.ReceiptReader);

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        // Back to the fixture's value before the next class builds a host.
        Environment.SetEnvironmentVariable("RateLimiting__ReceiptReads__PermitLimit", "1000000");
    }

    private async Task<HttpClient> SignInAsync(string email)
    {
        var client = _factory!.CreateClient();

        var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest
        {
            Email = email,
            Password = PostgresApiFixture.Password,
        });

        response.EnsureSuccessStatusCode();
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        return client;
    }

    private static Task<HttpResponseMessage> ReadAsync(HttpClient client) =>
        client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));

    [Fact]
    public async Task Reads_past_the_limit_are_refused_and_the_model_is_not_asked()
    {
        var client = await SignInAsync(PostgresApiFixture.UserEmail);

        for (var i = 0; i < ReadLimit; i++)
        {
            using var allowed = await ReadAsync(client);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var refused = await ReadAsync(client);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(ReadLimit, _fixture.ReceiptReader.Calls.Count);
    }

    [Fact]
    public async Task A_refusal_is_a_problem_document_that_says_how_long_to_wait()
    {
        var client = await SignInAsync(PostgresApiFixture.UserEmail);

        for (var i = 0; i < ReadLimit; i++)
        {
            using var allowed = await ReadAsync(client);
        }

        using var refused = await ReadAsync(client);

        Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(refused.Headers.RetryAfter?.Delta);
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 3600);
    }

    [Fact]
    public async Task One_users_reads_do_not_spend_anothers_budget()
    {
        var first = await SignInAsync(PostgresApiFixture.UserEmail);
        var second = await SignInAsync(PostgresApiFixture.OtherUserEmail);

        for (var i = 0; i < ReadLimit; i++)
        {
            using var allowed = await ReadAsync(first);
        }

        using var refused = await ReadAsync(first);
        using var stillAllowed = await ReadAsync(second);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, stillAllowed.StatusCode);
    }

    [Fact]
    public async Task The_limit_is_on_reading_only()
    {
        var client = await SignInAsync(PostgresApiFixture.UserEmail);

        for (var i = 0; i < ReadLimit + 1; i++)
        {
            using var read = await ReadAsync(client);
        }

        using var elsewhere = await client.GetAsync(Routes.Expenses);

        Assert.Equal(HttpStatusCode.OK, elsewhere.StatusCode);
    }
}
