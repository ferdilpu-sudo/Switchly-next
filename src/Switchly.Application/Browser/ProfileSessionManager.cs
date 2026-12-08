using Switchly.Application.Profiles;
using Switchly.Domain.Profiles;

namespace Switchly.Application.Browser;

/// <summary>
/// Manages per-profile BrowserHost contexts, window counts, and lifecycle transitions
/// (Closed -> Starting -> Active -> Suspending -> Suspended / Error).
/// Guarantees one unique isolated IBrowserProfileContext per active ProfileId (REQ-003, REQ-005).
/// </summary>
public sealed class ProfileSessionManager : IProfileSessionManager
{
    private const string DefaultBlankUrl = "about:blank";

    private readonly IProfileSessionStore _store;
    private readonly IProfileStorageDirectory _storage;
    private readonly IProfileLockManager _lockManager;
    private readonly IBrowserRuntime _runtime;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, ActiveProfileSession> _sessions = [];
    private readonly Dictionary<Guid, Task<IBrowserProfileContext>> _inFlightOpens = [];
    private readonly Dictionary<Guid, Task> _inFlightCloses = [];
    private readonly HashSet<Guid> _closingProfiles = [];
    private readonly Dictionary<Guid, ProfileRuntimeState> _states = [];
    private bool _disposed;

    public ProfileSessionManager(
        IProfileSessionStore store,
        IProfileStorageDirectory storage,
        IProfileLockManager lockManager,
        IBrowserRuntime runtime,
        TimeProvider? timeProvider = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _lockManager = lockManager ?? throw new ArgumentNullException(nameof(lockManager));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public event Action<ProfileSessionSnapshot>? StateChanged;

    public async Task<IBrowserProfileContext> OpenProfileAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        while (true)
        {
            Task? inFlightClose;
            lock (_gate)
            {
                _inFlightCloses.TryGetValue(profileId, out inFlightClose);
            }

            if (inFlightClose is null)
            {
                break;
            }

            await (cancellationToken.CanBeCanceled ? inFlightClose.WaitAsync(cancellationToken) : inFlightClose);
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        Task<IBrowserProfileContext> sharedTask;
        lock (_gate)
        {
            if (_sessions.TryGetValue(profileId, out var existing) && !existing.CloseRequested)
            {
                return existing.Context;
            }

            if (_inFlightOpens.TryGetValue(profileId, out var inFlight))
            {
                sharedTask = inFlight;
            }
            else
            {
                _closingProfiles.Remove(profileId);
                sharedTask = OpenProfileCoreAsync(profileId);
                if (!sharedTask.IsCompleted)
                {
                    _inFlightOpens[profileId] = sharedTask;
                }
            }
        }

        return await (cancellationToken.CanBeCanceled
            ? sharedTask.WaitAsync(cancellationToken)
            : sharedTask);
    }

    private async Task<IBrowserProfileContext> OpenProfileCoreAsync(Guid profileId)
    {
        try
        {
            var profile = await _store.GetProfileAsync(profileId, CancellationToken.None)
                ?? throw new ProfileNotFoundException(profileId);

            if (profile.IsArchived)
            {
                throw new ProfileArchivedException(profileId);
            }

            if (!_lockManager.TryAcquire(profileId))
            {
                throw new ProfileInUseException(profileId);
            }

            IBrowserProfileContext? context = null;
            try
            {
                SetState(profileId, ProfileRuntimeState.Starting, openWindowCount: 0);

                var fullStoragePath = _storage.EnsureCreated(profile.StorageRelativePath);
                context = _runtime.CreateProfileContext(profile.ProfileId, fullStoragePath, profile.PersistSessionCookies);

                await _store.RecordLastOpenedAsync(profileId, _timeProvider.GetUtcNow(), CancellationToken.None);

                lock (_gate)
                {
                    if (_disposed || _closingProfiles.Remove(profileId))
                    {
                        throw new OperationCanceledException($"Profile '{profileId}' was closed during startup.");
                    }

                    _sessions[profileId] = new ActiveProfileSession(profile, context);
                }

                SetState(profileId, ProfileRuntimeState.Active, openWindowCount: 0);
                return context;
            }
            catch (Exception ex)
            {
                try
                {
                    context?.Dispose();
                }
                finally
                {
                    _lockManager.Release(profileId);
                }

                var nextState = ex is OperationCanceledException ? ProfileRuntimeState.Closed : ProfileRuntimeState.Error;
                TrySetState(profileId, nextState, openWindowCount: 0, lastError: ex is OperationCanceledException ? null : ex.GetType().Name);
                throw;
            }
        }
        finally
        {
            lock (_gate)
            {
                _inFlightOpens.Remove(profileId);
            }
        }
    }

    public async Task<IBrowserWindowHost> OpenWindowAsync(
        Guid profileId,
        string? initialUrl = null,
        CancellationToken cancellationToken = default)
    {
        var context = await OpenProfileAsync(profileId, cancellationToken);

        string resolvedUrl;
        ActiveProfileSession sessionRef;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(profileId, out var session) || session.CloseRequested)
            {
                throw new InvalidOperationException($"Profile '{profileId}' was closed before window creation completed.");
            }

            session.PendingWindowCreations++;
            sessionRef = session;
            resolvedUrl = !string.IsNullOrWhiteSpace(initialUrl)
                ? initialUrl
                : session.Profile.StartupUrl ?? DefaultBlankUrl;
        }

