using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;
using BillsMinimalApi.Repeating;

namespace BillsMinimalApi.UnitTests;

/// <summary>How a series starts and how a change to it lands.</summary>
public sealed class RepeatingBillsRulesTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Today = D(2026, 12, 10);

    [Fact]
    public void A_series_starts_from_its_bill()
    {
        var bill = new Bill { DueDate = D(2027, 1, 31) };

        var series = RepeatingBills.Start(bill, new RepeatSchedule(RepeatUnit.Month, 1), paysItself: true, Today);

        Assert.Equal(RepeatUnit.Month, series.Unit);
        Assert.Equal(1, series.Every);
        Assert.Equal(31, series.AnchorDay);
        Assert.Equal(D(2027, 1, 31), series.LastDueDate);
        Assert.True(series.PaysItself);
        Assert.Equal(D(2026, 12, 9), series.AutoPaidThrough);
        Assert.False(series.Stopped);
    }

    [Fact]
    public void Moving_from_weeks_to_months_takes_the_day_the_series_reached()
    {
        var series = new BillSeries { Unit = RepeatUnit.Week, Every = 2, AnchorDay = 3, LastDueDate = D(2027, 1, 14) };

        RepeatingBills.Change(series, new RepeatSchedule(RepeatUnit.Month, 1), paysItself: false, Today);

        Assert.Equal(RepeatUnit.Month, series.Unit);
        Assert.Equal(1, series.Every);
        Assert.Equal(14, series.AnchorDay);
    }

    [Fact]
    public void Changing_how_many_months_keeps_the_anchor_day()
    {
        var series = new BillSeries { Unit = RepeatUnit.Month, Every = 1, AnchorDay = 31, LastDueDate = D(2027, 2, 28) };

        RepeatingBills.Change(series, new RepeatSchedule(RepeatUnit.Month, 2), paysItself: false, Today);

        Assert.Equal(2, series.Every);
        Assert.Equal(31, series.AnchorDay);
    }

    [Fact]
    public void Turning_pays_itself_on_covers_bills_from_today()
    {
        var series = new BillSeries { Unit = RepeatUnit.Month, Every = 1, PaysItself = false, AutoPaidThrough = D(2026, 1, 1) };

        RepeatingBills.Change(series, new RepeatSchedule(RepeatUnit.Month, 1), paysItself: true, Today);

        Assert.True(series.PaysItself);
        Assert.Equal(D(2026, 12, 9), series.AutoPaidThrough);
    }

    [Fact]
    public void Leaving_pays_itself_on_keeps_what_autopay_has_handled()
    {
        var series = new BillSeries { Unit = RepeatUnit.Month, Every = 1, PaysItself = true, AutoPaidThrough = D(2026, 12, 1) };

        RepeatingBills.Change(series, new RepeatSchedule(RepeatUnit.Month, 3), paysItself: true, Today);

        Assert.Equal(D(2026, 12, 1), series.AutoPaidThrough);
        Assert.Equal(3, series.Every);
    }

    [Fact]
    public void Pays_itself_can_be_turned_off()
    {
        var series = new BillSeries { Unit = RepeatUnit.Month, Every = 1, PaysItself = true };

        RepeatingBills.Change(series, new RepeatSchedule(RepeatUnit.Month, 1), paysItself: false, Today);

        Assert.False(series.PaysItself);
    }
}
