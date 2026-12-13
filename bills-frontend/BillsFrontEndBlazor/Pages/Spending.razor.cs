using System.Globalization;
using BillsFrontEndBlazor.Models;
using BillsFrontEndBlazor.Services;
using BillsMinimalApi.Contracts;
using BillsFrontEndBlazor.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace BillsFrontEndBlazor.Pages
{
    /// <summary>
    /// Everything spent, a month at a time — or, while the search box has text,
    /// every month at once. Built for a phone first.
    /// </summary>
    public partial class Spending : IDisposable
    {
        /// <summary>The same pause the Bills page's search waits for.</summary>
        private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(300);

        [Inject]
        public ExpenseService Expenses { get; set; } = default!;

        [Inject]
        public ToastService Toasts { get; set; } = default!;

        [Inject]
        public SpaceState SpaceState { get; set; } = default!;

        /// <summary>UTC, as the API reckons it — see Bills.razor.cs's _today.</summary>
        private DateTime _today = DateTime.UtcNow.Date;

        /// <summary>The first of the month on screen, midnight UTC.</summary>
        private DateTime _month = ExpenseQuery.MonthOf(DateTime.UtcNow);

        private string _searchText = string.Empty;
        private bool _pendingOnly;
        private SpendingCategory? _category;

        private CappedList<Expense> _list = new();
        private ExpenseSummary _summary = new();
        private bool _isLoading = true;
        private bool _loadFailed;

        /// <summary>Which load is current — see Bills.razor.cs.</summary>
        private int _loadGeneration;
        private bool _disposed;

        private CancellationTokenSource? _searchCts;

        private readonly HashSet<long> _selectedIds = new();
        private readonly HashSet<long> _expandedIds = new();
        private readonly HashSet<long> _busyIds = new();
        private long? _armedPaidId;
        private bool _isBulkWriting;
        private bool _isConfirmingBulkDelete;

        /// <summary>The expense in the form, or null when the form is shut.</summary>
        private Expense? _form;
        private bool _formIsNew;

        /// <summary>The form is for an expense a bill recorded: date only.</summary>
        private bool _formFromBill;
        private bool _isSaving;

        /// <summary>The scan sheet. Always rendered, so never null once the
        /// page is on screen.</summary>
        private ReceiptScanSheet? _scanSheet;

        /// <summary>Changing it replaces the Scan receipt file input, which is
        /// the only way to empty one — see ReceiptScanSheet.</summary>
        private int _scanInputKey;

        /// <summary>The photos behind the form, when it was filled from a
        /// scan. They are stored once the expense has an id to store them on.</summary>
        private IReadOnlyList<ScannedPhoto>? _formPhotos;

        /// <summary>What was read from <see cref="_formPhotos"/>.</summary>
        private ReceiptReading? _formReading;

        private QuotaError? _formQuotaError;
        private string? _formQuotaLead;
        private bool _formExpenseSavedWithoutPhotos;

        /// <summary>Scanned receipts whose expense was saved but whose photos
        /// were not stored, kept until they are or until they are discarded.</summary>
        private readonly List<PendingUpload> _pendingUploads = new();

        private bool _isRetryingUpload;

        /// <summary>The import sheet is open.</summary>
        private bool _isImporting;

        private sealed record PendingUpload(
            long ExpenseId,
            string Merchant,
            IReadOnlyList<ScannedPhoto> Photos,
            long? SpaceId,
            QuotaError? Quota = null);

        private sealed record PhotoStoreOutcome(bool Stored, QuotaError? Quota);

        private IReadOnlyList<SpaceMemberDto> ActiveMembers =>
            SpaceState.Active?.Members ?? (IReadOnlyList<SpaceMemberDto>)Array.Empty<SpaceMemberDto>();

        private IEnumerable<PendingUpload> VisiblePendingUploads =>
            _pendingUploads.Where(u => u.SpaceId == SpaceState.ActiveSpaceId);

        private sealed record ExpenseSection(DateTime Month, string Title, List<Expense> Expenses, decimal Total);

        private bool IsSearching => !string.IsNullOrWhiteSpace(_searchText);

        private bool IsCurrentMonth => _month >= ExpenseQuery.MonthOf(_today);

        private string MonthTitle => _month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

        private bool HasRows => _list.Items.Count > 0;

        /// <summary>One section in month mode; one per month in search mode.</summary>
        private IEnumerable<ExpenseSection> Sections => _list.Items
            .GroupBy(e => ExpenseQuery.MonthOf(e.Date ?? _today))
            .OrderByDescending(g => g.Key)
            .Select(g => new ExpenseSection(
                g.Key,
                g.Key.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
                g.ToList(),
                g.Sum(e => e.Total)));

        private IEnumerable<Expense> SelectedExpenses => _list.Items.Where(e => _selectedIds.Contains(e.Id));

        private int SelectedCount => _selectedIds.Count;

        private decimal SelectedTotal => SelectedExpenses.Sum(e => e.Total);

        private int PayableCount => SelectedExpenses.Count(e => !e.Paid);

        private string EmptyText =>
            IsSearching ? $"Nothing matches “{_searchText.Trim()}”."
            : _pendingOnly || _category is not null ? $"Nothing in {MonthTitle} matches the filter."
            : $"Nothing recorded for {MonthTitle} yet. Add an expense to get started.";

        protected override async Task OnInitializedAsync()
        {
            SpaceState.OnSpaceChanged += OnSpaceChangedAsync;
            await LoadAsync();
        }

        public void Dispose()
        {
            _disposed = true;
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
                _expandedIds.Clear();
                _armedPaidId = null;
                _isImporting = false;
                _isConfirmingBulkDelete = false;
                CloseForm();

                await LoadAsync();
            });
        }

        private ExpenseQuery BuildQuery() =>
            new(_month, IsSearching ? _searchText.Trim() : null, _category, _pendingOnly);

        private async Task LoadAsync()
        {
            var generation = ++_loadGeneration;

            _isLoading = true;
            _loadFailed = false;
            _today = DateTime.UtcNow.Date;

            // The rows under an armed pill are about to be replaced.
            _armedPaidId = null;

            StateHasChanged();

            try
            {
                var list = Expenses.GetExpensesAsync(BuildQuery());
                var summary = Expenses.GetSummaryAsync(_month);

                await Task.WhenAll(list, summary);

                if (generation != _loadGeneration)
                {
                    return;
                }

                _list = list.Result;
                _summary = summary.Result;

                // The bar's count and total would be lies if the set held rows
                // the page is no longer showing.
                _selectedIds.IntersectWith(_list.Items
                    .Where(e => !e.IsFromBill && !e.IsLockedByFormerMember)
                    .Select(e => e.Id));
                _expandedIds.IntersectWith(_list.Items.Select(e => e.Id));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (generation != _loadGeneration)
                {
                    return;
                }

                _list = new CappedList<Expense>();
                _summary = new ExpenseSummary();
                _selectedIds.Clear();
                _loadFailed = true;
                Toasts.ShowError("Could not load spending. Is the API running?");
            }
            finally
            {
                if (generation == _loadGeneration)
                {
                    _isLoading = false;
                    StateHasChanged();
                }
            }
        }

        // -- Month, search and filters -------------------------------------------

        private Task ShowPreviousMonthAsync()
        {
            _month = _month.AddMonths(-1);
            return LoadAsync();
        }

        private Task ShowNextMonthAsync()
        {
            if (IsCurrentMonth)
            {
                return Task.CompletedTask;
            }

            _month = _month.AddMonths(1);
            return LoadAsync();
        }

        private Task SetPendingOnlyAsync(bool pendingOnly)
        {
            if (_pendingOnly == pendingOnly)
            {
                return Task.CompletedTask;
            }

            _pendingOnly = pendingOnly;
            return LoadAsync();
        }

        private Task OnCategoryChangedAsync(ChangeEventArgs e)
        {
            _category = SpendingCategories.TryParse(e.Value?.ToString(), out var category) ? category : null;
            return LoadAsync();
        }

        private async Task OnSearchInputAsync(ChangeEventArgs e)
        {
            _searchText = e.Value?.ToString() ?? string.Empty;

            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;

            try
            {
                await Task.Delay(SearchDebounce, token);
            }
            catch (TaskCanceledException)
            {
                return;
            }

            await LoadAsync();
        }

        private Task ClearSearchAsync()
        {
            _searchCts?.Cancel();
            _searchText = string.Empty;
            return LoadAsync();
        }

        // -- Rows -------------------------------------------------------------------

        private void ToggleExpanded(Expense expense)
        {
            DisarmPaid();

            if (!_expandedIds.Remove(expense.Id))
            {
                _expandedIds.Add(expense.Id);
            }
        }

        private void ToggleSelected(Expense expense)
        {
            DisarmPaid();

            if (expense.IsFromBill || expense.IsLockedByFormerMember)
            {
                return;
            }

            if (!_selectedIds.Remove(expense.Id))
            {
                _selectedIds.Add(expense.Id);
            }
        }

        private void ClearSelection()
        {
            DisarmPaid();
            _selectedIds.Clear();
        }

        /// <summary>The first tap arms the pill ("Paid?"), the second commits —
        /// the bill pill's two-step.</summary>
        private Task OnPendingPillAsync(Expense expense)
        {
            if (_armedPaidId != expense.Id)
            {
                _armedPaidId = expense.Id;
                return Task.CompletedTask;
            }

            _armedPaidId = null;
            return MarkOnePaidAsync(expense);
        }

        /// <summary>
        /// Also called at the start of every other tap on the page: iOS Safari
        /// does not focus a button on tap, so the pill's @onblur never fires
        /// there and an armed pill would stay armed.
        /// </summary>
        private void DisarmPaid() => _armedPaidId = null;

        private async Task MarkOnePaidAsync(Expense expense)
        {
            if (!_busyIds.Add(expense.Id))
            {
                return;
            }

            try
            {
                var result = await Expenses.MarkPaidAsync(new[] { expense.Id });

                if (result.Success)
                {
                    Toasts.ShowSuccess("Marked as paid");
                }
                else
                {
                    Toasts.ShowError(result.ToMessage());
                }
            }
            finally
            {
                _busyIds.Remove(expense.Id);
            }

            await LoadAsync();
        }

        private async Task MarkSelectedPaidAsync()
        {
            DisarmPaid();

            if (_isBulkWriting)
            {
                return;
            }

            var ids = SelectedExpenses.Where(e => !e.Paid).Select(e => e.Id).ToList();

            if (ids.Count == 0)
            {
                return;
            }

            _isBulkWriting = true;

            try
            {
                var result = await Expenses.MarkPaidAsync(ids);

                if (result.Success)
                {
                    Toasts.ShowSuccess(result.ToMessage());
                    _selectedIds.Clear();
                }
                else
                {
                    Toasts.ShowError(result.ToMessage());
                }
            }
            finally
            {
                _isBulkWriting = false;
            }

            await LoadAsync();
        }

        private void OpenBulkDelete()
        {
            DisarmPaid();
            _isConfirmingBulkDelete = true;
        }

        private void CloseBulkDelete() => _isConfirmingBulkDelete = false;

        private async Task DeleteSelectedAsync()
        {
            if (_isBulkWriting)
            {
                return;
            }

            var ids = _selectedIds.ToList();
            _isBulkWriting = true;

            try
            {
                var result = await Expenses.DeleteManyAsync(ids);

                if (result.Success)
                {
                    Toasts.ShowSuccess(result.ToMessage());
                }
                else
                {
                    Toasts.ShowError(result.ToMessage());
                }

                _selectedIds.Clear();
                _isConfirmingBulkDelete = false;
            }
            finally
            {
                _isBulkWriting = false;
            }

            await LoadAsync();
        }

        // -- Form ---------------------------------------------------------------------

        private void OpenNew()
        {
            DisarmPaid();

            // _today is midnight UTC, which the API's Normalize hands straight
            // back — DateTime.Today would be local midnight and could land on
            // yesterday. See Bills.razor.cs's OpenCreateModal.
            _form = new Expense { Date = _today, Paid = true };
            ApplyNewSharedDefaults(_form);
            _formIsNew = true;
            _formFromBill = false;
            _formPhotos = null;
            _formReading = null;
            _formQuotaError = null;
            _formQuotaLead = null;
            _formExpenseSavedWithoutPhotos = false;
        }

        // -- Importing ----------------------------------------------------------------

        private void OpenImport()
        {
            DisarmPaid();
            _isImporting = true;
        }

        /// <summary>Closes the sheet and reloads. Closing during Import cancels
        /// the request, but the API may already have saved it, and the page
        /// should show what it holds. Import is idempotent, so nothing doubles.</summary>
        private async Task CloseImport()
        {
            _isImporting = false;
            await LoadAsync();
        }

        /// <summary>Closes the sheet, says what the import did, and reloads the
        /// page, which now holds the added rows.</summary>
        private async Task OnImportedAsync(ImportOutcome outcome)
        {
            _isImporting = false;
            Toasts.ShowSuccess(outcome.Describe());
            await LoadAsync();
        }

        // -- Scanning -----------------------------------------------------------------

        private async Task OnScanFilesChosenAsync(InputFileChangeEventArgs e)
        {
            DisarmPaid();

            if (_scanSheet is not null)
            {
                await _scanSheet.AddFilesAsync(e);
            }

            _scanInputKey++;
        }

        /// <summary>
        /// The add-expense form, filled from a reading. A value the model could
        /// not read is left as a new expense has it — today, no store, no
        /// total, Other — and when nothing was read at all the form is simply
        /// empty, with the photos and the reason above it. Paid is ticked: a
        /// receipt in hand is money already gone.
        /// </summary>
        private void OpenScanned(ReceiptScan scan)
        {
            DisarmPaid();

            var reading = scan.Reading;

            _form = new Expense
            {
                Merchant = reading.Merchant ?? string.Empty,
                Date = reading.Date ?? _today,
                Total = reading.Total ?? 0m,
                Category = reading.Category,
                Paid = true,
                Items = reading.Items
                    .Select(i => new ExpenseItem { Name = i.Name, Amount = i.Amount })
                    .ToList(),
            };
            ApplyNewSharedDefaults(_form);

            _formIsNew = true;
            _formFromBill = false;
            _formPhotos = scan.Photos;
            _formReading = reading;
            _formQuotaError = null;
            _formQuotaLead = null;
            _formExpenseSavedWithoutPhotos = false;
        }

        /// <summary>
        /// Stores a scanned receipt's photos on the expense just created from
        /// it. On non-quota failure the expense stays and the photos stay in
        /// memory, in a notice with Try again. Returns whether they were stored
        /// and any 402 quota refusal.
        /// </summary>
        private async Task<PhotoStoreOutcome> TryStorePhotosAsync(
            long? expenseId,
            string merchant,
            IReadOnlyList<ScannedPhoto> photos,
            long? spaceId = null)
        {
            if (expenseId is { } id)
            {
                var result = await Expenses.UploadPhotosAsync(id, photos, spaceId);

                if (result.Success)
                {
                    return new PhotoStoreOutcome(true, null);
                }

                if (result.Quota is { } quota)
                {
                    return new PhotoStoreOutcome(false, quota);
                }

                _pendingUploads.Add(new PendingUpload(id, merchant, photos, spaceId ?? SpaceState.ActiveSpaceId));
            }

            Toasts.ShowError("Saved, but the photos couldn't be stored");
            return new PhotoStoreOutcome(false, null);
        }

        /// <summary>The upload only: the expense is already saved.</summary>
        private async Task RetryUploadAsync(PendingUpload pending)
        {
            if (_isRetryingUpload)
            {
                return;
            }

            _isRetryingUpload = true;

            try
            {
                var result = await Expenses.UploadPhotosAsync(pending.ExpenseId, pending.Photos, pending.SpaceId);

                if (result.Success)
                {
                    _pendingUploads.Remove(pending);
                    Toasts.ShowSuccess($"Photos stored with {pending.Merchant}");
                    await LoadAsync();
                }
                else if (result.IsNotFound)
                {
                    // Deleted since. There is nothing left to put them on.
                    _pendingUploads.Remove(pending);
                    Toasts.ShowError("That expense no longer exists, so its photos were dropped.");
                }
                else if (result.Quota is { } quota)
                {
                    var index = _pendingUploads.IndexOf(pending);
                    if (index >= 0)
                    {
                        _pendingUploads[index] = pending with { Quota = quota };
                    }
                }
                else
                {
                    Toasts.ShowError("The photos still couldn't be stored. Is the API running?");
                }
            }
            finally
            {
                _isRetryingUpload = false;
            }
        }

        // A void method rather than an inline List.Remove — see ExpenseForm's RemoveItem.
        private void DiscardUpload(PendingUpload pending) => _pendingUploads.Remove(pending);

        private async Task DeleteFormPhotoAsync(long photoId)
        {
            if (_form is not { } form || _isSaving)
            {
                return;
            }

            _isSaving = true;

            try
            {
                var result = await Expenses.DeletePhotoAsync(photoId);

                // Already gone is the state the tap asked for.
                if (result.Success || result.IsNotFound)
                {
                    form.PhotoIds = form.PhotoIds.Where(id => id != photoId).ToArray();
                    _formQuotaError = null;
                    _formQuotaLead = null;

                    // The row behind the form, so its receipt icon is right
                    // without a reload. Deleting a photo does not touch the
                    // expense's version, so the form can still be saved.
                    if (_list.Items.FirstOrDefault(e => e.Id == form.Id) is { } row)
                    {
                        row.PhotoIds = form.PhotoIds.ToArray();
                    }

                    Toasts.ShowSuccess("Photo deleted");
                    return;
                }

                Toasts.ShowError(result.Status == System.Net.HttpStatusCode.Unauthorized
                    ? "Your session has expired. Reload the page to sign in again."
                    : "Could not delete the photo. Is the API running?");
            }
            finally
            {
                _isSaving = false;
            }
        }

        private void OpenEdit(Expense expense)
        {
            DisarmPaid();

            _form = expense.Copy();
            _formIsNew = false;
            _formPhotos = null;
            _formReading = null;
            _formQuotaError = null;
            _formQuotaLead = null;
            _formExpenseSavedWithoutPhotos = false;

            // A bill's expense follows the bill: the form offers its date only.
            _formFromBill = expense.IsFromBill;
        }

        private void CancelForm()
        {
            if (_formExpenseSavedWithoutPhotos
                && _form is { Id: > 0 } saved
                && _formPhotos is { Count: > 0 } pendingPhotos)
            {
                _pendingUploads.Add(new PendingUpload(
                    saved.Id,
                    saved.Merchant,
                    pendingPhotos,
                    SpaceState.ActiveSpaceId,
                    _formQuotaError));
            }

            CloseForm();
        }

        private void CloseForm()
        {
            _form = null;
            _formFromBill = false;
            _formPhotos = null;
            _formReading = null;
            _formQuotaError = null;
            _formQuotaLead = null;
            _formExpenseSavedWithoutPhotos = false;
            _isSaving = false;
        }

        private async Task SaveFormAsync()
        {
            if (_form is not { } form || _isSaving)
            {
                return;
            }

            _isSaving = true;
            _formQuotaError = null;
            _formQuotaLead = null;

            try
            {
                var fromBill = _formFromBill;
                var wasNew = _formIsNew;
                var hadPendingPhotos = _formPhotos is { Count: > 0 } && (wasNew || _formExpenseSavedWithoutPhotos);

                var result = wasNew
                    ? await Expenses.CreateAsync(form)
                    : fromBill
                        ? await Expenses.ChangeDateAsync(form)
                        : await Expenses.UpdateAsync(form);

                if (result.Success)
                {
                    var movedSpace = !wasNew && !fromBill
                        && form.TargetSpaceId is { } targetId
                        && targetId != SpaceState.ActiveSpaceId
                        ? SpaceState.Spaces.FirstOrDefault(s => s.Id == targetId)
                        : null;

                    if (movedSpace is not null && !hadPendingPhotos)
                    {
                        Toasts.ShowSuccess($"Moved to {movedSpace.Name}");
                        CloseForm();
                        await LoadAsync();
                        return;
                    }

                    // An expense saved into another month would vanish from the
                    // page: follow it there, and say so.
                    var movedTo = movedSpace is null ? MonthToFollow(form) : null;

                    if (movedTo is { } month)
                    {
                        _month = month;
                    }

                    var monthName = movedTo?.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

                    // Save, then upload: the photos need the expense's id. If
                    // photo storage hits the plan cap (402), keep the saved
                    // expense in edit mode so the inline quota notice and
                    // Upgrade to Pro link stay visible inside the form; on
                    // transient upload failure, fall back to the page's retry
                    // notice.
                    var photosStored = true;
                    if (hadPendingPhotos && _formPhotos is { Count: > 0 } photos)
                    {
                        var targetExpenseId = wasNew ? result.CreatedId : form.Id;
                        var uploadSpaceId = movedSpace?.Id;
                        var outcome = await TryStorePhotosAsync(targetExpenseId, form.Merchant, photos, uploadSpaceId);
                        photosStored = outcome.Stored;

                        if (!outcome.Stored && outcome.Quota is { } photoQuota)
                        {
                            if (movedSpace is null && targetExpenseId is { } savedId)
                            {
                                var fresh = await Expenses.GetExpenseAsync(savedId);
                                if (fresh is not null)
                                {
                                    _form = fresh;
                                    _formIsNew = false;
                                    _formExpenseSavedWithoutPhotos = true;
                                    _formQuotaError = photoQuota;
                                    _formQuotaLead = "Expense saved, but its photos couldn't be stored.";
                                    await LoadAsync();
                                    return;
                                }
                            }

                            if (targetExpenseId is { } pendingId)
                            {
                                _pendingUploads.Add(new PendingUpload(
                                    pendingId,
                                    form.Merchant,
                                    photos,
                                    uploadSpaceId ?? SpaceState.ActiveSpaceId,
                                    photoQuota));
                            }
                            else
                            {
                                Toasts.ShowError(photoQuota.Message);
                            }

                            CloseForm();
                            await LoadAsync();
                            return;
                        }
                    }

                    if (photosStored)
                    {
                        Toasts.ShowSuccess(movedSpace is not null
                            ? $"Moved to {movedSpace.Name}"
                            : wasNew
                                ? monthName is null ? $"Added {form.Merchant}" : $"Added {form.Merchant} to {monthName}"
                                : fromBill
                                    ? monthName is null ? "Date changed" : $"Date changed — now in {monthName}"
                                    : monthName is null ? "Expense updated" : $"Expense moved to {monthName}");
                    }

                    CloseForm();
                    await LoadAsync();
                    return;
                }

                if (result.Quota is { } writeQuota)
                {
                    _formQuotaError = writeQuota;
                    return;
                }

                Toasts.ShowError(result.ToMessage(wasNew ? "add" : "save"));

                // Someone else changed it: show what it is now, so the next save
                // is made against the current version rather than failing again.
                if (result.IsConflict && !wasNew && await Expenses.GetExpenseAsync(form.Id) is { } freshExpense)
                {
                    _form = freshExpense;
                }

                if (result.IsNotFound)
                {
                    CloseForm();
                    await LoadAsync();
                }
            }
            finally
            {
                _isSaving = false;
            }
        }

        /// <summary>The month to switch to after saving this expense, or null
        /// when the page should stay where it is: in search mode (results span
        /// every month) or when the expense landed in the month on screen.</summary>
        private DateTime? MonthToFollow(Expense saved)
        {
            if (IsSearching || saved.Date is not { } date)
            {
                return null;
            }

            var month = ExpenseQuery.MonthOf(date);

            return month == _month ? null : month;
        }

        private void ApplyNewSharedDefaults(Expense expense)
        {
            if (SpaceState.IsPersonal)
            {
                return;
            }

            var members = ActiveMembers;
            expense.PaidByUserId = SpaceState.Me?.Id ?? members.FirstOrDefault()?.UserId;
            expense.SplitUserIds = members
                .Select(m => m.UserId)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();
        }

        private async Task DeleteFormExpenseAsync()
        {
            if (_form is not { } form || _isSaving || form.IsLockedByFormerMember)
            {
                return;
            }

            _isSaving = true;

            try
            {
                var result = await Expenses.DeleteAsync(form.Id);

                // Already gone is the state the click asked for.
                if (result.Success || result.IsNotFound)
                {
                    Toasts.ShowSuccess($"Deleted {form.Merchant}");
                    CloseForm();
                    await LoadAsync();
                    return;
                }

                Toasts.ShowError(result.ToMessage("delete"));

                if (result.IsConflict && await Expenses.GetExpenseAsync(form.Id) is { } fresh)
                {
                    _form = fresh;
                }
            }
            finally
            {
                _isSaving = false;
            }
        }
    }
}
