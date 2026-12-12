using BillsFrontEndBlazor.Models;
using BillsFrontEndBlazor.Services;
using BillsMinimalApi.Contracts;
using Microsoft.AspNetCore.Components;

namespace BillsFrontEndBlazor.Pages
{
    /// <summary>
    /// The bills page. It holds the whole book — filtered and searched by
    /// Postgres, then partitioned into due windows here — rather than one page at
    /// a time, because a due window spans the book and cannot be assembled from a
    /// slice of it.
    /// <para>
    /// The pager and the column sorts went with that change: the groups impose
    /// their own order, and a book sorted by amount has no due windows in it.
    /// </para>
    /// </summary>
    public partial class Bills : IDisposable
    {
        /// <summary>
        /// The most rows the page will hold at once.
        /// <para>
        /// Not a display limit — a real bound. Every row rendered into a Blazor
        /// Server circuit is state the server keeps and diffs on every change, so
        /// an unbounded book would make one large account slow for everybody
        /// sharing the host. When it bites, the page says so.
        /// </para>
        /// </summary>
        private const int RowCap = 500;

        /// <summary>
        /// How long the search box waits after the last keystroke. Long enough
        /// that typing a payee name is one query rather than eleven, short enough
        /// that it still feels like it is keeping up.
        /// </summary>
        private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(300);

        /// <summary>The chips, in the order the design puts them.</summary>
        private static readonly BillStatus[] FilterOrder =
        {
            BillStatus.All,
            BillStatus.Unpaid,
            BillStatus.Overdue,
            BillStatus.Paid,
        };

        [Inject]
        public BillService BillService { get; set; } = default!;

        [Inject]
        public BillEventService BillEventService { get; set; } = default!;

        [Inject]
        public ToastService Toasts { get; set; } = default!;

        [Inject]
        public SpaceState SpaceState { get; set; } = default!;

        /// <summary>Set by the Overview's create link, which points at
        /// <c>bills?new=true</c>.</summary>
        [Parameter]
        [SupplyParameterFromQuery(Name = "new")]
        public bool OpenCreateForm { get; set; }

        /// <summary>
        /// Set by the Overview's "Clear the N late bills" link, which points at
        /// <c>bills?filter=overdue</c>. A string rather than a
        /// <see cref="BillStatus"/> so an unrecognised value falls back to All
        /// instead of failing to bind.
        /// </summary>
        [Parameter]
        [SupplyParameterFromQuery(Name = "filter")]
        public string? FilterName { get; set; }

        private BillBook _book = BillBook.Empty;
        private bool _isLoading = true;
        private bool _loadFailed;

        private string _searchText = string.Empty;
        private BillStatus _filter = BillStatus.All;

        /// <summary>
        /// Overdue bills across the whole table, not just what is loaded — the
        /// badge on the chip is a reason to click it, so counting only the rows on
        /// screen would defeat the point.
        /// </summary>
        private int _overdueCount;

        /// <summary>Every bill on the account, for the "N of M" tally.</summary>
        private int _billCount;

        /// <summary>
        /// The date the groups are cut against, fixed for the whole load so five
        /// sections cannot disagree about where the week ends.
        /// <para>
        /// UTC, not <see cref="DateTime.Today"/>. The API classifies overdue
        /// against <c>UtcDateTime.Today</c>, and this is a separate process from
        /// it — <see cref="DateTime.Today"/> is this host's *local* date whatever
        /// the API's is. West of Greenwich the two disagree between local
        /// midnight and UTC midnight, and the Overview's "clear the N late bills"
        /// link could land on a page whose Overdue chip was lit and whose Late
        /// section was empty. Index.razor.cs takes the server's own
        /// <c>AsOf</c>; this page has no summary to read it from, so it reckons
        /// the same way the server does instead.
        /// </para>
        /// </summary>
        private DateTime _today = DateTime.UtcNow.Date;

        /// <summary>Bills mid-flight in <see cref="WritePaidAsync"/>. Keyed by id
        /// rather than one bool so a slow row cannot freeze the whole page.</summary>
        private readonly HashSet<long> _busyIds = new();

        /// <summary>
        /// The one row whose status pill is armed, or null. A pill commits on the
        /// second click; see <see cref="TogglePaidAsync"/>.
        /// <para>
        /// Here rather than inside <c>BillGroup</c>, and a single id rather than a
        /// set: arming a pill has to withdraw any other, and a field inside the
        /// component could only ever see its own section's rows.
        /// </para>
        /// </summary>
        private long? _armedPaidId;

