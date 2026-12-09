using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

public sealed class ExpensePaidOutcomeTests
{
    [Theory]
    [InlineData(0, 0, "Nothing to mark as paid")]
    [InlineData(1, 0, "Marked 1 expense as paid")]
    [InlineData(4, 0, "Marked 4 expenses as paid")]
    [InlineData(0, 1, "That one was already paid")]
    [InlineData(0, 3, "All 3 were already paid")]
    [InlineData(2, 1, "Marked 2 expenses as paid — 1 was already paid")]
    [InlineData(1, 2, "Marked 1 expense as paid — 2 were already paid")]
    public void Describes_what_happened(int marked, int skipped, string expected)
    {
        Assert.Equal(expected, new ExpensePaidOutcome(marked, skipped).Describe());
    }
}