        IBrowserWindowHost windowHost;
        try
        {
            windowHost = _runtime.CreateWindowHost(context, resolvedUrl);
        }
        catch
        {
            ActiveProfileSession? orphanToClose = null;
            ProfileRuntimeState orphanState = ProfileRuntimeState.Error;
            string? orphanError = "WindowCreationFailed";
            lock (_gate)
            {
                sessionRef.PendingWindowCreations = Math.Max(0, sessionRef.PendingWindowCreations - 1);
                if (_sessions.TryGetValue(profileId, out var s)
                    && ReferenceEquals(s, sessionRef)
                    && s.Windows.Count == 0
                    && s.PendingWindowCreations == 0)
                {
                    _sessions.Remove(profileId);
                    orphanToClose = s;
                    if (s.CloseRequested)
                    {
                        orphanState = ProfileRuntimeState.Closed;
                        orphanError = null;
                    }
                }
            }

            if (orphanToClose is not null)
            {
                DisposeSessionResources(profileId, orphanToClose, orphanState, orphanError);
            }

            throw;
        }

        int count;
        ActiveProfileSession? deferredCloseSession = null;
        lock (_gate)
        {
            sessionRef.PendingWindowCreations = Math.Max(0, sessionRef.PendingWindowCreations - 1);
            if (!_sessions.TryGetValue(profileId, out var session) || !ReferenceEquals(session, sessionRef) || session.CloseRequested)
            {
                if (_sessions.TryGetValue(profileId, out var closing)
                    && ReferenceEquals(closing, sessionRef)
                    && closing.Windows.Count == 0
                    && closing.PendingWindowCreations == 0)
                {
                    _sessions.Remove(profileId);
                    deferredCloseSession = closing;
                }

                count = -1;
            }
            else
            {
                session.Windows.Add(windowHost);
                count = session.Windows.Count;
            }
        }

        if (count < 0)
        {
            SafeDisposeWindow(windowHost);
            if (deferredCloseSession is not null)
            {
                DisposeSessionResources(profileId, deferredCloseSession, ProfileRuntimeState.Closed);
            }

            throw new InvalidOperationException($"Profile '{profileId}' closed concurrently.");
        }

