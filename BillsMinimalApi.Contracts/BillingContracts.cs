using System.Globalization;

namespace BillsMinimalApi.Contracts;

/// <summary>Account subscription tier determining feature and usage entitlements.</summary>
public enum PlanTier
{
    Free = 0,
    Pro = 1,
}

/// <summary>Normalized Stripe subscription lifecycle status persisted per user.</summary>
public enum SubscriptionStatus
{
    None = 0,
    Active = 1,
    PastDue = 2,
    Canceled = 3,
    Incomplete = 4,
    Unpaid = 5,
}

/// <summary>Resolved quota and feature limits for a <see cref="PlanTier"/>.</summary>
public sealed record PlanEntitlements(
    PlanTier Plan,
    int MonthlyReceiptScans,
    long PhotoStorageBytes,
    int MaxSharedSpaces,
    int MaxMembersPerSharedSpace,
    int? MaxBankAccounts,
    bool CanExportCsv);

/// <summary>Authoritative plan entitlement definitions and quota helpers.</summary>
public static class PlanLimits
{
    public const long FreePhotoStorageBytes = 50L * 1024 * 1024;

    public const long ProPhotoStorageBytes = 2L * 1024 * 1024 * 1024;

    public const int FreeMonthlyReceiptScans = 5;

    public const int ProMonthlyReceiptScans = 150;

    public const int FreeMaxSharedSpaces = 1;

    public const int ProMaxSharedSpaces = 5;

    public const int FreeMaxMembersPerSharedSpace = 2;

    public const int ProMaxMembersPerSharedSpace = 10;

    public const int FreeMaxBankAccounts = 1;

    private static readonly PlanEntitlements FreeEntitlements = new(
        PlanTier.Free,
        FreeMonthlyReceiptScans,
        FreePhotoStorageBytes,
        FreeMaxSharedSpaces,
        FreeMaxMembersPerSharedSpace,
        FreeMaxBankAccounts,
        CanExportCsv: false);

    private static readonly PlanEntitlements ProEntitlements = new(
        PlanTier.Pro,
        ProMonthlyReceiptScans,
        ProPhotoStorageBytes,
        ProMaxSharedSpaces,
        ProMaxMembersPerSharedSpace,
        MaxBankAccounts: null,
        CanExportCsv: true);

    /// <summary>
    /// Maps a persisted subscription status to the effective plan tier.
    /// <see cref="SubscriptionStatus.PastDue"/> retains Pro during Stripe's Smart Retry grace window.
    /// </summary>
    public static PlanTier EffectivePlan(SubscriptionStatus status) =>
        status is SubscriptionStatus.Active or SubscriptionStatus.PastDue
            ? PlanTier.Pro
            : PlanTier.Free;

    /// <summary>Returns the entitlement limits for the given <paramref name="plan"/>.</summary>
    public static PlanEntitlements For(PlanTier plan) =>
        plan == PlanTier.Pro ? ProEntitlements : FreeEntitlements;

    /// <summary>Formats a UTC timestamp into the invariant <c>yyyy-MM</c> usage-tracking bucket.</summary>
    public static string UsageMonthFor(DateTime utcNow) =>
        utcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}

/// <summary>Machine-readable error codes returned with HTTP 402 quota refusals.</summary>
public static class QuotaErrorCodes
{
    public const string ReceiptScanLimit = "receipt_scan_limit";

    public const string PhotoStorageLimit = "photo_storage_limit";

    public const string SharedSpaceLimit = "shared_space_limit";

    public const string SpaceMemberLimit = "space_member_limit";

    public const string BankAccountLimit = "bank_account_limit";

    public const string CsvExportProOnly = "csv_export_pro_only";
}

/// <summary>Current usage counts against a user's plan entitlements.</summary>
public sealed record BillingUsageDto(
    string UsageMonth,
    int ScansUsedThisMonth,
    long PhotoStorageUsedBytes,
    int SharedSpacesCount,
    int BankAccountsCount);

/// <summary>Full billing state, plan limits, and current usage for the authenticated user.</summary>
public sealed record BillingOverviewDto(
    PlanTier Plan,
    SubscriptionStatus Status,
    DateTime? CurrentPeriodEnd,
    bool CancelAtPeriodEnd,
    bool BillingConfigured,
    bool HasBillingAccount,
    bool IsDemoAccount,
    string? ProMonthlyPriceLabel,
    PlanEntitlements Limits,
    BillingUsageDto Usage);

/// <summary>Hosted Checkout or Customer Portal redirect URL returned by billing endpoints.</summary>
public sealed record BillingRedirectDto(string Url);

/// <summary>Request body for syncing a completed Stripe Checkout session.</summary>
public sealed record SyncCheckoutRequest(string SessionId);
