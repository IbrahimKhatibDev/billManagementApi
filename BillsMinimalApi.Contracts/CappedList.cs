namespace BillsMinimalApi.Contracts;

/// <summary>
/// A list that may have been cut short, with how long it really was — so a page
/// can say "showing the newest 200 of 534" instead of presenting 200 as all.
/// </summary>
public sealed class CappedList<T>
{
    public List<T> Items { get; set; } = new();

    public int TotalCount { get; set; }

    public bool IsCapped => Items.Count < TotalCount;
}
