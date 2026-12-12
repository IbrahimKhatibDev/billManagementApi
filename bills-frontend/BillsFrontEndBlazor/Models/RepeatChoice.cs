using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Models
{
    /// <summary>
    /// What the bill options sheet's Save hands the page: the schedule (null:
    /// doesn't repeat), whether it pays itself, whether it is charged to a card,
    /// and an optional destination space for moving a non-repeating bill.
    /// </summary>
    public readonly record struct RepeatChoice(
        RepeatSchedule? Schedule,
        bool PaysItself,
        bool ChargedToCard,
        long? TargetSpaceId = null);
}
