using BillsMinimalApi.Contracts;
using BillsMinimalApi.Mappers;
using BillsMinimalApi.Models;

namespace BillsMinimalApi.UnitTests;

/// <summary>How a bill reports its series: what a read of the bills shows.</summary>
public sealed class BillMapperRepeatTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static BillSeries Series(DateTime lastDueDate, RepeatUnit unit = RepeatUnit.Month, int every = 1) => new()
    {
        Unit = unit,
        Every = every,
        AnchorDay = lastDueDate.Day,
        LastDueDate = lastDueDate,
        PaysItself = true,
        Version = 4,
    };

    [Fact]
    public void A_bill_in_no_series_does_not_repeat() =>
        Assert.Null(BillMapper.ToRepeat(null));

    [Fact]
    public void A_bill_in_a_stopped_series_does_not_repeat()
    {
        var series = Series(D(2027, 1, 1));
        series.Stopped = true;

        Assert.Null(BillMapper.ToRepeat(series));
    }

    [Fact]
    public void A_running_series_reports_its_schedule_and_its_next_date()
    {
        var repeat = BillMapper.ToRepeat(Series(D(2027, 1, 31), RepeatUnit.Week, 2));

        Assert.NotNull(repeat);
        Assert.Equal(RepeatUnit.Week, repeat!.Unit);
        Assert.Equal(2, repeat.Every);
        Assert.True(repeat.PaysItself);
        Assert.Equal(4, repeat.Version);
        Assert.Equal(D(2027, 2, 14), repeat.NextDueDate);
    }

    [Fact]
    public void A_series_with_no_date_after_its_last_does_not_throw()
    {
        var repeat = BillMapper.ToRepeat(Series(D(9999, 12, 10)));

        Assert.Equal(D(9999, 12, 31), repeat!.NextDueDate);
        Assert.Equal(DateTimeKind.Utc, repeat.NextDueDate.Kind);
    }
}
