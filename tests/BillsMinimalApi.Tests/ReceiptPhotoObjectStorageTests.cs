using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Dtos;
using BillsMinimalApi.Endpoints;
using BillsMinimalApi.Photos;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace BillsMinimalApi.Tests;

/// <summary>
/// End-to-end integration tests for object-backed receipt photo storage:
/// real upload normalization, space moves without object churn, missing/failing
/// read handling without secret leaks, multi-photo rollback on storage or DB
/// failure, and outbox-driven deletion with backoff retry.
/// </summary>
public sealed class ReceiptPhotoObjectStorageTests : ApiTestBase
{
    private const string SpacesRoute = "/restapi/spaces";

    public ReceiptPhotoObjectStorageTests(PostgresApiFixture fixture) : base(fixture)
    {
    }

    private sealed record StoredPhotoRow(string ContentType, string StorageKey, long SizeBytes, long SpaceId);

    private sealed record PendingDeletionRow(long Id, string StorageKey, DateTime EnqueuedAt, DateTime NextAttemptAt, int Attempts);

    private Task<int> CountRowsAsync(string tableName) =>
        Fixture.QueryScalarAsync<int>($"SELECT COUNT(*)::int AS \"Value\" FROM \"{tableName}\"");

    private Task<List<StoredPhotoRow>> ReadPhotoRowsAsync(long expenseId) =>
        Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.ReceiptPhotos
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(p => p.ExpenseId == expenseId)
                .OrderBy(p => p.Position)
                .Select(p => new StoredPhotoRow(p.ContentType, p.StorageKey, p.SizeBytes, p.SpaceId))
                .ToListAsync();
        });

    private Task<StoredPhotoRow> ReadPhotoRowAsync(long photoId) =>
        Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.ReceiptPhotos
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(p => p.Id == photoId)
                .Select(p => new StoredPhotoRow(p.ContentType, p.StorageKey, p.SizeBytes, p.SpaceId))
                .SingleAsync();
        });

    private Task<List<PendingDeletionRow>> ReadPendingDeletionsAsync() =>
        Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            return await db.PendingPhotoDeletions
                .AsNoTracking()
                .OrderBy(d => d.Id)
                .Select(d => new PendingDeletionRow(d.Id, d.StorageKey, d.EnqueuedAt, d.NextAttemptAt, d.Attempts))
                .ToListAsync();
        });

    private static string BackingFilePath(string rootDirectory, string storageKey) =>
        Path.Combine(rootDirectory, storageKey.Replace('/', Path.DirectorySeparatorChar));

    private static async Task<ExpenseDto> CreateExpenseAsync(HttpClient client, string merchant = "Corner Grocery")
    {
        var response = await client.PostAsJsonAsync(Routes.Expenses, new ExpenseDto
        {
            Merchant = merchant,
            Date = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc),
            Total = 42.00m,
            Category = SpendingCategory.Groceries,
            Paid = true,
        });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ExpenseDto>())!;
    }

    private static async Task<long[]> UploadPhotosAsync(
        HttpClient client,
        long expenseId,
        params (string ContentType, byte[] Bytes)[] photos)
    {
        using var form = TestPhotos.Form(photos);
        using var response = await client.PostAsync(Routes.ExpensePhotos(expenseId), form);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<long[]>())!;
    }

    private static async Task<SpaceDto> CreateSharedSpaceAsync(HttpClient client, string name = "Household")
    {
        using var response = await client.PostAsJsonAsync(SpacesRoute, new CreateSpaceRequest(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<SpaceDto>())!;
    }

    private static byte[] EncodeSolidPng(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] EncodeExifOrientation6QuadrantJpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        var halfW = width / 2;
        var halfH = height / 2;

        using var paint = new SKPaint();
        paint.Color = SKColors.Red;
        canvas.DrawRect(0, 0, halfW, halfH, paint);
        paint.Color = SKColors.Green;
        canvas.DrawRect(halfW, 0, halfW, halfH, paint);
        paint.Color = SKColors.Blue;
        canvas.DrawRect(0, halfH, halfW, halfH, paint);
        paint.Color = SKColors.Yellow;
        canvas.DrawRect(halfW, halfH, halfW, halfH, paint);

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        var jpegBytes = data.ToArray();

        // Insert APP1 EXIF Orientation = 6 (RightTop, 90° CW) right after SOI (FF D8).
        byte[] app1 =
        {
            0xFF, 0xE1,
            0x00, 0x22,
            0x45, 0x78, 0x69, 0x66, 0x00, 0x00,
            0x49, 0x49,
            0x2A, 0x00,
            0x08, 0x00, 0x00, 0x00,
            0x01, 0x00,
            0x12, 0x01,
            0x03, 0x00,
            0x01, 0x00, 0x00, 0x00,
            0x06, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00
        };

        var result = new byte[jpegBytes.Length + app1.Length];
        result[0] = jpegBytes[0];
        result[1] = jpegBytes[1];
        Buffer.BlockCopy(app1, 0, result, 2, app1.Length);
        Buffer.BlockCopy(jpegBytes, 2, result, 2 + app1.Length, jpegBytes.Length - 2);
        return result;
    }

    private static void AssertNoSecretLeak(CapturedLogs logs, string secret)
    {
        Assert.DoesNotContain(
            logs.All(),
            entry => entry.Message.Contains(secret, StringComparison.OrdinalIgnoreCase)
                || (entry.Exception?.ToString().Contains(secret, StringComparison.OrdinalIgnoreCase) ?? false));
    }

    private static Task<int> DrainNowAsync(PhotoStorageTestHost host, PhotoDeletionProcessor processor)
    {
        // Guard against container-vs-host clock skew relative to Postgres NOW() in the outbox trigger.
        host.Clock.SetUtcNow(DateTimeOffset.UtcNow.AddSeconds(5));
        return processor.DrainOnceAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Real_oversized_and_exif_rotated_uploads_are_normalized_and_recorded_with_size_bytes()
    {
        var expense = await Fixture.CreateExpenseAsync();
        var oversizedPng = EncodeSolidPng(2400, 1800);
        var exifRotatedJpeg = EncodeExifOrientation6QuadrantJpeg(800, 600);

        var photoIds = await UploadPhotosAsync(
            Client,
            expense.Id,
            ("image/png", oversizedPng),
            ("image/jpeg", exifRotatedJpeg));

        Assert.Equal(2, photoIds.Length);

        var storedRows = await ReadPhotoRowsAsync(expense.Id);
        Assert.Equal(2, storedRows.Count);

        for (var i = 0; i < photoIds.Length; i++)
        {
            var row = storedRows[i];
            Assert.Equal("image/jpeg", row.ContentType);
            Assert.StartsWith("receipt-photos/", row.StorageKey, StringComparison.Ordinal);
            Assert.Matches("^receipt-photos/[0-9a-f]{32}$", row.StorageKey);

            var segments = row.StorageKey.Split('/');
            Assert.Equal(2, segments.Length);
            Assert.DoesNotContain(row.SpaceId.ToString(), segments);
            Assert.DoesNotContain(expense.Id.ToString(), segments);

            var diskPath = BackingFilePath(Fixture.PhotoStorageDirectory, row.StorageKey);
            Assert.True(File.Exists(diskPath), $"Expected backing file at {diskPath}");
            var diskBytes = await File.ReadAllBytesAsync(diskPath);

            using var getResponse = await Client.GetAsync($"{Routes.ReceiptPhotos}/{photoIds[i]}");
            Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
            Assert.Equal("image/jpeg", getResponse.Content.Headers.ContentType?.MediaType);

            var servedBytes = await getResponse.Content.ReadAsByteArrayAsync();
            Assert.Equal(diskBytes.LongLength, row.SizeBytes);
            Assert.Equal(servedBytes.LongLength, row.SizeBytes);
            Assert.Equal(diskBytes, servedBytes);

            using var stream = new SKMemoryStream(servedBytes);
            using var codec = SKCodec.Create(stream);
            Assert.NotNull(codec);
            Assert.Equal(SKEncodedImageFormat.Jpeg, codec!.EncodedFormat);
            Assert.Equal(SKEncodedOrigin.TopLeft, codec.EncodedOrigin);

            if (i == 0)
            {
                Assert.Equal(1600, codec.Info.Width);
                Assert.Equal(1200, codec.Info.Height);
            }
            else
            {
                Assert.Equal(600, codec.Info.Width);
                Assert.Equal(800, codec.Info.Height);

                using var decoded = SKBitmap.Decode(servedBytes);
                Assert.NotNull(decoded);
                var topLeft = decoded!.GetPixel(20, 20);
                Assert.True(topLeft.Blue > 200 && topLeft.Red < 50 && topLeft.Green < 50,
                    $"Expected Blue at top-left after 90° CW EXIF normalization, got {topLeft}");
                var topRight = decoded.GetPixel(580, 20);
                Assert.True(topRight.Red > 200 && topRight.Green < 50 && topRight.Blue < 50,
                    $"Expected Red at top-right after 90° CW EXIF normalization, got {topRight}");
            }
        }
    }

    [Fact]
    public async Task Move_expense_preserves_storage_key_with_zero_deletions_and_serves_nosniff()
    {
        var shared = await CreateSharedSpaceAsync(Client, "Shared Receipts");
        var expense = await Fixture.CreateExpenseAsync("Hardware Store", 64.50m);
        var photoId = Assert.Single(await UploadPhotosAsync(Client, expense.Id, (TestPhotos.Jpeg, TestPhotos.Bytes(9))));

        var before = await ReadPhotoRowAsync(photoId);
        var diskPath = BackingFilePath(Fixture.PhotoStorageDirectory, before.StorageKey);
        Assert.True(File.Exists(diskPath));

        expense.TargetSpaceId = shared.Id;
        using var moveResponse = await Client.PutAsJsonAsync($"{Routes.Expenses}/{expense.Id}", expense);
        Assert.Equal(HttpStatusCode.OK, moveResponse.StatusCode);

        var after = await ReadPhotoRowAsync(photoId);
        Assert.Equal(before.StorageKey, after.StorageKey);
        Assert.Equal(shared.Id, after.SpaceId);
        Assert.Equal(0, await CountRowsAsync("PendingPhotoDeletions"));
        Assert.True(File.Exists(diskPath));

        using var personalGet = await Client.GetAsync($"{Routes.ReceiptPhotos}/{photoId}");
        Assert.Equal(HttpStatusCode.NotFound, personalGet.StatusCode);

        using var sharedClient = Fixture.WithSpace(Client, shared.Id);
        using var sharedGet = await sharedClient.GetAsync($"{Routes.ReceiptPhotos}/{photoId}");
        Assert.Equal(HttpStatusCode.OK, sharedGet.StatusCode);
        Assert.Equal(TestPhotos.Bytes(9), await sharedGet.Content.ReadAsByteArrayAsync());

        var cache = sharedGet.Headers.CacheControl;
        Assert.NotNull(cache);
        Assert.True(cache.Private);
        Assert.True(cache.NoCache);
        Assert.Null(cache.MaxAge);

        Assert.True(sharedGet.Headers.TryGetValues("X-Content-Type-Options", out var nosniffValues));
        Assert.Equal(ReceiptPhotoEndpoints.NoSniff, Assert.Single(nosniffValues));
    }

    [Fact]
    public async Task Read_missing_object_returns_404_and_storage_failure_returns_503_without_leaking_details()
    {
        // (a) Missing backing object on disk -> 404 + warning log.
        var expense = await Fixture.CreateExpenseAsync("Missing File Cafe");
        var photoId = Assert.Single(await UploadPhotosAsync(Client, expense.Id, (TestPhotos.Jpeg, TestPhotos.Bytes(4))));
        var stored = await ReadPhotoRowAsync(photoId);

        File.Delete(BackingFilePath(Fixture.PhotoStorageDirectory, stored.StorageKey));
        Fixture.Logs.Clear();

        using var missingResponse = await Client.GetAsync($"{Routes.ReceiptPhotos}/{photoId}");
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
        Assert.Contains(
            Fixture.Logs.Entries("BillsMinimalApi.ReceiptPhotos"),
            e => e.Level == LogLevel.Warning && e.Message.Contains(photoId.ToString(), StringComparison.Ordinal));

        // (b) Dedicated host whose store throws an exception containing a secret marker -> 503 without leak.
        const string secretMarker = "secret-bucket-leak";
        await using var host = new PhotoStorageTestHost(Fixture.ReceiptReader, suppressWorker: true);
        using var client = await host.SignInAsPrimaryUserAsync();

        var hostExpense = await CreateExpenseAsync(client, "Failing Store Diner");
        var hostPhotoId = Assert.Single(await UploadPhotosAsync(client, hostExpense.Id, (TestPhotos.Jpeg, TestPhotos.Bytes(5))));

        host.Store.OnOpenReadAsync = (_, _) => throw new IOException($"S3 read failed for {secretMarker}");
        host.Logs.Clear();

        using var failureResponse = await client.GetAsync($"{Routes.ReceiptPhotos}/{hostPhotoId}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failureResponse.StatusCode);

        var body = await failureResponse.Content.ReadAsStringAsync();
        Assert.Contains(ReceiptPhotoEndpoints.StorageUnavailableMessage, body);
        Assert.DoesNotContain(secretMarker, body, StringComparison.OrdinalIgnoreCase);

        Assert.Contains(
            host.Logs.Entries("BillsMinimalApi.ReceiptPhotos"),
            e => e.Level == LogLevel.Warning && e.Message.Contains(hostPhotoId.ToString(), StringComparison.Ordinal));
        AssertNoSecretLeak(host.Logs, secretMarker);
    }

    [Fact]
    public async Task Upload_storage_failure_rolls_back_earlier_objects_and_returns_503()
    {
        const string secretMarker = "secret-upload-leak";

        await using var host = new PhotoStorageTestHost(Fixture.ReceiptReader, suppressWorker: true);
        using var client = await host.SignInAsPrimaryUserAsync();

        // (a) Mid-batch PutAsync failure on photo 2 of 2 -> 503, key 1 rolled back, 0 ReceiptPhotos rows.
        var expense1 = await CreateExpenseAsync(client, "Batch Failure Store");
        var putCall = 0;
        host.Store.OnPutAsync = async (key, bytes, contentType, inner, ct) =>
        {
            putCall++;
            if (putCall == 2)
            {
                throw new IOException($"Upload exploded on {secretMarker}");
            }

            await inner.PutAsync(key, bytes, contentType, ct);
        };

        host.Logs.Clear();
        using var form1 = TestPhotos.Jpegs(2);
        using var resp1 = await client.PostAsync(Routes.ExpensePhotos(expense1.Id), form1);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resp1.StatusCode);
        var body1 = await resp1.Content.ReadAsStringAsync();
        Assert.Contains(ReceiptPhotoEndpoints.StorageUnavailableMessage, body1);
        Assert.DoesNotContain(secretMarker, body1, StringComparison.OrdinalIgnoreCase);
        AssertNoSecretLeak(host.Logs, secretMarker);

        var uploadedKey1 = Assert.Single(host.Store.PutKeys);
        Assert.Equal(new[] { uploadedKey1 }, host.Store.DeletedKeys);
        Assert.False(File.Exists(BackingFilePath(host.TempDirectory, uploadedKey1)));
        Assert.Equal(0, await CountRowsAsync("ReceiptPhotos"));
        Assert.Equal(0, await CountRowsAsync("PendingPhotoDeletions"));

        // (b) Target expense deleted while PutAsync runs -> SaveChangesAsync hits ForeignKeyViolation -> 409, key rolled back.
        host.Store.ResetTracking();
        var expense2 = await CreateExpenseAsync(client, "Deleted Mid Upload");
        host.Store.OnPutAsync = async (key, bytes, contentType, inner, ct) =>
        {
            await inner.PutAsync(key, bytes, contentType, ct);
            await Fixture.ExecuteSqlAsync($"DELETE FROM \"Expenses\" WHERE \"Id\" = {expense2.Id}");
        };

        using var form2 = TestPhotos.Jpegs(1);
        using var resp2 = await client.PostAsync(Routes.ExpensePhotos(expense2.Id), form2);

        Assert.Equal(HttpStatusCode.Conflict, resp2.StatusCode);
        var uploadedKey2 = Assert.Single(host.Store.PutKeys);
        Assert.Equal(new[] { uploadedKey2 }, host.Store.DeletedKeys);
        Assert.False(File.Exists(BackingFilePath(host.TempDirectory, uploadedKey2)));
        Assert.Equal(0, await CountRowsAsync("ReceiptPhotos"));
        Assert.Equal(0, await CountRowsAsync("PendingPhotoDeletions"));
    }

    [Fact]
    public async Task All_three_delete_paths_enqueue_outbox_and_drain_removes_backing_files()
    {
        await using var host = new PhotoStorageTestHost(Fixture.ReceiptReader, suppressWorker: true);
        using var client = await host.SignInAsPrimaryUserAsync();
        var processor = host.Services.GetRequiredService<PhotoDeletionProcessor>();

        // (a) DELETE /restapi/receipt-photos/{id}
        var expA = await CreateExpenseAsync(client, "Single Photo Delete");
        var photoA = Assert.Single(await UploadPhotosAsync(client, expA.Id, (TestPhotos.Jpeg, TestPhotos.Bytes(1))));
        var keyA = (await ReadPhotoRowAsync(photoA)).StorageKey;
        var pathA = BackingFilePath(host.TempDirectory, keyA);
        Assert.True(File.Exists(pathA));

        using (var deletePhotoResp = await client.DeleteAsync($"{Routes.ReceiptPhotos}/{photoA}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deletePhotoResp.StatusCode);
        }

        var outboxA = Assert.Single(await ReadPendingDeletionsAsync());
        Assert.Equal(keyA, outboxA.StorageKey);
        Assert.Equal(0, outboxA.Attempts);
        Assert.True(File.Exists(pathA));

        Assert.Equal(1, await DrainNowAsync(host, processor));
        Assert.Empty(await ReadPendingDeletionsAsync());
        Assert.False(File.Exists(pathA));

        // (b) DELETE /restapi/expenses/{id}
        var expB = await CreateExpenseAsync(client, "Cascade Expense Delete");
        await UploadPhotosAsync(
            client,
            expB.Id,
            (TestPhotos.Jpeg, TestPhotos.Bytes(2)),
            (TestPhotos.Jpeg, TestPhotos.Bytes(3)));
        var keysB = (await ReadPhotoRowsAsync(expB.Id)).Select(r => r.StorageKey).ToArray();
        Assert.Equal(2, keysB.Length);
        Assert.All(keysB, k => Assert.True(File.Exists(BackingFilePath(host.TempDirectory, k))));

        using (var deleteExpenseResp = await client.DeleteAsync($"{Routes.Expenses}/{expB.Id}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleteExpenseResp.StatusCode);
        }

        var outboxB = await ReadPendingDeletionsAsync();
        Assert.Equal(keysB.OrderBy(k => k), outboxB.Select(o => o.StorageKey).OrderBy(k => k));
        Assert.All(keysB, k => Assert.True(File.Exists(BackingFilePath(host.TempDirectory, k))));

        Assert.Equal(2, await DrainNowAsync(host, processor));
        Assert.Empty(await ReadPendingDeletionsAsync());
        Assert.All(keysB, k => Assert.False(File.Exists(BackingFilePath(host.TempDirectory, k))));

        // (c) POST /restapi/spaces/{id}/leave by the last member
        var space = await CreateSharedSpaceAsync(client, "Solo Trip");
        using var spaceClient = host.CreateSpaceClient(client, space.Id);
        var expC = await CreateExpenseAsync(spaceClient, "Space Leave Delete");
        await UploadPhotosAsync(
            spaceClient,
            expC.Id,
            (TestPhotos.Jpeg, TestPhotos.Bytes(4)),
            (TestPhotos.Jpeg, TestPhotos.Bytes(5)));
        var keysC = (await ReadPhotoRowsAsync(expC.Id)).Select(r => r.StorageKey).ToArray();
        Assert.Equal(2, keysC.Length);
        Assert.All(keysC, k => Assert.True(File.Exists(BackingFilePath(host.TempDirectory, k))));

        using (var leaveResp = await client.PostAsJsonAsync(
            $"{SpacesRoute}/{space.Id}/leave",
            new LeaveSpaceRequest(ConfirmDelete: true)))
        {
            Assert.Equal(HttpStatusCode.NoContent, leaveResp.StatusCode);
        }

        var outboxC = await ReadPendingDeletionsAsync();
        Assert.Equal(keysC.OrderBy(k => k), outboxC.Select(o => o.StorageKey).OrderBy(k => k));
        Assert.All(keysC, k => Assert.True(File.Exists(BackingFilePath(host.TempDirectory, k))));

        Assert.Equal(2, await DrainNowAsync(host, processor));
        Assert.Empty(await ReadPendingDeletionsAsync());
        Assert.All(keysC, k => Assert.False(File.Exists(BackingFilePath(host.TempDirectory, k))));

        // (d) Non-UTC Postgres session timezone still enqueues UTC EnqueuedAt / NextAttemptAt
        var expD = await CreateExpenseAsync(client, "Non-UTC Session Delete");
        var photoD = Assert.Single(await UploadPhotosAsync(client, expD.Id, (TestPhotos.Jpeg, TestPhotos.Bytes(6))));
        var keyD = (await ReadPhotoRowAsync(photoD)).StorageKey;
        var pathD = BackingFilePath(host.TempDirectory, keyD);
        Assert.True(File.Exists(pathD));

        var beforeDeleteUtc = DateTime.UtcNow;
        await Fixture.ExecuteInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("SET LOCAL TIME ZONE 'America/Toronto'");
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM \"ReceiptPhotos\" WHERE \"Id\" = {photoD}");
            await tx.CommitAsync();
        });
        var afterDeleteUtc = DateTime.UtcNow;

        var outboxD = Assert.Single(await ReadPendingDeletionsAsync());
        Assert.Equal(keyD, outboxD.StorageKey);
        Assert.InRange(outboxD.EnqueuedAt, beforeDeleteUtc.AddSeconds(-5), afterDeleteUtc.AddSeconds(5));
        Assert.InRange(outboxD.NextAttemptAt, beforeDeleteUtc.AddSeconds(-5), afterDeleteUtc.AddSeconds(5));

        Assert.Equal(1, await DrainNowAsync(host, processor));
        Assert.Empty(await ReadPendingDeletionsAsync());
        Assert.False(File.Exists(pathD));
    }

    [Fact]
    public async Task Transient_delete_failure_backs_off_and_succeeds_on_retry()
    {
        const string secretMarker = "secret-delete-leak";

        await using var host = new PhotoStorageTestHost(Fixture.ReceiptReader, suppressWorker: true);
        using var client = await host.SignInAsPrimaryUserAsync();
        var processor = host.Services.GetRequiredService<PhotoDeletionProcessor>();

        var expense = await CreateExpenseAsync(client, "Retry Store");
        var photoId = Assert.Single(await UploadPhotosAsync(client, expense.Id, (TestPhotos.Jpeg, TestPhotos.Bytes(6))));
        var storageKey = (await ReadPhotoRowAsync(photoId)).StorageKey;
        var diskPath = BackingFilePath(host.TempDirectory, storageKey);
        Assert.True(File.Exists(diskPath));

        using (var deleteResp = await client.DeleteAsync($"{Routes.ReceiptPhotos}/{photoId}"))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);
        }

        // Put the fake clock safely at or after Postgres's NOW() so the enqueued row is immediately due.
        var drainNow = DateTimeOffset.UtcNow.AddSeconds(5);
        host.Clock.SetUtcNow(drainNow);

        host.Store.OnDeleteAsync = (_, _, _) => throw new IOException($"Delete error: {secretMarker}");
        host.Logs.Clear();

        Assert.Equal(1, await processor.DrainOnceAsync(CancellationToken.None));
        AssertNoSecretLeak(host.Logs, secretMarker);

        var failedRow = Assert.Single(await ReadPendingDeletionsAsync());
        Assert.Equal(storageKey, failedRow.StorageKey);
        Assert.Equal(1, failedRow.Attempts);
        Assert.True(
            failedRow.NextAttemptAt > drainNow.UtcDateTime,
            $"Expected NextAttemptAt ({failedRow.NextAttemptAt:O}) > now ({drainNow.UtcDateTime:O}).");
        Assert.True(File.Exists(diskPath));

        // Switch store back to succeeding; draining before backoff expires claims nothing.
        host.Store.OnDeleteAsync = null;
        Assert.Equal(0, await processor.DrainOnceAsync(CancellationToken.None));
        Assert.Single(await ReadPendingDeletionsAsync());
        Assert.True(File.Exists(diskPath));

        // Advance past the 30-second initial backoff and drain again -> outbox row and file are removed.
        host.Clock.SetUtcNow(drainNow + PhotoDeletionBackoff.InitialDelay + TimeSpan.FromSeconds(1));
        Assert.Equal(1, await processor.DrainOnceAsync(CancellationToken.None));
        Assert.Empty(await ReadPendingDeletionsAsync());
        Assert.False(File.Exists(diskPath));
    }

    private sealed class PhotoStorageTestHost : IAsyncDisposable
    {
        private readonly WebApplicationFactory<Program> _factory;

        public string TempDirectory { get; } =
            Path.Combine(Path.GetTempPath(), $"bills-api-photo-host-{Guid.NewGuid():N}");

        public ConfigurableReceiptPhotoStore Store { get; }

        public ControllableClock Clock { get; } = new();

        public CapturedLogs Logs { get; } = new();

        public IServiceProvider Services => _factory.Services;

        public PhotoStorageTestHost(FakeReceiptReader receiptReader, bool suppressWorker)
        {
            Store = new ConfigurableReceiptPhotoStore(new LocalFileReceiptPhotoStore(TempDirectory));

            _factory = PostgresApiFixture.WithReceiptReader(new WebApplicationFactory<Program>(), receiptReader)
                .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                {
                    if (suppressWorker)
                    {
                        var workers = services
                            .Where(d => d.ServiceType == typeof(IHostedService)
                                && d.ImplementationType == typeof(PhotoDeletionWorker))
                            .ToList();
                        foreach (var worker in workers)
                        {
                            services.Remove(worker);
                        }
                    }

                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(Clock);

                    services.RemoveAll<IReceiptPhotoStore>();
                    services.AddSingleton<IReceiptPhotoStore>(Store);

                    Logs.CaptureFrom(services);
                }));
        }

        public async Task<HttpClient> SignInAsPrimaryUserAsync()
        {
            var client = _factory.CreateClient();
            using var response = await client.PostAsJsonAsync("/auth/login", new LoginRequest
            {
                Email = PostgresApiFixture.UserEmail,
                Password = PostgresApiFixture.Password,
            });
            response.EnsureSuccessStatusCode();
            var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
            return client;
        }

        public HttpClient CreateSpaceClient(HttpClient baseClient, long spaceId)
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = baseClient.DefaultRequestHeaders.Authorization;
            client.DefaultRequestHeaders.Add(SpaceHeaders.HeaderName, spaceId.ToString());
            return client;
        }

        public async ValueTask DisposeAsync()
        {
            await _factory.DisposeAsync();

            try
            {
                if (Directory.Exists(TempDirectory))
                {
                    Directory.Delete(TempDirectory, recursive: true);
                }
            }
            catch
            {
                // Best-effort temp directory cleanup.
            }
        }
    }

    private sealed class ControllableClock : TimeProvider
    {
        private DateTimeOffset? _utcNow;

        public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow ?? base.GetUtcNow();
    }

    private sealed class ConfigurableReceiptPhotoStore(IReceiptPhotoStore inner) : IReceiptPhotoStore
    {
        public List<string> PutKeys { get; } = new();

        public List<string> DeletedKeys { get; } = new();

        public Func<string, ReadOnlyMemory<byte>, string, IReceiptPhotoStore, CancellationToken, Task>? OnPutAsync { get; set; }

        public Func<string, CancellationToken, Task<Stream?>>? OnOpenReadAsync { get; set; }

        public Func<string, IReceiptPhotoStore, CancellationToken, Task>? OnDeleteAsync { get; set; }

        public void ResetTracking()
        {
            PutKeys.Clear();
            DeletedKeys.Clear();
        }

        public async Task PutAsync(
            string storageKey,
            ReadOnlyMemory<byte> bytes,
            string contentType,
            CancellationToken cancellationToken)
        {
            if (OnPutAsync is not null)
            {
                await OnPutAsync(storageKey, bytes, contentType, inner, cancellationToken);
            }
            else
            {
                await inner.PutAsync(storageKey, bytes, contentType, cancellationToken);
            }

            PutKeys.Add(storageKey);
        }

        public Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken) =>
            OnOpenReadAsync is not null
                ? OnOpenReadAsync(storageKey, cancellationToken)
                : inner.OpenReadAsync(storageKey, cancellationToken);

        public async Task DeleteAsync(string storageKey, CancellationToken cancellationToken)
        {
            DeletedKeys.Add(storageKey);

            if (OnDeleteAsync is not null)
            {
                await OnDeleteAsync(storageKey, inner, cancellationToken);
                return;
            }

            await inner.DeleteAsync(storageKey, cancellationToken);
        }
    }
}
