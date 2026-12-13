using System.Globalization;
using System.Net;
using BillsFrontEndBlazor.Services;
using BillsMinimalApi.Contracts;
using Microsoft.AspNetCore.Components;

namespace BillsFrontEndBlazor.Pages;

public partial class Billing : IDisposable
{
    private enum BillingAction
    {
        None,
        Checkout,
        Portal,
    }

    private enum BannerKind
    {
        None,
        CheckoutSuccess,
        CheckoutCanceled,
        Upgrade,
        Info,
        Error,
    }

    [Inject]
    public BillingService BillingService { get; set; } = default!;

    [Inject]
    public SpaceState SpaceState { get; set; } = default!;

    [Inject]
    public NavigationManager Nav { get; set; } = default!;

    [Parameter]
    [SupplyParameterFromQuery(Name = "checkout")]
    public string? Checkout { get; set; }

    [Parameter]
    [SupplyParameterFromQuery(Name = "session_id")]
    public string? SessionId { get; set; }

    [Parameter]
    [SupplyParameterFromQuery(Name = "upgrade")]
    public string? Upgrade { get; set; }

    private readonly HashSet<string> _handledSessionIds = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cts = new();

    private BillingOverviewDto? _overview;
    private bool _isLoading = true;
    private bool _loadFailed;
    private string? _loadError;
    private bool _hasLoadedOnce;

    private bool _isSyncingCheckout;
    private bool _syncInFlight;
    private string? _pendingSyncSessionId;

    private BillingAction _activeAction;
    private string? _actionError;

    private BannerKind _bannerKind;
    private string? _bannerMessage;
    private string? _upgradeReason;

    private int _loadGeneration;
    private bool _disposed;

    private bool IsBusy => _isLoading || _isSyncingCheckout || _activeAction != BillingAction.None;

    private bool IsUpgradeDisabled =>
        IsBusy || _overview is null || _overview.IsDemoAccount || !_overview.BillingConfigured;

    private bool IsPortalDisabled =>
        IsBusy || _overview is null || _overview.IsDemoAccount || !_overview.BillingConfigured;

    private bool HighlightProTier =>
        _overview?.Plan == PlanTier.Free && !string.IsNullOrWhiteSpace(_upgradeReason);

