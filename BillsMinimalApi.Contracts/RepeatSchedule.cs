using System.Globalization;

namespace BillsMinimalApi.Contracts;

/// <summary>What a repeating bill's schedule counts in.</summary>
public enum RepeatUnit
{
    Week = 0,
    Month = 1,
}

/// <summary>
/// Every <see cref="Every"/> weeks or months; a year is 12 months. Pure date
/// arithmetic, shared by the API, which makes the bills, and the web app, which
/// previews them — so the two can never disagree about a date.
/// <para>
/// The computed answers are methods rather than properties so that none of them
/// crosses the wire: this record travels inside <see cref="ParsedBill"/>, and a
/// property would be serialised with it.
/// </para>
/// </summary>
public sealed record RepeatSchedule(RepeatUnit Unit, int Every)
{
    public const int MaxWeeks = 4;

    public const int MaxMonths = 12;

    /// <summary>What the pickers offer, in this order.</summary>
    public static IReadOnlyList<RepeatSchedule> Choices { get; } = new[]
    {
        new RepeatSchedule(RepeatUnit.Week, 1),
        new RepeatSchedule(RepeatUnit.Week, 2),
        new RepeatSchedule(RepeatUnit.Month, 1),
        new RepeatSchedule(RepeatUnit.Month, 2),
        new RepeatSchedule(RepeatUnit.Month, 3),
        new RepeatSchedule(RepeatUnit.Month, 6),
        new RepeatSchedule(RepeatUnit.Month, 12),
    };

    public bool IsValid() => Unit switch
    {
        RepeatUnit.Week => Every is >= 1 and <= MaxWeeks,
        RepeatUnit.Month => Every is >= 1 and <= MaxMonths,
        _ => false,
    };

    /// <summary>
    /// The due date after <paramref name="due"/>. Weeks add 7 × N days. Months
    /// land on <paramref name="anchorDay"/>, or on the month's last day when the
    /// month is shorter — so a bill anchored on the 31st falls on 28 February and
    /// on 31 March again after it.
    /// </summary>
    public DateTime After(DateTime due, int anchorDay)
    {
        if (Unit == RepeatUnit.Week)
        {
            return Utc(due.Date.AddDays(7 * Every));
        }

        var month = new DateTime(due.Year, due.Month, 1).AddMonths(Every);
        var day = Math.Min(anchorDay, DateTime.DaysInMonth(month.Year, month.Month));

        return new DateTime(month.Year, month.Month, day, 0, 0, 0, DateTimeKind.Utc);
    }

    /// <summary>
    /// Whether <see cref="After"/> has an answer for <paramref name="due"/>: the
    /// date after it must not fall past 31 December 9999, which a date cannot
    /// hold. Worked out from the numbers rather than by trying, so nothing is
    /// thrown and caught. The anchor day does not matter — a month is built from
    /// its 1st and clamped, so it exists whenever the month does.
    /// </summary>
    public bool CanFollow(DateTime due)
    {
        if (Unit == RepeatUnit.Week)
        {
            return due.Date <= DateTime.MaxValue.Date.AddDays(-7 * Every);
        }

        var monthIndex = due.Year * 12 + (due.Month - 1);
        var lastMonthIndex = DateTime.MaxValue.Year * 12 + (DateTime.MaxValue.Month - 1);

        return monthIndex + Every <= lastMonthIndex;
    }

    /// <summary>
    /// The dates a catch-up makes bills for, when the series has reached
    /// <paramref name="lastDueDate"/>: the next date for as long as the one
    /// before it is on or before <paramref name="today"/> — every date that has
    /// come, then the first one after today. Empty while the series is still
    /// ahead of today. Refuses an invalid schedule, whose next date would not be
    /// after the last; for a valid one it always ends, because every date is
    /// after the last.
    /// </summary>
    public IReadOnlyList<DateTime> DatesToCreate(DateTime lastDueDate, int anchorDay, DateTime today)
    {
        if (!IsValid())
        {
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"Cannot list the dates of an invalid schedule (every {Every} {Unit})."));
        }

        var dates = new List<DateTime>();
        var last = lastDueDate.Date;

        while (last <= today.Date)
        {
            last = After(last, anchorDay);
            dates.Add(last);
        }

        return dates;
    }

    /// <summary>"every week", "every 2 weeks", "every month", "every 3 months",
    /// "every year". Lower case: the UI capitalises it where a sentence
    /// begins.</summary>
    public string Describe() => (Unit, Every) switch
    {
        (RepeatUnit.Month, 12) => "every year",
        (RepeatUnit.Week, 1) => "every week",
        (RepeatUnit.Month, 1) => "every month",
        (RepeatUnit.Week, var weeks) => string.Create(CultureInfo.InvariantCulture, $"every {weeks} weeks"),
        (_, var months) => string.Create(CultureInfo.InvariantCulture, $"every {months} months"),
    };

    /// <summary>The earliest date a series may reach back to: a year before
    /// today. Without a limit, a typo of a year could make hundreds of
    /// bills.</summary>
    public static DateTime OldestStart(DateTime today) => Utc(today.Date.AddYears(-1));

    public static bool IsTooOld(DateTime dueDate, DateTime today) => dueDate.Date < OldestStart(today);

    private static DateTime Utc(DateTime date) => DateTime.SpecifyKind(date, DateTimeKind.Utc);
}
