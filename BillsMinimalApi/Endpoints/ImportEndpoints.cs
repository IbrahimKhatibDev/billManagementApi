using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using BillsMinimalApi.Auth;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Importing;
using BillsMinimalApi.Repeating;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Endpoints;

public static class ImportEndpoints
{
    public const string Route = "/restapi/imports";

    /// <summary>Where the import logs. Counts and durations only: never a
    /// description, store name, payee, amount or file name.</summary>
    public const string LogCategory = "BillsMinimalApi.Importing";

    public const string FileField = "file";

    public const string AccountField = "accountId";

    public const string LayoutField = "layout";

    /// <summary>The most a read request may send: the file's limit plus room
    /// for the form around it and the layout field.</summary>
    public const long MaxRequestBytes = ImportLimits.MaxBytes + 64 * 1024;

    /// <summary>The longest a form field's value may be: the layout, as JSON.
    /// The file is not a value; its own limit is <see cref="MaxRequestBytes"/>.</summary>
    private const int MaxFieldChars = 64 * 1024;

    public static void MapImportEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Route).WithTags("Imports");

        // READ A FILE
        //
        // Stores nothing: the file is read, sorted against your bills and
        // spending, and forgotten. Only Import saves.
        //
        // The form is read by hand, not bound, because one of its fields is
        // JSON. DisableAntiforgery for the reason given on the photo upload
        // route.
        group.MapPost("/read", async (
            HttpRequest request,
            AppDbContext db,
            ICurrentUser user,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (user.Id is not { } ownerId)
                return Results.Unauthorized();

            if (!request.HasFormContentType)
                return Results.BadRequest(ImportMessages.NoTable);

            // Refuse a body that says it is too big before reading any of it.
            if (request.ContentLength > MaxRequestBytes)
                return Results.BadRequest(ImportMessages.TooLarge);

            // A body with no Content-Length (chunked) must not run past the cap
            // either: the server stops reading at it, and the form reader has
            // its own limits below.
            if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit)
                bodyLimit.MaxRequestBodySize = MaxRequestBytes;

            IFormCollection form;

            try
            {
                form = await request.ReadFormAsync(
                    new FormOptions
                    {
                        MultipartBodyLengthLimit = MaxRequestBytes,
                        ValueLengthLimit = MaxFieldChars,
                        MemoryBufferThreshold = (int)MaxRequestBytes,
                    },
                    cancellationToken);
            }
            catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Results.BadRequest(ImportMessages.TooLarge);
            }
            catch (InvalidDataException ex)
            {
                // The multipart reader's: a limit was hit, or the body is not
                // a form it can read.
                return Results.BadRequest(
                    ex.Message.Contains("limit", StringComparison.OrdinalIgnoreCase)
                        ? ImportMessages.TooLarge
                        : ImportMessages.NoTable);
            }

            if (!long.TryParse(form[AccountField].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var accountId))
                return Results.NotFound();

            // Not tracked: catch-up below clears the change tracker.
            var account = await db.BankAccounts
                .AsNoTracking()
                .SingleOrDefaultAsync(a => a.Id == accountId, cancellationToken);

            if (account is null)
                return Results.NotFound();

            if (form.Files.GetFile(FileField) is not { Length: > 0 } file)
                return Results.BadRequest(ImportMessages.NoTable);

            if (file.Length > ImportLimits.MaxBytes)
                return Results.BadRequest(ImportMessages.TooLarge);

            ImportLayout? given = null;

            if (form[LayoutField].ToString() is { Length: > 0 } layoutJson)
            {
                try
                {
                    given = JsonSerializer.Deserialize<ImportLayout>(layoutJson, JsonSerializerOptions.Web);
                }
                catch (JsonException)
                {
                    return Results.BadRequest(ImportMessages.NoTable);
                }
            }

            byte[] bytes;

            await using (var stream = file.OpenReadStream())
            using (var buffer = new MemoryStream())
            {
                await stream.CopyToAsync(buffer, cancellationToken);
                bytes = buffer.ToArray();
            }

            // Bills that paid themselves and the next bill of each series are
            // in place across all spaces the caller belongs to before rows are
            // matched against them.
            var memberSpaceIds = await db.SpaceMembers
                .AsNoTracking()
                .Where(m => m.UserId == ownerId)
                .Select(m => m.SpaceId)
                .OrderBy(id => id)
                .ToListAsync(cancellationToken);

            await CatchUpFilter.CatchUpSpacesQuietlyAsync(request.HttpContext, memberSpaceIds);

            var clock = Stopwatch.StartNew();
            var answer = await ImportReads.ReadAsync(db, ownerId, account, bytes, given, cancellationToken);

            if (answer.Reading is not { } reading)
                return Results.BadRequest(answer.Refusal);

            loggers.CreateLogger(LogCategory).LogInformation(
                "Import read: {Rows} rows, {New} new, {Recorded} already recorded, {LeftOut} left out, "
                + "{AlreadyImported} already imported, {Unreadable} unreadable, needs confirming {NeedsConfirming}, {DurationMs} ms",
                reading.Rows.Count,
                CountIn(reading, ImportGroup.New),
                CountIn(reading, ImportGroup.Recorded),
                CountIn(reading, ImportGroup.LeftOut),
                reading.AlreadyImported,
                reading.Unreadable.Count,
                reading.NeedsConfirming,
                clock.ElapsedMilliseconds);

            return Results.Ok(reading);
        })
        .DisableAntiforgery();

        // IMPORT
        //
        // One transaction under the per-user lock catch-up takes; see
        // BankImporter. A refusal saves nothing, the layout included.
        group.MapPost("/", async (
            ImportRequest request,
            AppDbContext db,
            ICurrentUser user,
            TimeProvider time,
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (BankImporter.Check(request) is { } problem)
                return Results.BadRequest(problem);

            if (user.Id is not { } ownerId)
                return Results.Unauthorized();

            var clock = Stopwatch.StartNew();
            ImportOutcome outcome;

            try
            {
                outcome = await BankImporter.ImportAsync(
                    db, ownerId, request, UtcDateTime.TodayFrom(time), cancellationToken);
            }
            catch (ImportRefusedException ex) when (ex.AccountNotFound)
            {
                return Results.NotFound();
            }
            catch (ImportRefusedException)
            {
                return Results.Conflict(ImportMessages.Changed);
            }
            catch (DbUpdateConcurrencyException)
            {
                // An expense or bill changed between being read here and saved.
                return Results.Conflict(ImportMessages.Changed);
            }
            catch (DbUpdateException ex) when (BankImporter.IsFingerprintTaken(ex))
            {
                // The lock makes this unreachable for one user; the index is the backstop.
                return Results.Conflict(ImportMessages.Changed);
            }

            loggers.CreateLogger(LogCategory).LogInformation(
                "Import saved: {Added} added, {Joined} joined, {BillsPaid} bills paid, {Skipped} skipped, "
                + "{AlreadyImported} already imported, {DurationMs} ms",
                outcome.Added,
                outcome.Joined,
                outcome.BillsPaid,
                outcome.Skipped,
                outcome.AlreadyImported,
                clock.ElapsedMilliseconds);

            return Results.Ok(outcome);
        });
    }

    private static int CountIn(ImportReading reading, ImportGroup group) =>
        reading.Rows.Count(r => r.Group == group);
}
