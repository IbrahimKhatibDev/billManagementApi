using System.Globalization;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Importing;

/// <summary>Money and dates as Canadian banks write them, English or French.</summary>
public static class ImportValues
{
    /// <summary>Month names, English and French, full or short, upper case and
    /// without accents (see <see cref="ImportText.Fold"/>).</summary>
    private static readonly Dictionary<string, int> Months = new(StringComparer.Ordinal)
    {
        ["JAN"] = 1, ["JANUARY"] = 1, ["JANV"] = 1, ["JANVIER"] = 1,
        ["FEB"] = 2, ["FEBRUARY"] = 2, ["FEV"] = 2, ["FEVR"] = 2, ["FEVRIER"] = 2,
        ["MAR"] = 3, ["MARCH"] = 3, ["MARS"] = 3,
        ["APR"] = 4, ["APRIL"] = 4, ["AVR"] = 4, ["AVRIL"] = 4,
        ["MAY"] = 5, ["MAI"] = 5,
        ["JUN"] = 6, ["JUNE"] = 6, ["JUIN"] = 6,
        ["JUL"] = 7, ["JULY"] = 7, ["JUIL"] = 7, ["JUILLET"] = 7,
        ["AUG"] = 8, ["AUGUST"] = 8, ["AOU"] = 8, ["AOUT"] = 8,
        ["SEP"] = 9, ["SEPT"] = 9, ["SEPTEMBER"] = 9, ["SEPTEMBRE"] = 9,
        ["OCT"] = 10, ["OCTOBER"] = 10, ["OCTOBRE"] = 10,
        ["NOV"] = 11, ["NOVEMBER"] = 11, ["NOVEMBRE"] = 11,
        ["DEC"] = 12, ["DECEMBER"] = 12, ["DECEMBRE"] = 12,
    };

    private static readonly char[] DateSeparators = { '/', '-', ' ', ',' };

    private static readonly char[] DecimalPoints = { '.', ',' };

