using System.Diagnostics;
using BillsMinimalApi.Auth;
using BillsMinimalApi.Billing;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Queries;
using BillsMinimalApi.RateLimiting;
using BillsMinimalApi.Receipts;

namespace BillsMinimalApi.Endpoints;

public static class ReceiptEndpoints
{
    public const string ReadRoute = "/restapi/receipts/read";

    public static void MapReceiptEndpoints(this IEndpointRouteBuilder app)
    {
        // READ A RECEIPT
        //
        // Stores nothing. The photos go to the reader and are forgotten; what
        // comes back fills the add-expense form, and only saving that form
        // creates anything. So cancelling leaves nothing behind.
        //
        // Always 200 once the photos pass the upload rules: a model that is not
        // set up, timed out, declined or made no sense of the picture is an
        // answer the page handles (readable: false, with the reason), not an
        // error.
        //
        // DisableAntiforgery for the reason given on the photo upload route.
        app.MapPost(ReadRoute, async (
            IFormFileCollection files,
            IReceiptReader reader,
            ICurrentUser currentUser,
            EntitlementService entitlements,
            AppDbContext db,
            ILoggerFactory loggers,
            TimeProvider time,
            CancellationToken cancellationToken) =>
        {
            if (currentUser.Id is not { } userId)
                return Results.Unauthorized();

            var photos = files.GetFiles(ImageUploadRules.FieldName);

            if (ImageUploadRules.Check(photos) is { } problem)
                return Results.BadRequest(problem);

            var images = new List<ReceiptImage>(photos.Count);

            foreach (var photo in photos)
            {
                images.Add(new ReceiptImage(
                    ImageUploadRules.NormalizeType(photo.ContentType)!,
                    await ImageUploadRules.ReadAsync(photo, cancellationToken)));
            }

            string? reservedUsageMonth = null;
            if (reader.IsConfigured)
            {
                reservedUsageMonth = entitlements.CurrentUsageMonth();
                if (await entitlements.TryReserveReceiptScanAsync(userId, reservedUsageMonth, cancellationToken) is { } quotaExceeded)
                {
                    return quotaExceeded;
                }
            }

            var logger = loggers.CreateLogger("BillsMinimalApi.Receipts");
            var clock = Stopwatch.StartNew();
            ReceiptReaderResult result;
            var shouldRefund = false;

            try
            {
                result = await reader.ReadAsync(images, cancellationToken);
                shouldRefund = !result.IsBillable;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                shouldRefund = true;
                throw;
            }
            catch (Exception ex)
            {
                // A reader is meant to return its failures. This is the net
                // under one that does not, so that reading can never be a 500.
                // The type only: an exception message could quote the receipt.
                logger.LogWarning("Receipt reader threw {ExceptionType}", ex.GetType().Name);
                result = ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead);
                shouldRefund = true;
            }
            finally
            {
                if (shouldRefund && reservedUsageMonth is not null)
                {
                    // CancellationToken.None ensures client aborts during provider calls still refund.
                    await entitlements.RefundReceiptScanAsync(userId, reservedUsageMonth, CancellationToken.None);
                }
            }

            // The UTC date, which is never behind a Canadian local date, so "on or
            // before today" holds for a receipt printed today.
            var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

            var reading = result.Reading is { } raw
                ? ReceiptReadings.FromRaw(raw, today)
                : ReceiptReadings.Unreadable(result.FailureReason);

            if (reading is { Readable: true, Date: { } date, Total: { } total })
            {
                reading.PossibleDuplicates = await db.Expenses.PossibleDuplicatesOfAsync(date, total, cancellationToken);
            }

            // Numbers about the call, never anything the receipt said.
            logger.LogInformation(
                "Receipt read: {Photos} photos, model {Model}, escalated {Escalated}, "
                + "{InputTokens} input tokens ({CachedInputTokens} cached), {OutputTokens} output tokens, "
                + "{DurationMs} ms, readable {Readable}",
                images.Count, result.Model, result.Escalated, result.InputTokens,
                result.CachedInputTokens, result.OutputTokens, clock.ElapsedMilliseconds, reading.Readable);

            return Results.Ok(reading);
        })
        .DisableAntiforgery()
        .AddEndpointFilter<ReceiptReadLimitFilter>()
        .WithTags("Receipts");
    }
}
