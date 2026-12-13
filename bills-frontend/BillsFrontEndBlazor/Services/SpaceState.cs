using BillsMinimalApi.Contracts;
using Microsoft.JSInterop;

namespace BillsFrontEndBlazor.Services
{
    /// <summary>
    /// Scoped per-circuit state for the signed-in user's profile and active
    /// space. Holds the space list, persists the selected space ID to
    /// <c>localStorage</c> via <c>window.billsSpaces</c>, and notifies pages when
    /// the active space changes.
    /// </summary>
    public sealed class SpaceState
    {
        private readonly SpaceService _service;
        private readonly SemaphoreSlim _gate = new(1, 1);

        private IReadOnlyList<SpaceDto> _spaces = Array.Empty<SpaceDto>();
        private bool _jsApplied;
        private volatile bool _isLoading;

        public SpaceState(SpaceService service)
        {
            _service = service;
        }

        public IReadOnlyList<SpaceDto> Spaces => _spaces;

        public SpaceDto? Active { get; private set; }

        public long? ActiveSpaceId => Active?.Id;

        public bool IsPersonal => Active?.IsPersonal ?? true;

        public MeDto? Me { get; private set; }

        public bool Loaded { get; private set; }

        public bool IsLoading => _isLoading;

        /// <summary>Raised when the active space switches or falls back to
        /// Personal, so pages reload their data for the new space.</summary>
        public event Func<Task>? OnSpaceChanged;

        /// <summary>Raised whenever any shell-visible state changes (initial
        /// load, space switch, rename, member list refresh, or display name
        /// update).</summary>
        public event Action? OnChanged;

        /// <summary>
        /// Loads the user's profile and space list once per circuit, then
        /// restores the remembered space from <c>localStorage</c> if it is still
        /// in <see cref="Spaces"/>, otherwise falling back cleanly to Personal.
        /// Concurrent calls wait on the same load instead of double-fetching.
        /// </summary>
        public async Task EnsureLoadedAsync(IJSRuntime? js = null)
        {
            var stateChanged = false;
            var spaceSwitched = false;
            var startedLoading = false;

            await _gate.WaitAsync();
            try
            {
                if (!Loaded)
                {
                    _isLoading = true;
                    startedLoading = true;
                    NotifyChanged();

                    var meTask = _service.GetMeAsync();
                    var spacesTask = _service.GetSpacesAsync();
                    await Task.WhenAll(meTask, spacesTask);

                    var meResult = meTask.Result;
                    if (meResult.Success && meResult.Value is not null)
                    {
                        Me = meResult.Value;
                        stateChanged = true;
                    }

                    var spacesResult = spacesTask.Result;
                    if (spacesResult.Success && spacesResult.Value is { Count: > 0 } list)
                    {
                        _spaces = list;
                        Active = FindPersonalOrFirst(list);
                        Loaded = true;
                        stateChanged = true;
                    }
                }

                if (Loaded && js is not null && !_jsApplied)
                {
                    _jsApplied = true;
                    var remembered = await ReadRememberedAsync(js);
                    if (remembered is { } rememberedId)
                    {
                        var match = _spaces.FirstOrDefault(s => s.Id == rememberedId);
                        if (match is not null)
                        {
                            if (Active?.Id != match.Id)
                            {
                                Active = match;
                                stateChanged = true;
                                spaceSwitched = true;
                            }
                        }
                        else
                        {
                            // The remembered space is gone or belongs to another
                            // account: fall back cleanly to Personal and overwrite
                            // the stale ID.
                            var personal = FindPersonalOrFirst(_spaces);
                            if (Active?.Id != personal?.Id)
                            {
                                Active = personal;
                                stateChanged = true;
                            }

                            await WriteRememberedAsync(js, personal?.Id);
                        }
                    }
                }
            }
            finally
            {
                if (startedLoading)
                {
                    _isLoading = false;
                    stateChanged = true;
                }

                _gate.Release();
            }

            if (stateChanged)
            {
                NotifyChanged();
            }

            if (spaceSwitched)
            {
                await NotifySpaceChangedAsync();
            }
        }

