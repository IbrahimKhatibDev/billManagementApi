namespace BillsMinimalApi.Tests;

/// <summary>
/// The API's clock in the shared test host. Real time until a test sets a day;
/// <see cref="PostgresApiFixture.ResetAsync"/> puts it back, so a test that
/// never touches it sees no difference.
/// </summary>
public sealed class TestClock : TimeProvider
{
    private DateTimeOffset? _now;

    /// <summary>Noon UTC on <paramref name="day"/>, so no test sits on a
    /// midnight.</summary>
    public void Set(DateTime day) =>
        _now = new DateTimeOffset(day.Year, day.Month, day.Day, 12, 0, 0, TimeSpan.Zero);

    public void Reset() => _now = null;

    public override DateTimeOffset GetUtcNow() => _now ?? base.GetUtcNow();
}
