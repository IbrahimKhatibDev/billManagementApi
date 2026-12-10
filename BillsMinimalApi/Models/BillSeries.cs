using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Models;

/// <summary>
/// A bill that comes back: its schedule and how it is paid. Its bills are
/// ordinary <see cref="Bill"/> rows pointing here through
/// <see cref="Bill.SeriesId"/>, and each new one copies the most recent. See
/// <c>Repeating/RepeatingBills.cs</c> for how they are made. Never deleted by
/// the app — only stopped.
/// </summary>
public class BillSeries : IAuditedRecord
{
    public long Id { get; set; }

    /// <summary>Server-owned, as on <see cref="Bill"/>.</summary>
    public string OwnerId { get; set; } = string.Empty;

    public RepeatUnit Unit { get; set; }

    public int Every { get; set; }

    /// <summary>The day of the month the bills fall on (1–31), clamped in
    /// shorter months. Unused for weeks.</summary>
    public int AnchorDay { get; set; }

    /// <summary>The furthest due date the series has reached. Catch-up makes the
    /// next bill after it — which is why a deleted bill never comes
    /// back.</summary>
    public DateTime LastDueDate { get; set; }

    public bool PaysItself { get; set; }

    /// <summary>The last day autopay has handled. A bill due on or before it is
    /// never paid by autopay again, so one you un-paid stays unpaid. Used only
    /// while <see cref="PaysItself"/>.</summary>
    public DateTime AutoPaidThrough { get; set; }

    public bool Stopped { get; set; }

    /// <summary>Bumped by changes the user makes. Catch-up's bookkeeping
    /// (<see cref="LastDueDate"/>, <see cref="AutoPaidThrough"/>) does not bump
    /// it, so a sheet left open across a catch-up still saves.</summary>
    public int Version { get; set; }

    public DateTime CreateTime { get; set; }

    public DateTime? UpdateTime { get; set; }

    public RepeatSchedule Schedule() => new(Unit, Every);
}