        /// <summary>
        /// Ids of the checked rows.
        /// <para>
        /// Ids rather than <see cref="Bill"/> instances: every load replaces the
        /// list with fresh objects carrying fresh concurrency tokens, and a set
        /// of stale references would quietly hold the old ones.
        /// </para>
        /// </summary>
        private readonly HashSet<long> _selectedIds = new();

        /// <summary>
        /// Guards both batches — mark-paid and delete — from running at once, and
        /// from running twice. One flag rather than two because they write to the
        /// same rows: a delete overlapping a mark-paid on the same selection is
        /// two requests racing for one bill.
        /// </summary>
        private bool _isBulkWriting;

        /// <summary>Whether the bulk-delete confirmation is open.</summary>
        private bool _isConfirmingBulkDelete;

        /// <summary>
        /// Which load is the current one. A debounced keystroke, a chip click and
        /// a background refresh from <see cref="BillEventService"/> are routinely
        /// in flight together and do not come back in the order they were sent;
        /// without this a slow early response can land after a fast later one and
        /// put the page back to what you already stopped asking for.
        /// </summary>
        private int _loadGeneration;
        private int _spaceGeneration;
        private bool _disposed;

        /// <summary>Cancels the pending debounce when another key is pressed.</summary>
        private CancellationTokenSource? _searchCts;

        // Modal state. The two "modals" are plain conditional rendering with
        // Bootstrap's classes — no bootstrap.bundle.js, no JS interop, which
        // matters because IJSRuntime is unusable during the prerender pass.
        /// <summary>
        /// Whether the create modal is open. A bool now that the same block no
        /// longer has to be two forms — editing happens in the rows.
        /// </summary>
        private bool _isCreating;

        private Bill _formBill = new();
        private RepeatSchedule? _formRepeat;
        private bool _formPaysItself;
        private string? _formPaidByUserId;
        private Bill? _repeatTarget;
        private Bill? _deleteTarget;
        private bool _isSaving;

        private IReadOnlyList<SpaceMemberDto> ActiveMembers =>
            SpaceState.Active?.Members ?? (IReadOnlyList<SpaceMemberDto>)Array.Empty<SpaceMemberDto>();

        // -- What the markup binds ---------------------------------------------

        /// <summary>One due-window section, ready to render.</summary>
        private sealed record BillSection(
            DueWindow Window,
            string Title,
            string Tone,
            List<Bill> Bills,
            decimal Total);

        private IReadOnlyList<Bill> Rows => _book.Bills;

        private bool HasRows => _book.Bills.Count > 0;

        /// <summary>How many match the chip and the search — which is not
        /// <c>Rows.Count</c> once the cap bites.</summary>
        private int MatchCount => _book.TotalCount;

        private int BillCount => _billCount;

        private int OverdueCount => _overdueCount;

        private bool HasSearch => !string.IsNullOrEmpty(_searchText);

        /// <summary>
        /// Distinguishes "you have no bills" from "nothing matches what you asked
        /// for" without a second request: a zero count while nothing is filtered
        /// or searched can only be the former.
        /// </summary>
        private bool HasNoBillsAtAll =>
            _book.TotalCount == 0 && _filter == BillStatus.All && !HasSearch;

        private decimal LoadedTotal => _book.Bills.Sum(b => b.PaymentDue);

        /// <summary>
        /// The five sections, empty ones dropped.
        /// <para>
        /// Computed per render rather than cached, so an optimistic paid toggle
        /// moves its row into the Paid group immediately instead of waiting for
        /// the reload. It is a partition of at most <see cref="RowCap"/> rows.
        /// </para>
        /// </summary>
        private IEnumerable<BillSection> Sections =>
            DueWindows.Order
                .Select(window => (
                    Window: window,
                    Bills: _book.Bills
                        .Where(b => DueWindows.Classify(b.Paid, b.DueDate, _today) == window)
                        // Soonest first within a section, which is the order the
                        // grouping exists to express. Id breaks ties so the list
                        // does not reshuffle between renders.
                        .OrderBy(b => b.DueDate ?? DateTime.MaxValue)
                        .ThenBy(b => b.Id)
                        .ToList()))
                .Where(g => g.Bills.Count > 0)
                .Select(g => new BillSection(
                    g.Window,
                    DueWindows.Title(g.Window),
                    Tone(g.Window),
                    g.Bills,
                    g.Bills.Sum(b => b.PaymentDue)));

        /// <summary>The dot colour per section. Tokens only — the component it is
        /// handed to never names a palette.</summary>
        private static string Tone(DueWindow window) => window switch
        {
            DueWindow.Late => "var(--late)",
            DueWindow.ThisWeek => "var(--accent)",
            DueWindow.ThisMonth => "var(--text)",
            DueWindow.Later => "var(--muted)",
            _ => "var(--ok)",
        };

        private int SelectedCount => _selectedIds.Count;

