namespace BillsMinimalApi.Contracts;

/// <summary>
/// One row of the preview as the person has left it: the group it shows in,
/// its tick, and the store name and category it would be added with. The tick
/// rules are the spec's:
/// <list type="bullet">
/// <item>unticking a New row skips it;</item>
/// <item>unticking an Already recorded row means "not the same charge" — it
/// moves to New, ticked;</item>
/// <item>ticking a Left out row moves it to New, ticked.</item>
/// </list>
/// A row that has moved to New stays a New row.
/// </summary>
public sealed class ImportPreviewRow
{
    public ImportPreviewRow(ImportRowDto row)
    {
        Row = row;
        Shown = row.Group;
        Ticked = row.Group != ImportGroup.LeftOut;
        StoreName = row.StoreName;
        Category = row.Category;
    }

    public ImportRowDto Row { get; }

    public ImportGroup Shown { get; private set; }

    public bool Ticked { get; private set; }

    public string StoreName { get; set; }

    public SpendingCategory Category { get; set; }

    public ImportDecision Decision => Shown switch
    {
        ImportGroup.Recorded => Row.Decision,
        ImportGroup.New when Ticked => ImportDecision.Add,
        _ => ImportDecision.Skip,
    };

    /// <summary>Counted by the Import button.</summary>
    public bool Counts => Decision != ImportDecision.Skip;

    /// <summary>The server's reason while the row is where it was sorted; once
    /// moved to New, "refund" for money in and nothing otherwise.</summary>
    public string Reason => Shown == Row.Group
        ? Row.Reason
        : Row.Amount < 0 ? ImportReasons.Refund : string.Empty;

    public void Toggle()
    {
        if (Shown == ImportGroup.New)
        {
            Ticked = !Ticked;
            return;
        }

        Shown = ImportGroup.New;
        Ticked = true;
    }

    public ImportRowDecision ToDecision()
    {
        var decision = Decision;

        return new ImportRowDecision
        {
            Date = Row.Date,
            Amount = Row.Amount,
            Description = Row.Description,
            Occurrence = Row.Occurrence,
            Decision = decision,
            StoreName = StoreName,
            Category = Category,
            ExpenseId = decision == ImportDecision.Join ? Row.ExpenseId : null,
            BillId = decision == ImportDecision.PayBill ? Row.BillId : null,
            Version = decision is ImportDecision.Join or ImportDecision.PayBill ? Row.MatchVersion : null,
        };
    }
}
