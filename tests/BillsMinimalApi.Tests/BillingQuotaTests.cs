using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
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

namespace BillsMinimalApi.Tests;

public sealed class BillingQuotaTests : ApiTestBase
{
    private const string SpacesRoute = "/restapi/spaces";
    private const string InvitesRoute = "/restapi/invites";
    private const string ExportRoute = Routes.Bills + "/export";

    public BillingQuotaTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private sealed record QuotaProblemDetails(
        int? Status,
        string? Title,
        string? Detail,
        string? Code,
        bool? UpgradeAvailable,
        long? Limit,
        long? Used);

    private static DateTime D(int year, int month, int day) =>
        new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private async Task<(HttpClient Client, MeDto Me, long PersonalSpaceId)> RegisterFreshAsync(
        string? displayName = null,
        HttpClient? anonymousClient = null)
    {
        var email = $"quota-{Guid.NewGuid():N}@tests.local";
        var anon = anonymousClient ?? Fixture.AnonymousClient;
        using var response = await anon.PostAsJsonAsync("/auth/register", new RegisterRequest
        {
            Email = email,
            Password = PostgresApiFixture.Password,
            DisplayName = displayName,
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
        var client = Fixture.CreateClientWithToken(auth.Token);
        var me = (await client.GetFromJsonAsync<MeDto>("/auth/me"))!;

        var personalSpaceId = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.Spaces
                .AsNoTracking()
                .Where(s => s.PersonalOwnerId == me.Id)
                .Select(s => s.Id)
                .SingleAsync();
        });

        return (client, me, personalSpaceId);
    }

    private static async Task<QuotaProblemDetails> ReadQuotaProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        int? status = root.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.Number
            ? s.GetInt32()
            : null;
        string? title = root.TryGetProperty("title", out var t) ? t.GetString() : null;
        string? detail = root.TryGetProperty("detail", out var d) ? d.GetString() : null;
        string? code = root.TryGetProperty("code", out var c) ? c.GetString() : null;
        bool? upgradeAvailable = root.TryGetProperty("upgradeAvailable", out var u)
            && u.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? u.GetBoolean()
            : null;
        long? limit = root.TryGetProperty("limit", out var l) && l.ValueKind == JsonValueKind.Number
            ? l.GetInt64()
            : null;
        long? used = root.TryGetProperty("used", out var usedEl) && usedEl.ValueKind == JsonValueKind.Number
            ? usedEl.GetInt64()
            : null;

