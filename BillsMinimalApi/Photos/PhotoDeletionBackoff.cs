namespace BillsMinimalApi.Photos;

public static class PhotoDeletionBackoff
{
    public static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan MaxDelay = TimeSpan.FromHours(1);

    public static TimeSpan ComputeDelay(int attempts)
    {
        if (attempts <= 1)
        {
            return InitialDelay;
        }

        // 30s * 2^7 = 3840s > 3600s (1h), so attempts >= 8 always hit MaxDelay without overflow.
        var shift = Math.Min(attempts - 1, 7);
        var delay = TimeSpan.FromSeconds(InitialDelay.TotalSeconds * (1 << shift));
        return delay > MaxDelay ? MaxDelay : delay;
    }
}
