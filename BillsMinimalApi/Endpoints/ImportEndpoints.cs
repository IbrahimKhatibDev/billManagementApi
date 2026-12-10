using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Importing;
using BillsMinimalApi.Repeating;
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
            ILoggerFactory loggers,
            CancellationToken cancellationToken) =>
        {
            if (!request.HasFormContentType)
                return Results.BadRequest(ImportMessages.NoTable);

            var form = await request.ReadFormAsync(cancellationToken);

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
            // in place before rows are matched against them, as for any read of
            // bills or spending.
            await CatchUpFilter.CatchUpQuietlyAsync(request.HttpContext);

            var clock = Stopwatch.StartNew();
            var answer = await ImportReads.ReadAsync(db, account, bytes, given, cancellationToken);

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
    }

    private static int CountIn(ImportReading reading, ImportGroup group) =>
        reading.Rows.Count(r => r.Group == group);
}