    /// <summary>
    /// An amount, with or without "$" or "CAD", thousands separators (comma,
    /// point or space), and a negative written as a leading or trailing minus
    /// or in parentheses. The last point or comma is the decimal point when one
    /// or two digits follow it; any other is a thousands separator. At most ten
    /// digits before the point, so account numbers are not money.
    /// </summary>
    public static bool TryReadMoney(string text, out decimal amount)
    {
        amount = 0m;

        var s = text.Trim();
        var negative = false;

        if (s.Length > 1 && s[0] == '(' && s[^1] == ')')
        {
            negative = true;
            s = s[1..^1];
        }

        s = s.Replace("CAD", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("$", string.Empty)
            .Replace(" ", string.Empty)
            .Replace("\u00A0", string.Empty)
            .Replace("\u202F", string.Empty);

        if (s.EndsWith('-'))
        {
            negative = true;
            s = s[..^1];
        }
        else if (s.StartsWith('-'))
        {
            negative = true;
            s = s[1..];
        }
        else if (s.StartsWith('+'))
        {
            s = s[1..];
        }

        var point = s.LastIndexOfAny(DecimalPoints);
        var cents = point >= 0 && s.Length - point - 1 is 1 or 2 ? s[(point + 1)..] : string.Empty;
        var whole = (cents.Length > 0 ? s[..point] : s).Replace(",", string.Empty).Replace(".", string.Empty);

        if ((whole.Length == 0 && cents.Length == 0)
            || whole.Length > 10
            || !whole.All(char.IsAsciiDigit)
            || !cents.All(char.IsAsciiDigit))
        {
            return false;
        }

        amount = decimal.Parse(
            $"{(whole.Length == 0 ? "0" : whole)}.{(cents.Length == 0 ? "0" : cents)}",
            CultureInfo.InvariantCulture);

        if (negative)
        {
            amount = -amount;
        }

        return true;
    }

    /// <summary>Reads as a date in either day/month order.</summary>
    public static bool LooksLikeDate(string text) =>
        TryReadDate(text, DateOrder.MonthDayYear, out _) || TryReadDate(text, DateOrder.DayMonthYear, out _);

    /// <summary>A numeric date that starts with its year: 2026-12-03, 20261203.</summary>
    public static bool IsYearFirst(string text)
    {
        var s = text.Trim();
        return (s.Length == 8 && s.All(char.IsAsciiDigit)) || NumericParts(s) is { } parts && parts[0].Length == 4;
    }

    /// <summary>
    /// The first two parts of a numeric date with the year last — 12/03/2026,
    /// 3-12-26 — for deciding which is the day. Null for any other value.
    /// </summary>
    public static (int First, int Second)? DayMonthParts(string text)
    {
        if (NumericParts(text.Trim()) is not { } parts
            || parts[0].Length > 2
            || parts[1].Length > 2
            || parts[2].Length is not (2 or 4))
        {
            return null;
        }

        return (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// 2026-12-03, 2026/12/03, 12/03/2026, 3/12/2026, 12-03-2026, 20261203,
    /// Dec 3, 2026, 03 Dec 2026, 3-Dec-2026, and the same with two-digit years
    /// (20xx). <paramref name="order"/> decides numeric dates with the year
    /// last; year-first dates are always year/month/day. The date is UTC midnight.
    /// </summary>
    public static bool TryReadDate(string text, DateOrder order, out DateTime date)
    {
        date = default;

        var s = text.Trim();

        if (s.Length == 8 && s.All(char.IsAsciiDigit))
        {
            return Make(Int(s[..4]), Int(s[4..6]), Int(s[6..]), out date);
        }

        if (NumericParts(s) is { } numbers)
        {
            if (numbers[0].Length == 4)
            {
                return numbers[1].Length <= 2 && numbers[2].Length <= 2
                    && Make(Int(numbers[0]), Int(numbers[1]), Int(numbers[2]), out date);
            }

            if (numbers[0].Length > 2 || numbers[1].Length > 2 || numbers[2].Length is not (2 or 4))
            {
                return false;
            }

            var year = Year(numbers[2]);

            return order == DateOrder.DayMonthYear
                ? Make(year, Int(numbers[1]), Int(numbers[0]), out date)
                : Make(year, Int(numbers[0]), Int(numbers[1]), out date);
        }

        // A month name: "Dec 3, 2026", "03 Dec 2026", "3-Dec-26". The year is last.
        var parts = s.Split(DateSeparators, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length != 3)
        {
            return false;
        }

        var monthAt = Array.FindIndex(parts, p => MonthOf(p) is not null);

        if (monthAt is < 0 or 2)
        {
            return false;
        }

        var others = parts.Where((_, i) => i != monthAt).ToArray();
        var (dayText, yearText) = (others[0], others[1]);

        if (!dayText.All(char.IsAsciiDigit) || dayText.Length > 2
            || !yearText.All(char.IsAsciiDigit) || yearText.Length is not (2 or 4))
        {
            return false;
        }

        return Make(Year(yearText), MonthOf(parts[monthAt])!.Value, Int(dayText), out date);
    }

    private static string[]? NumericParts(string s)
    {
        var parts = s.Split(DateSeparators, StringSplitOptions.RemoveEmptyEntries);

        return parts.Length == 3 && parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit)) ? parts : null;
    }

    private static int? MonthOf(string word) =>
        Months.TryGetValue(ImportText.Fold(word).TrimEnd('.'), out var month) ? month : null;

    private static int Int(string digits) => int.Parse(digits, CultureInfo.InvariantCulture);

    private static int Year(string digits) => digits.Length == 2 ? 2000 + Int(digits) : Int(digits);

    private static bool Make(int year, int month, int day, out DateTime date)
    {
        date = default;

        if (year is < 1900 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        date = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc);
        return true;
    }
}
