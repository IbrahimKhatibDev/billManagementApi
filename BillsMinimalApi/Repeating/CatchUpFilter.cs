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
        var http = context.HttpContext;

        if (HttpMethods.IsGet(http.Request.Method)
            && http.RequestServices.GetRequiredService<ICurrentUser>().Id is { } ownerId)
        {
            var services = http.RequestServices;
            var db = services.GetRequiredService<AppDbContext>();
            var today = UtcDateTime.TodayFrom(services.GetRequiredService<TimeProvider>());

            try
            {
                await RepeatingBills.CatchUpAsync(db, ownerId, today, http.RequestAborted);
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

        return await next(context);
    }
}
