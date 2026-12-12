using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Models
{
    /// <summary>
    /// What the bill options sheet's Save hands the page: the schedule (null:
    /// doesn't repeat), whether it pays itself, whether it is charged to a card,
    /// an optional destination space for moving a non-repeating bill, the
    /// autopay payer (<see cref="PaidByUserId"/>), and (in shared spaces) the
    /// bill's split participants and paid-bill payer.
    /// </summary>
    public readonly record struct RepeatChoice(
        RepeatSchedule? Schedule,
        bool PaysItself,
        bool ChargedToCard,
        long? TargetSpaceId = null,
        string? PaidByUserId = null,
        List<string>? SplitUserIds = null,
        string? BillPaidByUserId = null);
}