    protected override async Task OnParametersSetAsync()
    {
        if (string.Equals(Checkout, "success", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(SessionId))
        {
            var normalizedSessionId = SessionId.Trim();
            if (!_handledSessionIds.Contains(normalizedSessionId))
            {
                _pendingSyncSessionId = normalizedSessionId;
                _isSyncingCheckout = true;
                _loadFailed = false;
                _loadError = null;
                _actionError = null;
                return;
            }
        }
        else if (string.Equals(Checkout, "cancel", StringComparison.OrdinalIgnoreCase))
        {
            _upgradeReason = null;
            _bannerKind = BannerKind.CheckoutCanceled;
            _bannerMessage = "Checkout was canceled — you haven't been charged, and your plan hasn't changed.";
        }
        else if (!string.IsNullOrWhiteSpace(Upgrade))
        {
            _upgradeReason = Upgrade.Trim();
            _bannerKind = BannerKind.Upgrade;
            _bannerMessage = DescribeUpgradeReason(_upgradeReason);
        }
        else if (_bannerKind is BannerKind.Upgrade or BannerKind.CheckoutCanceled)
        {
            _upgradeReason = null;
            _bannerKind = BannerKind.None;
            _bannerMessage = null;
        }

        if (!_hasLoadedOnce && !_isSyncingCheckout)
        {
            await LoadOverviewAsync();
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_pendingSyncSessionId is not { } sessionId || _syncInFlight)
        {
            return;
        }

        _pendingSyncSessionId = null;
        _handledSessionIds.Add(sessionId);
        _syncInFlight = true;
        _isSyncingCheckout = true;

        try
        {
            var result = await BillingService.SyncCheckoutAsync(sessionId, _cts.Token);
            if (_disposed)
            {
                return;
            }

            if (result.Success && result.Value is { } overview)
            {
                _overview = overview;
                _hasLoadedOnce = true;
                _isLoading = false;
                _loadFailed = false;
                _loadError = null;
                _upgradeReason = null;

                await SpaceState.RefreshMeAsync(_cts.Token);
                if (_disposed)
                {
                    return;
                }

                if (overview.Plan == PlanTier.Pro)
                {
                    _bannerKind = BannerKind.CheckoutSuccess;
                    _bannerMessage = "Welcome to Pro! Your upgraded plan limits are now active.";
                }
                else
                {
                    _bannerKind = BannerKind.Info;
                    _bannerMessage =
                        "Checkout completed — your subscription is still finalizing. Refresh in a moment if Pro isn't active yet.";
                }

                Nav.NavigateTo("/billing", replace: true);
            }
            else
            {
                _bannerKind = BannerKind.Error;
                _bannerMessage = result.ToMessage(
                    "Could not confirm your checkout session. Refresh to check your plan status.");
                await LoadOverviewAsync();

                if (!_disposed && (result.IsNotFound || result.Status == HttpStatusCode.BadRequest))
                {
                    Nav.NavigateTo("/billing", replace: true);
                }
            }
        }
        catch (OperationCanceledException) when (_disposed || _cts.IsCancellationRequested)
        {
            // Circuit disposed before checkout sync finished.
        }
        finally
        {
            _syncInFlight = false;
            _isSyncingCheckout = false;

            if (!_disposed)
            {
                StateHasChanged();
            }
        }
    }

    private async Task LoadOverviewAsync()
    {
        var generation = ++_loadGeneration;
        _isLoading = true;
        _loadFailed = false;
        _loadError = null;
        StateHasChanged();

        try
        {
            var result = await BillingService.GetOverviewAsync(_cts.Token);
            if (_disposed || generation != _loadGeneration)
            {
                return;
            }

            if (result.Success && result.Value is { } overview)
            {
                _overview = overview;
                _hasLoadedOnce = true;

                if (SpaceState.Me is not null && SpaceState.Me.Plan != overview.Plan)
                {
                    await SpaceState.RefreshMeAsync(_cts.Token);
                }
            }
            else
            {
                _loadFailed = true;
                _loadError = result.ToMessage("Could not reach the billing API.");
            }
        }
        catch (OperationCanceledException) when (_disposed || _cts.IsCancellationRequested)
        {
            // Circuit disposed while loading.
        }
        finally
        {
            if (!_disposed && generation == _loadGeneration)
            {
                _isLoading = false;
                StateHasChanged();
            }
        }
    }

    private async Task StartCheckoutAsync()
    {
        if (IsUpgradeDisabled || _overview is null)
        {
            return;
        }

        _activeAction = BillingAction.Checkout;
        _actionError = null;
        StateHasChanged();

        try
        {
            var result = await BillingService.StartCheckoutAsync(_cts.Token);
            if (_disposed)
            {
                return;
            }

            if (result.Success && result.Value is { Url: { Length: > 0 } url })
            {
                Nav.NavigateTo(url, forceLoad: true);
                return;
            }

            _actionError = result.ToMessage("Could not start Stripe Checkout. Try again.");
            if (result.IsConflict)
            {
                await LoadOverviewAsync();
                await SpaceState.RefreshMeAsync(_cts.Token);
            }
        }
        catch (OperationCanceledException) when (_disposed || _cts.IsCancellationRequested)
        {
            // Circuit disposed while starting checkout.
        }
        finally
        {
            if (!_disposed)
            {
                _activeAction = BillingAction.None;
                StateHasChanged();
            }
        }
    }

    private async Task OpenPortalAsync()
    {
        if (IsPortalDisabled || _overview is null)
        {
            return;
        }

        _activeAction = BillingAction.Portal;
        _actionError = null;
        StateHasChanged();

        try
        {
            var result = await BillingService.OpenPortalAsync(_cts.Token);
            if (_disposed)
            {
                return;
            }

            if (result.Success && result.Value is { Url: { Length: > 0 } url })
            {
                Nav.NavigateTo(url, forceLoad: true);
                return;
            }

            _actionError = result.ToMessage("Could not open the billing portal. Try again.");
        }
        catch (OperationCanceledException) when (_disposed || _cts.IsCancellationRequested)
        {
            // Circuit disposed while opening portal.
        }
        finally
        {
            if (!_disposed)
            {
                _activeAction = BillingAction.None;
                StateHasChanged();
            }
        }
    }

    private void DismissBanner()
    {
        _bannerKind = BannerKind.None;
        _bannerMessage = null;
        _upgradeReason = null;
    }

    private static string DescribeUpgradeReason(string upgrade) =>
        upgrade.ToLowerInvariant() switch
        {
            "csv_export" or QuotaErrorCodes.CsvExportProOnly =>
                "Reports CSV export is included in Pro.",
            "receipt_scans" or QuotaErrorCodes.ReceiptScanLimit =>
                $"Pro increases receipt scans from {PlanLimits.FreeMonthlyReceiptScans} to {PlanLimits.ProMonthlyReceiptScans} per month.",
            "photo_storage" or QuotaErrorCodes.PhotoStorageLimit =>
                "Pro increases receipt photo storage from 50 MB to 2 GB.",
            "shared_spaces" or QuotaErrorCodes.SharedSpaceLimit =>
                $"Pro includes up to {PlanLimits.ProMaxSharedSpaces} shared spaces.",
            "space_members" or QuotaErrorCodes.SpaceMemberLimit =>
                $"Pro supports up to {PlanLimits.ProMaxMembersPerSharedSpace} members per shared space.",
            "bank_accounts" or QuotaErrorCodes.BankAccountLimit =>
                "Pro includes unlimited bank accounts for CSV import.",
            _ => "Upgrade to Pro to unlock higher monthly limits and Reports CSV export.",
        };

    private static string PlanTitle(PlanTier plan) =>
        plan == PlanTier.Pro ? "Pro" : "Free";

    private static string StatusHeadline(BillingOverviewDto overview) => overview.Status switch
    {
        SubscriptionStatus.Active when overview.CancelAtPeriodEnd && overview.CurrentPeriodEnd is { } end =>
            $"Cancels on {end.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}",
        SubscriptionStatus.Active when overview.CancelAtPeriodEnd =>
            "Cancels at the end of the current billing period",
        SubscriptionStatus.Active when overview.CurrentPeriodEnd is { } end =>
            $"Active — renews {end.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}",
        SubscriptionStatus.Active =>
            "Active",
        SubscriptionStatus.PastDue =>
            "Payment past due — please update your payment method",
        SubscriptionStatus.Canceled =>
            "Canceled — on Free plan",
        SubscriptionStatus.Incomplete =>
            "Checkout incomplete — on Free plan",
        SubscriptionStatus.Unpaid =>
            "Subscription unpaid — on Free plan",
        _ => "Free plan — upgrade any time for higher limits and Reports CSV export.",
    };

    private static string FormatUsageMonth(string usageMonth)
    {
        if (DateTime.TryParseExact(
                usageMonth,
                "yyyy-MM",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed))
        {
            return parsed.ToString("MMMM yyyy", CultureInfo.InvariantCulture) + " (UTC)";
        }

        return usageMonth;
    }

    private static string FormatStorageBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "0 MB";
        }