        /// <summary>
        /// The selected bills, resolved against what is loaded. Safe to sum
        /// because <see cref="LoadBillsAsync"/> prunes the selection to the rows
        /// on screen — an id in the set is always an id in the list.
        /// </summary>
        private IEnumerable<Bill> SelectedBills =>
            _book.Bills.Where(b => _selectedIds.Contains(b.Id));

        private decimal SelectedTotal => SelectedBills.Sum(b => b.PaymentDue);

        /// <summary>How many of the selection there is anything to do to.</summary>
        private int PayableCount => SelectedBills.Count(b => !b.Paid);

        private void ToggleSelected(Bill bill)
        {
            if (bill.IsLockedByFormerMember)
            {
                return;
            }

            // Remove returns false when it was not there, which is the cheapest
            // correct way to write "toggle".
            if (!_selectedIds.Remove(bill.Id))
            {
                _selectedIds.Add(bill.Id);
            }
        }

        private void ClearSelection() => _selectedIds.Clear();

        /// <summary>
        /// Marks every unpaid bill in the selection as paid. The point of the
        /// whole idea: eight late bills in one gesture rather than eight clicks,
        /// eight round trips and eight re-renders.
        /// </summary>
        private async Task MarkSelectedPaidAsync()
        {
            if (_isBulkWriting)
            {
                return;
            }

            // Materialised before the awaits: SelectedBills is a live query over
            // state that the reload at the end of this method replaces.
            var selected = SelectedBills.Where(b => !b.Paid).ToList();

            // A row whose pill or inline edit is still in flight already has a
            // write out against the Version we are holding, and the API bumps
            // Version on every write — so a second PUT from here would 409
            // against our own first one and come back as "1 could not be
            // updated", blaming the server for a collision this page caused.
            // _isBulkWriting only ever guarded a second bulk run; this is the
            // other half of the same guard, and _busyIds is where the row-level
            // writes already state their claim.
            var payable = selected.Where(b => !_busyIds.Contains(b.Id)).ToList();
            var held = selected.Count - payable.Count;

            if (payable.Count == 0)
            {
                if (held > 0)
                {
                    Toasts.ShowInfo(Held(held));
                }

                return;
            }

            _isBulkWriting = true;

            // Claimed for the length of the batch, so the guard runs both ways:
            // while these are out, a pill click on one of the same rows takes
            // the early return in WritePaidAsync instead of racing it.
            foreach (var bill in payable)
            {
                _busyIds.Add(bill.Id);
            }

            try
            {
                var result = await BillService.MarkManyPaidAsync(payable);

                if (result.Success)
                {
                    Toasts.ShowSuccess(result.ToMessage());
                }
                else
                {
                    Toasts.ShowError(result.ToMessage());
                }

                if (held > 0)
                {
                    Toasts.ShowInfo(Held(held));
                }

                // Cleared whatever happened. The successful writes are committed,
                // so leaving the batch selected invites a second run at bills that
                // are already paid — and the message has already said how many did
                // not land.
                //
                // The ones we wrote, not the whole selection: a row left out
                // because it was mid-write stays checked, so the second click the
                // message asks for picks it up once its own write has landed.
                // Clearing it would drop a bill the reader had selected and say
                // nothing about it.
                foreach (var bill in payable)
                {
                    _selectedIds.Remove(bill.Id);
                }

                // Not merely to refresh the Overview: every bill written now has a
                // higher Version, so the copies in this list are stale.
                AfterWrite();
            }
            finally
            {
                foreach (var bill in payable)
                {
                    _busyIds.Remove(bill.Id);
                }

                _isBulkWriting = false;
            }
        }

        /// <summary>
        /// What to say about the rows a batch left alone because they were already
        /// being written. Phrased as a wait rather than a failure: nothing has gone
        /// wrong, and they are still selected.
        /// </summary>
        private static string Held(int count) =>
            count == 1
                ? "1 bill was still saving and was left selected — try it again in a moment."
                : $"{count} bills were still saving and were left selected — try them again in a moment.";

        /// <summary>
        /// Opens the confirmation for a bulk delete. The button does not delete
        /// anything: this is the one action on the page that cannot be undone by
        /// clicking again, so it asks first — the same bargain the single-row
        /// delete strikes with its own dialog, and the pill with its two clicks.
        /// </summary>
        private void OpenBulkDeleteModal() => _isConfirmingBulkDelete = true;

        private void CloseBulkDelete() => _isConfirmingBulkDelete = false;

