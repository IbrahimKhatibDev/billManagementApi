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
        Assert.Equal("Next bill: 1 Feb 2027", RepeatPreview.Starting(Monthly, D(2027, 1, 1), Today, paysItself: false));

    [Fact]
    public void A_bill_due_today_adds_the_next_one() =>
        Assert.Equal("Adds 1 bill: 10 Jan 2027", RepeatPreview.Starting(Monthly, D(2026, 12, 10), Today, paysItself: false));

    [Fact]
    public void Up_to_four_bills_are_listed() =>
        Assert.Equal(
            "Adds 3 bills: 23 Oct 2026, 23 Nov 2026, 23 Dec 2026",
            RepeatPreview.Starting(Monthly, D(2026, 9, 23), Today, paysItself: false));

    [Fact]
    public void Four_bills_are_still_listed() =>
        Assert.Equal(
            "Adds 4 bills: 23 Sep 2026, 23 Oct 2026, 23 Nov 2026, 23 Dec 2026",
            RepeatPreview.Starting(Monthly, D(2026, 8, 23), Today, paysItself: false));

    [Fact]
    public void More_than_four_bills_are_given_as_a_range() =>
        Assert.Equal(
            "Adds 11 bills, 23 Feb 2026 to 23 Dec 2026",
            RepeatPreview.Starting(Monthly, D(2026, 1, 23), Today, paysItself: false));

    [Fact]
    public void A_bill_more_than_a_year_back_gets_the_refusal() =>
        Assert.Equal(BillMessages.TooOld, RepeatPreview.Starting(Monthly, D(2025, 12, 9), Today, paysItself: false));

    [Fact]
    public void An_invalid_schedule_gets_the_schedule_message() =>
        Assert.Equal(
            BillMessages.InvalidSchedule,
            RepeatPreview.Starting(new RepeatSchedule(RepeatUnit.Month, 0), D(2026, 9, 23), Today, paysItself: false));

    [Fact]
    public void One_added_bill_already_due_is_said_to_be_marked_paid() =>
        Assert.Equal(
            "Adds 2 bills: 10 Dec 2026, 10 Jan 2027. The one already due is marked paid.",
            RepeatPreview.Starting(Monthly, D(2026, 11, 10), Today, paysItself: true));

    [Fact]
    public void Several_added_bills_already_due_are_counted() =>
        Assert.Equal(
            "Adds 3 bills: 23 Oct 2026, 23 Nov 2026, 23 Dec 2026. The 2 already due are marked paid.",
            RepeatPreview.Starting(Monthly, D(2026, 9, 23), Today, paysItself: true));

    [Fact]
    public void The_range_form_carries_the_same_sentence() =>
        Assert.Equal(
            "Adds 11 bills, 23 Feb 2026 to 23 Dec 2026. The 10 already due are marked paid.",
            RepeatPreview.Starting(Monthly, D(2026, 1, 23), Today, paysItself: true));

    [Fact]
    public void A_series_that_does_not_pay_itself_says_nothing_of_payment() =>
        Assert.Equal(
            "Adds 3 bills: 23 Oct 2026, 23 Nov 2026, 23 Dec 2026",
            RepeatPreview.Starting(Monthly, D(2026, 9, 23), Today, paysItself: false));

    [Fact]
    public void A_bill_still_ahead_has_nothing_marked_paid() =>
        Assert.Equal("Next bill: 1 Feb 2027", RepeatPreview.Starting(Monthly, D(2027, 1, 1), Today, paysItself: true));

    [Fact]
    public void The_refusals_are_unchanged_when_the_series_pays_itself()
    {
        Assert.Equal(BillMessages.TooOld, RepeatPreview.Starting(Monthly, D(2025, 12, 9), Today, paysItself: true));
        Assert.Equal(
            BillMessages.InvalidSchedule,
            RepeatPreview.Starting(new RepeatSchedule(RepeatUnit.Month, 0), D(2026, 9, 23), Today, paysItself: true));
    }

    [Fact]
    public void A_bill_whose_next_date_cannot_exist_gets_the_refusal_and_does_not_throw()
    {
        Assert.Equal(BillMessages.TooFarAhead, RepeatPreview.Starting(Monthly, D(9999, 12, 10), D(2026, 12, 10), paysItself: false));
        Assert.Equal(BillMessages.TooFarAhead, RepeatPreview.Starting(Monthly, D(9999, 12, 10), D(2026, 12, 10), paysItself: true));
    }

    [Fact]
    public void A_bill_in_the_last_month_that_can_be_followed_gets_a_normal_line() =>
        Assert.Equal(
            "Next bill: 10 Dec 9999",
            RepeatPreview.Starting(Monthly, D(9999, 11, 10), D(2026, 12, 10), paysItself: false));

    [Fact]
    public void An_existing_series_names_its_next_new_bill() =>
        Assert.Equal("Next new bill: 1 Feb 2027", RepeatPreview.Existing(D(2027, 2, 1)));
}
