namespace BillsMinimalApi.Contracts;

/// <summary>
/// Refusals for spaces, invites, and shared splits, kept here so the API and
/// web app share the exact wording.
/// </summary>
public static class SpaceMessages
{
    public const string BadName = "Give the space a name of 1 to 60 characters.";

    public const string BadDisplayName = "Give your display name 1 to 60 characters.";

    public const string PersonalReadOnly = "Personal space can't be renamed, shared or left.";

    public const string InvalidInvite = "This invite link is no longer valid.";

    public const string TooManyInvites = "Too many open invite links. Cancel an old one first.";

    public const string Changed = "Something changed while you were editing. Reload and try again.";

    public const string NoCardPaymentInShared = "Credit card payment bills can only live in Personal.";

    public const string CannotMoveRepeating = "Repeating bills can't move between spaces.";

    public const string OnlyPayerCanMoveOut = "Only the person who paid can move this out of the space.";

    public const string EmptySplit = "Pick at least one person to split with.";

    public const string SettleBeforeLeaving = "Settle your balance before leaving this space.";

    public const string BadSettlement = "Choose two different members and an amount greater than zero.";

    public const string LockedByFormerMember =
        "This item involves someone who has left the space, so its amount and split are locked.";
}