        /// <summary>
        /// Deletes every selected bill, once the dialog has been agreed to.
        /// <para>
        /// The shape of <see cref="MarkSelectedPaidAsync"/> with two differences.
        /// There is no equivalent of the already-paid filter — every selected
        /// bill is one there is something to do to — and the dialog closes
        /// before the batch runs rather than after, because the count it is
        /// quoting starts going out of date the moment the first delete lands.
        /// </para>
        /// </summary>
        private async Task DeleteSelectedAsync()
        {
            if (_isBulkWriting)
            {
                return;
            }

            // Materialised before the awaits: SelectedBills is a live query over
            // state the reload at the end of this method replaces.
            var selected = SelectedBills.ToList();

            // A row with a write already in flight is left alone, the same way
            // the paid batch leaves it. Deleting underneath an inline edit would
            // turn that edit into a 404 the reader never asked for and cannot
            // make sense of — their own two actions colliding, reported as if
            // the server had lost the row.
            var deletable = selected.Where(b => !_busyIds.Contains(b.Id)).ToList();
            var held = selected.Count - deletable.Count;

            CloseBulkDelete();

            if (deletable.Count == 0)
            {
                if (held > 0)
                {
                    Toasts.ShowInfo(Held(held));
                }

                return;
            }

            _isBulkWriting = true;

            // Claimed for the length of the batch, so a pill click or an inline
            // edit on one of these rows takes its own early return rather than
            // racing a delete.
            foreach (var bill in deletable)
            {
                _busyIds.Add(bill.Id);
            }

            try
            {
                var result = await BillService.DeleteManyAsync(
                    deletable.Select(b => b.Id).ToList());

                if (result.Success)
                {
                    Toasts.ShowSuccess(result.ToMessage());
                }
                else
                {
                    Toasts.ShowError(result.ToMessage());
                }

                if (held > 0)
                {
                    Toasts.ShowInfo(Held(held));
                }

                // The rows we sent, not the whole selection — a bill held back
                // for being mid-write stays checked, so the second click the
                // message asks for still has something to act on.
                foreach (var bill in deletable)
                {
                    _selectedIds.Remove(bill.Id);
                }

                // The reload is what removes the rows from the page. Nothing is
                // deleted optimistically here: unlike a paid toggle, there is no
                // putting the row back if the write is refused.
                AfterWrite();
            }
            finally
            {
                foreach (var bill in deletable)
                {
                    _busyIds.Remove(bill.Id);
                }

                _isBulkWriting = false;
            }
        }

        // -- Controls -----------------------------------------------------------

        private Task SetFilterAsync(BillStatus filter)
        {
            if (_filter == filter)
            {
                return Task.CompletedTask;
            }

            _filter = filter;

            return LoadBillsAsync();
        }

        /// <summary>
        /// Waits out <see cref="SearchDebounce"/> before asking the server, and
        /// abandons the wait if another key arrives.
        /// </summary>
        private async Task OnSearchInputAsync(ChangeEventArgs e)
        {
            var next = e.Value?.ToString() ?? string.Empty;

            if (_searchText == next)
            {
                return;
            }

            _searchText = next;

            // Cancel first, then dispose: Cancel runs the delay's registration
            // synchronously, so by the time it returns there is nothing left
            // holding the source.
            _searchCts?.Cancel();
            _searchCts?.Dispose();

            var cts = new CancellationTokenSource();
            _searchCts = cts;

            try
            {
                await Task.Delay(SearchDebounce, cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Another key arrived; that keystroke owns the request now.
                return;
            }

            await LoadBillsAsync();
        }

        private Task ClearSearchAsync()
        {
            if (!HasSearch)
            {
                return Task.CompletedTask;
            }

            // No debounce on the way back to empty: pressing Clear is a decision,
            // not a keystroke on the way to one.
            _searchCts?.Cancel();
            _searchText = string.Empty;

            return LoadBillsAsync();
        }

        // -- Loading ------------------------------------------------------------

        protected override async Task OnInitializedAsync()
        {
            BillEventService.OnBillsChanged += OnBillsChanged;
            SpaceState.OnSpaceChanged += OnSpaceChangedAsync;

            // Here rather than in OnParametersSet: this runs exactly once per
            // component instance, so a deep link cannot re-apply its filter — or
            // pop the form open again — on some later re-render while the user is
            // part-way through changing it.
            ApplyQueryFilter();

            if (OpenCreateForm)
            {
                OpenCreateModal();
            }

            await LoadBillsAsync();
        }

        /// <summary>
        /// Honours <c>?filter=overdue</c>. Case-insensitive because the link is
        /// written in a URL, and validated because anyone can type anything into
        /// one — an unrecognised value leaves the chip on All rather than
        /// throwing.
        /// </summary>
        private void ApplyQueryFilter()
        {
            if (Enum.TryParse<BillStatus>(FilterName, ignoreCase: true, out var status)
                && Enum.IsDefined(status))
            {
                _filter = status;
            }
        }

        public void Dispose()
        {
            _disposed = true;
            BillEventService.OnBillsChanged -= OnBillsChanged;
            SpaceState.OnSpaceChanged -= OnSpaceChangedAsync;

            _searchCts?.Cancel();
            _searchCts?.Dispose();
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

                _searchCts?.Cancel();
                _searchText = string.Empty;
                _selectedIds.Clear();
                _armedPaidId = null;
                _isCreating = false;
                _repeatTarget = null;
                _deleteTarget = null;
                _isConfirmingBulkDelete = false;
                _isSaving = false;
                _spaceGeneration++;

                await LoadBillsAsync();
            });
        }

