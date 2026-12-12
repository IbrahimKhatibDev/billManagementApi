using BillsFrontEndBlazor.Services;
using BillsMinimalApi.Contracts;
using Microsoft.AspNetCore.Components;

namespace BillsFrontEndBlazor.Pages
{
    /// <summary>
    /// The Overview. One <see cref="BillSummary"/> for the whole book, rendered
    /// as four sections: what is owed, how late it is, when it falls, and what
    /// needs settling today.
    /// <para>
    /// All the chart geometry that used to live here has moved into
    /// <see cref="TimelineLayout"/> and <see cref="StackedStrip"/>, where it can
    /// be tested. What is left is loading, and one write.
    /// </para>
    /// </summary>
    public partial class Index : IDisposable
    {
        [Inject]
        public BillService BillService { get; set; } = default!;

        [Inject]
        public BillEventService BillEventService { get; set; } = default!;

        [Inject]
        public ToastService Toasts { get; set; } = default!;

        [Inject]
        public SpaceState SpaceState { get; set; } = default!;

        [Inject]
        public BalanceService BalanceService { get; set; } = default!;

        /// <summary>Stands in until the first response lands, so the markup can
        /// read a summary without a null check per section.</summary>
        private static readonly BillSummary NoData = new();

        private BillSummary? _summary;
        private BalancesResponse? _balances;

        private bool _isLoading = true;
        private bool _loadFailed;
        private bool _balancesLoading;
        private bool _balancesLoadFailed;

        private bool _settleSheetOpen;
        private SuggestedSettlementDto? _settleSuggestion;
        private long? _deletingSettlementId;

        /// <summary>The date the figures were computed against — the server's,
        /// from <see cref="BillSummary.AsOf"/>, so the timeline's "now" marker
        /// agrees with the bars beside it.
        /// <para>
        /// The seed is UTC because that is what the server's answer will be:
        /// the API reckons today as <c>UtcDateTime.Today</c>, and
        /// <see cref="DateTime.Today"/> is this host's local date, which west of
        /// Greenwich is yesterday's between local evening and midnight.
        /// </para>
        /// </summary>
        private DateTime _today = DateTime.UtcNow.Date;

        /// <summary>Which late bill is being settled, if any.</summary>
        private long? _busyId;

        /// <summary>
        /// Bumped only by the Refresh button, which replays the headline's
        /// count-up from zero. See <c>AnimatedCounter.Generation</c>.
        /// <para>
        /// Deliberately not bumped by the other two callers of
        /// <see cref="LoadStatsAsync"/>. A load driven by
        /// <see cref="BillEventService"/> follows a bill actually changing, so
        /// the total has moved and the counter eases from the old figure to the
        /// new one on its own — which is the reading worth showing. Restarting
        /// it at zero every time a bill is ticked off would throw that away, and
        /// make the number jump about on a page the reader is working in.
        /// </para>
        /// </summary>
        private int _animationGeneration;

        /// <summary>
        /// Which load is the current one. Three callers put this page's load in
        /// flight — the first render, the <see cref="BillEventService"/> handler,
        /// and the resync after a refused write — and nothing serialises them, so
        /// they do not come back in the order they were sent. Without this a slow
        /// earlier response lands after a fast later one and puts a just-settled
        /// bill back in the late list. <c>Bills.razor.cs</c> guards its load the
        /// same way and for the same reason.
        /// </summary>
        private int _loadGeneration;
        private int _balancesGeneration;
        private bool _disposed;

        private BillSummary Summary => _summary ?? NoData;

        protected override async Task OnInitializedAsync()
        {
            BillEventService.OnBillsChanged += RefreshDashboard;
            SpaceState.OnSpaceChanged += OnSpaceChangedAsync;
            await LoadStatsAsync();
        }

        public void Dispose()
        {
            _disposed = true;
            BillEventService.OnBillsChanged -= RefreshDashboard;
            SpaceState.OnSpaceChanged -= OnSpaceChangedAsync;
        }

        private Task OnSpaceChangedAsync()
        {
            if (_disposed)
            {
                return Task.CompletedTask;
            }

            return InvokeAsync(async () =>
            {
                if (_disposed)
                {
                    return;
                }

                _busyId = null;
                _balances = null;
                _balancesLoading = false;
                _balancesLoadFailed = false;
                _settleSheetOpen = false;
                _settleSuggestion = null;
                _deletingSettlementId = null;
                _animationGeneration++;
                await LoadStatsAsync();
            });
        }

        private void RefreshDashboard()
        {
            // Not `async void`: that form throws on a pooled thread with nobody
            // to catch it if the API is down. InvokeAsync also puts the work back
            // on the circuit's synchronization context, which StateHasChanged
            // requires.
            _ = InvokeAsync(LoadStatsAsync);
        }

        /// <summary>What the Refresh button does: the same load, plus a replay of
        /// the count-up so pressing it is visibly answered even when every figure
        /// comes back identical.</summary>
        private async Task RefreshAsync()
        {
            _animationGeneration++;
            await LoadStatsAsync();
        }

