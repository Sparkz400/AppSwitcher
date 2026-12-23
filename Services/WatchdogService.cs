using System.Collections.Concurrent;

namespace AppSwitcher.Services;

public readonly record struct WatchdogStatus(
    bool IsCircuitOpen,
    bool RequiresAcknowledgement,
    DateTime? NextRestartAt,
    int AttemptCount)
{
    public static WatchdogStatus None => new(false, false, null, 0);
}

public class WatchdogService : IDisposable
{
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ExpectedStopWindow = TimeSpan.FromSeconds(15);
    // A watchdog launch the process check never saw running counts as another crash after this long.
    private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(5);
    private readonly ILogger<WatchdogService> _logger;
    private readonly ProcessHelper _processHelper;
    private readonly IAppLifecycleService _appLifecycleService;
    private readonly NotificationService _notifications;
    private readonly CrashHistoryService _crashHistory;
    private readonly IWatchdogCircuitStore _circuitStore;
    private readonly TimeProvider _timeProvider;
    private readonly MaintenanceService? _maintenance;
    private readonly ConcurrentDictionary<string, bool> _pausedStops = new();
    private readonly ConcurrentDictionary<string, RestartState> _restartStates = new();
    private readonly ConcurrentDictionary<string, CrashStats> _crashStats = new();
    private readonly ConcurrentDictionary<string, long> _expectedStops = new();

    public WatchdogService(
        ILogger<WatchdogService> logger,
        ProcessHelper processHelper,
        IAppLifecycleService appLifecycleService,
        NotificationService notifications,
        CrashHistoryService crashHistory)
        : this(logger, processHelper, appLifecycleService, notifications, crashHistory, new MemoryWatchdogCircuitStore(), TimeProvider.System)
    {
    }

    public WatchdogService(
        ILogger<WatchdogService> logger,
        ProcessHelper processHelper,
        IAppLifecycleService appLifecycleService,
        NotificationService notifications,
        CrashHistoryService crashHistory,
        IWatchdogCircuitStore circuitStore,
        TimeProvider timeProvider, MaintenanceService? maintenance = null)
    {
        _logger = logger;
        _processHelper = processHelper;
        _appLifecycleService = appLifecycleService;
        _notifications = notifications;
        _crashHistory = crashHistory;
        _circuitStore = circuitStore;
        _timeProvider = timeProvider;
        _maintenance = maintenance;

        LoadPersistedCircuits();
    }

    public void ExpectStop(AppProcessTarget target)
    {
        if (!string.IsNullOrWhiteSpace(target.Path))
            _expectedStops[target.Key] = _timeProvider.GetTimestamp();
    }

