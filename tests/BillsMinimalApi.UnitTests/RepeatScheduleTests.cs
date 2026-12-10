using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The date arithmetic behind repeating bills. The API makes bills with it and
/// the web app previews them with it, so every case here is a date both of
/// them will agree on.
/// </summary>
public sealed class RepeatScheduleTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static readonly RepeatSchedule Monthly = new(RepeatUnit.Month, 1);

    [Fact]
    public void A_week_is_seven_days_on() =>
        Assert.Equal(D(2026, 12, 17), new RepeatSchedule(RepeatUnit.Week, 1).After(D(2026, 12, 10), 10));

    [Fact]
    public void Every_two_weeks_is_fourteen_days_on() =>
        Assert.Equal(D(2026, 12, 24), new RepeatSchedule(RepeatUnit.Week, 2).After(D(2026, 12, 10), 10));

    [Fact]
    public void Every_three_months_keeps_the_day() =>
        Assert.Equal(D(2027, 3, 15), new RepeatSchedule(RepeatUnit.Month, 3).After(D(2026, 12, 15), 15));

    [Fact]
    public void A_month_crosses_into_the_next_year() =>
        Assert.Equal(D(2027, 1, 1), Monthly.After(D(2026, 12, 1), 1));

    [Theory]
    [InlineData(2027, 1, 31, 2027, 2, 28)]
    [InlineData(2028, 1, 31, 2028, 2, 29)]
    [InlineData(2027, 2, 28, 2027, 3, 31)]
    [InlineData(2027, 3, 31, 2027, 4, 30)]
    [InlineData(2027, 4, 30, 2027, 5, 31)]
    public void The_31st_is_clamped_in_short_months_and_comes_back(
        int year, int month, int day, int nextYear, int nextMonth, int nextDay) =>
        Assert.Equal(D(nextYear, nextMonth, nextDay), Monthly.After(D(year, month, day), 31));

    [Fact]
    public void A_yearly_bill_on_29_february_falls_on_the_28th_until_a_leap_year()
    {
        var yearly = new RepeatSchedule(RepeatUnit.Month, 12);

        Assert.Equal(D(2029, 2, 28), yearly.After(D(2028, 2, 29), 29));
        Assert.Equal(D(2032, 2, 29), yearly.After(D(2031, 2, 28), 29));
    }

    [Fact]
    public void Nothing_is_created_while_the_series_is_ahead_of_today() =>
        Assert.Empty(Monthly.DatesToCreate(D(2027, 1, 1), 1, D(2026, 12, 10)));

    [Fact]
    public void A_series_that_has_reached_today_makes_the_next_one() =>
        Assert.Equal(new[] { D(2027, 1, 10) }, Monthly.DatesToCreate(D(2026, 12, 10), 10, D(2026, 12, 10)));

    [Fact]
    public void Every_missed_date_is_made_then_the_next_upcoming_one() =>
        Assert.Equal(
            new[] { D(2026, 10, 23), D(2026, 11, 23), D(2026, 12, 23) },
            Monthly.DatesToCreate(D(2026, 9, 23), 23, D(2026, 12, 10)));

    [Fact]
    public void Dates_come_back_as_utc() =>
        Assert.All(
            new RepeatSchedule(RepeatUnit.Week, 1).DatesToCreate(D(2026, 11, 1), 1, D(2026, 12, 10)),
            date => Assert.Equal(DateTimeKind.Utc, date.Kind));

    [Theory]
    [InlineData(RepeatUnit.Week, 1, "every week")]
    [InlineData(RepeatUnit.Week, 2, "every 2 weeks")]
    [InlineData(RepeatUnit.Week, 4, "every 4 weeks")]
    [InlineData(RepeatUnit.Month, 1, "every month")]
    [InlineData(RepeatUnit.Month, 2, "every 2 months")]
    [InlineData(RepeatUnit.Month, 3, "every 3 months")]
    [InlineData(RepeatUnit.Month, 6, "every 6 months")]
    [InlineData(RepeatUnit.Month, 12, "every year")]
    public void Describe_says_it_in_words(RepeatUnit unit, int every, string expected) =>
        Assert.Equal(expected, new RepeatSchedule(unit, every).Describe());

    [Theory]
    [InlineData(RepeatUnit.Week, 0, false)]
    [InlineData(RepeatUnit.Week, 1, true)]
    [InlineData(RepeatUnit.Week, 4, true)]
    [InlineData(RepeatUnit.Week, 5, false)]
    [InlineData(RepeatUnit.Month, 0, false)]
    [InlineData(RepeatUnit.Month, 1, true)]
    [InlineData(RepeatUnit.Month, 12, true)]
    [InlineData(RepeatUnit.Month, 13, false)]
    [InlineData((RepeatUnit)7, 1, false)]
    public void IsValid_holds_the_ranges(RepeatUnit unit, int every, bool expected) =>
        Assert.Equal(expected, new RepeatSchedule(unit, every).IsValid());

    [Fact]
    public void The_choices_are_in_order_and_all_valid()
    {
        Assert.Equal(
            new[]
            {
                new RepeatSchedule(RepeatUnit.Week, 1),
                new RepeatSchedule(RepeatUnit.Week, 2),
                new RepeatSchedule(RepeatUnit.Month, 1),
                new RepeatSchedule(RepeatUnit.Month, 2),
                new RepeatSchedule(RepeatUnit.Month, 3),
                new RepeatSchedule(RepeatUnit.Month, 6),
                new RepeatSchedule(RepeatUnit.Month, 12),
            },
            RepeatSchedule.Choices);

        Assert.All(RepeatSchedule.Choices, choice => Assert.True(choice.IsValid()));
    }

    [Theory]
    [InlineData(RepeatUnit.Month, 0)]
    [InlineData(RepeatUnit.Week, -1)]
    [InlineData((RepeatUnit)7, 1)]
    public void An_invalid_schedule_refuses_to_list_dates_rather_than_loop_forever(RepeatUnit unit, int every) =>
        Assert.Throws<InvalidOperationException>(
            () => new RepeatSchedule(unit, every).DatesToCreate(D(2026, 9, 23), 23, D(2026, 12, 10)));

    [Fact]
    public void A_series_reaches_back_a_year_and_no_further()
    {
        Assert.Equal(D(2025, 12, 10), RepeatSchedule.OldestStart(D(2026, 12, 10)));
        Assert.False(RepeatSchedule.IsTooOld(D(2025, 12, 10), D(2026, 12, 10)));
        Assert.True(RepeatSchedule.IsTooOld(D(2025, 12, 9), D(2026, 12, 10)));
    }

    [Fact]
    public void A_year_back_from_the_longest_list_stays_bounded()
    {
        // Weekly from a year back is the most a catch-up can ever make.
        var dates = new RepeatSchedule(RepeatUnit.Week, 1)
            .DatesToCreate(RepeatSchedule.OldestStart(D(2026, 12, 10)), 10, D(2026, 12, 10));

        Assert.InRange(dates.Count, 52, 54);
    }

    [Theory]
    [InlineData(RepeatUnit.Month, 1, 9999, 11, 10, true)]
    [InlineData(RepeatUnit.Month, 1, 9999, 12, 10, false)]
    [InlineData(RepeatUnit.Month, 1, 9999, 12, 31, false)]
    [InlineData(RepeatUnit.Month, 12, 9999, 1, 1, false)]
    [InlineData(RepeatUnit.Month, 12, 9999, 12, 31, false)]
    [InlineData(RepeatUnit.Month, 12, 9998, 12, 31, true)]
    [InlineData(RepeatUnit.Month, 3, 9999, 9, 30, true)]
    [InlineData(RepeatUnit.Month, 3, 9999, 10, 1, false)]
    [InlineData(RepeatUnit.Week, 1, 9999, 12, 24, true)]
    [InlineData(RepeatUnit.Week, 1, 9999, 12, 25, false)]
    [InlineData(RepeatUnit.Week, 4, 9999, 12, 3, true)]
    [InlineData(RepeatUnit.Week, 4, 9999, 12, 4, false)]
    [InlineData(RepeatUnit.Month, 1, 2026, 12, 10, true)]
    [InlineData(RepeatUnit.Week, 2, 2026, 12, 10, true)]
    public void CanFollow_says_whether_the_next_date_exists(
        RepeatUnit unit, int every, int year, int month, int day, bool expected) =>
        Assert.Equal(expected, new RepeatSchedule(unit, every).CanFollow(D(year, month, day)));

    [Theory]
    [InlineData(RepeatUnit.Week, 1, 9999, 12, 23)]
    [InlineData(RepeatUnit.Week, 1, 9999, 12, 24)]
    [InlineData(RepeatUnit.Week, 1, 9999, 12, 25)]
    [InlineData(RepeatUnit.Week, 1, 9999, 12, 31)]
    [InlineData(RepeatUnit.Week, 4, 9999, 12, 3)]
    [InlineData(RepeatUnit.Week, 4, 9999, 12, 4)]
    [InlineData(RepeatUnit.Week, 4, 9999, 12, 5)]
    [InlineData(RepeatUnit.Month, 1, 9999, 11, 30)]
    [InlineData(RepeatUnit.Month, 1, 9999, 12, 1)]
    [InlineData(RepeatUnit.Month, 1, 9999, 12, 31)]
    [InlineData(RepeatUnit.Month, 12, 9998, 12, 31)]
    [InlineData(RepeatUnit.Month, 12, 9999, 1, 1)]
    [InlineData(RepeatUnit.Month, 12, 9999, 12, 31)]
    [InlineData(RepeatUnit.Month, 3, 9999, 9, 30)]
    [InlineData(RepeatUnit.Month, 3, 9999, 10, 1)]
    public void CanFollow_is_true_exactly_when_After_does_not_throw(
        RepeatUnit unit, int every, int year, int month, int day)
    {
        var schedule = new RepeatSchedule(unit, every);
        var due = D(year, month, day);

        var afterWorks = true;
        try
        {
            schedule.After(due, day);
        }
        catch (ArgumentOutOfRangeException)
        {
            afterWorks = false;
        }

        Assert.Equal(afterWorks, schedule.CanFollow(due));
    }
}
