using System.Net.Http.Headers;
using System.Net.Http.Json;
using BillsMinimalApi.Billing;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Models;
using BillsMinimalApi.Photos;
using BillsMinimalApi.Receipts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Testcontainers.PostgreSql;

namespace BillsMinimalApi.Tests;

/// <summary>
/// Boots the real API against a throwaway PostgreSQL container.
/// <para>
/// A real Postgres is not overkill here, it is the whole point. EF's InMemory
/// provider enforces no relational constraints and never runs the migration,
/// and — decisively — neither it nor SQLite has a <c>timestamp with time zone</c>
/// column, so neither can reproduce the Npgsql <see cref="DateTimeKind"/> rule
/// that is the most likely runtime failure in this app. They would green-light
/// the exact bug the suite exists to catch.
/// </para>
/// </summary>
public sealed class PostgresApiFixture : IAsyncLifetime
{
    // Same image tag as docker-compose.yml, so the suite runs against the
    // version the app is actually deployed on.
    private readonly PostgreSqlContainer _container =
        new PostgreSqlBuilder("postgres:16-alpine").Build();

    private WebApplicationFactory<Program>? _factory;

    /// <summary>
    /// Authenticated as the primary test user. Every pre-auth test used this
    /// client already, so attaching a token here rather than making each test
    /// log in kept the whole existing suite unchanged.
    /// </summary>
    public HttpClient Client { get; private set; } = default!;

    /// <summary>
    /// A second, unrelated account. The point of the isolation tests: data
    /// arranged through this client must be invisible through
    /// <see cref="Client"/>, and vice versa.
    /// </summary>
    public HttpClient OtherClient { get; private set; } = default!;

    /// <summary>
    /// No <c>Authorization</c> header at all — for asserting that endpoints are
    /// closed rather than merely scoped.
    /// </summary>
    public HttpClient AnonymousClient { get; private set; } = default!;

    /// <summary>Identity id of the user behind <see cref="Client"/>.</summary>
    public string OwnerId { get; private set; } = string.Empty;

    /// <summary>Identity id of the user behind <see cref="OtherClient"/>.</summary>
    public string OtherOwnerId { get; private set; } = string.Empty;

    /// <summary>Personal space id of the user behind <see cref="Client"/>.</summary>
    public long PersonalSpaceId { get; private set; }

    /// <summary>Personal space id of the user behind <see cref="OtherClient"/>.</summary>
    public long OtherPersonalSpaceId { get; private set; }

    /// <summary>Connection string of the running Postgres test container.</summary>
    public string ConnectionString => _container.GetConnectionString();

    /// <summary>Isolated per-run local photo storage directory.</summary>
    public string PhotoStorageDirectory { get; } =
        Path.Combine(Path.GetTempPath(), $"bills-api-photos-{Guid.NewGuid():N}");

    public const string UserEmail = "user-a@tests.local";

    public const string OtherUserEmail = "user-b@tests.local";

    /// <summary>Both test accounts' password — public so a test class with a
    /// host of its own can sign in to it as either of them.</summary>
    public const string Password = "Test-Password-1";

    /// <summary>
    /// What the read route is given instead of a model. One instance for the
    /// whole run, put back to its default by <see cref="ResetAsync"/>.
    /// </summary>
    public FakeReceiptReader ReceiptReader { get; } = new();

    /// <summary>
    /// Deterministic Stripe gateway replacement so tests never contact Stripe.
    /// Reset between tests by <see cref="ResetAsync"/>.
    /// </summary>
    public FakeBillingGateway BillingGateway { get; } = new();

    /// <summary>
    /// The clock the API reads "today" from for repeating bills. Set it to put
    /// the app on a given day; <see cref="ResetAsync"/> returns it to real time.
    /// </summary>
    public TestClock Clock { get; } = new();

    /// <summary>
    /// Warnings and errors the API logged, for tests that must see a failure
    /// the response hides. Cleared by <see cref="ResetAsync"/>.
    /// </summary>
    public CapturedLogs Logs { get; } = new();

