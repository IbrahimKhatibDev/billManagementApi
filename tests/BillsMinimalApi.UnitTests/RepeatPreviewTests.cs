using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>The repeat sheet's line about what a schedule will add.</summary>
public sealed class RepeatPreviewTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Today = D(2026, 12, 10);

    private static readonly RepeatSchedule Monthly = new(RepeatUnit.Month, 1);

    [Fact]
    public void A_bill_still_ahead_names_the_one_after_it() =>
        Assert.Equal("Next bill: 1 Feb 2027", RepeatPreview.Starting(Monthly, D(2027, 1, 1), Today));

    [Fact]
    public void A_bill_due_today_adds_the_next_one() =>
        Assert.Equal("Adds 1 bill: 10 Jan 2027", RepeatPreview.Starting(Monthly, D(2026, 12, 10), Today));

    [Fact]
    public void Up_to_four_bills_are_listed() =>
        Assert.Equal(
            "Adds 3 bills: 23 Oct 2026, 23 Nov 2026, 23 Dec 2026",
            RepeatPreview.Starting(Monthly, D(2026, 9, 23), Today));

    [Fact]
    public void Four_bills_are_still_listed() =>
        Assert.Equal(
            "Adds 4 bills: 23 Sep 2026, 23 Oct 2026, 23 Nov 2026, 23 Dec 2026",
            RepeatPreview.Starting(Monthly, D(2026, 8, 23), Today));

    [Fact]
    public void More_than_four_bills_are_given_as_a_range() =>
        Assert.Equal(
            "Adds 11 bills, 23 Feb 2026 to 23 Dec 2026",
            RepeatPreview.Starting(Monthly, D(2026, 1, 23), Today));

    [Fact]
    public void A_bill_more_than_a_year_back_gets_the_refusal() =>
        Assert.Equal(BillMessages.TooOld, RepeatPreview.Starting(Monthly, D(2025, 12, 9), Today));

    [Fact]
    public void An_invalid_schedule_gets_the_schedule_message() =>
        Assert.Equal(
            BillMessages.InvalidSchedule,
            RepeatPreview.Starting(new RepeatSchedule(RepeatUnit.Month, 0), D(2026, 9, 23), Today));

    [Fact]
    public void An_existing_series_names_its_next_new_bill() =>
        Assert.Equal("Next new bill: 1 Feb 2027", RepeatPreview.Existing(D(2027, 2, 1)));
}
