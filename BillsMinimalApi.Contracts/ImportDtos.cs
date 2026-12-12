namespace BillsMinimalApi.Contracts;

/// <summary>A bank account, as listed and as sent to create or rename one.
/// Id, HasLayout and Version are the server's; a create ignores them.</summary>
public sealed class BankAccountDto
{
    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public AccountKind Kind { get; set; }

    /// <summary>It has learned a file layout, so its next file with the same
    /// header needs no confirming.</summary>
    public bool HasLayout { get; set; }

    public int Version { get; set; }
}

/// <summary>One column of the file, for the confirm step.</summary>
public sealed class ImportColumn
{
    public int Index { get; set; }

    /// <summary>The header's text, or "Column N" when there is none.</summary>
    public string Header { get; set; } = string.Empty;

    /// <summary>The column's first value that is not empty.</summary>
    public string Sample { get; set; } = string.Empty;
}

/// <summary>A row as read, for the confirm step's first five.</summary>
public sealed class ImportSampleRow
{
    public int Line { get; set; }

    public DateTime Date { get; set; }

    public string Description { get; set; } = string.Empty;

    public decimal Amount { get; set; }
}

/// <summary>One row of the preview: the row as read, where it was sorted, and
/// what Import would do with it.</summary>
public sealed class ImportRowDto
{
    /// <summary>The file's line it was read from, counted from 1.</summary>
    public int Line { get; set; }

    public DateTime Date { get; set; }

    /// <summary>Money out positive, money in negative.</summary>
    public decimal Amount { get; set; }

    public string Description { get; set; } = string.Empty;

    public int Occurrence { get; set; }

    public ImportGroup Group { get; set; }

    public string Reason { get; set; } = string.Empty;

    public ImportDecision Decision { get; set; }

    /// <summary>The store name a new expense would have: learned, or cleaned
    /// from the description.</summary>
    public string StoreName { get; set; } = string.Empty;

    public SpendingCategory Category { get; set; }

    /// <summary>Paid from chequing, pending on a card.</summary>
    public bool Paid { get; set; }

    /// <summary>The expense a Join would join.</summary>
    public long? ExpenseId { get; set; }

    /// <summary>The bill a PayBill would pay.</summary>
    public long? BillId { get; set; }

    /// <summary>The version of that expense or bill when read.</summary>
    public int? MatchVersion { get; set; }

    /// <summary>The shared space a matched bill or expense lives in, or null for Personal.</summary>
    public string? SpaceName { get; set; }
}

/// <summary>What <c>POST /restapi/imports/read</c> answers. Nothing is stored
/// by reading.</summary>
public sealed class ImportReading
{
    public ImportLayout Layout { get; set; } = new();

    /// <summary>The layout was recognised afresh, for the account's first file
    /// or a changed header, and should be shown for confirming.</summary>
    public bool NeedsConfirming { get; set; }

    public List<ImportColumn> Columns { get; set; } = new();

    /// <summary>The first five rows as read.</summary>
    public List<ImportSampleRow> Sample { get; set; } = new();

    /// <summary>Every row not imported before, in file order.</summary>
    public List<ImportRowDto> Rows { get; set; } = new();

    public int AlreadyImported { get; set; }

    /// <summary>Line numbers of rows whose date, amount or description did
    /// not read, or whose amount is zero.</summary>
    public List<int> Unreadable { get; set; } = new();
}

/// <summary>One row of an import, as the preview left it.</summary>
public sealed class ImportRowDecision
{
    public DateTime Date { get; set; }

    public decimal Amount { get; set; }

    public string Description { get; set; } = string.Empty;

    public int Occurrence { get; set; }

    public ImportDecision Decision { get; set; }

    /// <summary>For Add.</summary>
    public string? StoreName { get; set; }

    /// <summary>For Add.</summary>
    public SpendingCategory Category { get; set; }

    /// <summary>For Join.</summary>
    public long? ExpenseId { get; set; }

    /// <summary>For PayBill.</summary>
    public long? BillId { get; set; }

    /// <summary>The expense's or the bill's version when read, for Join and PayBill.</summary>
    public int? Version { get; set; }
}

/// <summary>The body of <c>POST /restapi/imports</c>.</summary>
public sealed class ImportRequest
{
    public long AccountId { get; set; }

    /// <summary>Saved to the account, so the next file with this header
    /// needs no confirming.</summary>
    public ImportLayout? Layout { get; set; }

    public List<ImportRowDecision>? Rows { get; set; }
}

/// <summary>What one import did.</summary>
public sealed record ImportOutcome(int Added, int Joined, int BillsPaid, int Skipped, int AlreadyImported)
{
    /// <summary>"Imported 3 · joined 2 · 1 bill paid", leaving out the parts
    /// that are 0.</summary>
    public string Describe()
    {
        var parts = new List<string>();

        if (Added > 0)
        {
            parts.Add($"imported {Added}");
        }

        if (Joined > 0)
        {
            parts.Add($"joined {Joined}");
        }

        if (BillsPaid > 0)
        {
            parts.Add(BillsPaid == 1 ? "1 bill paid" : $"{BillsPaid} bills paid");
        }

        if (parts.Count == 0)
        {
            return "Nothing new to import";
        }

        var text = string.Join(" · ", parts);
        return char.ToUpperInvariant(text[0]) + text[1..];
    }
}
