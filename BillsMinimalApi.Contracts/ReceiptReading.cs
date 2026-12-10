using System.Globalization;

namespace BillsMinimalApi.Contracts;

/// <summary>
/// What reading a receipt produced, as <c>POST /restapi/receipts/read</c>
/// returns it and as the Spending page fills its form from it. Nothing here is
/// stored: it becomes an ordinary expense only when the form is saved.
/// </summary>
public sealed class ReceiptReading
{
    /// <summary>False when the model could not be used, or read nothing
    /// useful. <see cref="Note"/> then says why.</summary>
    public bool Readable { get; set; }

    public string? Merchant { get; set; }

    /// <summary>Midnight UTC. When the receipt's numbers could be read either
    /// way round, the reading on or before today that is nearest to it.</summary>
    public DateTime? Date { get; set; }

    public decimal? Total { get; set; }

    public SpendingCategory Category { get; set; }

    public List<ReceiptReadingItem> Items { get; set; } = new();

    /// <summary>The model's short note, or the reason reading failed.</summary>
    public string? Note { get; set; }

    /// <summary>Expenses the user already has that look like this receipt.
    /// Filled by the API route, never by <see cref="ReceiptReadings"/>.</summary>
    public List<ReceiptDuplicate> PossibleDuplicates { get; set; } = new();
}

public sealed class ReceiptReadingItem
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Negative for a discount or a coupon line.</summary>
    public decimal Amount { get; set; }
}

public sealed class ReceiptDuplicate
{
    public long Id { get; set; }

    public string Merchant { get; set; } = string.Empty;

    public DateTime Date { get; set; }

    public decimal Total { get; set; }
}

/// <summary>
/// The model's answer exactly as it gave it: every value optional, the date
/// and the category still text. <see cref="ReceiptReadings.FromRaw"/> turns it
/// into a <see cref="ReceiptReading"/>.
/// </summary>
public sealed class RawReceiptReading
{
    public string? Merchant { get; set; }

    /// <summary><c>YYYY-MM-DD</c>.</summary>
    public string? Date { get; set; }

    /// <summary>False when the date's numbers could be day/month or
    /// month/day and nothing on the receipt says which. Missing counts as
    /// true: the date is taken as read.</summary>
    public bool? DateOrderClear { get; set; }

    public decimal? Total { get; set; }

    /// <summary>A <see cref="SpendingCategory"/> member name.</summary>
    public string? Category { get; set; }

    public List<RawReceiptItem>? Items { get; set; }

    public string? Note { get; set; }
}

public sealed class RawReceiptItem
{
    public string? Name { get; set; }

    public decimal? Amount { get; set; }
}

/// <summary>
/// Turns what the model said into what the app will accept. Pure, so every
/// rule in it is unit tested without a model or a database.
/// </summary>
public static class ReceiptReadings
{
    /// <summary>The longest store or item name an expense allows.</summary>
    public const int MaxNameLength = 255;

    /// <summary>As many items as an expense allows.</summary>
    public const int MaxItems = 200;

    public const int MaxNoteLength = 500;

    public const string CouldNotRead = "Couldn't read this receipt.";

    public const string NotSetUp = "Receipt reading isn't set up on this server.";

    public static ReceiptReading Unreadable(string? note) => new()
    {
        Readable = false,
        Note = Clean(note, MaxNoteLength) ?? CouldNotRead,
    };

    /// <param name="today">The UTC date, which is never behind a Canadian
    /// local date. It settles a date whose order is unclear.</param>
    public static ReceiptReading FromRaw(RawReceiptReading? raw, DateOnly today)
    {
        if (raw is null)
        {
            return Unreadable(null);
        }

        var (date, otherDate) = ResolveDate(ParseDate(raw.Date), raw.DateOrderClear, today);

        var reading = new ReceiptReading
        {
            Merchant = Clean(raw.Merchant, MaxNameLength),
            Date = date,
            Total = Cents(raw.Total) is { } total && total >= 0.01m ? total : null,
            Category = SpendingCategories.TryParse(raw.Category, out var category)
                ? category
                : SpendingCategory.Other,
            Items = (raw.Items ?? new List<RawReceiptItem>())
                .Where(item => item is not null && Clean(item.Name, MaxNameLength) is not null)
                .Take(MaxItems)
                .Select(item => new ReceiptReadingItem
                {
                    Name = Clean(item.Name, MaxNameLength)!,
                    Amount = Cents(item.Amount) ?? 0m,
                })
                .ToList(),
            Note = Clean(raw.Note, MaxNoteLength),
        };

        // A date or a category alone fills nothing worth checking.
        reading.Readable = reading.Merchant is not null || reading.Total is not null || reading.Items.Count > 0;

        if (!reading.Readable)
        {
            reading.Note ??= CouldNotRead;
        }
        else if (otherDate is { } other)
        {
            reading.Note = WithDateGuess(raw.Note, other);
        }

        return reading;
    }

    /// <summary>The model's note followed by the date sentence, within
    /// <see cref="MaxNoteLength"/>. The model's note is the part that gives way,
    /// so the sentence always fits whole.</summary>
    private static string WithDateGuess(string? modelNote, DateTime other)
    {
        var sentence = $"The date could also be {other.ToString("d MMM yyyy", CultureInfo.InvariantCulture)} \u2014 check it.";
        var note = Clean(modelNote, MaxNoteLength - sentence.Length - 1);

        return note is null ? sentence : $"{note} {sentence}";
    }

    private static string? Clean(string? value, int maxLength)
    {
        var trimmed = value?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length <= maxLength)
        {
            return trimmed;
        }

        // Never end on the first half of a two-part character (an emoji, say):
        // if the cut would, stop one earlier.
        var length = char.IsHighSurrogate(trimmed[maxLength - 1]) ? maxLength - 1 : maxLength;

        return trimmed[..length].TrimEnd();
    }

    // Adding 0.00m raises the scale to two places and never changes the value:
    // a decimal keeps the scale it was written with, and the API and the form
    // show it as is, so 83.6 would otherwise appear as 83.6 and not 83.60.
    private static decimal? Cents(decimal? value) =>
        value is { } amount ? Math.Round(amount, 2, MidpointRounding.AwayFromZero) + 0.00m : null;

    /// <summary>The date to use and, when the day and month gave two readings
    /// that are both on or before today, the one not chosen. That second value
    /// is what lets the note say the date was a guess.</summary>
    private static (DateTime? Date, DateTime? Other) ResolveDate(DateTime? read, bool? orderClear, DateOnly today)
    {
        if (read is not { } date || orderClear is not false)
        {
            return (read, null);
        }

        // Only one reading when the day is above 12 or equals the month.
        if (date.Day > 12 || date.Day == date.Month)
        {
            return (read, null);
        }

        var swapped = new DateTime(date.Year, date.Day, date.Month, 0, 0, 0, DateTimeKind.Utc);
        var limit = today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        // Of the readings on or before today, the later one; if neither is, as read.
        return (date <= limit, swapped <= limit) switch
        {
            (true, true) => date > swapped ? (date, swapped) : (swapped, date),
            (true, false) => (date, null),
            (false, true) => (swapped, null),
            _ => (date, null),
        };
    }

    private static DateTime? ParseDate(string? value) =>
        DateTime.TryParseExact(
            value?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? DateTime.SpecifyKind(date, DateTimeKind.Utc)
            : null;
}