        private void OnBillsChanged()
        {
            // Never `async void`: the handler is invoked from whatever thread
            // raised the event, and an unhandled exception there has no
            // SynchronizationContext to marshal it back to the circuit.
            _ = InvokeAsync(LoadBillsAsync);
        }

        /// <summary>
        /// Turns the current state of the page into one request. Deliberately the
        /// only place that happens, so the chips, the search box and the tally
        /// cannot end up describing different queries.
        /// </summary>
        private BillQuery BuildQuery() => new(
            Page: 1,
            PageSize: BillQuery.MaxPageSize,
            Search: _searchText,
            Status: _filter,
            // The groups re-sort within themselves anyway; asking the server for
            // due-date order means the cap keeps the soonest bills rather than an
            // arbitrary 500.
            Sort: BillSort.DueDate,
            Descending: false,
            From: null,
            To: null);

        /// <summary>
        /// Kept parameterless so the markup can still write
        /// <c>@onclick="LoadBillsAsync"</c> — an optional parameter would break
        /// the method-group conversion the event binding relies on.
        /// </summary>
        private async Task LoadBillsAsync()
        {
            var generation = ++_loadGeneration;

            _isLoading = true;
            _loadFailed = false;
            _today = DateTime.UtcNow.Date;

            // The rows underneath an armed pill are about to be replaced, so the
            // question it is asking may no longer be about the bill it was asked
            // of. A background refresh landing between someone's two clicks costs
            // them a third; the alternative costs them the wrong bill.
            _armedPaidId = null;

            StateHasChanged();

            try
            {
                // Concurrently: the two counts ask different questions from the
                // rows — every overdue bill and every bill, regardless of what is
                // filtered or searched — so neither can be derived from them, but
                // neither need wait for them either.
                var book = BillService.GetBookAsync(BuildQuery(), RowCap);
                var overdue = BillService.CountAsync(BillStatus.Overdue);
                var everything = BillService.CountAsync(BillStatus.All);

                await Task.WhenAll(book, overdue, everything);

                if (generation != _loadGeneration)
                {
                    return;
                }

                _book = book.Result;
                _overdueCount = overdue.Result;
                _billCount = everything.Result;

                // Drop anything that is no longer on screen — a different chip, a
                // narrower search, a deleted bill, or a row past the cap. The bar
                // reports a count and a total, and both would be lies if the set
                // could hold bills the page cannot show.
                //
                // Pruning rather than clearing outright, which is what the design
                // prototype did on every filter change: a selection that survives
                // narrowing the list is the more useful of the two, and pruning is
                // needed here anyway for deletes and the cap.
                _selectedIds.IntersectWith(_book.Bills.Where(b => !b.IsLockedByFormerMember).Select(b => b.Id));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // In Blazor Server an unhandled exception kills the circuit and
                // replaces the page with the yellow error bar — very likely on
                // first load if the blazor container outruns the api container.
                if (generation != _loadGeneration)
                {
                    return;
                }

                _book = BillBook.Empty;
                _overdueCount = 0;
                _billCount = 0;
                _selectedIds.Clear();
                _loadFailed = true;
                Toasts.ShowError("Could not load bills. Is the API running?");
            }
            finally
            {
                // A superseded load must not clear the spinner: the load that
                // replaced it is still running, and the page would flash from
                // dimmed to crisp and back.
                if (generation == _loadGeneration)
                {
                    _isLoading = false;
                    StateHasChanged();
                }
            }
        }

        /// <summary>A card payment is stored with the category Other, so ticking
        /// the box must not leave an earlier choice behind the disabled
        /// select, and a card payment can't also be charged to a card.</summary>
        private void ResetCategoryForCardPayment()
        {
            if (_formBill.IsCardPayment)
            {
                _formBill.Category = SpendingCategory.Other;
                _formBill.ChargedToCard = false;
            }
        }

        // -- Writes -------------------------------------------------------------

        private void OnFormSplitChanged(List<string> ids) => _formBill.SplitUserIds = ids;

