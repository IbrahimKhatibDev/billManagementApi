using System.Globalization;

namespace BillsMinimalApi.Contracts;

/// <summary>
/// The repeat sheet's line about what a schedule will do. Pure, so it is tested
/// here rather than in a browser, and built on the same
/// <see cref="RepeatSchedule.DatesToCreate"/> the API's catch-up uses.
/// </summary>
public static class RepeatPreview
{
    public const string DateFormat = "d MMM yyyy";

    private const int MaxListed = 4;

    /// <summary>
    /// What making a bill due <paramref name="dueDate"/> repeat on
    /// <paramref name="schedule"/> adds. When the series <paramref name="paysItself"/>,
    /// the bills added for a date that has already come are made paid, so the
    /// line says how many.
    /// </summary>
    public static string Starting(RepeatSchedule schedule, DateTime dueDate, DateTime today, bool paysItself)
    {
        if (!schedule.IsValid())
        {
            return BillMessages.InvalidSchedule;
        }

        if (RepeatSchedule.IsTooOld(dueDate, today))
        {
            return BillMessages.TooOld;
        }

        // There is no date after one in the last days of year 9999. The sheet
        // builds this line while it renders, so it must answer rather than throw.
        if (!schedule.CanFollow(dueDate))
        {
            return BillMessages.TooFarAhead;
        }

        var dates = schedule.DatesToCreate(dueDate, dueDate.Day, today);

        var adds = dates.Count switch
        {
            // Still ahead: nothing is made until it falls due, so name the one after it.
            0 => $"Next bill: {Format(schedule.After(dueDate, dueDate.Day))}",
            1 => $"Adds 1 bill: {Format(dates[0])}",
            <= MaxListed => string.Create(
                CultureInfo.InvariantCulture,
                $"Adds {dates.Count} bills: {string.Join(", ", dates.Select(Format))}"),
            _ => string.Create(
                CultureInfo.InvariantCulture,
                $"Adds {dates.Count} bills, {Format(dates[0])} to {Format(dates[^1])}"),
        };

        // Catch-up pays a bill on or after its due date, so a date that has
        // already come is made paid rather than left for you to tick off.
        var due = paysItself ? dates.Count(date => date <= today.Date) : 0;

        return due switch
        {
            0 => adds,
            1 => $"{adds}. The one already due is marked paid.",
            _ => string.Create(CultureInfo.InvariantCulture, $"{adds}. The {due} already due are marked paid."),
        };
    }

    /// <summary>The line for a bill whose series already exists.</summary>
    public static string Existing(DateTime nextDueDate) => $"Next new bill: {Format(nextDueDate)}";

    public static string Format(DateTime date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);
}
