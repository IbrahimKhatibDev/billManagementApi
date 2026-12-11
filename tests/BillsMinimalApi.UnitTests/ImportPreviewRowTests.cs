using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The preview's ticks, as the spec has them: unticking a new row skips it,
/// unticking a recorded row moves it to New, and ticking a left-out row moves
/// it to New.
/// </summary>
public sealed class ImportPreviewRowTests
{
    private static ImportRowDto Row(ImportGroup group, ImportDecision decision, decimal amount = 12.5m, string reason = "") => new()
    {
        Line = 4,
        Date = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc),
        Amount = amount,
        Description = "TIM HORTONS #1234 TORONTO ON",
        Occurrence = 1,
        Group = group,
        Decision = decision,
        Reason = reason,
        StoreName = "Tim Hortons Toronto",
        Category = SpendingCategory.Dining,
        Paid = true,
        ExpenseId = decision == ImportDecision.Join ? 7 : null,
        BillId = decision == ImportDecision.PayBill ? 9 : null,
        MatchVersion = decision is ImportDecision.Join or ImportDecision.PayBill ? 3 : null,
    };

    [Fact]
    public void New_and_recorded_rows_start_ticked_and_left_out_rows_do_not()
    {
        Assert.True(new ImportPreviewRow(Row(ImportGroup.New, ImportDecision.Add)).Ticked);
        Assert.True(new ImportPreviewRow(Row(ImportGroup.Recorded, ImportDecision.Join)).Ticked);
        Assert.False(new ImportPreviewRow(Row(ImportGroup.LeftOut, ImportDecision.Skip)).Ticked);
    }

    [Fact]
    public void Unticking_a_new_row_skips_it()
    {
        var row = new ImportPreviewRow(Row(ImportGroup.New, ImportDecision.Add));

        row.Toggle();

        Assert.Equal(ImportGroup.New, row.Shown);
        Assert.False(row.Ticked);
        Assert.Equal(ImportDecision.Skip, row.Decision);
        Assert.False(row.Counts);
    }

    [Fact]
    public void Unticking_a_recorded_row_moves_it_to_new_and_ticked()
    {
        var row = new ImportPreviewRow(Row(ImportGroup.Recorded, ImportDecision.Join, reason: "joined to Tim Hortons"));

        row.Toggle();

        Assert.Equal(ImportGroup.New, row.Shown);
        Assert.True(row.Ticked);
        Assert.Equal(ImportDecision.Add, row.Decision);
        Assert.Equal(string.Empty, row.Reason);
    }

    [Fact]
    public void Ticking_a_left_out_row_moves_it_to_new_and_money_in_becomes_a_refund()
    {
        var row = new ImportPreviewRow(Row(ImportGroup.LeftOut, ImportDecision.Skip, amount: -2000m, reason: ImportReasons.MoneyIn));

        row.Toggle();

        Assert.Equal(ImportGroup.New, row.Shown);
        Assert.True(row.Ticked);
        Assert.Equal(ImportDecision.Add, row.Decision);
        Assert.Equal(ImportReasons.Refund, row.Reason);
    }

    [Fact]
    public void A_recorded_row_keeps_its_decision_and_reason()
    {
        var row = new ImportPreviewRow(Row(ImportGroup.Recorded, ImportDecision.PayBill, reason: "pays Rogers (due Dec 5)"));

        Assert.Equal(ImportDecision.PayBill, row.Decision);
        Assert.Equal("pays Rogers (due Dec 5)", row.Reason);
        Assert.True(row.Counts);
    }

    [Fact]
    public void A_decision_carries_the_match_only_when_it_uses_it()
    {
        var join = new ImportPreviewRow(Row(ImportGroup.Recorded, ImportDecision.Join)).ToDecision();

        Assert.Equal(ImportDecision.Join, join.Decision);
        Assert.Equal(7, join.ExpenseId);
        Assert.Null(join.BillId);
        Assert.Equal(3, join.Version);

        var moved = new ImportPreviewRow(Row(ImportGroup.Recorded, ImportDecision.Join));
        moved.Toggle();
        var add = moved.ToDecision();

        Assert.Equal(ImportDecision.Add, add.Decision);
        Assert.Null(add.ExpenseId);
        Assert.Null(add.Version);
    }

    [Fact]
    public void A_decision_carries_the_row_and_the_edits()
    {
        var row = new ImportPreviewRow(Row(ImportGroup.New, ImportDecision.Add))
        {
            StoreName = "Tim Hortons",
            Category = SpendingCategory.Groceries,
        };

        var decision = row.ToDecision();

        Assert.Equal(new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc), decision.Date);
        Assert.Equal(12.5m, decision.Amount);
        Assert.Equal("TIM HORTONS #1234 TORONTO ON", decision.Description);
        Assert.Equal(1, decision.Occurrence);
        Assert.Equal("Tim Hortons", decision.StoreName);
        Assert.Equal(SpendingCategory.Groceries, decision.Category);
    }
}
