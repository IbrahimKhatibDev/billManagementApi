using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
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
            CancellationToken cancellationToken) =>
        {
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

            for (var i = 0; i < photos.Count; i++)
            {
                db.ReceiptPhotos.Add(new ReceiptPhoto
                {
                    ExpenseId = id,
                    Position = free[i],
                    ContentType = ImageUploadRules.NormalizeType(photos[i].ContentType)!,
                    Bytes = await ImageUploadRules.ReadAsync(photos[i], cancellationToken),
                });
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation
            })
            {
                // Only two failures are the caller's to retry: two uploads to
                // one expense at once (the unique index on (ExpenseId,
                // Position) let one in), and the expense being deleted
                // meanwhile (a foreign-key violation). Nothing of this request
                // was stored. Any other database failure is not caught here, so
                // it is logged and answered as a 500.
                return Results.Conflict("The expense changed while its photos were being stored — try again.");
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
        // The only query in the API that reads Bytes. Private, because the
        // bytes are one user's; `no-cache`, because a photo can be deleted: the
        // browser asks again every time rather than showing one from its cache.
        group.MapGet("/{id:long}", async (
            long id,
            AppDbContext db,
            HttpContext http,
            CancellationToken cancellationToken) =>
        {
            var photo = await db.ReceiptPhotos
                .AsNoTracking()
                .Where(p => p.Id == id)
                .Select(p => new { p.ContentType, p.Bytes })
                .SingleOrDefaultAsync(cancellationToken);

            if (photo is null)
                return Results.NotFound();

            http.Response.Headers.CacheControl = CacheControl;

            return Results.File(photo.Bytes, photo.ContentType);
        });

        // DELETE ONE PHOTO
        //
        // ExecuteDelete, so the bytes are never loaded just to be thrown away.
        // The ownership filter applies to it like any other query, so someone
        // else's photo deletes nothing and is a 404.
        group.MapDelete("/{id:long}", async (long id, AppDbContext db, CancellationToken cancellationToken) =>
        {
            var deleted = await db.ReceiptPhotos
                .Where(p => p.Id == id)
                .ExecuteDeleteAsync(cancellationToken);

            return deleted == 0 ? Results.NotFound() : Results.NoContent();
        });
    }
}
