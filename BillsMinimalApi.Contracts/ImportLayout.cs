namespace BillsMinimalApi.Contracts;

/// <summary>
/// Which column of a bank's file is which, learned from the account's first
/// file and kept on the account. A later file with the same
/// <see cref="Signature"/> is read with it without asking. Column numbers count
/// from 0.
/// <para>
/// The checks are methods, not properties, so none of them crosses the wire:
/// this travels in the reading, back in the import request, and into the
/// account's jsonb column.
/// </para>
/// </summary>
public sealed class ImportLayout
{
    public bool HasHeader { get; set; }

    public int ColumnCount { get; set; }

    public int DateColumn { get; set; }

    /// <summary>Joined with one space, in this order.</summary>
    public List<int> DescriptionColumns { get; set; } = new();

    /// <summary>One column of signed amounts; null when there is a pair.</summary>
    public int? AmountColumn { get; set; }

    public int? MoneyOutColumn { get; set; }

    public int? MoneyInColumn { get; set; }

    public DateOrder DateOrder { get; set; }

    /// <summary>For one signed column: purchases are the negative values.
    /// Unused with a pair, whose columns say which way the money went.</summary>
    public bool MoneyOutIsNegative { get; set; } = true;

    /// <summary>The header as read, fields joined with commas, or
    /// "no header, N columns".</summary>
    public string Signature { get; set; } = string.Empty;

    public ColumnRole RoleOf(int column) =>
        column == DateColumn ? ColumnRole.Date
        : column == AmountColumn ? ColumnRole.Amount
        : column == MoneyOutColumn ? ColumnRole.MoneyOut
        : column == MoneyInColumn ? ColumnRole.MoneyIn
        : DescriptionColumns.Contains(column) ? ColumnRole.Description
        : ColumnRole.Ignore;

    public IReadOnlyList<ColumnRole> Roles() => Enumerable.Range(0, ColumnCount).Select(RoleOf).ToList();

    /// <summary>
    /// Fits a file of <paramref name="columnCount"/> columns: one date column,
    /// at least one description column, and either one amount column or a
    /// money-out and money-in pair, each a different column of the file.
    /// </summary>
    public bool Fits(int columnCount)
    {
        if (ColumnCount != columnCount || DescriptionColumns is not { Count: > 0 } || !Enum.IsDefined(DateOrder))
        {
            return false;
        }

        var named = new List<int> { DateColumn };

        if (AmountColumn is { } amount)
        {
            if (MoneyOutColumn is not null || MoneyInColumn is not null)
            {
                return false;
            }

            named.Add(amount);
        }
        else if (MoneyOutColumn is { } moneyOut && MoneyInColumn is { } moneyIn)
        {
            named.Add(moneyOut);
            named.Add(moneyIn);
        }
        else
        {
            return false;
        }

        named.AddRange(DescriptionColumns);

        return named.All(c => c >= 0 && c < columnCount) && named.Distinct().Count() == named.Count;
    }

    /// <summary>
    /// The layout the confirm step's choices make, keeping this one's header
    /// and signature, or null when they do not make one (see
    /// <see cref="Fits"/>).
    /// </summary>
    public ImportLayout? WithRoles(IReadOnlyList<ColumnRole> roles, DateOrder order, bool moneyOutIsNegative)
    {
        List<int> At(ColumnRole role) => Enumerable.Range(0, roles.Count).Where(c => roles[c] == role).ToList();

        var dates = At(ColumnRole.Date);
        var amounts = At(ColumnRole.Amount);
        var outs = At(ColumnRole.MoneyOut);
        var ins = At(ColumnRole.MoneyIn);

        if (dates.Count != 1)
        {
            return null;
        }

        var made = new ImportLayout
        {
            HasHeader = HasHeader,
            ColumnCount = roles.Count,
            DateColumn = dates[0],
            DescriptionColumns = At(ColumnRole.Description),
            DateOrder = order,
            MoneyOutIsNegative = moneyOutIsNegative,
            Signature = Signature,
        };

        if (amounts.Count == 1 && outs.Count == 0 && ins.Count == 0)
        {
            made.AmountColumn = amounts[0];
        }
        else if (amounts.Count == 0 && outs.Count == 1 && ins.Count == 1)
        {
            made.MoneyOutColumn = outs[0];
            made.MoneyInColumn = ins[0];
        }
        else
        {
            return null;
        }

        return made.Fits(roles.Count) ? made : null;
    }
}