        /// <summary>Switches the active space, persists the choice to
        /// <c>localStorage</c>, and notifies subscribers.</summary>
        public async Task SelectAsync(long spaceId, IJSRuntime? js = null)
        {
            var switched = false;

            await _gate.WaitAsync();
            try
            {
                var match = _spaces.FirstOrDefault(s => s.Id == spaceId);
                if (match is null)
                {
                    return;
                }

                if (Active?.Id != match.Id)
                {
                    Active = match;
                    switched = true;
                }

                if (js is not null)
                {
                    _jsApplied = true;
                    await WriteRememberedAsync(js, match.Id);
                }
            }
            finally
            {
                _gate.Release();
            }

            if (switched)
            {
                NotifyChanged();
                await NotifySpaceChangedAsync();
            }
        }

        /// <summary>
        /// Re-fetches the user's profile and spaces. Keeps the current active
        /// space updated with its latest name, version, and members; if it is no
        /// longer in <see cref="Spaces"/> (e.g. after leaving), falls back to
        /// Personal, updates <c>localStorage</c>, and raises
        /// <see cref="OnSpaceChanged"/>.
        /// </summary>
        public async Task RefreshAsync(IJSRuntime? js = null)
        {
            var stateChanged = false;
            var spaceSwitched = false;

            await _gate.WaitAsync();
            try
            {
                var meTask = _service.GetMeAsync();
                var spacesTask = _service.GetSpacesAsync();
                await Task.WhenAll(meTask, spacesTask);

                var meResult = meTask.Result;
                if (meResult.Success && meResult.Value is not null)
                {
                    Me = meResult.Value;
                    stateChanged = true;
                }

                var spacesResult = spacesTask.Result;
                if (spacesResult.Success && spacesResult.Value is { Count: > 0 } list)
                {
                    var previousId = Active?.Id;
                    _spaces = list;
                    Loaded = true;
                    stateChanged = true;

                    var updatedActive = previousId is { } id
                        ? list.FirstOrDefault(s => s.Id == id)
                        : null;

                    if (updatedActive is not null)
                    {
                        Active = updatedActive;
                    }
                    else
                    {
                        Active = FindPersonalOrFirst(list);
                        if (previousId is not null && Active?.Id != previousId)
                        {
                            spaceSwitched = true;
                            if (js is not null)
                            {
                                await WriteRememberedAsync(js, Active?.Id);
                            }
                        }
                    }
                }
            }
            finally
            {
                _gate.Release();
            }

            if (stateChanged)
            {
                NotifyChanged();
            }

            if (spaceSwitched)
            {
                await NotifySpaceChangedAsync();
            }
        }

        private static SpaceDto? FindPersonalOrFirst(IReadOnlyList<SpaceDto> spaces) =>
            spaces.FirstOrDefault(s => s.IsPersonal) ?? spaces.FirstOrDefault();

        /// <summary>
        /// Re-fetches <c>GET /auth/me</c> (for example after completing Stripe
        /// Checkout) so <see cref="Me"/> reflects the latest effective plan, and
        /// notifies shell subscribers via <see cref="OnChanged"/>.
        /// </summary>
        public async Task RefreshMeAsync(CancellationToken ct = default)
        {
            var stateChanged = false;

            await _gate.WaitAsync(ct);
            try
            {
                var meResult = await _service.GetMeAsync(ct);
                if (meResult.Success && meResult.Value is not null)
                {
                    Me = meResult.Value;
                    stateChanged = true;
                }
            }
            finally
            {
                _gate.Release();
            }

            if (stateChanged)
            {
                NotifyChanged();
            }
        }

        private static async Task<long?> ReadRememberedAsync(IJSRuntime js)
        {
            try
            {
                return await js.InvokeAsync<long?>("billsSpaces.read");
            }
            catch (Exception ex) when (ex is JSException or InvalidOperationException or TaskCanceledException)
            {
                return null;
            }
        }

        private static async Task WriteRememberedAsync(IJSRuntime js, long? spaceId)
        {
            try
            {
                await js.InvokeVoidAsync("billsSpaces.write", spaceId);
            }
            catch (Exception ex) when (ex is JSException or InvalidOperationException or TaskCanceledException)
            {
                // Storage unavailable or circuit disconnecting; keep going.
            }
        }

        private void NotifyChanged() => OnChanged?.Invoke();

        private async Task NotifySpaceChangedAsync()
        {
            var handler = OnSpaceChanged;
            if (handler is null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList().Cast<Func<Task>>())
            {
                await subscriber();
            }
        }
    }
}