        private async Task LoadStatsAsync()
        {
            var generation = ++_loadGeneration;
            var balancesGeneration = ++_balancesGeneration;
            var isPersonal = SpaceState.IsPersonal;
            var expectedSpaceId = SpaceState.ActiveSpaceId;

            _isLoading = true;
            _loadFailed = false;

            if (isPersonal)
            {
                _balances = null;
                _balancesLoading = false;
                _balancesLoadFailed = false;
                _settleSheetOpen = false;
                _settleSuggestion = null;
                _deletingSettlementId = null;
            }
            else
            {
                _balancesLoading = true;
                _balancesLoadFailed = false;
            }

            StateHasChanged();

            // No window: the Overview is about everything on record, so it
            // asks for the unbounded summary. In shared spaces, balances load
            // alongside it; in Personal, /restapi/balances is skipped entirely.
            var summaryTask = BillService.GetSummaryAsync(from: null, to: null);
            var balancesTask = isPersonal ? null : BalanceService.GetBalancesAsync();

            try
            {
                var summary = await summaryTask;

                if (_disposed || generation != _loadGeneration || expectedSpaceId != SpaceState.ActiveSpaceId)
                {
                    return;
                }

                _summary = summary;
                _today = summary.AsOf;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (_disposed || generation != _loadGeneration || expectedSpaceId != SpaceState.ActiveSpaceId)
                {
                    return;
                }

                _summary = NoData;

                // Back to the seed: NoData.AsOf is default(DateTime), and a
                // "now" marker in year 1 is not a marker.
                _today = DateTime.UtcNow.Date;
                _loadFailed = true;
                Toasts.ShowError("Could not load the overview. Is the API running?");
            }
            finally
            {
                // A superseded load must not clear the spinner: the load that
                // replaced it is still running.
                if (!_disposed && generation == _loadGeneration)
                {
                    _isLoading = false;
                    StateHasChanged();
                }
            }

            if (balancesTask is not null)
            {
                try
                {
                    var balancesResult = await balancesTask;

                    if (_disposed
                        || balancesGeneration != _balancesGeneration
                        || expectedSpaceId != SpaceState.ActiveSpaceId
                        || SpaceState.IsPersonal)
                    {
                        return;
                    }

                    ApplyBalancesResult(balancesResult);
                }
                finally
                {
                    if (!_disposed && balancesGeneration == _balancesGeneration)
                    {
                        _balancesLoading = false;
                        StateHasChanged();
                    }
                }
            }
        }

        private async Task ReloadBalancesAsync()
        {
            if (_disposed || SpaceState.IsPersonal)
            {
                _balances = null;
                _balancesLoading = false;
                _balancesLoadFailed = false;
                return;
            }

            var balancesGeneration = ++_balancesGeneration;
            var expectedSpaceId = SpaceState.ActiveSpaceId;

            _balancesLoading = true;
            _balancesLoadFailed = false;
            StateHasChanged();

            try
            {
                var result = await BalanceService.GetBalancesAsync();

                if (_disposed
                    || balancesGeneration != _balancesGeneration
                    || expectedSpaceId != SpaceState.ActiveSpaceId
                    || SpaceState.IsPersonal)
                {
                    return;
                }

                ApplyBalancesResult(result);
            }
            finally
            {
                if (!_disposed && balancesGeneration == _balancesGeneration)
                {
                    _balancesLoading = false;
                    StateHasChanged();
                }
            }
        }

        private void ApplyBalancesResult(BalanceResult<BalancesResponse> result)
        {
            if (result.Success && result.Value is not null)
            {
                _balances = result.Value;
                _balancesLoadFailed = false;
                return;
            }

            _balancesLoadFailed = true;
            if (_balances is not null)
            {
                Toasts.ShowError(result.ToMessage("Could not load balances."));
            }
        }

        private void OpenSettleUp(SuggestedSettlementDto? suggestion)
        {
            if (SpaceState.IsPersonal)
            {
                return;
            }

            _settleSuggestion = suggestion;
            _settleSheetOpen = true;
        }

        private void CloseSettleUp()
        {
            _settleSheetOpen = false;
            _settleSuggestion = null;
        }

        private async Task OnSettlementSavedAsync()
        {
            _settleSheetOpen = false;
            _settleSuggestion = null;
            await ReloadBalancesAsync();
        }

        private async Task DeleteSettlementAsync(SettlementDto settlement)
        {
            if (_deletingSettlementId is not null || SpaceState.IsPersonal || settlement.IsLocked)
            {
                return;
            }

            var expectedSpaceId = SpaceState.ActiveSpaceId;
            _deletingSettlementId = settlement.Id;
            StateHasChanged();

            try
            {
                var result = await BalanceService.DeleteSettlementAsync(settlement.Id);

                if (_disposed || expectedSpaceId != SpaceState.ActiveSpaceId || SpaceState.IsPersonal)
                {
                    return;
                }

                if (result.Success)
                {
                    Toasts.ShowSuccess("Settle-up deleted");
                    await ReloadBalancesAsync();
                    return;
                }

                Toasts.ShowError(result.ToMessage("Could not delete the settle-up."));

                if (result.IsConflict || result.IsNotFound)
                {
                    await ReloadBalancesAsync();
                }
            }
            finally
            {
                if (!_disposed && expectedSpaceId == SpaceState.ActiveSpaceId)
                {
                    _deletingSettlementId = null;
                    StateHasChanged();
                }
            }
        }

        private async Task MarkPaidAsync(SummaryBill bill)
        {
            if (_busyId is not null)
            {
                return;
            }

            _busyId = bill.Id;
            StateHasChanged();

            try
            {
                var result = await BillService.MarkPaidAsync(bill.Id);

                if (result.Success)
                {
                    Toasts.ShowSuccess($"{bill.PayeeName} marked paid.");

                    // Every other open page recomputes too — and this page is
                    // subscribed, so this is also what reloads it.
                    BillEventService.NotifyBillsChanged();
                    return;
                }

                Toasts.ShowError(result.ToMessage("update"));

                // A 409 or a 404 both mean this page is looking at stale data, so
                // the honest response is to go and get the current answer.
                await LoadStatsAsync();
            }
            finally
            {
                _busyId = null;
            }
        }
    }
}
