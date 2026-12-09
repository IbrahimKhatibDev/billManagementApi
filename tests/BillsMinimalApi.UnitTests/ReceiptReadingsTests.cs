using System.Globalization;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The step between what the model said and what the form is filled with. The
/// model is asked for clean values and usually gives them; these are the rules
/// that hold when it does not, so a bad reading can never fail a save.
/// </summary>
public sealed class ReceiptReadingsTests
{
    private static readonly DateOnly Today = new(2026, 12, 9);

    private static RawReceiptReading Raw(
        string? merchant = "Corner Grocery",
        string? date = "2026-12-03",
        bool? dateOrderClear = null,
        decimal? total = 47.49m,
        string? category = "Groceries",
        List<RawReceiptItem>? items = null,
        string? note = null) => new()
    {
        Merchant = merchant,
        Date = date,
        DateOrderClear = dateOrderClear,
        Total = total,
        Category = category,
        Items = items,
        Note = note,
    };

    private static RawReceiptItem Item(string? name, decimal? amount) => new() { Name = name, Amount = amount };

    [Theory]
    [InlineData("2026-08-12", false, "2026-12-08")] // the live case: read as 12 August, the receipt meant 8 December
    [InlineData("2026-12-08", false, "2026-12-08")]
    [InlineData("2026-03-12", false, "2026-12-03")]
    [InlineData("2026-12-10", false, "2026-10-12")] // as read it is after today
    [InlineData("2026-09-12", false, "2026-12-09")] // today itself counts as on or before
    [InlineData("2027-01-02", false, "2027-01-02")] // both readings are after today: kept as read
    [InlineData("2026-10-12", false, "2026-10-12")] // as read it is on or before today, the swapped reading is after it
    [InlineData("2026-12-25", false, "2026-12-25")] // a day above 12 has one reading
    [InlineData("2026-05-05", false, "2026-05-05")] // the same both ways
    [InlineData("2026-08-12", true, "2026-08-12")]
    [InlineData("2026-08-12", null, "2026-08-12")]
    [InlineData(null, false, null)]
    public void An_unclear_date_order_is_settled_by_the_server_nearest_on_or_before_today(
        string? read, bool? dateOrderClear, string? expected)
    {
        var reading = ReceiptReadings.FromRaw(Raw(date: read, dateOrderClear: dateOrderClear), Today);

        Assert.Equal(
            expected is null ? null : DateTime.SpecifyKind(DateTime.Parse(expected, CultureInfo.InvariantCulture), DateTimeKind.Utc),
            reading.Date);
    }

    private const string CouldAlsoBe = "The date could also be ";

