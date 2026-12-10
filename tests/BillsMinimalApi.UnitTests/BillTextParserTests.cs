using BillsMinimalApi.Contracts;
using BillsMinimalApi.Parsing;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The grammar behind "Add a bill in words". The parser takes today as an
/// argument rather than reading a clock, which is the whole reason a weekday
/// like "fri" can be asserted on at all.
/// </summary>
public sealed class BillTextParserTests
{
    // A Wednesday. Every case below is relative to it.
    private static readonly DateTime Today = new(2026, 8, 19, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_payee_an_amount_and_a_weekday_come_out_of_one_line()
    {
        var parsed = BillTextParser.Parse("Verizon 89.20 fri", Today);

        Assert.Equal("Verizon", parsed.Payee);
        Assert.Equal(89.20m, parsed.Amount);
        Assert.Equal(new DateTime(2026, 8, 21, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
        Assert.Equal(ParseConfidence.High, parsed.Confidence);
    }

    [Fact]
    public void A_weekday_points_forward_and_never_at_the_day_you_are_standing_on()
    {
        // "wed" typed on a Wednesday means the one coming. Resolving it to today
        // would silently file the bill as due now.
        var parsed = BillTextParser.Parse("Rent 1200 wed", Today);

        Assert.Equal(new DateTime(2026, 8, 26, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
    }

    [Fact]
    public void A_slashed_date_is_not_mistaken_for_the_amount()
    {
        // The amount is the first number token, and 8/21 is full of number
        // tokens. The pattern refuses digits that touch a slash.
        var parsed = BillTextParser.Parse("Verizon 89.20 8/21", Today);

        Assert.Equal(89.20m, parsed.Amount);
        Assert.Equal(new DateTime(2026, 8, 21, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
    }

    [Fact]
    public void A_month_and_day_already_gone_this_year_lands_in_the_next_one()
    {
        var parsed = BillTextParser.Parse("Insurance 300 mar 3", Today);

        Assert.Equal(new DateTime(2027, 3, 3, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
    }

    [Fact]
    public void A_preposition_carries_no_information_and_is_dropped()
    {
        var parsed = BillTextParser.Parse("Water 42.10 due tomorrow", Today);

        Assert.Equal("Water", parsed.Payee);
        Assert.Equal(new DateTime(2026, 8, 20, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
    }

    [Fact]
    public void A_dollar_sign_belongs_to_the_amount_and_not_to_the_payee()
    {
        var parsed = BillTextParser.Parse("Coffee Shop $12.50 today", Today);

        Assert.Equal("Coffee Shop", parsed.Payee);
        Assert.Equal(12.50m, parsed.Amount);
        Assert.Equal(Today, parsed.DueDate);
    }

    [Fact]
    public void A_line_with_no_date_reads_low_rather_than_guessing_one()
    {
        // Low confidence is the signal the client uses to keep the preview open
        // for correction instead of offering a one-click save.
        var parsed = BillTextParser.Parse("Verizon 89.20", Today);

        Assert.Equal("Verizon", parsed.Payee);
        Assert.Equal(89.20m, parsed.Amount);
        Assert.Null(parsed.DueDate);
        Assert.Equal(ParseConfidence.Low, parsed.Confidence);
    }

    [Fact]
    public void An_impossible_date_is_no_date_rather_than_an_exception()
    {
        // The user is typing; every intermediate string reaches this method.
        var parsed = BillTextParser.Parse("Gym 30 2/30", Today);

        Assert.Null(parsed.DueDate);
        Assert.Equal(ParseConfidence.Low, parsed.Confidence);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Nothing_typed_yet_parses_to_nothing(string? text)
    {
        var parsed = BillTextParser.Parse(text, Today);

        Assert.Null(parsed.Payee);
        Assert.Null(parsed.Amount);
        Assert.Null(parsed.DueDate);
        Assert.Equal(ParseConfidence.Low, parsed.Confidence);
    }

    [Fact]
    public void The_due_date_is_UTC_because_Npgsql_rejects_anything_else()
    {
        var parsed = BillTextParser.Parse("Verizon 89.20 fri", Today);

        Assert.Equal(DateTimeKind.Utc, parsed.DueDate!.Value.Kind);
    }

    [Fact]
    public void A_day_before_the_month_name_is_also_a_valid_date()
    {
        var parsed = BillTextParser.Parse("Verizon 89.20 21 aug", Today);

        Assert.Equal("Verizon", parsed.Payee);
        Assert.Equal(89.20m, parsed.Amount);
        Assert.Equal(new DateTime(2026, 8, 21, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
        Assert.Equal(ParseConfidence.High, parsed.Confidence);
    }

    [Theory]
    [InlineData("Verizon 89.20 8/21/26")]
    [InlineData("Verizon 89.20 8/21/2026")]
    public void A_two_digit_or_four_digit_year_resolves_to_the_same_date(string text)
    {
        var parsed = BillTextParser.Parse(text, Today);

        Assert.Equal(new DateTime(2026, 8, 21, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
    }

    [Fact]
    public void An_explicit_past_year_is_kept_rather_than_rolled_forward()
    {
        // Only a year the caller did not type is eligible to roll into next
        // year; "8/21/20" means 2020, not a typo for a future one.
        var parsed = BillTextParser.Parse("Verizon 89.20 8/21/20", Today);

        Assert.Equal(new DateTime(2020, 8, 21, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
    }

    [Theory]
    [InlineData("Verizon 89.20 friday", 2026, 8, 21)]
    [InlineData("Verizon 89.20 tmrw", 2026, 8, 20)]
    public void A_full_weekday_name_and_the_tmrw_alias_resolve_like_their_short_forms(
        string text, int year, int month, int day)
    {
        var parsed = BillTextParser.Parse(text, Today);

        Assert.Equal(new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
    }

    [Theory]
    [InlineData("Verizon 89.20 aug 18 2027")]
    [InlineData("Verizon 89.20 Aug 18, 2027")]
    [InlineData("Verizon 89.20 18 aug 2027")]
    [InlineData("Verizon 89.20 aug 18 27")]
    public void A_spelled_out_month_takes_a_year_the_way_the_slashed_form_does(string text)
    {
        // "8/21/2027" has always worked and "aug 18 2027" came back with no date
        // at all — the same information typed the way most people write it, read
        // as unparseable. The comma is optional because a date written out long
        // usually has one.
        var parsed = BillTextParser.Parse(text, Today);

        Assert.Equal(new DateTime(2027, 8, 18, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
        Assert.Equal(ParseConfidence.High, parsed.Confidence);
    }

    [Fact]
    public void A_spelled_out_month_in_a_past_year_is_kept_rather_than_rolled_forward()
    {
        // Same rule the slashed form follows: only a year the caller left out is
        // eligible to roll. Without it "aug 18 2020" would file as 2020 — which
        // is already past, so the roll-forward would quietly make it 2021.
        var parsed = BillTextParser.Parse("Verizon 89.20 aug 18 2020", Today);

        Assert.Equal(new DateTime(2020, 8, 18, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
    }

    [Fact]
    public void A_trailing_period_after_the_month_name_is_optional()
    {
        var parsed = BillTextParser.Parse("Verizon 89.20 Aug. 21", Today);

        Assert.Equal(new DateTime(2026, 8, 21, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
    }

    [Theory]
    [InlineData("Verizon 1,299.50 fri", 1299.50)]
    [InlineData("Verizon 1,299 fri", 1299)]
    [InlineData("Verizon 12,345,678.90 fri", 12345678.90)]
    public void A_thousands_separator_is_part_of_the_amount(string text, decimal expected)
    {
        // The trailing lookaround excluded digits, dots and slashes but not
        // commas, so "1,299.50" matched the "1" and stopped: a bill for $1,299.50
        // was read as one for $1.00, with no error and a date that no longer
        // parsed. Wrong money, silently.
        var parsed = BillTextParser.Parse(text, Today);

        Assert.Equal(expected, parsed.Amount);
        Assert.Equal("Verizon", parsed.Payee);
        Assert.Equal(new DateTime(2026, 8, 21, 0, 0, 0, DateTimeKind.Utc), parsed.DueDate);
    }

    [Fact]
    public void A_number_too_large_for_a_decimal_is_a_low_reading_and_not_a_crash()
    {
        // An account number pasted into the box. decimal.Parse threw
        // OverflowException past ~7.9e28 and the parse endpoint has no exception
        // handler, so this came back as a 500 on every debounced keystroke while
        // the chips silently vanished.
        var parsed = BillTextParser.Parse($"Verizon {new string('9', 40)} fri", Today);

        Assert.Null(parsed.Amount);
        Assert.Equal("Verizon", parsed.Payee);
        Assert.Equal(ParseConfidence.Low, parsed.Confidence);
    }

    [Theory]
    [InlineData("Gas 0 fri")]
    [InlineData("Gas 0.00 fri")]
    public void An_amount_the_add_button_would_refuse_is_not_a_confident_reading(string text)
    {
        // ParsedBill documents High as "all three fields resolved", and the
        // client's IsComplete holds the amount to MinimumAmount. Calling this
        // high-confidence put a confident reading next to a dead Add button with
        // nothing to say which chip was at fault.
        var parsed = BillTextParser.Parse(text, Today);

        Assert.Equal(0m, parsed.Amount);
        Assert.NotNull(parsed.DueDate);
        Assert.Equal(ParseConfidence.Low, parsed.Confidence);
    }

    private static DateTime Utc(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("weekly", RepeatUnit.Week, 1)]
    [InlineData("every week", RepeatUnit.Week, 1)]
    [InlineData("biweekly", RepeatUnit.Week, 2)]
    [InlineData("fortnightly", RepeatUnit.Week, 2)]
    [InlineData("every other week", RepeatUnit.Week, 2)]
    [InlineData("every 2 weeks", RepeatUnit.Week, 2)]
    [InlineData("every 4 weeks", RepeatUnit.Week, 4)]
    [InlineData("every 1 week", RepeatUnit.Week, 1)]
    [InlineData("monthly", RepeatUnit.Month, 1)]
    [InlineData("every month", RepeatUnit.Month, 1)]
    [InlineData("every other month", RepeatUnit.Month, 2)]
    [InlineData("every 2 months", RepeatUnit.Month, 2)]
    [InlineData("quarterly", RepeatUnit.Month, 3)]
    [InlineData("every 3 months", RepeatUnit.Month, 3)]
    [InlineData("every 6 months", RepeatUnit.Month, 6)]
    [InlineData("yearly", RepeatUnit.Month, 12)]
    [InlineData("annually", RepeatUnit.Month, 12)]
    [InlineData("every year", RepeatUnit.Month, 12)]
    [InlineData("every 12 months", RepeatUnit.Month, 12)]
    [InlineData("MONTHLY", RepeatUnit.Month, 1)]
    [InlineData("monthly.", RepeatUnit.Month, 1)]
    public void A_schedule_at_the_end_is_read_and_the_date_still_comes_out(string phrase, RepeatUnit unit, int every)
    {
        var parsed = BillTextParser.Parse($"Rent 1850 aug 21 {phrase}", Today);

        Assert.Equal(new RepeatSchedule(unit, every), parsed.Repeat);
        Assert.Equal(Utc(2026, 8, 21), parsed.DueDate);
        Assert.Equal("Rent", parsed.Payee);
        Assert.Equal(1850m, parsed.Amount);
        Assert.Equal(ParseConfidence.High, parsed.Confidence);
    }

    [Theory]
    [InlineData("Gym 25 fri every 5 weeks")]
    [InlineData("Gym 25 fri every 13 months")]
    [InlineData("Gym 25 fri every 0 months")]
    [InlineData("Gym 25 fri every other year")]
    public void A_schedule_out_of_range_is_not_taken_and_the_line_is_not_cut(string line)
    {
        var parsed = BillTextParser.Parse(line, Today);

        Assert.Null(parsed.Repeat);
        Assert.Null(parsed.DueDate);
        Assert.Equal(ParseConfidence.Low, parsed.Confidence);
    }

    [Fact]
    public void A_schedule_with_no_date_leaves_the_date_for_you()
    {
        var parsed = BillTextParser.Parse("Netflix 16.99 monthly", Today);

        Assert.Equal(new RepeatSchedule(RepeatUnit.Month, 1), parsed.Repeat);
        Assert.Equal("Netflix", parsed.Payee);
        Assert.Equal(16.99m, parsed.Amount);
        Assert.Null(parsed.DueDate);
        Assert.Equal(ParseConfidence.Low, parsed.Confidence);
    }

    [Fact]
    public void A_weekday_and_a_schedule_read_together()
    {
        var parsed = BillTextParser.Parse("Gym 25 fri every 2 weeks", Today);

        Assert.Equal(new RepeatSchedule(RepeatUnit.Week, 2), parsed.Repeat);
        Assert.Equal(Utc(2026, 8, 21), parsed.DueDate);
        Assert.Equal(25m, parsed.Amount);
    }

    [Fact]
    public void A_line_without_a_schedule_has_none()
    {
        Assert.Null(BillTextParser.Parse("Verizon 89.20 fri", Today).Repeat);
    }

    [Theory]
    [InlineData("Rent 1850 1st", 2026, 9, 1)]
    [InlineData("Rent 1850 19th", 2026, 8, 19)]
    [InlineData("Rent 1850 20th", 2026, 8, 20)]
    [InlineData("Rent 1850 on the 31st", 2026, 8, 31)]
    [InlineData("Rent 1850 due the 2nd", 2026, 9, 2)]
    [InlineData("Rent 1850 3RD", 2026, 9, 3)]
    [InlineData("Rent 1850 dec 1st", 2026, 12, 1)]
    [InlineData("Rent 1850 1st dec", 2026, 12, 1)]
    [InlineData("Rent 1850 aug 22nd", 2026, 8, 22)]
    public void A_day_ordinal_is_the_next_date_with_that_day(string line, int year, int month, int day)
    {
        Assert.Equal(Utc(year, month, day), BillTextParser.Parse(line, Today).DueDate);
    }

    [Fact]
    public void A_day_the_month_lacks_moves_to_the_next_month_that_has_it()
    {
        var november = Utc(2026, 11, 10);

        Assert.Equal(Utc(2026, 12, 31), BillTextParser.Parse("Rent 1850 31st", november).DueDate);
    }

    [Theory]
    [InlineData("Rent 1850 0th")]
    [InlineData("Rent 1850 32nd")]
    public void An_ordinal_that_is_no_day_gives_no_date(string line)
    {
        Assert.Null(BillTextParser.Parse(line, Today).DueDate);
    }

    [Fact]
    public void An_ordinal_and_a_schedule_read_together()
    {
        var parsed = BillTextParser.Parse("Rent 1850 1st monthly", Today);

        Assert.Equal(Utc(2026, 9, 1), parsed.DueDate);
        Assert.Equal(new RepeatSchedule(RepeatUnit.Month, 1), parsed.Repeat);
        Assert.Equal(ParseConfidence.High, parsed.Confidence);
    }
}
