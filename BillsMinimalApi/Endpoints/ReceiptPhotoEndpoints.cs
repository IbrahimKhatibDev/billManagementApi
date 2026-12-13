using BillsMinimalApi.Auth;
using BillsMinimalApi.Billing;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using BillsMinimalApi.Photos;
using BillsMinimalApi.Queries;
using BillsMinimalApi.Receipts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BillsMinimalApi.Endpoints;

/// <summary>
/// The photos kept with an expense: stored after it is saved, served one at a
/// time, and deleted singly. Never listed — an expense's <c>photoIds</c> is the
/// list.
/// </summary>
public static class ReceiptPhotoEndpoints
{
    public const string Route = "/restapi/receipt-photos";

    /// <summary>The 409 for photos sent to an expense a bill recorded.</summary>
    public const string OnBillExpenseMessage =
        "Photos go on purchases, not on expenses a bill recorded.";

    /// <summary>Private because the photo is one user's, and no-cache because
    /// a photo can be deleted: the browser asks again every time, so a deleted
    /// one stops showing at once instead of lingering in a phone's cache.</summary>
    public const string CacheControl = "private, no-cache";

    public const string NoSniff = "nosniff";

    public const string StorageUnavailableMessage =
        "Photo storage is temporarily unavailable — try again.";

    private const string LogCategory = "BillsMinimalApi.ReceiptPhotos";

