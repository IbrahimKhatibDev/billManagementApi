using BillsMinimalApi.Auth;
using BillsMinimalApi.Data;

namespace BillsMinimalApi.Repeating;

/// <summary>
/// Runs <see cref="RepeatingBills.CatchUpAsync"/> before every GET on the
/// routes it is added to, so whatever reads bills or spending — the Bills page,
/// the dashboard, Reports — sees repeating bills up to date. There is no
/// background job: using the app is what makes the bills.
/// </summary>
public sealed class CatchUpFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (HttpMethods.IsGet(context.HttpContext.Request.Method))
        {
            await CatchUpQuietlyAsync(context.HttpContext);
        }

        return await next(context);
    }

    /// <summary>
    /// Brings the signed-in user's repeating bills up to date, and logs rather
    /// than throws when that fails. Public for a route that reads bills without
    /// being a GET: the bank import's read, which matches rows against them.
    /// </summary>
    public static async Task CatchUpQuietlyAsync(HttpContext http)
    {
        var spaceId = http.RequestServices.GetRequiredService<ICurrentSpace>().Id;
        if (spaceId <= 0)
        {
            return;
        }

        var services = http.RequestServices;
        var db = services.GetRequiredService<AppDbContext>();
        var today = UtcDateTime.TodayFrom(services.GetRequiredService<TimeProvider>());

        try
        {
            await RepeatingBills.CatchUpAsync(db, spaceId, today, http.RequestAborted);
        }
        catch (Exception ex) when (!http.RequestAborted.IsCancellationRequested)
        {
            // A read should not fail because the bills it would have made
            // could not be. The transaction rolled back, so nothing of the
            // attempt was kept, and the next read tries again. No payee or
            // amount is logged: the message is fixed, and EF's exceptions
            // carry no parameter values without sensitive-data logging.
            db.ChangeTracker.Clear();

            services.GetRequiredService<ILogger<CatchUpFilter>>()
                .LogError(ex, "Catching up repeating bills failed; answering the read without it.");
        }
    }
}
