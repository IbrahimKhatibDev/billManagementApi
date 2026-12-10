namespace BillsMinimalApi.Contracts;

/// <summary>
/// The import's refusals, which the web app shows word for word. Here rather
/// than in the API so both ends hold the same sentence.
/// </summary>
public static class ImportMessages
{
    public const string TooLarge = "That file is too large. Export a shorter date range.";

    public const string NoTable = "Couldn't find dates and amounts in this file. Is it your bank's CSV export?";

    public const string Changed = "Something changed while you were checking. Read the file again.";

    public const string NameTaken = "You already have an account with that name.";

    public const string BadName = "Give the account a name of 1 to 60 characters.";

    public const string BadKind = "Choose Chequing or Credit card.";

    /// <summary>A request the web app would never send: a row with no store
    /// name, a zero amount, or a join with no expense.</summary>
    public const string BadRows = "Some rows can't be imported as sent. Read the file again.";
}

public static class ImportLimits
{
    /// <summary>One megabyte: years of a personal account.</summary>
    public const long MaxBytes = 1_048_576;

    public const int MaxRows = 5_000;

    public const int MaxNameLength = 60;

    public const int MaxDescriptionLength = 500;

    /// <summary>An expense's store name, as the expense table holds it.</summary>
    public const int MaxStoreNameLength = 255;

    /// <summary>The longest header signature an account's saved layout keeps.</summary>
    public const int MaxSignatureLength = 4_000;

    /// <summary>The most columns an account's saved layout may describe.</summary>
    public const int MaxColumns = 200;
}