    /// <summary>
    /// A host whose receipt reader is <paramref name="reader"/>. Every host the
    /// suite builds that can reach the read route goes through this, so no
    /// test calls a model even on a machine with ANTHROPIC_API_KEY set.
    /// </summary>
    public static WebApplicationFactory<Program> WithReceiptReader(
        WebApplicationFactory<Program> factory,
        IReceiptReader reader) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IReceiptReader>();
            services.AddSingleton(reader);
        }));

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        // Must be set before the factory is constructed. Program.cs reads the
        // connection string eagerly inside AddDbContext, well before
        // builder.Build() — so UseSetting/ConfigureAppConfiguration on the
        // factory would land too late to be seen.
        Environment.SetEnvironmentVariable(
            "ConnectionStrings__DefaultConnection",
            _container.GetConnectionString());

        // Rate limiting effectively off for the shared host, for the same
        // before-the-factory reason.
        //
        // Under TestServer there is no socket, so Connection.RemoteIpAddress is
        // null and every request in the suite falls into the limiter's one
        // "unknown" partition — the whole run shares a single budget. Several
        // hundred requests arrive in a couple of seconds, so the production
        // limits would start returning 429 partway through and fail whichever
        // tests happened to be running at the time. Which ones would depend on
        // ordering and machine speed, which is the worst kind of failure to own.
        //
        // RateLimitTests builds its own host with real limits instead, so the
        // limiter is still exercised — just not by every test at once.
        Environment.SetEnvironmentVariable("RateLimiting__Global__PermitLimit", "1000000");
        Environment.SetEnvironmentVariable("RateLimiting__Auth__PermitLimit", "1000000");
        Environment.SetEnvironmentVariable("RateLimiting__Ready__PermitLimit", "1000000");
        Environment.SetEnvironmentVariable("RateLimiting__ReceiptReads__PermitLimit", "1000000");

        // Keep tests on an isolated local photo directory even if R2 env vars
        // are exported on the host machine.
        Environment.SetEnvironmentVariable("PhotoStorage__Provider", "Local");
        Environment.SetEnvironmentVariable("PhotoStorage__LocalPath", PhotoStorageDirectory);

        _factory = WithReceiptReader(new WebApplicationFactory<Program>(), ReceiptReader)
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    // Background polling races deterministic outbox tests and
                    // ResetAsync table truncation; PhotoDeletionProcessor.DrainOnceAsync
                    // is exercised directly in ReceiptPhotoObjectStorageTests.
                    var workers = services
                        .Where(d => d.ServiceType == typeof(IHostedService)
                            && d.ImplementationType == typeof(PhotoDeletionWorker))
                        .ToList();
                    foreach (var worker in workers)
                    {
                        services.Remove(worker);
                    }

                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(Clock);
                    services.RemoveAll<IBillingGateway>();
                    services.AddSingleton<IBillingGateway>(BillingGateway);
                    Logs.CaptureFrom(services);
                });
            });

        // Booting the host runs MigrateAsync() and DbSeeder for real, so the
        // migration and the seeder's UTC handling are exercised on every run
        // before a single test body executes.
        AnonymousClient = _factory.CreateClient();

        // Registered once for the whole run rather than per test: ResetAsync
        // truncates Bills and leaves AspNetUsers alone, so these two accounts and
        // their tokens stay valid throughout. Registering per test would add a
        // password hash — deliberately expensive — to every single one.
        //
        // The API signs with a key generated at startup (Development, no
        // Jwt__SigningKey set), which is exactly why the tokens are minted here
        // from the running host instead of being constructed by the test.
        (Client, OwnerId, PersonalSpaceId) = await RegisterAsync(UserEmail);
        (OtherClient, OtherOwnerId, OtherPersonalSpaceId) = await RegisterAsync(OtherUserEmail);

        await SetUserSubscriptionAsync(OwnerId, SubscriptionStatus.Active);
        await SetUserSubscriptionAsync(OtherOwnerId, SubscriptionStatus.Active);
    }

    /// <summary>Creates a client carrying the given bearer token.</summary>
    public HttpClient CreateClientWithToken(string token)
    {
        var client = _factory!.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Creates a client authenticated as <paramref name="baseClient"/>
    /// targeting <paramref name="spaceId"/> via <c>X-Space-Id</c>.</summary>
    public HttpClient CreateSpaceClient(HttpClient baseClient, long spaceId)
    {
        var client = _factory!.CreateClient();
        client.DefaultRequestHeaders.Authorization = baseClient.DefaultRequestHeaders.Authorization;
        client.DefaultRequestHeaders.Add(SpaceHeaders.HeaderName, spaceId.ToString());
        return client;
    }

    /// <summary>Alias for <see cref="CreateSpaceClient"/>.</summary>
    public HttpClient WithSpace(HttpClient baseClient, long spaceId) =>
        CreateSpaceClient(baseClient, spaceId);

    public async Task ExecuteInScopeAsync(Func<IServiceProvider, Task> action)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        await action(scope.ServiceProvider);
    }

    public async Task<T> ExecuteInScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private async Task<(HttpClient Client, string UserId, long PersonalSpaceId)> RegisterAsync(string email)
    {
        var response = await AnonymousClient.PostAsJsonAsync("/auth/register", new RegisterRequest
        {
            Email = email,
            Password = Password,
        });

        response.EnsureSuccessStatusCode();
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;

        var client = CreateClientWithToken(auth.Token);

        // Read back from /auth/me rather than decoding the token: it is the id
        // the API itself stores, so a test comparing against it is comparing
        // against the server's own answer.
        var me = await client.GetFromJsonAsync<MeDto>("/auth/me");

        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var spaceId = await db.Spaces
            .AsNoTracking()
            .Where(s => s.PersonalOwnerId == me!.Id)
            .Select(s => s.Id)
            .SingleAsync();

        return (client, me!.Id, spaceId);
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _container.DisposeAsync();

        try
        {
            if (Directory.Exists(PhotoStorageDirectory))
            {
                Directory.Delete(PhotoStorageDirectory, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp directory cleanup.
        }
    }

    /// <summary>
    /// Clears the table so each test starts from a known state. The seeder's 25
    /// random rows prove the host boots and nothing else, so tests arrange their
    /// own data.
    /// <para>
    /// The bills and the ledger — the two registered accounts have to outlive
    /// this, or the tokens handed out in <see cref="InitializeAsync"/> would name
    /// users that no longer exist. Every table is named explicitly; see the
    /// comment in the body for why CASCADE is not relied on.
    /// </para>
    /// </summary>
    public async Task ResetAsync()
    {
        ReceiptReader.Reset();
        BillingGateway.Reset();
        Clock.Reset();
        Logs.Clear();

        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // All space-owned, bank, and billing tables named explicitly; non-Personal spaces
        // are deleted while user-a, user-b, and demo's Personal spaces stay.
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE \"BankRows\", \"BankAccounts\", \"Bills\", \"BillSplits\", \"BillSeries\", \"Expenses\", \"ExpenseSplits\", \"ExpenseItems\", \"ReceiptPhotos\", \"PendingPhotoDeletions\", \"Settlements\", \"SpaceInvites\", \"ProcessedStripeEvents\", \"ReceiptScanUsages\", \"UserSubscriptions\" RESTART IDENTITY CASCADE");
        await db.Database.ExecuteSqlRawAsync(
            "DELETE FROM \"Spaces\" WHERE NOT \"IsPersonal\"");

        await SetUserSubscriptionAsync(OwnerId, SubscriptionStatus.Active);
        await SetUserSubscriptionAsync(OtherOwnerId, SubscriptionStatus.Active);

        if (Directory.Exists(PhotoStorageDirectory))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(PhotoStorageDirectory))
            {
                if (Directory.Exists(entry))
                {
                    Directory.Delete(entry, recursive: true);
                }
                else
                {
                    File.Delete(entry);
                }
            }
        }
    }

    /// <summary>
    /// Reads a bill straight out of the database, bypassing the API — the audit
    /// columns the tests assert on are server-owned and not on the DTO.
    /// <para>
    /// <c>IgnoreQueryFilters</c> is load-bearing. This runs in a scope of its own
    /// with no HTTP request behind it, so <c>ICurrentUser.Id</c> is null and the
    /// ownership filter would match nothing — every call would return null and
    /// every assertion built on it would fail for a reason having nothing to do
    /// with what the test is about. Ignoring the filter is also what lets a test
    /// assert on <see cref="Bill.OwnerId"/> at all.
    /// </para>
    /// </summary>
    public async Task<Bill?> ReadEntityAsync(long id)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Bills
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(b => b.Id == id);
    }

    /// <summary>
    /// Runs a single-value query straight against the database, for asserting on
    /// what is stored rather than what the API returns. The column must be
    /// aliased <c>"Value"</c> — that is the name EF's scalar SqlQueryRaw reads.
    /// </summary>
    public async Task<T> QueryScalarAsync<T>(string sql)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Database.SqlQueryRaw<T>(sql).SingleAsync();
    }

    public async Task ExecuteSqlAsync(string sql)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlRawAsync(sql);
    }

    /// <summary>
    /// The expense a bill recorded, read past the ownership filter for the same
    /// reason <see cref="ReadEntityAsync"/> is: there is no request here, so the
    /// filter would match nothing.
    /// </summary>
    public async Task<Expense?> ReadExpenseForBillAsync(long billId)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Expenses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(e => e.BillId == billId);
    }

    public async Task<List<Expense>> ReadExpensesAsync()
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Expenses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .OrderBy(e => e.Id)
            .ToListAsync();
    }

    /// <summary>
    /// Inserts expenses straight through the DbContext — for arranging more rows
    /// than it is sensible to POST one by one. There is no current user here, so
    /// each expense keeps the <see cref="Expense.OwnerId"/> it was built with.
    /// </summary>
    public async Task SaveExpensesAsync(params Expense[] expenses)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Expenses.AddRange(expenses);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Stores receipt photos straight through the DbContext and returns their
    /// ids in the order given — for arranging photos without the upload route.
    /// Positions run from 1 in the order given; defaults to the primary test
    /// user's Personal space unless told otherwise.
    /// </summary>
    public async Task<long[]> SavePhotosAsync(long expenseId, string? ownerId = null, params byte[][] images)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IReceiptPhotoStore>();

        var spaceId = ResolveSpaceId(ownerId, spaceId: null);
        var photos = new List<ReceiptPhoto>(images.Length);

        for (var index = 0; index < images.Length; index++)
        {
            var bytes = images[index];
            var key = PhotoStorageKeys.NewKey();
            await store.PutAsync(key, bytes, "image/jpeg", CancellationToken.None);

            photos.Add(new ReceiptPhoto
            {
                ExpenseId = expenseId,
                SpaceId = spaceId,
                Position = index + 1,
                ContentType = "image/jpeg",
                StorageKey = key,
                SizeBytes = bytes.Length,
            });
        }

        db.ReceiptPhotos.AddRange(photos);
        await db.SaveChangesAsync();

        return photos.Select(p => p.Id).ToArray();
    }

    /// <summary>A purchase in the primary test user's Personal space unless
    /// told otherwise, ready for <see cref="SaveExpensesAsync"/>.</summary>
    public Expense Purchase(
        string merchant,
        DateTime date,
        decimal total = 10m,
        SpendingCategory category = SpendingCategory.Other,
        bool paid = true,
        string? ownerId = null,
        IEnumerable<string>? items = null,
        long? spaceId = null) => new()
    {
        SpaceId = ResolveSpaceId(ownerId, spaceId),
        PaidByUserId = ownerId ?? OwnerId,
        Merchant = merchant,
        Date = date,
        Total = total,
        Category = category,
        Paid = paid,
        Items = (items ?? Enumerable.Empty<string>())
            .Select((name, index) => new ExpenseItem { Position = index, Name = name, Amount = 1m })
            .ToList(),
    };

    private long ResolveSpaceId(string? ownerId, long? spaceId) =>
        spaceId ?? (ownerId == OtherOwnerId ? OtherPersonalSpaceId : PersonalSpaceId);

    /// <summary>
    /// Arranges one bill through the API rather than the DbContext, so it takes
    /// the same mapping and stamping path the tests are asserting against.
    /// </summary>
    /// <param name="client">
    /// Whose bill it is. Defaults to the primary user; pass
    /// <see cref="OtherClient"/> to arrange data the primary user must not see.
    /// </param>
    public async Task<BillDto> CreateBillAsync(
        string payeeName = "Acme Corp",
        decimal paymentDue = 100.00m,
        bool paid = false,
        DateTime? dueDate = null,
        HttpClient? client = null)
    {
        var response = await (client ?? Client).PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = payeeName,
            DueDate = dueDate ?? new DateTime(2026, 3, 15, 0, 0, 0, DateTimeKind.Utc),
            PaymentDue = paymentDue,
            Paid = paid,
        });

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BillDto>())!;
    }

    /// <summary>Arranges one expense through the API, so it takes the same
    /// mapping and stamping path the tests assert against.</summary>
    public async Task<ExpenseDto> CreateExpenseAsync(
        string merchant = "Corner Grocery",
        decimal total = 25.00m,
        DateTime? date = null,
        SpendingCategory category = SpendingCategory.Groceries,
        bool paid = true,
        List<ExpenseItemDto>? items = null,
        HttpClient? client = null)
    {
        var response = await (client ?? Client).PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = merchant,
            Date = date ?? new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc),
            Total = total,
            Category = category,
            Paid = paid,
            Items = items ?? new List<ExpenseItemDto>(),
        });

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;
    }

    /// <summary>
    /// Fetches one page of the list endpoint. The query string is written out
    /// literally rather than built from <see cref="BillQuery"/>, so a test
    /// exercises the same parsing a browser would rather than the round trip of
    /// the type that does the parsing.
    /// </summary>
    public async Task<PagedResult<BillDto>> GetPageAsync(string? query = null, HttpClient? client = null)
    {
        var url = string.IsNullOrEmpty(query) ? Routes.Bills : $"{Routes.Bills}?{query}";
        return (await (client ?? Client).GetFromJsonAsync<PagedResult<BillDto>>(url))!;
    }

    public async Task<BillSummary> GetSummaryAsync(string? query = null, HttpClient? client = null)
    {
        var url = string.IsNullOrEmpty(query) ? Routes.Summary : $"{Routes.Summary}?{query}";
        return (await (client ?? Client).GetFromJsonAsync<BillSummary>(url))!;
    }

    public async Task<CappedList<ExpenseDto>> GetExpensesAsync(string? query = null, HttpClient? client = null)
    {
        var url = string.IsNullOrEmpty(query) ? Routes.Expenses : $"{Routes.Expenses}?{query}";
        return (await (client ?? Client).GetFromJsonAsync<CappedList<ExpenseDto>>(url))!;
    }

    /// <summary>Arranges one repeating bill through POST, which starts its
    /// series in the same write.</summary>
    public async Task<BillDto> CreateRepeatingBillAsync(
        string payeeName,
        DateTime dueDate,
        RepeatUnit unit = RepeatUnit.Month,
        int every = 1,
        bool paysItself = false,
        decimal paymentDue = 100.00m,
        bool paid = false,
        bool chargedToCard = false,
        HttpClient? client = null)
    {
        var response = await (client ?? Client).PostAsJsonAsync(Routes.Bills, new BillDto
        {
            PayeeName = payeeName,
            DueDate = dueDate,
            PaymentDue = paymentDue,
            Paid = paid,
            ChargedToCard = chargedToCard,
            Repeat = new BillRepeat { Unit = unit, Every = every, PaysItself = paysItself },
        });

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BillDto>())!;
    }

    /// <summary>The series a bill belongs to, read past the ownership filter
    /// (there is no request here).</summary>
    public async Task<BillSeries> ReadSeriesOfAsync(long billId)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var seriesId = await db.Bills
            .IgnoreQueryFilters()
            .Where(b => b.Id == billId)
            .Select(b => b.SeriesId)
            .SingleAsync();

        return await db.BillSeries
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(s => s.Id == seriesId);
    }

    /// <summary>A series' bills, earliest first.</summary>
    public async Task<List<Bill>> ReadSeriesBillsAsync(long seriesId)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        return await db.Bills
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(b => b.SeriesId == seriesId)
            .OrderBy(b => b.DueDate)
            .ToListAsync();
    }

    /// <summary>Puts an existing bill into a series — for arranging a series'
    /// history without waiting for catch-up to make it.</summary>
    public Task AddToSeriesAsync(long billId, long seriesId) =>
        ExecuteSqlAsync($"UPDATE \"Bills\" SET \"SeriesId\" = {seriesId} WHERE \"Id\" = {billId}");

    public Task SetLastDueDateAsync(long seriesId, DateTime date) =>
        ExecuteSqlAsync(
            $"UPDATE \"BillSeries\" SET \"LastDueDate\" = '{date:yyyy-MM-dd}T00:00:00Z' WHERE \"Id\" = {seriesId}");

    public async Task<ExpenseSummary> GetExpenseSummaryAsync(string? query = null, HttpClient? client = null)
    {
        var url = string.IsNullOrEmpty(query) ? Routes.ExpenseSummary : $"{Routes.ExpenseSummary}?{query}";
        return (await (client ?? Client).GetFromJsonAsync<ExpenseSummary>(url))!;
    }

    /// <summary>Arranges one bank account through the API.</summary>
    public async Task<BankAccountDto> CreateAccountAsync(
        string name = "TD Visa",
        AccountKind kind = AccountKind.CreditCard,
        HttpClient? client = null)
    {
        var response = await (client ?? Client).PostAsJsonAsync(
            Routes.BankAccounts, new BankAccountDto { Name = name, Kind = kind });

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<BankAccountDto>())!;
    }

    /// <summary>An account as stored, past the ownership filter (there is no
    /// request here).</summary>
    public async Task<BankAccount?> ReadAccountAsync(long id)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.BankAccounts
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == id);
    }

    /// <summary>Every stored bank row, in the order they were saved.</summary>
    public async Task<List<BankRow>> ReadBankRowsAsync()
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.BankRows
            .IgnoreQueryFilters()
            .AsNoTracking()
            .OrderBy(r => r.Id)
            .ToListAsync();
    }

    /// <summary>Stores bank rows straight through the DbContext. Each keeps
    /// the OwnerId it was built with.</summary>
    public async Task SaveBankRowsAsync(params BankRow[] rows)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.BankRows.AddRange(rows);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Upserts a <see cref="UserSubscription"/> row for <paramref name="userId"/>
    /// directly in the database so tests can arrange Free, Pro, PastDue, or
    /// Canceled states without going through Stripe.
    /// </summary>
    public async Task SetUserSubscriptionAsync(
        string userId,
        SubscriptionStatus status,
        string? stripeCustomerId = null,
        string? stripeSubscriptionId = null,
        DateTime? currentPeriodEnd = null,
        bool cancelAtPeriodEnd = false)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var now = Clock.GetUtcNow().UtcDateTime;
        var resolvedPeriodEnd = currentPeriodEnd is { } explicitEnd
            ? UtcDateTime.Normalize(explicitEnd)
            : status == SubscriptionStatus.None
                ? (DateTime?)null
                : now.AddMonths(1);

        var existing = await db.UserSubscriptions
            .SingleOrDefaultAsync(s => s.UserId == userId);

        if (existing is null)
        {
            db.UserSubscriptions.Add(new UserSubscription
            {
                UserId = userId,
                StripeCustomerId = stripeCustomerId,
                StripeSubscriptionId = stripeSubscriptionId,
                Status = status,
                CurrentPeriodStart = status == SubscriptionStatus.None ? null : now,
                CurrentPeriodEnd = resolvedPeriodEnd,
                CancelAtPeriodEnd = cancelAtPeriodEnd,
                UpdatedAt = now,
            });
        }
        else
        {
            if (stripeCustomerId is not null)
            {
                existing.StripeCustomerId = stripeCustomerId;
            }

            if (stripeSubscriptionId is not null)
            {
                existing.StripeSubscriptionId = stripeSubscriptionId;
            }

            existing.Status = status;
            existing.CurrentPeriodStart ??= status == SubscriptionStatus.None ? null : now;
            if (currentPeriodEnd is not null || status == SubscriptionStatus.None || existing.CurrentPeriodEnd is null)
            {
                existing.CurrentPeriodEnd = resolvedPeriodEnd;
            }

            existing.CancelAtPeriodEnd = cancelAtPeriodEnd;
            existing.UpdatedAt = now;
        }

        await db.SaveChangesAsync();
    }
}

