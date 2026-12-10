using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Models
{
    /// <summary>
    /// What the repeat sheet's Save hands the page: the schedule (null: doesn't
    /// repeat), whether it pays itself, and whether it is charged to a card.
    /// </summary>
    public readonly record struct RepeatChoice(RepeatSchedule? Schedule, bool PaysItself, bool ChargedToCard);
}