        private void OnFormRepeatChanged(RepeatSchedule? value)
        {
            _formRepeat = value;
            if (value is null)
            {
                _formPaysItself = false;
            }
        }

        private void OpenCreateModal()
        {
            // _today, not DateTime.Today: this is the date a reader is most
            // likely to submit untouched, and it goes to the API as it stands.
            // DateTime.Today is midnight *Local*, and UtcDateTime.Normalize
            // converts a Local kind rather than relabelling it — so on a host at
            // UTC+10 midnight local is 14:00 the day before, and a bill filed as
            // due today is stored as due yesterday. _today is already midnight
            // UTC, which Normalize hands straight back, and it is the same date
            // this page cuts its sections on. See the field for why it is UTC.
            _formBill = new Bill { DueDate = _today };
            _formRepeat = null;
            _formPaysItself = false;
            _formPaidByUserId = null;

            if (!SpaceState.IsPersonal)
            {
                var members = ActiveMembers;
                _formPaidByUserId = SpaceState.Me?.Id ?? members.FirstOrDefault()?.UserId;
                _formBill.SplitUserIds = members
                    .Select(m => m.UserId)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToList();
            }

            _isCreating = true;
        }

        private void OpenDeleteModal(Bill bill)
        {
            if (bill.IsLockedByFormerMember)
            {
                return;
            }

            _deleteTarget = bill;
        }

        private void CloseForm()
        {
            _isCreating = false;
            _isSaving = false;
        }

        private void CloseDelete()
        {
            _deleteTarget = null;
            _isSaving = false;
        }

        /// <summary>
        /// A click on a status pill. The first arms it, the second commits.
        /// <para>
        /// The pill shipped as a one-click toggle, which put an irreversible
        /// change of data behind a single click on what reads, in a row of cells
        /// that are all editable in place, like one more label. Nothing else on
        /// the page writes without a confirmation.
        /// </para>
        /// </summary>
        private Task TogglePaidAsync(Bill bill)
        {
            if (bill.IsLockedByFormerMember)
            {
                return Task.CompletedTask;
            }

            if (_armedPaidId != bill.Id)
            {
                _armedPaidId = bill.Id;
                return Task.CompletedTask;
            }

            _armedPaidId = null;
            return WritePaidAsync(bill);
        }

        /// <summary>
        /// Withdraws the armed pill without writing — Escape, or focus leaving it.
        /// </summary>
        private void DisarmPaid() => _armedPaidId = null;

        /// <summary>
        /// Marks a bill paid or unpaid straight from its row. Ticking a box is the
        /// most common thing anyone does on this page, and routing it through the
        /// edit modal meant opening a form, changing one checkbox, and submitting
        /// five fields back.
        /// </summary>
        private async Task WritePaidAsync(Bill bill)
        {
            // Add returns false if the id is already in the set, which is what
            // stops a double-click sending two writes.
            if (!_busyIds.Add(bill.Id))
            {
                return;
            }

            // Optimistic: flip now and put it back if the write fails. Sections is
            // computed per render, so the row moves to its new group immediately.
            bill.Paid = !bill.Paid;

            try
            {
                var result = await BillService.UpdateBillAsync(bill);

                if (!result.Success)
                {
                    bill.Paid = !bill.Paid;
                    Toasts.ShowError(result.ToMessage("update"));

                    // Our copy is stale (409) or the row is gone (404); either way
                    // what is on screen is wrong, so resync.
                    if (result.IsConflict || result.IsNotFound)
                    {
                        AfterWrite();
                    }

                    return;
                }

                Toasts.ShowSuccess(bill.Paid ? "Marked as paid" : "Marked as unpaid");

                // Not merely to refresh the Overview: the API increments Version
                // on every write, so the copy in this list is now stale and a
                // second toggle would 409 against it.
                AfterWrite();
            }
            finally
            {
                _busyIds.Remove(bill.Id);
            }
        }