    public static void MapReceiptPhotoEndpoints(this IEndpointRouteBuilder app)
    {
        // STORE PHOTOS ON AN EXPENSE
        //
        // Multipart, so the files are bound from the form — and a form-bound
        // minimal API endpoint demands an antiforgery token unless told
        // otherwise. This API has no cookies to forge a request with: every
        // call carries a bearer token the browser never holds. Hence
        // DisableAntiforgery.
        app.MapPost(ExpenseEndpoints.Route + "/{id:long}/photos", async (
            long id,
            IFormFileCollection files,
            AppDbContext db,
            ICurrentUser currentUser,
            EntitlementService entitlements,
            IReceiptPhotoStore store,
            PhotoDeletionSignal deletionSignal,
            TimeProvider time,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var photos = files.GetFiles(ImageUploadRules.FieldName);

            if (ImageUploadRules.Check(photos) is { } problem)
                return Results.BadRequest(problem);

            // Just the one column: the ownership filter still applies, and
            // nothing else about the expense matters here.
            var expense = await db.Expenses
                .Where(e => e.Id == id)
                .Select(e => new { e.BillId })
                .SingleOrDefaultAsync(cancellationToken);

            if (expense is null)
                return Results.NotFound();

            if (expense.BillId is not null)
                return Results.Conflict(OnBillExpenseMessage);

            var taken = await db.ReceiptPhotos
                .Where(p => p.ExpenseId == id)
                .Select(p => p.Position)
                .ToListAsync(cancellationToken);

            if (taken.Count + photos.Count > ImageUploadRules.MaxPhotos)
                return Results.BadRequest(ImageUploadRules.ExpenseFullMessage);

            // The lowest free positions, in order. With no gaps that is "after
            // any it already has"; after a delete it reuses the gap, which
            // keeps every position inside 1 to 4.
            var free = Enumerable.Range(1, ImageUploadRules.MaxPhotos).Except(taken).ToList();

            var prepared = new List<(string Key, ReceiptImage Image, int Position)>(photos.Count);
            for (var i = 0; i < photos.Count; i++)
            {
                var normalizedType = ImageUploadRules.NormalizeType(photos[i].ContentType)!;
                var rawBytes = await ImageUploadRules.ReadAsync(photos[i], cancellationToken);
                var normalized = ReceiptImageNormalizer.Normalize(new ReceiptImage(normalizedType, rawBytes));
                prepared.Add((PhotoStorageKeys.NewKey(), normalized, free[i]));
            }

            var incomingBytes = prepared.Sum(p => (long)p.Image.Bytes.Length);
            var plan = await entitlements.GetEffectivePlanAsync(userId, cancellationToken);
            var limits = PlanLimits.For(plan);
            var usedBytes = await entitlements.GetPhotoStorageUsedBytesAsync(userId, cancellationToken);
            if (usedBytes + incomingBytes > limits.PhotoStorageBytes)
            {
                return PhotoQuotaExceeded(plan, limits.PhotoStorageBytes, usedBytes);
            }

            var logger = loggers.CreateLogger(LogCategory);
            var uploadedKeys = new List<string>(prepared.Count);

            // Upload objects outside any database transaction so slow storage calls
            // never hold a Postgres connection or lock open.
            try
            {
                foreach (var item in prepared)
                {
                    await store.PutAsync(item.Key, item.Image.Bytes, item.Image.ContentType, cancellationToken);
                    uploadedKeys.Add(item.Key);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await CleanupUploadedAsync(uploadedKeys, store, db, deletionSignal, time, logger);
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Photo storage upload failed: {ExceptionType}", ex.GetType().Name);
                await CleanupUploadedAsync(uploadedKeys, store, db, deletionSignal, time, logger);
                return Results.Problem(StorageUnavailableMessage, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            IResult? quotaFailure;
            var strategy = db.Database.CreateExecutionStrategy();
            try
            {
                quotaFailure = await strategy.ExecuteAsync<IResult?>(async ct =>
                {
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);

                    await entitlements.LockUserQuotaAsync(userId, ct);

                    var lockedPlan = await entitlements.GetEffectivePlanAsync(userId, ct);
                    var lockedLimits = PlanLimits.For(lockedPlan);
                    var lockedUsedBytes = await entitlements.GetPhotoStorageUsedBytesAsync(userId, ct);

                    if (lockedUsedBytes + incomingBytes > lockedLimits.PhotoStorageBytes)
                    {
                        await transaction.RollbackAsync(ct);
                        return PhotoQuotaExceeded(lockedPlan, lockedLimits.PhotoStorageBytes, lockedUsedBytes);
                    }

                    foreach (var item in prepared)
                    {
                        db.ReceiptPhotos.Add(new ReceiptPhoto
                        {
                            ExpenseId = id,
                            UploadedByUserId = userId,
                            Position = item.Position,
                            ContentType = item.Image.ContentType,
                            StorageKey = item.Key,
                            SizeBytes = item.Image.Bytes.Length,
                        });
                    }

                    await db.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);
                    return null;
                }, cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation
            })
            {
                // Only two failures are the caller's to retry: two uploads to
                // one expense at once (the unique index on (ExpenseId,
                // Position) let one in), and the expense being deleted
                // meanwhile (a foreign-key violation). Clean up uploaded
                // objects so none are orphaned in storage.
                await CleanupUploadedAsync(uploadedKeys, store, db, deletionSignal, time, logger);
                return Results.Conflict("The expense changed while its photos were being stored — try again.");
            }
            catch
            {
                await CleanupUploadedAsync(uploadedKeys, store, db, deletionSignal, time, logger);
                throw;
            }

            if (quotaFailure is not null)
            {
                await CleanupUploadedAsync(uploadedKeys, store, db, deletionSignal, time, logger);
                return quotaFailure;
            }

            return Results.Created(
                $"{ExpenseEndpoints.Route}/{id}",
                await db.PhotoIdsOfAsync(id, cancellationToken));
        })
        .DisableAntiforgery()
        .WithTags("Receipts");

        var group = app.MapGroup(Route)
                       .WithTags("Receipts");

        // GET ONE PHOTO
        //
        // Streams the stored object by StorageKey. Private, because the bytes
        // are one space's; `no-cache`, because a photo can be deleted: the
        // browser asks again every time rather than showing one from its cache.
        group.MapGet("/{id:long}", async (
            long id,
            AppDbContext db,
            IReceiptPhotoStore store,
            ILoggerFactory loggers,
            HttpContext http,
            CancellationToken cancellationToken) =>
        {
            var photo = await db.ReceiptPhotos
                .AsNoTracking()
                .Where(p => p.Id == id)
                .Select(p => new { p.ContentType, p.StorageKey })
                .SingleOrDefaultAsync(cancellationToken);

            if (photo is null)
                return Results.NotFound();

            var logger = loggers.CreateLogger(LogCategory);
            Stream? stream;
            try
            {
                stream = await store.OpenReadAsync(photo.StorageKey, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    "Receipt photo {PhotoId} could not be read: {ExceptionType}",
                    id,
                    ex.GetType().Name);
                return Results.Problem(StorageUnavailableMessage, statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            if (stream is null)
            {
                logger.LogWarning("Receipt photo {PhotoId} missing from storage", id);
                return Results.NotFound();
            }

            http.Response.Headers.CacheControl = CacheControl;
            http.Response.Headers.XContentTypeOptions = NoSniff;

            return Results.Stream(stream, photo.ContentType);
        });

        // DELETE ONE PHOTO
        //
        // ExecuteDelete fires the database AFTER DELETE trigger to enqueue the
        // object deletion in PendingPhotoDeletions, then notifies the worker.
        // The ownership filter applies like any other query, so someone else's
        // photo deletes nothing and is a 404.
        group.MapDelete("/{id:long}", async (
            long id,
            AppDbContext db,
            PhotoDeletionSignal deletionSignal,
            CancellationToken cancellationToken) =>
        {
            var deleted = await db.ReceiptPhotos
                .Where(p => p.Id == id)
                .ExecuteDeleteAsync(cancellationToken);

            if (deleted == 0)
                return Results.NotFound();

            deletionSignal.Notify();
            return Results.NoContent();
        });
    }

    private static IResult PhotoQuotaExceeded(PlanTier plan, long limitBytes, long usedBytes) =>
        QuotaResults.Exceeded(
            QuotaErrorCodes.PhotoStorageLimit,
            plan == PlanTier.Free
                ? "This upload exceeds your 50 MB photo storage limit. Delete old photos or upgrade to Pro for 2 GB."
                : "This upload exceeds your 2 GB photo storage limit. Delete old photos to free up space.",
            upgradeAvailable: plan == PlanTier.Free,
            limit: limitBytes,
            used: usedBytes);

    private static async Task CleanupUploadedAsync(
        IReadOnlyList<string> uploadedKeys,
        IReceiptPhotoStore store,
        AppDbContext db,
        PhotoDeletionSignal deletionSignal,
        TimeProvider time,
        ILogger logger)
    {
        if (uploadedKeys.Count == 0)
            return;

        using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var failedKeys = new List<string>();

        foreach (var key in uploadedKeys)
        {
            if (cleanupCts.IsCancellationRequested)
            {
                failedKeys.Add(key);
                continue;
            }

            try
            {
                await store.DeleteAsync(key, cleanupCts.Token);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    "Photo cleanup failed for key {StorageKey}: {ExceptionType}",
                    key,
                    ex.GetType().Name);
                failedKeys.Add(key);
            }
        }

        if (failedKeys.Count == 0)
            return;

        using var dbFallbackCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            db.ChangeTracker.Clear();
            var now = time.GetUtcNow().UtcDateTime;
            foreach (var key in failedKeys)
            {
                db.PendingPhotoDeletions.Add(new PendingPhotoDeletion
                {
                    StorageKey = key,
                    EnqueuedAt = now,
                    NextAttemptAt = now,
                    Attempts = 0,
                });
            }

            await db.SaveChangesAsync(dbFallbackCts.Token);
            deletionSignal.Notify();
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Failed to enqueue {Count} orphaned photo deletions: {ExceptionType}",
                failedKeys.Count,
                ex.GetType().Name);
        }
    }
}