    [Fact]
    public void A_guessed_date_names_the_other_reading_in_the_note()
    {
        var reading = ReceiptReadings.FromRaw(Raw(date: "2026-08-12", dateOrderClear: false), Today);

        Assert.Equal(new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc), reading.Date);
        Assert.Equal("The date could also be 12 Aug 2026 \u2014 check it.", reading.Note);
    }

    [Fact]
    public void A_guessed_date_names_the_other_reading_with_the_month_in_english()
    {
        var reading = ReceiptReadings.FromRaw(Raw(date: "2026-03-12", dateOrderClear: false), Today);

        Assert.Equal(new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc), reading.Date);
        Assert.EndsWith("The date could also be 12 Mar 2026 \u2014 check it.", reading.Note);
    }

    [Fact]
    public void A_guessed_date_sentence_follows_the_models_note_after_one_space()
    {
        var reading = ReceiptReadings.FromRaw(
            Raw(date: "2026-08-12", dateOrderClear: false, note: "Faded at the bottom."), Today);

        Assert.Equal("Faded at the bottom. The date could also be 12 Aug 2026 \u2014 check it.", reading.Note);
    }

    [Fact]
    public void A_guessed_date_sentence_always_fits_whole_by_cutting_the_models_note()
    {
        var reading = ReceiptReadings.FromRaw(
            Raw(date: "2026-08-12", dateOrderClear: false, note: new string('x', 500)), Today);

        Assert.True(reading.Note!.Length <= ReceiptReadings.MaxNoteLength);
        Assert.EndsWith(" The date could also be 12 Aug 2026 \u2014 check it.", reading.Note);
        Assert.StartsWith("xxx", reading.Note);
    }

    [Fact]
    public void Cutting_the_models_note_for_the_date_sentence_never_splits_a_two_part_character()
    {
        const string sentence = "The date could also be 12 Aug 2026 \u2014 check it.";
        var room = ReceiptReadings.MaxNoteLength - sentence.Length - 1;
        var reading = ReceiptReadings.FromRaw(
            Raw(date: "2026-08-12", dateOrderClear: false, note: new string('n', room - 1) + "\U0001F600 and more"), Today);

        Assert.Equal(new string('n', room - 1) + " " + sentence, reading.Note);
        Assert.True(reading.Note!.Length <= ReceiptReadings.MaxNoteLength);
    }

    [Theory]
    [InlineData("2026-12-10", false)] // as read it is after today, so there was no choice
    [InlineData("2026-10-12", false)] // the swapped reading, 10 December, is after today
    [InlineData("2026-08-12", true)]
    [InlineData("2026-08-12", null)]
    [InlineData("2026-12-25", false)] // a day above 12 has one reading
    [InlineData("2026-05-05", false)] // the same both ways
    [InlineData("2027-01-02", false)] // both after today
    public void No_date_sentence_when_there_was_no_real_choice(string read, bool? dateOrderClear)
    {
        var reading = ReceiptReadings.FromRaw(Raw(date: read, dateOrderClear: dateOrderClear), Today);

        Assert.Null(reading.Note);
    }

    [Fact]
    public void The_other_reading_after_today_gets_no_sentence_even_beside_a_model_note()
    {
        var reading = ReceiptReadings.FromRaw(
            Raw(date: "2026-12-10", dateOrderClear: false, note: "Faded."), Today);

        Assert.Equal(new DateTime(2026, 10, 12, 0, 0, 0, DateTimeKind.Utc), reading.Date);
        Assert.Equal("Faded.", reading.Note);
        Assert.DoesNotContain(CouldAlsoBe, reading.Note);
    }

    [Fact]
    public void An_unreadable_reading_with_a_guessed_date_keeps_the_could_not_read_note_alone()
    {
        var reading = ReceiptReadings.FromRaw(
            Raw(merchant: null, total: null, items: null, date: "2026-08-12", dateOrderClear: false), Today);

        Assert.False(reading.Readable);
        Assert.Equal(ReceiptReadings.CouldNotRead, reading.Note);
    }

    [Fact]
    public void Every_amount_has_two_decimal_places_however_the_model_wrote_it()
    {
        var reading = ReceiptReadings.FromRaw(
            Raw(total: 83.6m, items: new()
            {
                Item("Refund", -3.0m),
                Item("Whole", 18m),
                Item("Exact", 4.75m),
                Item("Half a cent", 1.005m),
            }),
            Today);

        Assert.Equal("83.60", reading.Total!.Value.ToString(CultureInfo.InvariantCulture));
        Assert.Equal(
            new[] { "-3.00", "18.00", "4.75", "1.01" },
            reading.Items.Select(item => item.Amount.ToString(CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void A_clean_reading_comes_through_as_it_was_read()
    {
        var reading = ReceiptReadings.FromRaw(Raw(
            items: new() { Item("Bananas", 1.20m), Item("Coupon", -1.00m) },
            note: "Two item prices were unreadable."), Today);

        Assert.True(reading.Readable);
        Assert.Equal("Corner Grocery", reading.Merchant);
        Assert.Equal(new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc), reading.Date);
        Assert.Equal(DateTimeKind.Utc, reading.Date!.Value.Kind);
        Assert.Equal(47.49m, reading.Total);
        Assert.Equal(SpendingCategory.Groceries, reading.Category);
        Assert.Equal(new[] { "Bananas", "Coupon" }, reading.Items.Select(i => i.Name));
        Assert.Equal(-1.00m, reading.Items[1].Amount);
        Assert.Equal("Two item prices were unreadable.", reading.Note);
        Assert.Empty(reading.PossibleDuplicates);
    }

    [Fact]
    public void The_merchant_is_trimmed_and_cut_to_what_an_expense_allows()
    {
        var reading = ReceiptReadings.FromRaw(Raw(merchant: "  " + new string('a', 300) + "  "), Today);

        Assert.Equal(ReceiptReadings.MaxNameLength, reading.Merchant!.Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_merchant_is_no_merchant(string? merchant)
    {
        Assert.Null(ReceiptReadings.FromRaw(Raw(merchant: merchant), Today).Merchant);
    }

    [Theory]
    [InlineData("47.494", "47.49")]
    [InlineData("47.495", "47.50")]
    [InlineData("0.01", "0.01")]
    [InlineData("0.125", "0.13")]
    [InlineData("0.005", "0.01")]
    public void The_total_is_rounded_to_cents(string read, string expected)
    {
        var reading = ReceiptReadings.FromRaw(Raw(total: decimal.Parse(read, CultureInfo.InvariantCulture)), Today);

        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), reading.Total);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.004")]
    [InlineData("-12.50")]
    public void A_total_below_one_cent_is_no_total(string read)
    {
        // The expense form refuses anything under 0.01, so a zero here would
        // only be a field the user has to clear before typing the real one.
        var reading = ReceiptReadings.FromRaw(Raw(total: decimal.Parse(read, CultureInfo.InvariantCulture)), Today);

        Assert.Null(reading.Total);
    }

    [Fact]
    public void A_total_of_half_a_cent_rounds_up_to_one_cent_and_is_kept()
    {
        var reading = ReceiptReadings.FromRaw(Raw(total: 0.005m), Today);

        Assert.Equal(0.01m, reading.Total);
    }

    [Fact]
    public void A_missing_total_stays_missing()
    {
        Assert.Null(ReceiptReadings.FromRaw(Raw(total: null), Today).Total);
    }

    [Theory]
    [InlineData("groceries", SpendingCategory.Groceries)]
    [InlineData("GasTransport", SpendingCategory.GasTransport)]
    [InlineData(" Dining ", SpendingCategory.Dining)]
    [InlineData("Gas & Transport", SpendingCategory.Other)]
    [InlineData("Pets", SpendingCategory.Other)]
    [InlineData("3", SpendingCategory.Other)]
    [InlineData("", SpendingCategory.Other)]
    [InlineData(null, SpendingCategory.Other)]
    public void The_category_is_read_by_member_name_and_anything_else_is_Other(
        string? read, SpendingCategory expected)
    {
        Assert.Equal(expected, ReceiptReadings.FromRaw(Raw(category: read), Today).Category);
    }

    [Theory]
    [InlineData("12/03/2026")]
    [InlineData("2026-13-40")]
    [InlineData("yesterday")]
    [InlineData("2026-12-03T10:00:00")]
    [InlineData("2026-02-30")]
    [InlineData("")]
    [InlineData(null)]
    public void A_date_that_is_not_year_month_day_is_no_date(string? read)
    {
        Assert.Null(ReceiptReadings.FromRaw(Raw(date: read), Today).Date);
    }

    [Fact]
    public void Lines_with_no_name_are_dropped_and_the_rest_keep_their_order()
    {
        var reading = ReceiptReadings.FromRaw(Raw(items: new()
        {
            Item("Milk", 4.50m),
            Item(null, 2.00m),
            Item("   ", 3.00m),
            Item("  Bread  ", 3.255m),
        }), Today);

        Assert.Equal(new[] { "Milk", "Bread" }, reading.Items.Select(i => i.Name));
        Assert.Equal(3.26m, reading.Items[1].Amount);
    }

    [Fact]
    public void An_item_amount_rounds_half_away_from_zero_so_a_discount_goes_further_negative()
    {
        // Banker's rounding would give -1.00 here.
        var reading = ReceiptReadings.FromRaw(Raw(items: new() { Item("Discount", -1.005m) }), Today);

        Assert.Equal(-1.01m, Assert.Single(reading.Items).Amount);
    }

    [Fact]
    public void A_named_line_with_no_price_is_kept_at_zero()
    {
        // The name is worth keeping for search; the user can type the price.
        var reading = ReceiptReadings.FromRaw(Raw(items: new() { Item("Smudged line", null) }), Today);

        Assert.Equal(0m, Assert.Single(reading.Items).Amount);
    }

    [Fact]
    public void An_item_name_is_cut_to_what_an_expense_allows()
    {
        var reading = ReceiptReadings.FromRaw(Raw(items: new() { Item(new string('b', 400), 1m) }), Today);

        Assert.Equal(ReceiptReadings.MaxNameLength, Assert.Single(reading.Items).Name.Length);
    }

    [Fact]
    public void A_merchant_longer_than_255_characters_is_cut_to_255()
    {
        var reading = ReceiptReadings.FromRaw(Raw(merchant: new string('a', 300)), Today);

        Assert.Equal(255, reading.Merchant!.Length);
    }

    [Fact]
    public void A_merchant_of_exactly_255_characters_is_kept_whole()
    {
        var merchant = new string('a', 255);

        Assert.Equal(merchant, ReceiptReadings.FromRaw(Raw(merchant: merchant), Today).Merchant);
    }

    [Fact]
    public void A_date_with_surrounding_spaces_is_read_as_midnight_utc()
    {
        var reading = ReceiptReadings.FromRaw(Raw(date: " 2026-12-03 "), Today);

        Assert.Equal(new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc), reading.Date);
        Assert.Equal(DateTimeKind.Utc, reading.Date!.Value.Kind);
    }

    [Fact]
    public void At_most_200_items_are_kept_counted_after_the_unnamed_ones_are_dropped()
    {
        var items = new List<RawReceiptItem> { Item(null, 1m) };
        items.AddRange(Enumerable.Range(1, 250).Select(n => Item($"Item {n}", 1m)));

        var reading = ReceiptReadings.FromRaw(Raw(items: items), Today);

        Assert.Equal(ReceiptReadings.MaxItems, reading.Items.Count);
        Assert.Equal("Item 1", reading.Items[0].Name);
        Assert.Equal("Item 200", reading.Items[^1].Name);
    }

    [Fact]
    public void The_note_is_trimmed_and_a_blank_one_is_no_note()
    {
        Assert.Equal("Faded.", ReceiptReadings.FromRaw(Raw(note: "  Faded.  "), Today).Note);
        Assert.Null(ReceiptReadings.FromRaw(Raw(note: "   "), Today).Note);
    }

    [Fact]
    public void A_merchant_is_cut_before_a_two_part_character_rather_than_through_it()
    {
        // The emoji's first half sits at index 254, the last place that fits.
        var reading = ReceiptReadings.FromRaw(Raw(merchant: new string('a', 254) + "😀 and more"), Today);

        Assert.Equal(new string('a', 254), reading.Merchant);
        Assert.Equal(254, reading.Merchant!.Length);
        Assert.False(char.IsSurrogate(reading.Merchant[^1]));
    }

    [Fact]
    public void An_item_name_is_cut_before_a_two_part_character_rather_than_through_it()
    {
        var reading = ReceiptReadings.FromRaw(Raw(items: new() { Item(new string('b', 254) + "😀 and more", 1m) }), Today);

        var name = Assert.Single(reading.Items).Name;
        Assert.Equal(new string('b', 254), name);
        Assert.Equal(254, name.Length);
        Assert.False(char.IsSurrogate(name[^1]));
    }

    [Fact]
    public void A_note_is_cut_before_a_two_part_character_rather_than_through_it()
    {
        var reading = ReceiptReadings.FromRaw(Raw(note: new string('n', 499) + "😀 and more"), Today);

        Assert.Equal(new string('n', 499), reading.Note);
        Assert.Equal(499, reading.Note!.Length);
        Assert.False(char.IsSurrogate(reading.Note[^1]));
    }

    [Fact]
    public void A_note_longer_than_500_characters_is_cut_to_500()
    {
        var reading = ReceiptReadings.FromRaw(Raw(note: new string('n', 501)), Today);

        Assert.Equal(500, reading.Note!.Length);
    }

    [Fact]
    public void A_reason_longer_than_500_characters_is_cut_to_500_in_the_note()
    {
        var reading = ReceiptReadings.Unreadable(new string('r', 501));

        Assert.Equal(500, reading.Note!.Length);
    }

    [Fact]
    public void A_reading_with_no_store_no_total_and_no_items_is_not_readable()
    {
        var reading = ReceiptReadings.FromRaw(Raw(merchant: null, total: null, note: "This is a photo of a cat."), Today);

        Assert.False(reading.Readable);
        Assert.Equal("This is a photo of a cat.", reading.Note);
    }

    [Fact]
    public void An_unreadable_reading_with_no_note_says_so_itself()
    {
        var reading = ReceiptReadings.FromRaw(Raw(merchant: null, total: null), Today);

        Assert.False(reading.Readable);
        Assert.Equal(ReceiptReadings.CouldNotRead, reading.Note);
    }

    [Theory]
    [InlineData("Corner Grocery", null, false)]
    [InlineData(null, "47.49", false)]
    [InlineData(null, null, true)]
    public void Any_one_of_store_total_or_items_makes_it_readable(string? merchant, string? total, bool withItem)
    {
        var reading = ReceiptReadings.FromRaw(Raw(
            merchant: merchant,
            total: total is null ? null : decimal.Parse(total, CultureInfo.InvariantCulture),
            items: withItem ? new() { Item("Milk", 4.50m) } : null), Today);

        Assert.True(reading.Readable);
    }

    [Fact]
    public void No_reading_at_all_is_unreadable()
    {
        var reading = ReceiptReadings.FromRaw(null, Today);

        Assert.False(reading.Readable);
        Assert.Equal(ReceiptReadings.CouldNotRead, reading.Note);
        Assert.Equal(SpendingCategory.Other, reading.Category);
    }

    [Fact]
    public void Unreadable_carries_the_reason_given()
    {
        var reading = ReceiptReadings.Unreadable(ReceiptReadings.NotSetUp);

        Assert.False(reading.Readable);
        Assert.Equal("Receipt reading isn't set up on this server.", reading.Note);
        Assert.Null(reading.Merchant);
        Assert.Null(reading.Date);
        Assert.Null(reading.Total);
        Assert.Empty(reading.Items);
    }

    [Fact]
    public void Unreadable_with_no_reason_says_it_could_not_be_read()
    {
        Assert.Equal("Couldn't read this receipt.", ReceiptReadings.Unreadable(null).Note);
    }
}
