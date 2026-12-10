using System.Globalization;
using System.Threading.RateLimiting;
using BillsMinimalApi.Auth;

namespace BillsMinimalApi.RateLimiting;

/// <summary>
/// How many receipts one user may have read in an hour. Reading is the only
/// thing this API does that costs money per call, so it has a budget of its
/// own, counted per signed-in user.
/// <para>
/// Not one of the policies in <see cref="RateLimitSetup"/>, and it cannot be:
/// <c>UseRateLimiter</c> runs before authentication — deliberately, see
/// Program.cs — so a policy there cannot know who is asking and could only
/// count per IP. This one runs as an endpoint filter, after the token has been
/// checked, and counts against the user id.
/// </para>
/// </summary>
public sealed class ReceiptReadLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter;

    public ReceiptReadLimiter(IConfiguration configuration)
    {
        var limits = new RateLimitOptions();
        configuration.GetSection(RateLimitOptions.SectionName).Bind(limits);

        // A fixed window: this is a spending cap rather than a defence, so the
        // boundary burst a sliding window prevents does not matter, and a fixed
        // window is the shape that can say how long is left.
        _limiter = PartitionedRateLimiter.Create<string, string>(userId =>
            RateLimitPartition.GetFixedWindowLimiter(userId, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.ReceiptReads.PermitLimit,
                Window = limits.ReceiptReads.Window,
                QueueLimit = 0,
            }));
    }

    public RateLimitLease Acquire(string userId) => _limiter.AttemptAcquire(userId);

    public void Dispose() => _limiter.Dispose();
}

/// <summary>
/// Applies <see cref="ReceiptReadLimiter"/> to an endpoint: over the limit is a
/// 429 problem document with <c>Retry-After</c>, the same shape
/// <see cref="RateLimitSetup"/> answers with.
/// </summary>
public sealed class ReceiptReadLimitFilter : IEndpointFilter
{
    private readonly ReceiptReadLimiter _limiter;

    public ReceiptReadLimitFilter(ReceiptReadLimiter limiter) => _limiter = limiter;

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;

        // Authorization has already run, so there is an id. The fallback keeps
        // the limiter fail-closed if that ever stops being true: everyone
        // without an id would share one budget rather than have none.
        var userId = http.RequestServices.GetRequiredService<ICurrentUser>().Id ?? "anonymous";

        using var lease = _limiter.Acquire(userId);

        if (lease.IsAcquired)
        {
            return await next(context);
        }

        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds))
                .ToString(CultureInfo.InvariantCulture);
        }

        return Results.Problem(
            title: "Too many requests.",
            detail: "You have read too many receipts in the last hour. Try again later.",
            statusCode: StatusCodes.Status429TooManyRequests);
    }
}