    public bool IsStopExpected(AppProcessTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Path))
            return false;

        if (!_expectedStops.TryGetValue(target.Key, out var expectedAt))
            return false;

        if (_timeProvider.GetElapsedTime(expectedAt) > ExpectedStopWindow)
        {
            _expectedStops.TryRemove(target.Key, out _);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Called from the process monitor tick. Detects crashes and auto-restarts with exponential backoff.
    /// </summary>
    public async Task CheckAndRestartAsync(AppItem app, bool wasRunning, bool isRunningNow, CancellationToken ct = default)
    {
        if (app.IsWebsite && _processHelper.GetWebsitePresence(app.ProcessTarget) is WebsitePresence.Unknown or WebsitePresence.Conflict)
            return;
        if (!app.WatchdogEnabled || string.IsNullOrWhiteSpace(app.ProcessTarget.Path))
            return;

        var target = app.ProcessTarget;
        var key = target.Key;
        if (wasRunning && !isRunningNow && _processHelper.GetLastExitKind(target) != ProcessExitKind.Unexpected)
        {
            // A normal user close (or an unconfirmed disappearance) is not a crash.
            ConsumeExpectedStop(target);
            _pausedStops.TryRemove(key, out _);
            if (_restartStates.TryGetValue(key, out var stopped))
                lock (stopped) { stopped.NextRestartAt = null; stopped.PendingAttemptNumber = 0; stopped.LaunchedAt = null; }
            return;
        }
        if (_maintenance?.IsPaused == true)
        {
            if (wasRunning && !isRunningNow && !IsStopExpected(target)) _pausedStops[key] = true;
            if (isRunningNow || IsStopExpected(target)) _pausedStops.TryRemove(key, out _);
            return;
        }
        wasRunning |= _pausedStops.TryRemove(key, out _);
        using var automatic = CancellationTokenSource.CreateLinkedTokenSource(ct, _maintenance?.AutomaticToken ?? CancellationToken.None);
        ct = automatic.Token;
        var now = _timeProvider.GetTimestamp();

        if (isRunningNow)
        {
            if (_restartStates.TryGetValue(key, out var runningState))
            {
                lock (runningState)
                {
                    runningState.NextRestartAt = null;
                    runningState.PendingAttemptNumber = 0;
                    runningState.LaunchedAt = null;
                }
            }

            return;
        }

        // A restarted app that died before any process check saw it running is a failed start: count it as a crash.
        if (!wasRunning && _restartStates.TryGetValue(key, out var launched))
        {
            lock (launched)
            {
                if (launched.LaunchedAt is { } launchedAt && _timeProvider.GetElapsedTime(launchedAt, now) >= StartupGrace)
                {
                    launched.LaunchedAt = null;
                    wasRunning = true;
                }
            }
        }

        if (wasRunning && !isRunningNow)
        {
            if (ConsumeExpectedStop(target))
                return;

            _crashHistory.RecordCrash(app.Name, app.Path);
            IncrementCrashCount(target);

            var state = GetOrCreateState(target);
            var openedCircuit = false;
            var scheduledRestart = false;
            var attemptNumber = 0;
            var backoffSeconds = 0;

            lock (state)
            {
                state.Target = target;
                PruneExpiredAttempts(state, now);
                state.NextRestartAt = null;
                state.PendingAttemptNumber = 0;
                state.LaunchedAt = null;

                if (!state.CircuitOpen)
                {
                    if (state.RestartAttemptTimestamps.Count >= app.MaxRestarts)
                    {
                        state.CircuitOpen = true;
                        state.CircuitOpenAttemptCount = state.RestartAttemptTimestamps.Count;
                        state.CircuitOpenedAtUtc = UtcNow;
                        openedCircuit = true;
                    }
                    else
                    {
                        attemptNumber = state.RestartAttemptTimestamps.Count + 1;
                        backoffSeconds = CalculateBackoffSeconds(attemptNumber);
                        state.PendingAttemptNumber = attemptNumber;
                        state.NextRestartAt = now + (long)(backoffSeconds * _timeProvider.TimestampFrequency);
                        scheduledRestart = true;
                    }
                }
            }

            if (scheduledRestart)
            {
                _logger.LogWarning(
                    "App {Name} crashed, scheduling restart in {Backoff}s ({Count}/{Max})",
                    app.Name,
                    backoffSeconds,
                    attemptNumber,
                    app.MaxRestarts);
                _notifications.Show(
                    LocalizationService.T("Msg_AppCrashRestart", app.Name, attemptNumber, app.MaxRestarts),
                    NotificationType.Warning);
            }
            else if (openedCircuit)
            {
                _crashHistory.RecordEvent(app.Name, app.Path, "Circuit opened");
                PersistOpenCircuits();
                _logger.LogError("App {Name} exceeded max restarts ({Max})", app.Name, app.MaxRestarts);
                _notifications.Show(
                    LocalizationService.T("Msg_MaxRestartsExhausted", app.Name, app.MaxRestarts),
                    NotificationType.Error);
            }
        }

        if (!_restartStates.TryGetValue(key, out var pending))
            return;

        var shouldRestart = false;
        var pendingAttemptNumber = 0;

        lock (pending)
        {
            pending.Target = target;
            PruneExpiredAttempts(pending, now);

            if (pending.CircuitOpen || pending.NextRestartAt == null || now < pending.NextRestartAt.Value)
                return;

            pendingAttemptNumber = pending.PendingAttemptNumber > 0
                ? pending.PendingAttemptNumber
                : pending.RestartAttemptTimestamps.Count + 1;

            pending.NextRestartAt = null;
            pending.PendingAttemptNumber = 0;
            pending.RestartAttemptTimestamps.Add(now);
            shouldRestart = true;
        }

        if (!shouldRestart)
            return;

        try
        {
            ct.ThrowIfCancellationRequested();
            IncrementRestartCount(target);
            _crashHistory.RecordRestart(app.Name, app.Path, pendingAttemptNumber);
            await _appLifecycleService.LaunchAsync(app, ct);
            lock (pending) pending.LaunchedAt = _timeProvider.GetTimestamp();
            _logger.LogInformation("Watchdog restarted {Name} (attempt {Count})", app.Name, pendingAttemptNumber);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Watchdog restart cancelled for {Name}", app.Name);
            // A pause that interrupts the restart only postpones it.
            if (_maintenance?.IsPaused == true) _pausedStops[key] = true;
        }
        catch (Exception ex)
        {
            // Readiness timeouts and other failures leave the app down; the operator must see that too.
            _notifications.Show(ex is AppLifecycleException lifecycleException
                ? lifecycleException.Message
                : LocalizationService.T("Msg_LaunchFailed", app.Name, ex.Message), NotificationType.Error);

            _logger.LogError(ex, "Failed to restart {Name}", app.Name);
            // A start that failed (network path away, hook error) uses up one attempt; the next check retries after the backoff.
            if (ex is not AppStoppedBeforeReadyException)
                lock (pending) pending.LaunchedAt = _timeProvider.GetTimestamp();
        }
    }

    public WatchdogStatus GetStatus(AppProcessTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Path))
            return WatchdogStatus.None;

        if (!_restartStates.TryGetValue(target.Key, out var state))
            return WatchdogStatus.None;

        lock (state)
        {
            var now = _timeProvider.GetTimestamp();
            PruneExpiredAttempts(state, now);

            var attemptCount = state.CircuitOpen
                ? state.CircuitOpenAttemptCount
                : state.PendingAttemptNumber > 0
                    ? state.PendingAttemptNumber
                    : state.RestartAttemptTimestamps.Count;

            return new WatchdogStatus(
                state.CircuitOpen,
                state.CircuitOpen,
                state.NextRestartAt is { } next ? UtcNow + _timeProvider.GetElapsedTime(now, next) : null,
                attemptCount);
        }
    }

    public void AcknowledgeCircuit(AppProcessTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Path))
            return;

        _restartStates.TryRemove(target.Key, out _);
        _expectedStops.TryRemove(target.Key, out _);
        PersistOpenCircuits();
    }

    /// <summary>
    /// Gets crash statistics for an app.
    /// </summary>
    public (int CrashCountToday, int TotalRestarts) GetCrashStats(AppProcessTarget target)
    {
        if (string.IsNullOrWhiteSpace(target.Path))
            return (0, 0);

        if (_crashStats.TryGetValue(target.Key, out var stats))
        {
            lock (stats)
            {
                ResetDailyStatsIfNeeded(stats, LocalToday);
                return (stats.CrashCountToday, stats.TotalRestarts);
            }
        }

        return (0, 0);
    }

    public void Dispose()
    {
    }

    // Wall-clock time only for display and the persisted circuit time; durations use monotonic timestamps.
    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;
    // "Crashes today" follows the operator's shift day, not the UTC date.
    private DateTime LocalToday => _timeProvider.GetLocalNow().Date;

    private RestartState GetOrCreateState(AppProcessTarget target) =>
        _restartStates.GetOrAdd(target.Key, _ => new RestartState { Target = target });

    private void IncrementCrashCount(AppProcessTarget target)
    {
        var stats = _crashStats.GetOrAdd(target.Key, _ => new CrashStats());
        lock (stats)
        {
            ResetDailyStatsIfNeeded(stats, LocalToday);
            stats.CrashCountToday++;
        }
    }

    private void IncrementRestartCount(AppProcessTarget target)
    {
        var stats = _crashStats.GetOrAdd(target.Key, _ => new CrashStats());
        lock (stats)
        {
            ResetDailyStatsIfNeeded(stats, LocalToday);
            stats.TotalRestarts++;
        }
    }

    private static void ResetDailyStatsIfNeeded(CrashStats stats, DateTime today)
    {
        if (stats.LastResetDate == today)
            return;

        stats.CrashCountToday = 0;
        stats.LastResetDate = today;
    }

    private void PruneExpiredAttempts(RestartState state, long now) =>
        state.RestartAttemptTimestamps.RemoveAll(timestamp => _timeProvider.GetElapsedTime(timestamp, now) > FailureWindow);

    private static int CalculateBackoffSeconds(int attemptNumber)
    {
        if (attemptNumber <= 1)
            return 0;

        return Math.Min(60, (int)Math.Pow(2, attemptNumber - 1));
    }

    private bool ConsumeExpectedStop(AppProcessTarget target)
    {
        if (!IsStopExpected(target))
            return false;

        _expectedStops.TryRemove(target.Key, out _);
        return true;
    }

    private void LoadPersistedCircuits()
    {
        foreach (var circuit in _circuitStore.LoadOpenCircuits())
        {
            if (string.IsNullOrWhiteSpace(circuit.Path))
                continue;

            var target = new AppProcessTarget(circuit.Path, circuit.WinPattern, circuit.WebsiteId, circuit.BrowserProfileId, circuit.Browser);
            _restartStates[target.Key] = new RestartState
            {
                Target = target,
                CircuitOpen = true,
                CircuitOpenAttemptCount = Math.Max(0, circuit.AttemptCount),
                CircuitOpenedAtUtc = circuit.OpenedAtUtc
            };
        }
    }

    private void PersistOpenCircuits()
    {
        var openCircuits = new List<WatchdogCircuitSnapshot>();

        foreach (var pair in _restartStates)
        {
            var state = pair.Value;
            lock (state)
            {
                if (!state.CircuitOpen || string.IsNullOrWhiteSpace(state.Target.Path))
                    continue;

                openCircuits.Add(new WatchdogCircuitSnapshot(
                    state.Target.Path,
                    state.Target.WinPattern,
                    state.CircuitOpenAttemptCount,
                    state.CircuitOpenedAtUtc ?? UtcNow,
                    state.Target.WebsiteId, state.Target.BrowserProfileId, state.Target.Browser));
            }
        }

        _circuitStore.SaveOpenCircuits(openCircuits);
    }

    private class RestartState
    {
        public AppProcessTarget Target;
        public List<long> RestartAttemptTimestamps { get; } = [];
        public long? NextRestartAt;
        public long? LaunchedAt;
        public int PendingAttemptNumber;
        public bool CircuitOpen;
        public int CircuitOpenAttemptCount;
        public DateTime? CircuitOpenedAtUtc;
    }

    private class CrashStats
    {
        public int CrashCountToday;
        public int TotalRestarts;
        public DateTime LastResetDate;
    }
}
