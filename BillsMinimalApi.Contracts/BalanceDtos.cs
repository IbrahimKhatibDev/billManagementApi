namespace BillsMinimalApi.Contracts;

public sealed record MemberBalanceDto(string UserId, string DisplayName, string Email, decimal NetAmount);

public sealed record SuggestedSettlementDto(
    string FromUserId,
    string FromName,
    string ToUserId,
    string ToName,
    decimal Amount);

public sealed record SettlementDto(
    long Id,
    string FromUserId,
    string FromName,
    string ToUserId,
    string ToName,
    decimal Amount,
    DateTime Date,
    string? Note,
    bool IsLocked);

public sealed record BalancesResponse(
    List<MemberBalanceDto> Members,
    List<SuggestedSettlementDto> Suggestions,
    List<SettlementDto> Settlements);

public sealed record CreateSettlementRequest(
    string FromUserId,
    string ToUserId,
    decimal Amount,
    DateTime? Date,
    string? Note);
