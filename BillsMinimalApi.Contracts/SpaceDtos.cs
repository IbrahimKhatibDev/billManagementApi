namespace BillsMinimalApi.Contracts;

public sealed record MeDto(string Id, string Email, string DisplayName, PlanTier Plan = PlanTier.Free);

public sealed record UpdateMeRequest(string DisplayName);

public sealed record SpaceMemberDto(string UserId, string DisplayName, string Email, DateTime JoinedAt);

public sealed record SpaceDto(long Id, string Name, bool IsPersonal, int Version, List<SpaceMemberDto> Members);

public sealed record CreateSpaceRequest(string Name);

public sealed record RenameSpaceRequest(string Name, int Version);

public sealed record LeaveSpaceRequest(bool ConfirmDelete);

public sealed record LeaveSpaceConflict(int BillCount, int ExpenseCount, string Message);

public sealed record SpaceInviteDto(long Id, string CreatedByName, DateTime CreateTime, DateTime ExpiresAt);

public sealed record CreatedInviteDto(long Id, string Token, string CreatedByName, DateTime ExpiresAt);

public sealed record InvitePreviewDto(long SpaceId, string SpaceName, int MemberCount, bool AlreadyMember);

public sealed record JoinSpaceResult(long SpaceId, string SpaceName, bool AlreadyMember);
