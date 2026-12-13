using BillsMinimalApi.Contracts;
using BillsMinimalApi.Data;
using BillsMinimalApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BillsMinimalApi.Billing;

/// <summary>
/// Resolves effective plan entitlements, live quota usage, per-space member caps,
/// and deadlock-safe advisory-locked reservations across Free and Pro limits.
/// </summary>
public sealed class EntitlementService
{
    private readonly AppDbContext _db;
    private readonly TimeProvider _time;

    public EntitlementService(AppDbContext db, TimeProvider time)
    {
        _db = db;
        _time = time;
    }

    public string CurrentUsageMonth() =>
        PlanLimits.UsageMonthFor(UtcDateTime.Normalize(_time.GetUtcNow().UtcDateTime));

    public async Task<PlanTier> GetEffectivePlanAsync(string userId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var status = await _db.UserSubscriptions
            .AsNoTracking()
            .Where(s => s.UserId == userId)
            .Select(s => (SubscriptionStatus?)s.Status)
            .SingleOrDefaultAsync(ct);

        return PlanLimits.EffectivePlan(status ?? SubscriptionStatus.None);
    }

    public async Task<BillingUsageDto> GetUsageAsync(string userId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var usageMonth = CurrentUsageMonth();

        var scansUsed = await _db.ReceiptScanUsages
            .AsNoTracking()
            .Where(u => u.UserId == userId && u.YearMonth == usageMonth)
            .Select(u => (int?)u.ScanCount)
            .SingleOrDefaultAsync(ct) ?? 0;

        var photoStorageUsedBytes = await GetPhotoStorageUsedBytesAsync(userId, ct);
        var sharedSpacesCount = await GetSharedSpacesCountAsync(userId, ct);

        var bankAccountsCount = await _db.BankAccounts
            .IgnoreQueryFilters()
            .AsNoTracking()
            .CountAsync(a => a.OwnerId == userId, ct);

        return new BillingUsageDto(
            usageMonth,
            scansUsed,
            photoStorageUsedBytes,
            sharedSpacesCount,
            bankAccountsCount);
    }

    public async Task<long> GetPhotoStorageUsedBytesAsync(string userId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        // IgnoreQueryFilters is load-bearing because photo storage counts the
        // uploader's bytes across every space they currently belong to, not just
        // the active X-Space-Id on the request.
        return await (
            from p in _db.ReceiptPhotos.IgnoreQueryFilters().AsNoTracking()
            join m in _db.SpaceMembers.AsNoTracking() on p.SpaceId equals m.SpaceId
            where m.UserId == userId && p.UploadedByUserId == userId
            select (long?)p.SizeBytes
        ).SumAsync(ct) ?? 0L;
    }

    public Task<int> GetSharedSpacesCountAsync(string userId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        return (
            from m in _db.SpaceMembers.AsNoTracking()
            join s in _db.Spaces.AsNoTracking() on m.SpaceId equals s.Id
            where m.UserId == userId && !s.IsPersonal
            select s.Id
        ).CountAsync(ct);
    }

    public async Task<int> GetSpaceMemberCapAsync(long spaceId, string? candidateUserId, CancellationToken ct)
    {
        var memberStatuses = await (
            from m in _db.SpaceMembers.AsNoTracking()
            join s in _db.UserSubscriptions.AsNoTracking() on m.UserId equals s.UserId
            where m.SpaceId == spaceId
            select s.Status
        ).ToListAsync(ct);

        if (memberStatuses.Any(status => PlanLimits.EffectivePlan(status) == PlanTier.Pro))
        {
            return PlanLimits.ProMaxMembersPerSharedSpace;
        }

        if (!string.IsNullOrWhiteSpace(candidateUserId))
        {
            var candidatePlan = await GetEffectivePlanAsync(candidateUserId, ct);
            if (candidatePlan == PlanTier.Pro)
            {
                return PlanLimits.ProMaxMembersPerSharedSpace;
            }
        }

        return PlanLimits.FreeMaxMembersPerSharedSpace;
    }

    public Task<IResult?> TryReserveReceiptScanAsync(string userId, CancellationToken ct) =>
        TryReserveReceiptScanAsync(userId, CurrentUsageMonth(), ct);

    public async Task<IResult?> TryReserveReceiptScanAsync(
        string userId,
        string yearMonth,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(yearMonth);

        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync<IResult?>(async innerCt =>
        {
            _db.ChangeTracker.Clear();
            await using var tx = await _db.Database.BeginTransactionAsync(innerCt);

            await LockUserQuotaAsync(userId, innerCt);

            var plan = await GetEffectivePlanAsync(userId, innerCt);
            var limits = PlanLimits.For(plan);

            var usage = await _db.ReceiptScanUsages
                .SingleOrDefaultAsync(u => u.UserId == userId && u.YearMonth == yearMonth, innerCt);

            var currentCount = usage?.ScanCount ?? 0;
            if (currentCount >= limits.MonthlyReceiptScans)
            {
                await tx.RollbackAsync(innerCt);
                return QuotaResults.Exceeded(
                    QuotaErrorCodes.ReceiptScanLimit,
                    plan == PlanTier.Free
                        ? $"You've used all {limits.MonthlyReceiptScans} receipt scans for this month. Upgrade to Pro for {PlanLimits.ProMonthlyReceiptScans} scans per month."
                        : $"You've used all {limits.MonthlyReceiptScans} receipt scans for this month.",
                    upgradeAvailable: plan == PlanTier.Free,
                    limit: limits.MonthlyReceiptScans,
                    used: currentCount);
            }

            var now = UtcDateTime.Normalize(_time.GetUtcNow().UtcDateTime);
            if (usage is null)
            {
                _db.ReceiptScanUsages.Add(new ReceiptScanUsage
                {
                    UserId = userId,
                    YearMonth = yearMonth,
                    ScanCount = 1,
                    UpdatedAt = now,
                });
            }
            else
            {
                usage.ScanCount = currentCount + 1;
                usage.UpdatedAt = now;
            }

            await _db.SaveChangesAsync(innerCt);
            await tx.CommitAsync(innerCt);
            return null;
        }, ct);
    }

    public async Task RefundReceiptScanAsync(string userId, string yearMonth, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(yearMonth);

        var strategy = _db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async innerCt =>
        {
            _db.ChangeTracker.Clear();
            await using var tx = await _db.Database.BeginTransactionAsync(innerCt);

            await LockUserQuotaAsync(userId, innerCt);

            var now = UtcDateTime.Normalize(_time.GetUtcNow().UtcDateTime);
            await _db.Database.ExecuteSqlAsync(
                $"""
                UPDATE "ReceiptScanUsages"
                SET "ScanCount" = GREATEST("ScanCount" - 1, 0),
                    "UpdatedAt" = {now}
                WHERE "UserId" = {userId} AND "YearMonth" = {yearMonth}
                """,
                innerCt);

            await tx.CommitAsync(innerCt);
        }, ct);
    }

    public Task LockUserQuotaAsync(string userId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        var lockKey = FormattableString.Invariant($"user-quota:{userId}");
        return _db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
            ct);
    }
}