        const double oneGb = 1024d * 1024d * 1024d;
        const double oneMb = 1024d * 1024d;

        if (bytes >= oneGb)
        {
            return (bytes / oneGb).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
        }

        var mb = bytes / oneMb;
        return mb < 0.1
            ? "< 0.1 MB"
            : mb.ToString("0.#", CultureInfo.InvariantCulture) + " MB";
    }

    private static double ComputeBarPercent(long used, long limit)
    {
        if (limit <= 0)
        {
            return used > 0 ? 100d : 0d;
        }

        return Math.Clamp((double)used / limit * 100d, 0d, 100d);
    }

    private static string FormatPercentCss(double percent) =>
        percent.ToString("0.##", CultureInfo.InvariantCulture);

    private static bool IsAtOrOverCap(long used, long limit) =>
        limit > 0 && used >= limit;

    private static bool IsOverCap(long used, long limit) =>
        limit > 0 && used > limit;

    private string BannerClass => _bannerKind switch
    {
        BannerKind.CheckoutSuccess => "notice notice-success",
        BannerKind.Upgrade => "notice notice-accent",
        BannerKind.Error => "notice notice-error",
        _ => "notice notice-info",
    };

    private string BannerIcon => _bannerKind switch
    {
        BannerKind.CheckoutSuccess => "check-circle",
        BannerKind.Upgrade => "sparkle",
        BannerKind.Error => "warning-octagon",
        _ => "info",
    };

    public void Dispose()
    {
        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
    }
}
