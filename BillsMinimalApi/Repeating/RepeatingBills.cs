using BillsMinimalApi.Contracts;
using BillsMinimalApi.Models;

namespace BillsMinimalApi.Repeating;

/// <summary>
/// How a bill series starts, changes and — through catch-up — makes its bills.
/// The two rules here are pure, so they are unit tested; the routes apply them.
/// </summary>
public static class RepeatingBills
{
    /// <summary>
    /// A new series starting from <paramref name="bill"/>: anchored on its day,
    /// having reached its date. Autopay covers bills due from today on — a bill
    /// already late when the series starts stays for you to tick off.
    /// </summary>
    public static BillSeries Start(Bill bill, RepeatSchedule schedule, bool paysItself, DateTime today) => new()
    {
        Unit = schedule.Unit,
        Every = schedule.Every,
        AnchorDay = bill.DueDate.Day,
        LastDueDate = bill.DueDate.Date,
        PaysItself = paysItself,
        AutoPaidThrough = today.Date.AddDays(-1),
    };

    /// <summary>
    /// Applies a new schedule and Pays itself to <paramref name="series"/>. Both
    /// take effect from the next bill made; a bill that exists keeps its date.
    /// </summary>
    public static void Change(BillSeries series, RepeatSchedule schedule, bool paysItself, DateTime today)
    {
        // Weeks have no day of the month, so a series moving to months takes
        // the day it has reached. Any other change keeps the day it had.
        if (series.Unit == RepeatUnit.Week && schedule.Unit == RepeatUnit.Month)
        {
            series.AnchorDay = series.LastDueDate.Day;
        }

        series.Unit = schedule.Unit;
        series.Every = schedule.Every;

        // Switched on now, it covers bills due from today on; bills already
        // late stay for you to tick off.
        if (paysItself && !series.PaysItself)
        {
            series.AutoPaidThrough = today.Date.AddDays(-1);
        }

        series.PaysItself = paysItself;
    }
}
