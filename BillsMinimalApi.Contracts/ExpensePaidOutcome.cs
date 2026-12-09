namespace BillsMinimalApi.Contracts;

/// <summary>
/// What <c>POST /restapi/expenses/paid</c> did. Skipped covers ids that were
/// already paid and ids that are not yours, without saying which — a count of
/// "not found" would confirm that someone else's ids exist. From the Spending
/// page every id is yours, so the sentence can call them "already paid".
/// </summary>
public readonly record struct ExpensePaidOutcome(int Marked, int Skipped)
{
    public string Describe() => (Marked, Skipped) switch
    {
        (0, 0) => "Nothing to mark as paid",
        (_, 0) => $"Marked {Marked} {Noun(Marked)} as paid",
        (0, 1) => "That one was already paid",
        (0, _) => $"All {Skipped} were already paid",
        _ => $"Marked {Marked} {Noun(Marked)} as paid — {Skipped} {(Skipped == 1 ? "was" : "were")} already paid",
    };

    private static string Noun(int count) => count == 1 ? "expense" : "expenses";
}