        return new QuotaProblemDetails(status, title, detail, code, upgradeAvailable, limit, used);
    }

    private static async Task<SpaceDto> CreateSpaceAsync(HttpClient client, string name)
    {
        using var response = await client.PostAsJsonAsync(SpacesRoute, new CreateSpaceRequest(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SpaceDto>())!;
    }

    private static async Task<CreatedInviteDto> CreateInviteAsync(HttpClient client, long spaceId)
    {
        using var response = await client.PostAsync($"{SpacesRoute}/{spaceId}/invites", content: null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreatedInviteDto>())!;
    }

    private Task<int> GetScanCountAsync(string userId, string yearMonth) =>
        Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.ReceiptScanUsages
                .AsNoTracking()
                .Where(u => u.UserId == userId && u.YearMonth == yearMonth)
                .Select(u => u.ScanCount)
                .SingleOrDefaultAsync();
        });

    private async Task SeedUploadedPhotoAsync(
        long expenseId,
        long spaceId,
        string uploadedByUserId,
        long sizeBytes,
        int position = 1)
    {
        await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var key = PhotoStorageKeys.NewKey();
            db.ReceiptPhotos.Add(new ReceiptPhoto
            {
                ExpenseId = expenseId,
                SpaceId = spaceId,
                UploadedByUserId = uploadedByUserId,
                Position = position,
                ContentType = "image/jpeg",
                StorageKey = key,
                SizeBytes = sizeBytes,
            });
            await db.SaveChangesAsync();
        });
    }

    // -- Receipt scan quota ------------------------------------------------------

    [Fact]
    public async Task Free_user_can_scan_5_receipts_and_6th_returns_402_with_receipt_scan_limit()
    {
        Fixture.Clock.Set(D(2026, 12, 12));
        var (client, me, _) = await RegisterFreshAsync("Free Scanner");

        for (var i = 0; i < PlanLimits.FreeMonthlyReceiptScans; i++)
        {
            using var ok = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        Assert.Equal(PlanLimits.FreeMonthlyReceiptScans, Fixture.ReceiptReader.Calls.Count);

        using var blocked = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
        var problem = await ReadQuotaProblemAsync(blocked);

        Assert.Equal(402, problem.Status);
        Assert.Equal(QuotaErrorCodes.ReceiptScanLimit, problem.Code);
        Assert.Equal(PlanLimits.FreeMonthlyReceiptScans, problem.Limit);
        Assert.Equal(PlanLimits.FreeMonthlyReceiptScans, problem.Used);
        Assert.True(problem.UpgradeAvailable);
        Assert.Contains("5", problem.Detail);

        // Provider was never called on the 402 attempt.
        Assert.Equal(PlanLimits.FreeMonthlyReceiptScans, Fixture.ReceiptReader.Calls.Count);
        Assert.Equal(PlanLimits.FreeMonthlyReceiptScans, await GetScanCountAsync(me.Id, "2026-12"));
    }

    [Fact]
    public async Task Failed_provider_read_does_not_consume_monthly_scan_quota()
    {
        Fixture.Clock.Set(D(2026, 12, 12));
        var (client, me, _) = await RegisterFreshAsync("Failure Refund");

        // 1. Reader returns Failed(...) -> 200 Readable=false, quota refunded to 0.
        Fixture.ReceiptReader.Fails(ReceiptReadings.CouldNotRead);
        using (var failedResponse = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1)))
        {
            Assert.Equal(HttpStatusCode.OK, failedResponse.StatusCode);
            var reading = (await failedResponse.Content.ReadFromJsonAsync<ReceiptReading>())!;
            Assert.False(reading.Readable);
        }

        // 2. Reader throws -> 200 Readable=false, quota refunded to 0.
        Fixture.ReceiptReader.Respond = _ => throw new HttpRequestException("upstream 503");
        using (var threwResponse = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1)))
        {
            Assert.Equal(HttpStatusCode.OK, threwResponse.StatusCode);
            var reading = (await threwResponse.Content.ReadFromJsonAsync<ReceiptReading>())!;
            Assert.False(reading.Readable);
        }

        // 3. Invalid 400 upload does not consume quota.
        using (var badUpload = await client.PostAsync(
            Routes.ReceiptRead,
            new MultipartFormDataContent { { new StringContent("no file"), "note" } }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badUpload.StatusCode);
        }

        Assert.Equal(0, await GetScanCountAsync(me.Id, "2026-12"));

        // User still has all 5 billable scans available.
        Fixture.ReceiptReader.Reset();
        for (var i = 0; i < PlanLimits.FreeMonthlyReceiptScans; i++)
        {
            using var ok = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var sixth = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
        var problem = await ReadQuotaProblemAsync(sixth);
        Assert.Equal(QuotaErrorCodes.ReceiptScanLimit, problem.Code);
    }

    [Fact]
    public async Task Unconfigured_reader_does_not_consume_monthly_scan_quota()
    {
        Fixture.Clock.Set(D(2026, 12, 12));

        await using var unconfiguredFactory = PostgresApiFixture
            .WithReceiptReader(new WebApplicationFactory<Program>(), new UnconfiguredReceiptReader())
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(Fixture.Clock);
            }));

        using var anon = unconfiguredFactory.CreateClient();
        var email = $"unconf-{Guid.NewGuid():N}@tests.local";
        using var regResp = await anon.PostAsJsonAsync("/auth/register", new RegisterRequest
        {
            Email = email,
            Password = PostgresApiFixture.Password,
        });
        regResp.EnsureSuccessStatusCode();
        var auth = (await regResp.Content.ReadFromJsonAsync<AuthResponse>())!;

        using var client = unconfiguredFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        var me = (await client.GetFromJsonAsync<MeDto>("/auth/me"))!;

        for (var i = 0; i < PlanLimits.FreeMonthlyReceiptScans + 2; i++)
        {
            using var response = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var reading = (await response.Content.ReadFromJsonAsync<ReceiptReading>())!;
            Assert.False(reading.Readable);
            Assert.Equal(ReceiptReadings.NotSetUp, reading.Note);
        }

        Assert.Equal(0, await GetScanCountAsync(me.Id, "2026-12"));
    }

    [Fact]
    public async Task Month_rollover_resets_monthly_scan_quota_to_zero()
    {
        Fixture.Clock.Set(D(2026, 12, 31));
        var (client, me, _) = await RegisterFreshAsync("Rollover User");

        for (var i = 0; i < PlanLimits.FreeMonthlyReceiptScans; i++)
        {
            using var ok = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var capped = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
        Assert.Equal(HttpStatusCode.PaymentRequired, capped.StatusCode);

        // Advance into the next UTC calendar month.
        Fixture.Clock.Set(D(2027, 1, 1));

        var usageInNewMonth = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var entitlements = sp.GetRequiredService<EntitlementService>();
            return await entitlements.GetUsageAsync(me.Id, CancellationToken.None);
        });
        Assert.Equal("2027-01", usageInNewMonth.UsageMonth);
        Assert.Equal(0, usageInNewMonth.ScansUsedThisMonth);

        using var allowedAgain = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
        Assert.Equal(HttpStatusCode.OK, allowedAgain.StatusCode);

        Assert.Equal(5, await GetScanCountAsync(me.Id, "2026-12"));
        Assert.Equal(1, await GetScanCountAsync(me.Id, "2027-01"));
    }

    [Fact]
    public async Task Upgrading_mid_month_raises_scan_cap_immediately_from_5_to_150()
    {
        Fixture.Clock.Set(D(2026, 12, 10));
        var (client, me, _) = await RegisterFreshAsync("Mid Month Upgrader");

        for (var i = 0; i < PlanLimits.FreeMonthlyReceiptScans; i++)
        {
            using var ok = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var blockedFree = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
        Assert.Equal(HttpStatusCode.PaymentRequired, blockedFree.StatusCode);

        // Upgrade to Pro mid-month -> existing count (5) stays, ceiling jumps immediately to 150.
        await Fixture.SetUserSubscriptionAsync(me.Id, SubscriptionStatus.Active);

        using var sixthAllowed = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
        Assert.Equal(HttpStatusCode.OK, sixthAllowed.StatusCode);
        Assert.Equal(6, await GetScanCountAsync(me.Id, "2026-12"));

        // Push usage right to the 150 Pro cap and confirm 151st fails with upgradeAvailable: false.
        await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var row = await db.ReceiptScanUsages.SingleAsync(u => u.UserId == me.Id && u.YearMonth == "2026-12");
            row.ScanCount = PlanLimits.ProMonthlyReceiptScans;
            await db.SaveChangesAsync();
        });

        using var proCapped = await client.PostAsync(Routes.ReceiptRead, TestPhotos.Jpegs(1));
        var proProblem = await ReadQuotaProblemAsync(proCapped);
        Assert.Equal(QuotaErrorCodes.ReceiptScanLimit, proProblem.Code);
        Assert.Equal(PlanLimits.ProMonthlyReceiptScans, proProblem.Limit);
        Assert.Equal(PlanLimits.ProMonthlyReceiptScans, proProblem.Used);
        Assert.False(proProblem.UpgradeAvailable);
    }

    // -- Photo storage quota -----------------------------------------------------

    [Fact]
    public async Task Free_user_photo_upload_exceeding_50MB_returns_402_and_leaves_no_orphaned_files()
    {
        var (client, me, personalSpaceId) = await RegisterFreshAsync("Photo Cap");
        var expense = await Fixture.CreateExpenseAsync(merchant: "Camera Shop", client: client);

        await SeedUploadedPhotoAsync(
            expense.Id,
            personalSpaceId,
            me.Id,
            PlanLimits.FreePhotoStorageBytes - 100,
            position: 1);

        var filesBefore = GetStoredFiles(Fixture.PhotoStorageDirectory);

        // Exceeds 50 MB by 100 bytes -> rejected before writing to disk.
        using var overForm = TestPhotos.Form([(TestPhotos.Jpeg, TestPhotos.Bytes(fill: 9, length: 200))]);
        using var overResponse = await client.PostAsync(Routes.ExpensePhotos(expense.Id), overForm);
        var problem = await ReadQuotaProblemAsync(overResponse);

        Assert.Equal(QuotaErrorCodes.PhotoStorageLimit, problem.Code);
        Assert.Equal(PlanLimits.FreePhotoStorageBytes, problem.Limit);
        Assert.Equal(PlanLimits.FreePhotoStorageBytes - 100, problem.Used);
        Assert.True(problem.UpgradeAvailable);
        Assert.Contains("50 MB", problem.Detail);

        var filesAfterOver = GetStoredFiles(Fixture.PhotoStorageDirectory);
        Assert.Equal(filesBefore.Length, filesAfterOver.Length);

        // Exactly hitting 50 MB (100 bytes) succeeds and stamps UploadedByUserId.
        using var exactForm = TestPhotos.Form([(TestPhotos.Jpeg, TestPhotos.Bytes(fill: 4, length: 100))]);
        using var exactResponse = await client.PostAsync(Routes.ExpensePhotos(expense.Id), exactForm);
        Assert.Equal(HttpStatusCode.Created, exactResponse.StatusCode);

        var stampedUploader = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.ReceiptPhotos
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(p => p.ExpenseId == expense.Id && p.Position == 2)
                .Select(p => p.UploadedByUserId)
                .SingleAsync();
        });
        Assert.Equal(me.Id, stampedUploader);
    }

    [Fact]
    public async Task Concurrent_photo_uploads_exceeding_50MB_reject_loser_with_402_and_leave_no_orphaned_files()
    {
        var tempPhotoDir = Path.Combine(Path.GetTempPath(), $"bills-photo-race-{Guid.NewGuid():N}");
        var innerStore = new LocalFileReceiptPhotoStore(tempPhotoDir);
        var store = new BarrierPhotoStore(innerStore, expectedConcurrentPuts: 2);

        await using var factory = PostgresApiFixture
            .WithReceiptReader(new WebApplicationFactory<Program>(), Fixture.ReceiptReader)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                var workers = services
                    .Where(d => d.ServiceType == typeof(IHostedService)
                        && d.ImplementationType == typeof(PhotoDeletionWorker))
                    .ToList();
                foreach (var worker in workers)
                {
                    services.Remove(worker);
                }

                services.RemoveAll<IReceiptPhotoStore>();
                services.AddSingleton<IReceiptPhotoStore>(store);
                services.RemoveAll<IBillingGateway>();
                services.AddSingleton<IBillingGateway>(Fixture.BillingGateway);
            }));

        try
        {
            using var anon = factory.CreateClient();
            var email = $"photorace-{Guid.NewGuid():N}@tests.local";
            using var regResp = await anon.PostAsJsonAsync("/auth/register", new RegisterRequest
            {
                Email = email,
                Password = PostgresApiFixture.Password,
            });
            regResp.EnsureSuccessStatusCode();
            var auth = (await regResp.Content.ReadFromJsonAsync<AuthResponse>())!;

            using var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
            var me = (await client.GetFromJsonAsync<MeDto>("/auth/me"))!;

            var expense1 = await Fixture.CreateExpenseAsync(merchant: "Store 1", client: client);
            var expense2 = await Fixture.CreateExpenseAsync(merchant: "Store 2", client: client);

            var personalSpaceId = await Fixture.ExecuteInScopeAsync(async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                return await db.Spaces
                    .AsNoTracking()
                    .Where(s => s.PersonalOwnerId == me.Id)
                    .Select(s => s.Id)
                    .SingleAsync();
            });

            // 50 MB - 300 bytes already stored; two concurrent 200-byte uploads both pass pre-check,
            // both write to object storage, and the locked commit check rejects the loser and cleans up.
            await SeedUploadedPhotoAsync(
                expense1.Id,
                personalSpaceId,
                me.Id,
                PlanLimits.FreePhotoStorageBytes - 300,
                position: 1);

            using var form1 = TestPhotos.Form([(TestPhotos.Jpeg, TestPhotos.Bytes(fill: 1, length: 200))]);
            using var form2 = TestPhotos.Form([(TestPhotos.Jpeg, TestPhotos.Bytes(fill: 2, length: 200))]);

            var task1 = client.PostAsync(Routes.ExpensePhotos(expense1.Id), form1);
            var task2 = client.PostAsync(Routes.ExpensePhotos(expense2.Id), form2);

            var responses = await Task.WhenAll(task1, task2);
            try
            {
                Assert.Equal(2, store.PutCalls);

                var created = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
                var rejected = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.PaymentRequired);

                var problem = await ReadQuotaProblemAsync(rejected);
                Assert.Equal(QuotaErrorCodes.PhotoStorageLimit, problem.Code);
                Assert.True(problem.UpgradeAvailable);

                // Only the winning object remains on disk; zero orphaned files and zero pending deletions.
                var filesOnDisk = Directory.GetFiles(tempPhotoDir, "*", SearchOption.AllDirectories);
                Assert.Single(filesOnDisk);

                var (dbCount, pendingCount) = await Fixture.ExecuteInScopeAsync(async sp =>
                {
                    var db = sp.GetRequiredService<AppDbContext>();
                    var photos = await db.ReceiptPhotos
                        .IgnoreQueryFilters()
                        .CountAsync(p => p.UploadedByUserId == me.Id);
                    var pending = await db.PendingPhotoDeletions.CountAsync();
                    return (photos, pending);
                });
                Assert.Equal(2, dbCount); // seeded row + 1 winner
                Assert.Equal(0, pendingCount);
            }
            finally
            {
                foreach (var r in responses)
                {
                    r.Dispose();
                }
            }
        }
        finally
        {
            if (Directory.Exists(tempPhotoDir))
            {
                Directory.Delete(tempPhotoDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Deleting_photo_or_leaving_shared_space_frees_photo_storage_quota()
    {
        var (aliceClient, alice, _) = await RegisterFreshAsync("Alice Photos");
        var (bobClient, _, _) = await RegisterFreshAsync("Bob Photos");

        var shared = await CreateSpaceAsync(aliceClient, "Shared Receipts");
        var invite = await CreateInviteAsync(aliceClient, shared.Id);
        using (var joinResp = await bobClient.PostAsync($"{InvitesRoute}/{invite.Token}/join", null))
        {
            Assert.Equal(HttpStatusCode.OK, joinResp.StatusCode);
        }

        using var sharedAlice = Fixture.WithSpace(aliceClient, shared.Id);

        // Alice uploads/stores 50 MB in the shared space (paid by Alice and split 100% to Alice so Alice has $0 balance and can leave).
        var sharedExpResp = await sharedAlice.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = "Shared Bulk",
            Date = D(2026, 12, 10),
            Total = 50.00m,
            Category = SpendingCategory.Other,
            Paid = true,
            PaidByUserId = alice.Id,
            SplitUserIds = [alice.Id],
        });
        Assert.Equal(HttpStatusCode.Created, sharedExpResp.StatusCode);
        var sharedExpense = (await sharedExpResp.Content.ReadFromJsonAsync<ExpenseDto>())!;

        await SeedUploadedPhotoAsync(
            sharedExpense.Id,
            shared.Id,
            alice.Id,
            PlanLimits.FreePhotoStorageBytes - 150,
            position: 1);

        // Upload a real 150-byte photo in shared space -> hits exact 50 MB.
        using (var fillForm = TestPhotos.Form([(TestPhotos.Jpeg, TestPhotos.Bytes(fill: 5, length: 150))]))
        using (var fillResp = await sharedAlice.PostAsync(Routes.ExpensePhotos(sharedExpense.Id), fillForm))
        {
            Assert.Equal(HttpStatusCode.Created, fillResp.StatusCode);
        }

        var personalExpense = await Fixture.CreateExpenseAsync(merchant: "Personal Coffee", client: aliceClient);

        // Personal upload is now blocked because Alice's quota counts her uploads across all spaces she belongs to.
        using (var blockedForm = TestPhotos.Form([(TestPhotos.Jpeg, TestPhotos.Bytes(fill: 6, length: 100))]))
        using (var blockedResp = await aliceClient.PostAsync(Routes.ExpensePhotos(personalExpense.Id), blockedForm))
        {
            var problem = await ReadQuotaProblemAsync(blockedResp);
            Assert.Equal(QuotaErrorCodes.PhotoStorageLimit, problem.Code);
            Assert.Equal(PlanLimits.FreePhotoStorageBytes, problem.Used);
        }

        // 1. Deleting the 150-byte photo frees 150 bytes immediately.
        var uploadedPhotoId = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.ReceiptPhotos
                .IgnoreQueryFilters()
                .Where(p => p.ExpenseId == sharedExpense.Id && p.Position == 2)
                .Select(p => p.Id)
                .SingleAsync();
        });
        using (var delResp = await sharedAlice.DeleteAsync($"{Routes.ReceiptPhotos}/{uploadedPhotoId}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, delResp.StatusCode);
        }

        using (var smallPersonalForm = TestPhotos.Form([(TestPhotos.Jpeg, TestPhotos.Bytes(fill: 7, length: 150))]))
        using (var smallPersonalResp = await aliceClient.PostAsync(Routes.ExpensePhotos(personalExpense.Id), smallPersonalForm))
        {
            Assert.Equal(HttpStatusCode.Created, smallPersonalResp.StatusCode);
        }

        // Now Alice is back at 50 MB total (50MB-150 in shared + 150 in Personal) -> another upload is blocked.
        using (var blockedAgainForm = TestPhotos.Form([(TestPhotos.Jpeg, TestPhotos.Bytes(fill: 8, length: 100))]))
        using (var blockedAgainResp = await aliceClient.PostAsync(Routes.ExpensePhotos(personalExpense.Id), blockedAgainForm))
        {
            Assert.Equal(HttpStatusCode.PaymentRequired, blockedAgainResp.StatusCode);
        }

        // 2. Alice leaves the shared space -> photos in that space no longer count against her quota.
        using (var leaveResp = await aliceClient.PostAsync($"{SpacesRoute}/{shared.Id}/leave", null))
        {
            Assert.Equal(HttpStatusCode.NoContent, leaveResp.StatusCode);
        }

        using var postLeaveForm = TestPhotos.Form([(TestPhotos.Jpeg, TestPhotos.Bytes(fill: 9, length: 1024))]);
        using var postLeaveResp = await aliceClient.PostAsync(Routes.ExpensePhotos(personalExpense.Id), postLeaveForm);
        Assert.Equal(HttpStatusCode.Created, postLeaveResp.StatusCode);
    }

    // -- Shared spaces & member caps ---------------------------------------------

    [Fact]
    public async Task Free_user_can_create_1_shared_space_and_2nd_returns_402_shared_space_limit()
    {
        var (client, _, _) = await RegisterFreshAsync("One Space Free");

        var first = await CreateSpaceAsync(client, "Household");
        Assert.Equal("Household", first.Name);

        using var second = await client.PostAsJsonAsync(SpacesRoute, new CreateSpaceRequest("Cottage"));
        var problem = await ReadQuotaProblemAsync(second);

        Assert.Equal(QuotaErrorCodes.SharedSpaceLimit, problem.Code);
        Assert.Equal(PlanLimits.FreeMaxSharedSpaces, problem.Limit);
        Assert.Equal(PlanLimits.FreeMaxSharedSpaces, problem.Used);
        Assert.True(problem.UpgradeAvailable);
    }

    [Fact]
    public async Task Free_user_already_in_1_shared_space_cannot_join_another_and_invite_remains_unused()
    {
        var (freeClient, freeUser, _) = await RegisterFreshAsync("Free Joiner");
        var (proClient, proUser, _) = await RegisterFreshAsync("Pro Inviter");
        await Fixture.SetUserSubscriptionAsync(proUser.Id, SubscriptionStatus.Active);

        // Free user already owns 1 shared space.
        await CreateSpaceAsync(freeClient, "Existing Home");

        var targetSpace = await CreateSpaceAsync(proClient, "Trip");
        var invite = await CreateInviteAsync(proClient, targetSpace.Id);

        // Attempting to join 2nd shared space fails with 402 and does NOT consume invite.
        using var joinBlocked = await freeClient.PostAsync($"{InvitesRoute}/{invite.Token}/join", null);
        var problem = await ReadQuotaProblemAsync(joinBlocked);

        Assert.Equal(QuotaErrorCodes.SharedSpaceLimit, problem.Code);
        Assert.Equal(PlanLimits.FreeMaxSharedSpaces, problem.Limit);
        Assert.Equal(PlanLimits.FreeMaxSharedSpaces, problem.Used);
        Assert.True(problem.UpgradeAvailable);

        var dbInviteAfter402 = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.SpaceInvites.AsNoTracking().SingleAsync(i => i.Id == invite.Id);
        });
        Assert.Null(dbInviteAfter402.UsedAt);
        Assert.Null(dbInviteAfter402.UsedByUserId);

        // Preview still shows the invite as active.
        using var preview = await freeClient.GetAsync($"{InvitesRoute}/{invite.Token}");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);

        // After upgrading to Pro, retrying the exact same invite token succeeds!
        await Fixture.SetUserSubscriptionAsync(freeUser.Id, SubscriptionStatus.Active);

        using var retryJoin = await freeClient.PostAsync($"{InvitesRoute}/{invite.Token}/join", null);
        Assert.Equal(HttpStatusCode.OK, retryJoin.StatusCode);
        var joined = (await retryJoin.Content.ReadFromJsonAsync<JoinSpaceResult>())!;
        Assert.Equal(targetSpace.Id, joined.SpaceId);
        Assert.False(joined.AlreadyMember);
    }

    [Fact]
    public async Task Free_space_at_2_members_blocks_3rd_free_join_and_invite_create_with_402_space_member_limit()
    {
        var (ownerClient, _, _) = await RegisterFreshAsync("Free Owner");
        var (secondClient, _, _) = await RegisterFreshAsync("Free Second");
        var (thirdClient, _, _) = await RegisterFreshAsync("Free Third");

        var space = await CreateSpaceAsync(ownerClient, "Two Max");

        // Create two active invites while space still has 1 member.
        var invite1 = await CreateInviteAsync(ownerClient, space.Id);
        var invite2 = await CreateInviteAsync(ownerClient, space.Id);

        using (var join1 = await secondClient.PostAsync($"{InvitesRoute}/{invite1.Token}/join", null))
        {
            Assert.Equal(HttpStatusCode.OK, join1.StatusCode);
        }

        // Creating a new invite on a 2-member Free space is refused with 402.
        using var createBlocked = await ownerClient.PostAsync($"{SpacesRoute}/{space.Id}/invites", null);
        var createProblem = await ReadQuotaProblemAsync(createBlocked);
        Assert.Equal(QuotaErrorCodes.SpaceMemberLimit, createProblem.Code);
        Assert.Equal(PlanLimits.FreeMaxMembersPerSharedSpace, createProblem.Limit);
        Assert.Equal(2, createProblem.Used);
        Assert.True(createProblem.UpgradeAvailable);

        // 3rd Free user trying to join via pre-existing invite2 is refused with 402 and invite2 stays unused.
        using var joinBlocked = await thirdClient.PostAsync($"{InvitesRoute}/{invite2.Token}/join", null);
        var joinProblem = await ReadQuotaProblemAsync(joinBlocked);
        Assert.Equal(QuotaErrorCodes.SpaceMemberLimit, joinProblem.Code);
        Assert.Equal(PlanLimits.FreeMaxMembersPerSharedSpace, joinProblem.Limit);
        Assert.Equal(2, joinProblem.Used);
        Assert.True(joinProblem.UpgradeAvailable);

        var dbInvite2 = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.SpaceInvites.AsNoTracking().SingleAsync(i => i.Id == invite2.Id);
        });
        Assert.Null(dbInvite2.UsedAt);
    }

    [Fact]
    public async Task Pro_joiner_unlocks_10_member_cap_on_2_member_free_space()
    {
        var (ownerClient, _, _) = await RegisterFreshAsync("Free Owner");
        var (member2Client, _, _) = await RegisterFreshAsync("Free Member 2");
        var (proClient, proUser, _) = await RegisterFreshAsync("Pro Joiner");
        await Fixture.SetUserSubscriptionAsync(proUser.Id, SubscriptionStatus.Active);

        var space = await CreateSpaceAsync(ownerClient, "Group Trip");
        var invite1 = await CreateInviteAsync(ownerClient, space.Id);
        var proInvite = await CreateInviteAsync(ownerClient, space.Id);

        // 2 Free members fill the Free cap.
        using (var join1 = await member2Client.PostAsync($"{InvitesRoute}/{invite1.Token}/join", null))
        {
            Assert.Equal(HttpStatusCode.OK, join1.StatusCode);
        }

        // Incoming Pro joiner unlocks the 10-member cap and succeeds!
        using (var proJoin = await proClient.PostAsync($"{InvitesRoute}/{proInvite.Token}/join", null))
        {
            Assert.Equal(HttpStatusCode.OK, proJoin.StatusCode);
        }

        // Now that a Pro member belongs to the space, Free friends can join up to 10 total members.
        for (var i = 4; i <= PlanLimits.ProMaxMembersPerSharedSpace; i++)
        {
            var (friendClient, _, _) = await RegisterFreshAsync($"Friend {i}");
            var friendInvite = await CreateInviteAsync(ownerClient, space.Id);
            using var friendJoin = await friendClient.PostAsync($"{InvitesRoute}/{friendInvite.Token}/join", null);
            Assert.Equal(HttpStatusCode.OK, friendJoin.StatusCode);
        }

        // Pre-seed an unused invite check? Wait: at 10 members, invite creation is blocked with upgradeAvailable: false.
        using var createAt10 = await ownerClient.PostAsync($"{SpacesRoute}/{space.Id}/invites", null);
        var createProblem = await ReadQuotaProblemAsync(createAt10);
        Assert.Equal(QuotaErrorCodes.SpaceMemberLimit, createProblem.Code);
        Assert.Equal(PlanLimits.ProMaxMembersPerSharedSpace, createProblem.Limit);
        Assert.Equal(10, createProblem.Used);
        Assert.False(createProblem.UpgradeAvailable);

        // Also test an 11th join attempt against a previously created invite -> 402 with upgradeAvailable: false.
        var (owner2Client, _, _) = await RegisterFreshAsync("Owner 10 Test");
        var (pro2Client, pro2User, _) = await RegisterFreshAsync("Pro 10 Test");
        await Fixture.SetUserSubscriptionAsync(pro2User.Id, SubscriptionStatus.Active);

        var cappedSpace = await CreateSpaceAsync(owner2Client, "Ten Max");
        var extraInvite = await CreateInviteAsync(owner2Client, cappedSpace.Id);
        var pro2Invite = await CreateInviteAsync(owner2Client, cappedSpace.Id);
        using (var pJoin = await pro2Client.PostAsync($"{InvitesRoute}/{pro2Invite.Token}/join", null))
        {
            Assert.Equal(HttpStatusCode.OK, pJoin.StatusCode);
        }

        for (var i = 3; i <= 10; i++)
        {
            var (fClient, _, _) = await RegisterFreshAsync($"Capped Friend {i}");
            var fInvite = await CreateInviteAsync(owner2Client, cappedSpace.Id);
            using var fJoin = await fClient.PostAsync($"{InvitesRoute}/{fInvite.Token}/join", null);
            Assert.Equal(HttpStatusCode.OK, fJoin.StatusCode);
        }

        var (eleventhClient, _, _) = await RegisterFreshAsync("Eleventh Free");
        using var eleventhJoin = await eleventhClient.PostAsync($"{InvitesRoute}/{extraInvite.Token}/join", null);
        var eleventhProblem = await ReadQuotaProblemAsync(eleventhJoin);
        Assert.Equal(QuotaErrorCodes.SpaceMemberLimit, eleventhProblem.Code);
        Assert.Equal(PlanLimits.ProMaxMembersPerSharedSpace, eleventhProblem.Limit);
        Assert.Equal(10, eleventhProblem.Used);
        Assert.False(eleventhProblem.UpgradeAvailable);
    }

    [Fact]
    public async Task Pro_user_can_belong_to_5_shared_spaces_and_6th_returns_402_with_upgradeAvailable_false()
    {
        var (proClient, proUser, _) = await RegisterFreshAsync("Five Spaces Pro");
        await Fixture.SetUserSubscriptionAsync(proUser.Id, SubscriptionStatus.Active);

        for (var i = 1; i <= PlanLimits.ProMaxSharedSpaces; i++)
        {
            await CreateSpaceAsync(proClient, $"Space {i}");
        }

        using var sixthCreate = await proClient.PostAsJsonAsync(SpacesRoute, new CreateSpaceRequest("Space 6"));
        var createProblem = await ReadQuotaProblemAsync(sixthCreate);
        Assert.Equal(QuotaErrorCodes.SharedSpaceLimit, createProblem.Code);
        Assert.Equal(PlanLimits.ProMaxSharedSpaces, createProblem.Limit);
        Assert.Equal(PlanLimits.ProMaxSharedSpaces, createProblem.Used);
        Assert.False(createProblem.UpgradeAvailable);

        // Joining a 6th shared space also returns 402 with upgradeAvailable: false and leaves invite unused.
        var (otherClient, _, _) = await RegisterFreshAsync("Other Owner");
        var otherSpace = await CreateSpaceAsync(otherClient, "Sixth Space");
        var invite = await CreateInviteAsync(otherClient, otherSpace.Id);

        using var sixthJoin = await proClient.PostAsync($"{InvitesRoute}/{invite.Token}/join", null);
        var joinProblem = await ReadQuotaProblemAsync(sixthJoin);
        Assert.Equal(QuotaErrorCodes.SharedSpaceLimit, joinProblem.Code);
        Assert.Equal(PlanLimits.ProMaxSharedSpaces, joinProblem.Limit);
        Assert.Equal(PlanLimits.ProMaxSharedSpaces, joinProblem.Used);
        Assert.False(joinProblem.UpgradeAvailable);

        var dbInvite = await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.SpaceInvites.AsNoTracking().SingleAsync(i => i.Id == invite.Id);
        });
        Assert.Null(dbInvite.UsedAt);
    }

    // -- Bank accounts -----------------------------------------------------------

    [Fact]
    public async Task Free_user_can_create_1_bank_account_and_2nd_returns_402_bank_account_limit()
    {
        var (client, _, _) = await RegisterFreshAsync("Free Bank");

        await Fixture.CreateAccountAsync("TD Chequing", AccountKind.Chequing, client: client);

        using var second = await client.PostAsJsonAsync(
            Routes.BankAccounts,
            new BankAccountDto { Name = "RBC Visa", Kind = AccountKind.CreditCard });
        var problem = await ReadQuotaProblemAsync(second);

        Assert.Equal(QuotaErrorCodes.BankAccountLimit, problem.Code);
        Assert.Equal(PlanLimits.FreeMaxBankAccounts, problem.Limit);
        Assert.Equal(PlanLimits.FreeMaxBankAccounts, problem.Used);
        Assert.True(problem.UpgradeAvailable);
    }

    [Fact]
    public async Task Pro_user_can_create_multiple_bank_accounts()
    {
        var (client, me, _) = await RegisterFreshAsync("Pro Bank");
        await Fixture.SetUserSubscriptionAsync(me.Id, SubscriptionStatus.Active);

        await Fixture.CreateAccountAsync("TD Chequing", AccountKind.Chequing, client: client);
        await Fixture.CreateAccountAsync("TD Visa", AccountKind.CreditCard, client: client);
        await Fixture.CreateAccountAsync("Amex Cobalt", AccountKind.CreditCard, client: client);

        var accounts = (await client.GetFromJsonAsync<List<BankAccountDto>>(Routes.BankAccounts))!;
        Assert.Equal(3, accounts.Count);
    }

    // -- Reports CSV export ------------------------------------------------------

    [Fact]
    public async Task Free_user_export_returns_402_csv_export_pro_only_and_Pro_user_gets_200()
    {
        var (client, me, _) = await RegisterFreshAsync("Export Tester");

        var march10 = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);
        var march20 = new DateTime(2026, 3, 20, 0, 0, 0, DateTimeKind.Utc);
        var march31Afternoon = new DateTime(2026, 3, 31, 15, 30, 0, DateTimeKind.Utc);
        var april1 = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc);

        var b2 = await Fixture.CreateBillAsync("March 20 B", 20m, dueDate: march20, client: client);
        var b1 = await Fixture.CreateBillAsync("March 10", 10m, dueDate: march10, client: client);
        var b3 = await Fixture.CreateBillAsync("March 20 A", 30m, dueDate: march20, client: client);
        var b4 = await Fixture.CreateBillAsync("March 31 PM", 40m, dueDate: march31Afternoon, client: client);
        await Fixture.CreateBillAsync("April 1 Out", 50m, dueDate: april1, client: client);

        // Also put a bill in a shared space to verify X-Space-Id scoping.
        var shared = await CreateSpaceAsync(client, "Shared Export");
        using var sharedClient = Fixture.WithSpace(client, shared.Id);
        var sharedBill = await Fixture.CreateBillAsync("Shared Hydro", 75m, dueDate: march10, client: sharedClient);

        // Free user gets 402 on Personal and Shared export, with no numeric limit/used.
        using (var freePersonal = await client.GetAsync($"{ExportRoute}?from=2026-03-01&to=2026-03-31"))
        {
            var problem = await ReadQuotaProblemAsync(freePersonal);
            Assert.Equal(QuotaErrorCodes.CsvExportProOnly, problem.Code);
            Assert.True(problem.UpgradeAvailable);
            Assert.Null(problem.Limit);
            Assert.Null(problem.Used);
        }

        using (var freeShared = await sharedClient.GetAsync($"{ExportRoute}?from=2026-03-01&to=2026-03-31"))
        {
            var problem = await ReadQuotaProblemAsync(freeShared);
            Assert.Equal(QuotaErrorCodes.CsvExportProOnly, problem.Code);
            Assert.True(problem.UpgradeAvailable);
        }

        // Upgrade to Pro -> 200 OK with exact window & (DueDate asc, Id asc) order.
        await Fixture.SetUserSubscriptionAsync(me.Id, SubscriptionStatus.Active);

        using var proPersonal = await client.GetAsync($"{ExportRoute}?from=2026-03-01&to=2026-03-31");
        Assert.Equal(HttpStatusCode.OK, proPersonal.StatusCode);
        var exportedPersonal = (await proPersonal.Content.ReadFromJsonAsync<List<BillDto>>())!;
        Assert.Equal(new[] { b1.Id, b2.Id, b3.Id, b4.Id }, exportedPersonal.Select(b => b.Id).ToArray());

        using var proShared = await sharedClient.GetAsync($"{ExportRoute}?from=2026-03-01&to=2026-03-31");
        Assert.Equal(HttpStatusCode.OK, proShared.StatusCode);
        var exportedShared = (await proShared.Content.ReadFromJsonAsync<List<BillDto>>())!;
        var singleShared = Assert.Single(exportedShared);
        Assert.Equal(sharedBill.Id, singleShared.Id);
    }

    // -- Downgrade behavior ------------------------------------------------------

    [Fact]
    public async Task Downgraded_user_keeps_read_edit_delete_on_existing_spaces_and_bank_accounts_but_cannot_add_new_over_free_cap()
    {
        var (client, me, _) = await RegisterFreshAsync("Downgraded User");
        await Fixture.SetUserSubscriptionAsync(me.Id, SubscriptionStatus.Active);

        var space1 = await CreateSpaceAsync(client, "Household");
        var space2 = await CreateSpaceAsync(client, "Cabin");
        var bank1 = await Fixture.CreateAccountAsync("TD Chequing", AccountKind.Chequing, client: client);
        var bank2 = await Fixture.CreateAccountAsync("RBC Visa", AccountKind.CreditCard, client: client);

        using var space1Client = Fixture.WithSpace(client, space1.Id);
        var space1Bill = await Fixture.CreateBillAsync("Hydro", 110m, dueDate: D(2026, 12, 15), client: space1Client);

        // PastDue still retains Pro.
        await Fixture.SetUserSubscriptionAsync(me.Id, SubscriptionStatus.PastDue);
        using (var pastDueExport = await client.GetAsync(ExportRoute))
        {
            Assert.Equal(HttpStatusCode.OK, pastDueExport.StatusCode);
        }

        // Canceled downgrades immediately to Free.
        await Fixture.SetUserSubscriptionAsync(me.Id, SubscriptionStatus.Canceled);

        // Existing spaces stay readable and editable.
        var spaces = (await client.GetFromJsonAsync<List<SpaceDto>>(SpacesRoute))!;
        Assert.Equal(3, spaces.Count); // Personal + 2 shared

        using var renameResp = await client.PutAsJsonAsync(
            $"{SpacesRoute}/{space2.Id}",
            new RenameSpaceRequest("Lake Cabin", space2.Version));
        Assert.Equal(HttpStatusCode.OK, renameResp.StatusCode);

        // Bills in existing shared space stay readable, editable, and deletable.
        space1Bill.PaymentDue = 125m;
        using var editBillResp = await space1Client.PutAsJsonAsync($"{Routes.Bills}/{space1Bill.Id}", space1Bill);
        Assert.Equal(HttpStatusCode.OK, editBillResp.StatusCode);

        // Existing bank accounts stay readable, editable, and deletable.
        var banks = (await client.GetFromJsonAsync<List<BankAccountDto>>(Routes.BankAccounts))!;
        Assert.Equal(2, banks.Count);

        bank1.Name = "TD Main Chequing";
        using var editBankResp = await client.PutAsJsonAsync($"{Routes.BankAccounts}/{bank1.Id}", bank1);
        Assert.Equal(HttpStatusCode.OK, editBankResp.StatusCode);

        // Creating new shared space or bank account over Free cap is blocked with 402.
        using (var newSpaceResp = await client.PostAsJsonAsync(SpacesRoute, new CreateSpaceRequest("Third")))
        {
            var problem = await ReadQuotaProblemAsync(newSpaceResp);
            Assert.Equal(QuotaErrorCodes.SharedSpaceLimit, problem.Code);
            Assert.Equal(1, problem.Limit);
            Assert.Equal(2, problem.Used);
            Assert.True(problem.UpgradeAvailable);
        }

        using (var newBankResp = await client.PostAsJsonAsync(
            Routes.BankAccounts,
            new BankAccountDto { Name = "BMO", Kind = AccountKind.Chequing }))
        {
            var problem = await ReadQuotaProblemAsync(newBankResp);
            Assert.Equal(QuotaErrorCodes.BankAccountLimit, problem.Code);
            Assert.Equal(1, problem.Limit);
            Assert.Equal(2, problem.Used);
            Assert.True(problem.UpgradeAvailable);
        }

        using (var exportResp = await client.GetAsync(ExportRoute))
        {
            var problem = await ReadQuotaProblemAsync(exportResp);
            Assert.Equal(QuotaErrorCodes.CsvExportProOnly, problem.Code);
        }

        // Deleting existing bank accounts drops count below 1 -> can create 1 again.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Routes.BankAccounts}/{bank1.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Routes.BankAccounts}/{bank2.Id}")).StatusCode);

        var recreated = await Fixture.CreateAccountAsync("Scotia", AccountKind.Chequing, client: client);
        Assert.Equal("Scotia", recreated.Name);
    }

    // -- /auth/me plan -----------------------------------------------------------

    [Fact]
    public async Task Auth_me_returns_effective_plan_for_free_and_pro_users()
    {
        var (client, me, _) = await RegisterFreshAsync("Plan Viewer");
        Assert.Equal(PlanTier.Free, me.Plan);

        using (var putFree = await client.PutAsJsonAsync("/auth/me", new UpdateMeRequest("Plan Viewer 2")))
        {
            Assert.Equal(HttpStatusCode.OK, putFree.StatusCode);
            var updated = (await putFree.Content.ReadFromJsonAsync<MeDto>())!;
            Assert.Equal(PlanTier.Free, updated.Plan);
        }

        await Fixture.SetUserSubscriptionAsync(me.Id, SubscriptionStatus.Active);
        var proMe = (await client.GetFromJsonAsync<MeDto>("/auth/me"))!;
        Assert.Equal(PlanTier.Pro, proMe.Plan);

        using (var putPro = await client.PutAsJsonAsync("/auth/me", new UpdateMeRequest("Plan Viewer Pro")))
        {
            Assert.Equal(HttpStatusCode.OK, putPro.StatusCode);
            var updated = (await putPro.Content.ReadFromJsonAsync<MeDto>())!;
            Assert.Equal(PlanTier.Pro, updated.Plan);
        }

        await Fixture.SetUserSubscriptionAsync(me.Id, SubscriptionStatus.PastDue);
        Assert.Equal(PlanTier.Pro, (await client.GetFromJsonAsync<MeDto>("/auth/me"))!.Plan);

        await Fixture.SetUserSubscriptionAsync(me.Id, SubscriptionStatus.Canceled);
        Assert.Equal(PlanTier.Free, (await client.GetFromJsonAsync<MeDto>("/auth/me"))!.Plan);
    }

    private static string[] GetStoredFiles(string directory) =>
        Directory.Exists(directory)
            ? Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            : [];

    private sealed class BarrierPhotoStore(IReceiptPhotoStore inner, int expectedConcurrentPuts) : IReceiptPhotoStore
    {
        private readonly TaskCompletionSource _bothEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _putCalls;

        public int PutCalls => Volatile.Read(ref _putCalls);

        public async Task PutAsync(string storageKey, ReadOnlyMemory<byte> bytes, string contentType, CancellationToken cancellationToken)
        {
            await inner.PutAsync(storageKey, bytes, contentType, cancellationToken);
            if (Interlocked.Increment(ref _putCalls) >= expectedConcurrentPuts)
            {
                _bothEntered.TrySetResult();
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            await _bothEntered.Task.WaitAsync(linked.Token);
        }

        public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken) =>
            inner.OpenReadAsync(storageKey, cancellationToken);

        public Task DeleteAsync(string storageKey, CancellationToken cancellationToken) =>
            inner.DeleteAsync(storageKey, cancellationToken);
    }
}