        SetState(profileId, ProfileRuntimeState.Active, count);
        return windowHost;
    }

    public void CloseWindow(Guid profileId, IBrowserWindowHost windowHost)
    {
        ArgumentNullException.ThrowIfNull(windowHost);

        ActiveProfileSession? sessionToSuspend = null;
        int remainingWindows = 0;

        lock (_gate)
        {
            if (!_sessions.TryGetValue(profileId, out var session) || !session.Windows.Remove(windowHost))
            {
                SafeDisposeWindow(windowHost);
                return;
            }

            remainingWindows = session.Windows.Count;

            if (remainingWindows == 0 && session.PendingWindowCreations == 0)
            {
                _sessions.Remove(profileId);
                sessionToSuspend = session;
            }
        }

        SafeDisposeWindow(windowHost);

        if (sessionToSuspend is not null)
        {
            TrySetState(profileId, ProfileRuntimeState.Suspending, openWindowCount: 0);
            DisposeSessionResources(profileId, sessionToSuspend, ProfileRuntimeState.Suspended);
        }
        else
        {
            SetState(profileId, ProfileRuntimeState.Active, remainingWindows);
        }
    }

    public async Task CloseProfileAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        var closeTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? previousClose;
        lock (_gate)
        {
            _inFlightCloses.TryGetValue(profileId, out previousClose);
            if (previousClose is null)
            {
                _inFlightCloses[profileId] = closeTcs.Task;
            }
        }

        if (previousClose is not null)
        {
            await previousClose;
            return;
        }

        try
        {
            Task<IBrowserProfileContext>? inFlightToDrain;
            lock (_gate)
            {
                if (_inFlightOpens.TryGetValue(profileId, out inFlightToDrain))
                {
                    _closingProfiles.Add(profileId);
                }
            }

            if (inFlightToDrain is not null)
            {
                try
                {
                    await inFlightToDrain;
                }
                catch
                {
                    // Expected when cancelled/faulted during startup; drain before proceeding.
                }
            }

            ActiveProfileSession? sessionToClose = null;
            ActiveProfileSession? sessionWaitingForPending = null;
            List<IBrowserWindowHost> windowsToDispose;

            lock (_gate)
            {
                _closingProfiles.Remove(profileId);
                if (!_sessions.TryGetValue(profileId, out var existing))
                {
                    TrySetState(profileId, ProfileRuntimeState.Closed, openWindowCount: 0);
                    return;
                }

                existing.CloseRequested = true;
                windowsToDispose = [.. existing.Windows];
                existing.Windows.Clear();

                if (existing.PendingWindowCreations == 0)
                {
                    _sessions.Remove(profileId);
                    sessionToClose = existing;
                }
                else
                {
                    sessionWaitingForPending = existing;
                }
            }

            TrySetState(profileId, ProfileRuntimeState.Suspending, openWindowCount: 0);

            foreach (var window in windowsToDispose)
            {
                SafeDisposeWindow(window);
            }

            if (sessionToClose is not null)
            {
                DisposeSessionResources(profileId, sessionToClose, ProfileRuntimeState.Closed);
            }
            else if (sessionWaitingForPending is not null)
            {
                await sessionWaitingForPending.TeardownCompletion.Task;
            }
        }
        finally
        {
            lock (_gate)
            {
                if (_inFlightCloses.TryGetValue(profileId, out var current) && ReferenceEquals(current, closeTcs.Task))
                {
                    _inFlightCloses.Remove(profileId);
                }
            }

            closeTcs.TrySetResult();
        }
    }

    public ProfileRuntimeState GetState(Guid profileId)
    {
        lock (_gate)
        {
            return _states.TryGetValue(profileId, out var state)
                ? state
                : ProfileRuntimeState.Closed;
        }
    }

    public IReadOnlyList<ProfileSessionSnapshot> GetActiveSessions()
    {
        lock (_gate)
        {
            return _sessions
                .Select(kvp => new ProfileSessionSnapshot(
                    kvp.Key,
                    ProfileRuntimeState.Active,
                    kvp.Value.Windows.Count))
                .ToList();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        List<(Guid ProfileId, ActiveProfileSession Session, List<IBrowserWindowHost> Windows)> sessionsToClose = [];
        lock (_gate)
        {
            foreach (var inFlightId in _inFlightOpens.Keys)
            {
                _closingProfiles.Add(inFlightId);
            }

            foreach (var (id, session) in _sessions)
            {
                session.CloseRequested = true;
                var windows = new List<IBrowserWindowHost>(session.Windows);
                session.Windows.Clear();
                sessionsToClose.Add((id, session, windows));
            }

            _sessions.Clear();
        }

        foreach (var (id, session, windows) in sessionsToClose)
        {
            foreach (var window in windows)
            {
                SafeDisposeWindow(window);
            }

            DisposeSessionResources(id, session, ProfileRuntimeState.Closed);
        }
    }

    private static void SafeDisposeWindow(IBrowserWindowHost window)
    {
        try
        {
            window.Dispose();
        }
        catch
        {
            // Continue disposing remaining handles and releasing profile lock even if one host faults.
        }
    }

    private void DisposeSessionResources(
        Guid profileId,
        ActiveProfileSession session,
        ProfileRuntimeState finalState,
        string? lastError = null)
    {
        try
        {
            try
            {
                session.Context.Dispose();
            }
            catch
            {
            }
        }
        finally
        {
            _lockManager.Release(profileId);
            TrySetState(profileId, finalState, openWindowCount: 0, lastError);
            session.TeardownCompletion.TrySetResult();
        }
    }

    private void TrySetState(Guid profileId, ProfileRuntimeState state, int openWindowCount, string? lastError = null)
    {
        try
        {
            SetState(profileId, state, openWindowCount, lastError);
        }
        catch
        {
            // Never allow a faulting UI StateChanged listener to skip lock release or teardown completion.
        }
    }

    private void SetState(Guid profileId, ProfileRuntimeState state, int openWindowCount, string? lastError = null)
    {
        lock (_gate)
        {
            _states[profileId] = state;
        }

        StateChanged?.Invoke(new ProfileSessionSnapshot(profileId, state, openWindowCount, lastError));
    }

    private sealed class ActiveProfileSession(BrowserProfile profile, IBrowserProfileContext context)
    {
        public BrowserProfile Profile { get; } = profile;
        public IBrowserProfileContext Context { get; } = context;
        public List<IBrowserWindowHost> Windows { get; } = [];
        public int PendingWindowCreations { get; set; }
        public bool CloseRequested { get; set; }
        public TaskCompletionSource TeardownCompletion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