public static class Routes
{
    public const string Bills = "/restapi/BillDtos";

    public const string Summary = Bills + "/summary";

    public const string Parse = Bills + "/parse";

    public const string Expenses = "/restapi/expenses";

    public const string ExpenseSummary = Expenses + "/summary";

    public const string ExpensesPaid = Expenses + "/paid";

    public const string ReceiptPhotos = "/restapi/receipt-photos";

    public static string Repeat(long billId) => $"{Bills}/{billId}/repeat";

    public static string ExpensePhotos(long expenseId) => $"{Expenses}/{expenseId}/photos";

    public const string ReceiptRead = "/restapi/receipts/read";

    public const string BankAccounts = "/restapi/bank-accounts";

    public const string Imports = "/restapi/imports";

    public const string ImportRead = Imports + "/read";
}

/// <summary>
/// Photos for the upload routes. Nothing decodes them — the API checks the
/// declared type and the size, and the model is faked — so a few recognisable
/// bytes stand in for an image.
/// </summary>
public static class TestPhotos
{
    public const string Jpeg = "image/jpeg";

    /// <summary><paramref name="length"/> bytes, every one of them
    /// <paramref name="fill"/> — so two photos can be told apart when they are
    /// read back.</summary>
    public static byte[] Bytes(byte fill = 7, int length = 16) =>
        Enumerable.Repeat(fill, length).ToArray();

