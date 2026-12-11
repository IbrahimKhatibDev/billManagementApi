using System.Globalization;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Auth;

/// <summary>
/// Resolves the active <see cref="ICurrentSpace"/> for authenticated requests
/// on space-scoped routes from the optional <c>X-Space-Id</c> header.
/// <para>
/// Runs immediately after <c>UseAuthorization()</c>: missing or blank header
/// selects the caller's Personal space; a malformed header answers 400; a space
/// that does not exist or that the caller does not belong to answers 404 before
/// any endpoint runs.
/// </para>
/// </summary>
public sealed class SpaceResolutionMiddleware
{
    private const string InvalidHeaderMessage = "Invalid X-Space-Id header.";

    private static readonly PathString[] SpaceScopedPrefixes =
    [
        new("/restapi/BillDtos"),
        new("/restapi/expenses"),
        new("/restapi/receipts"),
        new("/restapi/receipt-photos"),
        new("/restapi/imports"),
        new("/restapi/balances"),
        new("/restapi/settlements"),
    ];

    private readonly RequestDelegate _next;

    public SpaceResolutionMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(
        HttpContext context,
        ICurrentUser currentUser,
        MutableCurrentSpace currentSpace,
        AppDbContext db)
    {
        if (currentUser.Id is not { } userId || !IsSpaceScoped(context.Request.Path))
        {
            await _next(context);
            return;
        }

        var headerValues = context.Request.Headers[SpaceHeaders.HeaderName];

        if (headerValues.Count > 1)
        {
            await Results.BadRequest(InvalidHeaderMessage).ExecuteAsync(context);
            return;
        }

        var raw = headerValues.Count == 1 ? headerValues[0]?.Trim() : null;

        if (string.IsNullOrEmpty(raw))
        {
            var personal = await db.Spaces
                .AsNoTracking()
                .Where(s => s.PersonalOwnerId == userId)
                .Select(s => new { s.Id, s.IsPersonal, s.Name })
                .SingleOrDefaultAsync(context.RequestAborted);

            if (personal is null)
            {
                await Results.NotFound().ExecuteAsync(context);
                return;
            }

            currentSpace.Set(personal.Id, personal.IsPersonal, personal.Name);
            await _next(context);
            return;
        }

        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var spaceId))
        {
            await Results.BadRequest(InvalidHeaderMessage).ExecuteAsync(context);
            return;
        }

        if (spaceId <= 0)
        {
            await Results.NotFound().ExecuteAsync(context);
            return;
        }

        var space = await (
            from m in db.SpaceMembers.AsNoTracking()
            join s in db.Spaces.AsNoTracking() on m.SpaceId equals s.Id
            where m.SpaceId == spaceId && m.UserId == userId
            select new { s.Id, s.IsPersonal, s.Name }
        ).SingleOrDefaultAsync(context.RequestAborted);

        if (space is null)
        {
            await Results.NotFound().ExecuteAsync(context);
            return;
        }

        currentSpace.Set(space.Id, space.IsPersonal, space.Name);
        await _next(context);
    }

    private static bool IsSpaceScoped(PathString path)
    {
        foreach (var prefix in SpaceScopedPrefixes)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
