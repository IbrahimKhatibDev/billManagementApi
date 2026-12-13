using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.UnitTests;

public sealed class PlanLimitsTests
{
    [Theory]
    [InlineData(SubscriptionStatus.None, PlanTier.Free)]
    [InlineData(SubscriptionStatus.Active, PlanTier.Pro)]
    [InlineData(SubscriptionStatus.PastDue, PlanTier.Pro)]
    [InlineData(SubscriptionStatus.Canceled, PlanTier.Free)]
    [InlineData(SubscriptionStatus.Incomplete, PlanTier.Free)]
    [InlineData(SubscriptionStatus.Unpaid, PlanTier.Free)]
    public void EffectivePlan_maps_each_subscription_status(SubscriptionStatus status, PlanTier expected)
    {
        Assert.Equal(expected, PlanLimits.EffectivePlan(status));
    }

    [Fact]
    public void Free_entitlements_match_spec_limits()
    {
        var limits = PlanLimits.For(PlanTier.Free);

        Assert.Equal(PlanTier.Free, limits.Plan);
        Assert.Equal(5, limits.MonthlyReceiptScans);
        Assert.Equal(50L * 1024 * 1024, limits.PhotoStorageBytes);
        Assert.Equal(1, limits.MaxSharedSpaces);
        Assert.Equal(2, limits.MaxMembersPerSharedSpace);
        Assert.Equal(1, limits.MaxBankAccounts);
        Assert.False(limits.CanExportCsv);
    }

    [Fact]
    public void Pro_entitlements_match_spec_limits()
    {
        var limits = PlanLimits.For(PlanTier.Pro);

        Assert.Equal(PlanTier.Pro, limits.Plan);
        Assert.Equal(150, limits.MonthlyReceiptScans);
        Assert.Equal(2L * 1024 * 1024 * 1024, limits.PhotoStorageBytes);
        Assert.Equal(5, limits.MaxSharedSpaces);
        Assert.Equal(10, limits.MaxMembersPerSharedSpace);
        Assert.Null(limits.MaxBankAccounts);
        Assert.True(limits.CanExportCsv);
    }

    [Fact]
    public void UsageMonthFor_formats_utc_year_month_invariantly()
    {
        var month = PlanLimits.UsageMonthFor(new DateTime(2026, 12, 12, 23, 59, 59, DateTimeKind.Utc));
        Assert.Equal("2026-12", month);
    }

    [Fact]
    public void Enums_serialize_as_numbers_matching_contracts_convention()
    {
        Assert.Equal("1", JsonSerializer.Serialize(PlanTier.Pro));
        Assert.Equal("2", JsonSerializer.Serialize(SubscriptionStatus.PastDue));
    }

    [Fact]
    public void MeDto_defaults_plan_to_free_for_existing_callers()
    {
        var me = new MeDto("u1", "a@b.test", "Alice");
        Assert.Equal(PlanTier.Free, me.Plan);
    }

    [Fact]
    public void QuotaErrorCodes_match_spec_constants()
    {
        Assert.Equal("receipt_scan_limit", QuotaErrorCodes.ReceiptScanLimit);
        Assert.Equal("photo_storage_limit", QuotaErrorCodes.PhotoStorageLimit);
        Assert.Equal("shared_space_limit", QuotaErrorCodes.SharedSpaceLimit);
        Assert.Equal("space_member_limit", QuotaErrorCodes.SpaceMemberLimit);
        Assert.Equal("bank_account_limit", QuotaErrorCodes.BankAccountLimit);
        Assert.Equal("csv_export_pro_only", QuotaErrorCodes.CsvExportProOnly);
    }
}