        /// <summary>
        /// Saves one inline edit. The same optimistic shape as
        /// <see cref="WritePaidAsync"/>: apply it, write it, put it back if the
        /// server refuses.
        /// </summary>
        private async Task SaveEditAsync(BillEdit edit)
        {
            var bill = edit.Bill;

            // Guards a second edit landing on a bill that already has a write in
            // flight — the version in hand would be one behind by the time it
            // arrived, and the second write would 409 against our own first one.
            if (!_busyIds.Add(bill.Id))
            {
                return;
            }

            // The editable fields, kept so a refusal can be undone. Cheaper
            // and more honest than reloading: a failed write should leave the page
            // exactly as it was, not as the server last saw it.
            var payee = bill.PayeeName;
            var dueDate = bill.DueDate;
            var amount = bill.PaymentDue;
            var category = bill.Category;
            var isCardPayment = bill.IsCardPayment;
            var chargedToCard = bill.ChargedToCard;

            edit.Apply(bill);

            try
            {
                var result = await BillService.UpdateBillAsync(bill);

                if (!result.Success)
                {
                    bill.PayeeName = payee;
                    bill.DueDate = dueDate;
                    bill.PaymentDue = amount;
                    bill.Category = category;
                    bill.IsCardPayment = isCardPayment;
                    bill.ChargedToCard = chargedToCard;

                    Toasts.ShowError(result.ToMessage("update"));

                    if (result.IsConflict || result.IsNotFound)
                    {
                        AfterWrite();
                    }

                    return;
                }

                Toasts.ShowSuccess("Bill updated");

                // A due-date edit can move the row to another group, and every
                // write bumps Version — so the list has to come back either way.
                AfterWrite();
            }
            finally
            {
                _busyIds.Remove(bill.Id);
            }
        }

        private async Task SaveFormAsync()
        {
            if (_isSaving)
            {
                return;
            }

            _isSaving = true;

            try
            {
                if (!SpaceState.IsPersonal)
                {
                    _formBill.IsCardPayment = false;
                    _formBill.PaidByUserId = _formBill.Paid ? _formPaidByUserId : null;
                    if (_formBill.SplitUserIds is { Count: 0 })
                    {
                        _formBill.SplitUserIds = null;
                    }
                }
                else
                {
                    _formBill.PaidByUserId = null;
                    _formBill.SplitUserIds = null;
                }

                // A schedule starts a series with the bill, in the same write.
                _formBill.Repeat = _formRepeat is { } schedule
                    ? new BillRepeat
                    {
                        Unit = schedule.Unit,
                        Every = schedule.Every,
                        PaysItself = _formPaysItself,
                        PaidByUserId = !SpaceState.IsPersonal && _formPaysItself ? _formPaidByUserId : null,
                    }
                    : null;

                var result = await BillService.CreateBillAsync(_formBill);

                if (!result.Success)
                {
                    // The form stays open with the values intact, so a rejection
                    // costs a retry rather than the whole entry.
                    Toasts.ShowError(result.ToMessage("create"));
                    return;
                }

                Toasts.ShowSuccess("Bill created");
                CloseForm();
                AfterWrite();
            }
            finally
            {
                _isSaving = false;
            }
        }

        /// <summary>
        /// Saves a bill built from the quick-add reading, and reports back so the
        /// box knows whether to empty itself.
        /// </summary>
        private async Task<bool> AddQuickBillAsync(Bill bill)
        {
            var result = await BillService.CreateBillAsync(bill);

            if (!result.Success)
            {
                // The typed line stays where it is. A refusal should cost a
                // retry, not the sentence.
                Toasts.ShowError(result.ToMessage("create"));
                return false;
            }

            // Named rather than generic: the box is emptying, so the toast is the
            // only confirmation of what went in.
            Toasts.ShowSuccess($"Added {bill.PayeeName}");
            AfterWrite();
            return true;
        }

        private async Task ConfirmDeleteAsync()
        {
            if (_deleteTarget is not { } bill || _isSaving)
            {
                return;
            }

            _isSaving = true;

            try
            {
                var result = await BillService.DeleteBillAsync(bill.Id);

                if (!result.Success)
                {
                    Toasts.ShowError(result.ToMessage("delete"));

                    if (result.IsNotFound || result.IsConflict)
                    {
                        CloseDelete();
                        AfterWrite();
                    }

                    return;
                }

                Toasts.ShowSuccess("Bill deleted");
                CloseDelete();
                AfterWrite();
            }
            finally
            {
                _isSaving = false;
            }
        }

        private void OpenRepeat(Bill bill) => _repeatTarget = bill;

        private void CloseRepeat()
        {
            _repeatTarget = null;
            _isSaving = false;
        }