    /// <summary>A multipart body with each photo under the field the API
    /// reads, <c>photos</c>, unless another field is named.</summary>
    public static MultipartFormDataContent Form(
        IEnumerable<(string ContentType, byte[] Bytes)> photos,
        string field = "photos")
    {
        var form = new MultipartFormDataContent();
        var number = 0;

        foreach (var (contentType, bytes) in photos)
        {
            var part = new ByteArrayContent(bytes);
            part.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            form.Add(part, field, $"receipt-{++number}");
        }

        return form;
    }

    /// <summary><paramref name="count"/> small JPEGs, filled 1, 2, 3…</summary>
    public static MultipartFormDataContent Jpegs(int count) =>
        Form(Enumerable.Range(1, count).Select(n => (Jpeg, Bytes((byte)n))));
}

/// <summary>
/// Every test class joins this collection, so xUnit runs them serially and the
/// single shared container is never truncated out from under a test in another
/// class.
/// </summary>
[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<PostgresApiFixture>
{
    public const string Name = "api";
}

/// <summary>
/// Truncates the table before every test. xUnit builds a fresh instance of the
/// test class per test, so <see cref="InitializeAsync"/> runs per test, not per
/// class — stricter isolation than the collection alone provides.
/// </summary>
[Collection(ApiCollection.Name)]
public abstract class ApiTestBase : IAsyncLifetime
{
    protected ApiTestBase(PostgresApiFixture fixture) => Fixture = fixture;

    protected PostgresApiFixture Fixture { get; }

    protected HttpClient Client => Fixture.Client;

    public Task InitializeAsync() => Fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;
}
