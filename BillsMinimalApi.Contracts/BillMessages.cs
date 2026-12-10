namespace BillsMinimalApi.Contracts;

/// <summary>
/// The API's refusals that the web app shows word for word. Here rather than in
/// the API so the client can recognise one — a date clash is a 409 like a stale
/// version, but it needs its own sentence.
/// </summary>
public static class BillMessages
{
    public const string Changed = "The data has changed since your last read.";

    public const string InvalidSchedule =
        "Choose how often it repeats: every 1 to 4 weeks, or every 1 to 12 months.";

    public const string TooOld = "A repeating bill can't go back more than a year.";

    /// <summary>The series' next date would fall after 31 December 9999, the
    /// last day a date can hold.</summary>
    public const string TooFarAhead = "A repeating bill can't be due that far ahead.";

    public const string BothCardFlags = "A credit card payment can't also be charged to a card.";

    public const string DateTaken = "This series already has a bill on that date.";
}