        /// <summary>
        /// Saves the bill options sheet in up to two writes: the bill's own PUT
        /// (card flag and/or space move), then the schedule through PUT
        /// /{id}/repeat — one is the bill's and the other its series'. A move
        /// is non-repeating only, so it returns after the PUT. Either way the
        /// sheet closes and the list reloads, so nothing on screen is stale.
        /// </summary>
        private async Task SaveRepeatAsync(RepeatChoice choice)
        {
            if (_repeatTarget is not { } bill || _isSaving)
            {
                return;
            }

            _isSaving = true;

            try
            {
                var movingSpace = choice.TargetSpaceId is { } targetId
                    && targetId != SpaceState.ActiveSpaceId
                    ? SpaceState.Spaces.FirstOrDefault(s => s.Id == targetId)
                    : null;

                var splitChanged = !SpaceState.IsPersonal
                    && !bill.IsLockedByFormerMember
                    && movingSpace is null
                    && choice.SplitUserIds is { Count: > 0 }
                    && !SameUserSet(bill.SplitUserIds, choice.SplitUserIds);

                var billPayerChanged = !SpaceState.IsPersonal
                    && !bill.IsLockedByFormerMember
                    && movingSpace is null
                    && bill.Paid
                    && !string.IsNullOrWhiteSpace(choice.BillPaidByUserId)
                    && !string.Equals(bill.PaidByUserId, choice.BillPaidByUserId, StringComparison.Ordinal);

                var needsPut = choice.ChargedToCard != bill.ChargedToCard
                    || movingSpace is not null
                    || splitChanged
                    || billPayerChanged;

                if (needsPut)
                {
                    // The list's own bill is what gets sent, so a refused write
                    // puts the fields back: the reload below cannot be relied on
                    // to, because it fails too when the API is unreachable, and
                    // the next inline edit of the row would save them.
                    var chargedToCard = bill.ChargedToCard;
                    var previousSplits = bill.SplitUserIds;
                    var previousPayer = bill.PaidByUserId;

                    bill.ChargedToCard = choice.ChargedToCard;
                    if (splitChanged)
                    {
                        bill.SplitUserIds = choice.SplitUserIds!.ToList();
                    }
                    if (billPayerChanged)
                    {
                        bill.PaidByUserId = choice.BillPaidByUserId;
                    }
                    bill.TargetSpaceId = movingSpace?.Id;

                    var updated = await BillService.UpdateBillAsync(bill);
                    bill.TargetSpaceId = null;

                    if (!updated.Success)
                    {
                        bill.ChargedToCard = chargedToCard;
                        bill.SplitUserIds = previousSplits;
                        bill.PaidByUserId = previousPayer;
                        Toasts.ShowError(updated.ToMessage("update"));
                        return;
                    }

                    if (movingSpace is not null)
                    {
                        Toasts.ShowSuccess($"Moved to {movingSpace.Name}");
                        return;
                    }
                }

                var repeatPaidBy = !SpaceState.IsPersonal && choice.PaysItself
                    ? choice.PaidByUserId
                    : null;

                if (choice.Schedule is { } schedule
                    && RepeatChanged(bill.Repeat, schedule, choice.PaysItself, repeatPaidBy))
                {
                    var repeated = await BillService.SetRepeatAsync(bill.Id, new RepeatRequest
                    {
                        Unit = schedule.Unit,
                        Every = schedule.Every,
                        PaysItself = choice.PaysItself,
                        PaidByUserId = repeatPaidBy,
                        Version = bill.Repeat?.Version,
                    });

                    if (!repeated.Success)
                    {
                        Toasts.ShowError(repeated.ToMessage("save"));
                        return;
                    }

                    Toasts.ShowSuccess($"{bill.PayeeName} repeats {schedule.Describe()}.");
                }
                else
                {
                    Toasts.ShowSuccess("Bill updated");
                }
            }
            finally
            {
                CloseRepeat();
                AfterWrite();
            }
        }

        private static bool RepeatChanged(
            BillRepeat? current,
            RepeatSchedule schedule,
            bool paysItself,
            string? paidByUserId) =>
            current is null
            || current.Schedule() != schedule
            || current.PaysItself != paysItself
            || (paysItself
                && !string.IsNullOrWhiteSpace(paidByUserId)
                && !string.Equals(current.PaidByUserId, paidByUserId, StringComparison.Ordinal));

        private static bool SameUserSet(IReadOnlyCollection<string>? left, IReadOnlyCollection<string>? right)
        {
            var a = left is null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(left, StringComparer.Ordinal);
            var b = right is null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(right, StringComparer.Ordinal);
            return a.SetEquals(b);
        }

        private async Task StopRepeatAsync()
        {
            if (_repeatTarget is not { } bill || _isSaving)
            {
                return;
            }

            _isSaving = true;

            try
            {
                var result = await BillService.StopRepeatAsync(bill.Id);

                if (result.Success)
                {
                    Toasts.ShowSuccess($"{bill.PayeeName} no longer repeats.");
                }
                else
                {
                    Toasts.ShowError(result.ToMessage("update"));
                }
            }
            finally
            {
                CloseRepeat();
                AfterWrite();
            }
        }

        private void AfterWrite()
        {
            // Publishing is enough: this page subscribes too, so the Overview
            // recomputes and this list reloads from the one notification — no
            // double fetch. Scoped per circuit, so it never reaches another
            // connected browser.
            BillEventService.NotifyBillsChanged();
        }
    }
}
