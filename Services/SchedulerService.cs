using System.Collections.Concurrent;

namespace AppSwitcher.Services;

/// <summary>
/// Manages time-based scheduled app launches, restarts, and shutdowns.
/// Checks every minute if any app with a configured schedule should be acted upon.
/// </summary>
public class SchedulerService : IDisposable
{
    private readonly ILogger<SchedulerService> _logger;
    private readonly ProcessHelper _processHelper;
    private readonly IAppLifecycleService _appLifecycleService;
    private readonly NotificationService _notifications;
    private readonly ConcurrentDictionary<string, DateTime> _launchedToday = new();
    private readonly ConcurrentDictionary<string, DateTime> _restartedToday = new();
    private readonly ConcurrentDictionary<string, DateTime> _shutdownToday = new();
    private readonly ConcurrentDictionary<string, Task> _pendingOperations = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly MaintenanceService? _maintenance;
    private readonly AppReadinessService? _readiness;

    public SchedulerService(
        ILogger<SchedulerService> logger,
        ProcessHelper processHelper,
        IAppLifecycleService appLifecycleService,
        NotificationService notifications, MaintenanceService? maintenance = null, AppReadinessService? readiness = null)
    {
        _logger = logger;
        _processHelper = processHelper;
        _appLifecycleService = appLifecycleService;
        _notifications = notifications;
        _maintenance = maintenance;
        _readiness = readiness;
    }

    public void Start(Func<IReadOnlyList<AppItem>> getApps)
    {
        if (_cts != null)
            return;

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Run(() => RunLoop(getApps, token));
        _logger.LogInformation("Scheduler service started");
    }

    public async Task StopAsync()
    {
        var cts = _cts;
        var loop = _loop;

        _cts = null;
        _loop = null;

        if (cts == null)
            return;

        cts.Cancel();
        try
        {
            if (loop != null)
                await loop;

            var pending = _pendingOperations.Values.ToArray();
            if (pending.Length > 0)
                await Task.WhenAll(pending);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            cts.Dispose();
        }
    }

    private async Task RunLoop(Func<IReadOnlyList<AppItem>> getApps, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(ct))
                    break;

                // Launches run as tracked operations; the loop does not wait for them.
                _ = CheckSchedulesAsync(getApps, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (OperationCanceledException) { /* Maintenance cancelled this pass, not the scheduler. */ }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in scheduler loop, continuing...");
            }
        }
    }

    /// <summary>Queues due actions; the returned task completes when this pass's launches have finished.</summary>
    internal Task CheckSchedulesAsync(Func<IReadOnlyList<AppItem>> getApps, CancellationToken ct)
    {
        if (_maintenance?.IsPaused == true) return Task.CompletedTask;
        var shutdown = ct;
        using var automatic = CancellationTokenSource.CreateLinkedTokenSource(ct, _maintenance?.AutomaticToken ?? CancellationToken.None);
        ct = automatic.Token;
        var now = DateTime.Now;
        var todayKey = now.ToString("yyyyMMdd");
        var apps = getApps();
        var launches = new List<Task>();

        foreach (var app in apps)
        {
            ct.ThrowIfCancellationRequested();

            // Queued operations outlive this pass and must link to the original shutdown token.
            // A slow launch (hooks, readiness) must not push other apps' same-minute actions out of their window.
            launches.Add(QueueScheduledLaunch(app, now, todayKey, getApps, shutdown));
            QueueScheduledRestart(app, now, todayKey, getApps, shutdown);
            QueueScheduledShutdown(app, now, todayKey, getApps, shutdown);
        }

        PurgeStaleKeys(_launchedToday, todayKey);
        PurgeStaleKeys(_restartedToday, todayKey);
        PurgeStaleKeys(_shutdownToday, todayKey);
        return Task.WhenAll(launches);
    }

    private Task QueueScheduledLaunch(
        AppItem app,
        DateTime now,
        string todayKey,
        Func<IReadOnlyList<AppItem>> getApps,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(app.ScheduleTime))
            return Task.CompletedTask;
        if (!TryParseScheduledTime(app.ScheduleTime, out var scheduledTime))
            return Task.CompletedTask;
        if (_maintenance?.Covers(new DateTimeOffset(now.Date + scheduledTime.ToTimeSpan())) == true) return Task.CompletedTask;

        var key = $"launch_{NormalizeIdentity(app.Name)}_{todayKey}";
        if (_launchedToday.ContainsKey(key))
            return Task.CompletedTask;
        if (!IsDue(scheduledTime, now, TimeZoneInfo.Local))
            return Task.CompletedTask;
        if (_processHelper.IsAppRunning(app.ProcessTarget))
            return Task.CompletedTask;

        return TrackOperationAsync(
            key,
            operationCt => ExecuteScheduledLaunchAsync(app, key, now, getApps, operationCt),
            ct,
            app.Name);
    }

    private async Task ExecuteScheduledLaunchAsync(
        AppItem app,
        string key,
        DateTime triggeredAt,
        Func<IReadOnlyList<AppItem>> getApps,
        CancellationToken ct)
    {
        if (_maintenance?.IsPaused == true) return;
        using var automatic = CancellationTokenSource.CreateLinkedTokenSource(ct, _maintenance?.AutomaticToken ?? CancellationToken.None);
        await StartScheduledAppWithDependenciesAsync(app, getApps(), automatic.Token);
        _launchedToday[key] = triggeredAt;
        _logger.LogInformation("Scheduled launch: {Name} at {Time}", app.Name, app.ScheduleTime);
        _notifications.Show(
            LocalizationService.T("Msg_ScheduledLaunch", app.Name, app.ScheduleTime),
            NotificationType.Info);
    }

    /// <summary>Due from the scheduled local time for five minutes; a time skipped by a DST gap fires right after the gap.</summary>
    internal static bool IsDue(TimeOnly scheduledTime, DateTime now, TimeZoneInfo zone)
    {
        var due = now.Date + scheduledTime.ToTimeSpan();
        while (zone.IsInvalidTime(due))
            due = due.AddMinutes(1);
        return now >= due && (now - due).TotalMinutes <= 5;
    }

    private void QueueScheduledRestart(
        AppItem app,
        DateTime now,
        string todayKey,
        Func<IReadOnlyList<AppItem>> getApps,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(app.ScheduleRestartTime))
            return;
        if (!TryParseScheduledTime(app.ScheduleRestartTime, out var scheduledTime))
            return;
        if (_maintenance?.Covers(new DateTimeOffset(now.Date + scheduledTime.ToTimeSpan())) == true) return;

        var key = $"restart_{NormalizeIdentity(app.Name)}_{todayKey}";
        if (_restartedToday.ContainsKey(key))
            return;
        if (!IsDue(scheduledTime, now, TimeZoneInfo.Local))
            return;
        if (!_processHelper.IsAppRunning(app.ProcessTarget))
            return;

        _ = TrackOperationAsync(
            key,
            operationCt => ExecuteScheduledRestartAsync(app, key, now, getApps, operationCt),
            ct,
            app.Name);
    }

    private void QueueScheduledShutdown(
        AppItem app,
        DateTime now,
        string todayKey,
        Func<IReadOnlyList<AppItem>> getApps,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(app.ScheduleShutdownTime))
            return;
        if (!TryParseScheduledTime(app.ScheduleShutdownTime, out var scheduledTime))
            return;
        if (_maintenance?.Covers(new DateTimeOffset(now.Date + scheduledTime.ToTimeSpan())) == true) return;

        var key = $"shutdown_{NormalizeIdentity(app.Name)}_{todayKey}";
        if (_shutdownToday.ContainsKey(key))
            return;
        if (!IsDue(scheduledTime, now, TimeZoneInfo.Local))
            return;
        if (!_processHelper.IsAppRunning(app.ProcessTarget))
            return;

        _ = TrackOperationAsync(
            key,
            operationCt => ExecuteScheduledShutdownAsync(app, key, now, getApps, operationCt),
            ct,
            app.Name);
    }

    internal Task TrackOperationAsync(string key, Func<CancellationToken, Task> operation) =>
        TrackOperationAsync(key, operation, _cts?.Token ?? CancellationToken.None);

    internal Task TrackOperationAsync(string key, Func<CancellationToken, Task> operation, CancellationToken ct, string? appName = null)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registered = _pendingOperations.GetOrAdd(key, completion.Task);
        if (ReferenceEquals(registered, completion.Task))
            _ = RunTrackedOperationAsync(key, appName ?? key, operation, ct, completion);
        return registered;
    }

    private async Task RunTrackedOperationAsync(string key, string appName, Func<CancellationToken, Task> operation, CancellationToken ct, TaskCompletionSource completion)
    {
        try
        {
            await operation(ct);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Cancelled scheduled operation {Key}", key);
        }
        catch (Exception ex)
        {
            // A planned stop is expected by the watchdog, so a failed relaunch would otherwise leave the app down unseen.
            _notifications.Show(ex is AppLifecycleException lifecycleException
                ? lifecycleException.Message
                : LocalizationService.T("Msg_ScheduledActionFailed", appName, ex.Message), NotificationType.Error);

            _logger.LogError(ex, "Scheduled operation failed: {Key}", key);
        }
        finally
        {
            _pendingOperations.TryRemove(new KeyValuePair<string, Task>(key, completion.Task));
            completion.TrySetResult();
        }
    }

    private async Task ExecuteScheduledRestartAsync(
        AppItem originalApp,
        string key,
        DateTime triggeredAt,
        Func<IReadOnlyList<AppItem>> getApps,
        CancellationToken ct)
    {
        if (_maintenance?.IsPaused == true) return;
        using var automatic = CancellationTokenSource.CreateLinkedTokenSource(ct, _maintenance?.AutomaticToken ?? CancellationToken.None);
        ct = automatic.Token;
        var currentApp = ResolveScheduledApp(getApps(), originalApp.Name, originalApp.ScheduleRestartTime, app => app.ScheduleRestartTime);
        if (currentApp == null)
            return;

        await _appLifecycleService.StopAsync(currentApp, AppStopMode.Restart, ct);

        currentApp = ResolveScheduledApp(getApps(), originalApp.Name, originalApp.ScheduleRestartTime, app => app.ScheduleRestartTime);
        if (currentApp == null)
            return;

        await _appLifecycleService.LaunchAsync(currentApp, ct);
        _restartedToday[key] = triggeredAt;
        _logger.LogInformation("Scheduled restart: {Name} at {Time}", currentApp.Name, currentApp.ScheduleRestartTime);
        _notifications.Show(
            LocalizationService.T("Msg_ScheduledRestart", currentApp.Name, currentApp.ScheduleRestartTime),
            NotificationType.Info);
    }

    private async Task ExecuteScheduledShutdownAsync(
        AppItem originalApp,
        string key,
        DateTime triggeredAt,
        Func<IReadOnlyList<AppItem>> getApps,
        CancellationToken ct)
    {
        if (_maintenance?.IsPaused == true) return;
        using var automatic = CancellationTokenSource.CreateLinkedTokenSource(ct, _maintenance?.AutomaticToken ?? CancellationToken.None);
        ct = automatic.Token;
        var currentApp = ResolveScheduledApp(getApps(), originalApp.Name, originalApp.ScheduleShutdownTime, app => app.ScheduleShutdownTime);
        if (currentApp == null)
            return;

        await _appLifecycleService.StopAsync(currentApp, AppStopMode.Shutdown, ct);

        _shutdownToday[key] = triggeredAt;
        _logger.LogInformation("Scheduled shutdown: {Name} at {Time}", currentApp.Name, currentApp.ScheduleShutdownTime);
        _notifications.Show(
            LocalizationService.T("Msg_ScheduledShutdown", currentApp.Name, currentApp.ScheduleShutdownTime),
            NotificationType.Info);
    }

    internal static AppItem? ResolveScheduledApp(
        IEnumerable<AppItem> apps,
        string appName,
        string expectedScheduleValue,
        Func<AppItem, string> scheduleSelector)
    {
        var currentApp = AppDependencyPlanner.FindByName(apps, appName);
        if (currentApp == null)
            return null;

        var currentSchedule = scheduleSelector(currentApp)?.Trim() ?? string.Empty;
        return string.Equals(currentSchedule, expectedScheduleValue?.Trim(), StringComparison.Ordinal)
            ? currentApp
            : null;
    }

    private static void PurgeStaleKeys(ConcurrentDictionary<string, DateTime> dict, string todayKey)
    {
        var staleKeys = dict.Keys.Where(k => !k.EndsWith(todayKey, StringComparison.Ordinal)).ToList();
        foreach (var stale in staleKeys)
            dict.TryRemove(stale, out _);
    }

    private static string NormalizeIdentity(string name) =>
        string.IsNullOrWhiteSpace(name) ? "_" : name.Trim().ToLowerInvariant();

    private async Task StartScheduledAppWithDependenciesAsync(
        AppItem requestedApp,
        IReadOnlyList<AppItem> allApps,
        CancellationToken ct)
    {
        var launchedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var plannedApp in AppDependencyPlanner.BuildLaunchPlan([requestedApp], allApps))
        {
            ct.ThrowIfCancellationRequested();

            var dependency = AppDependencyPlanner.FindByName(allApps, plannedApp.DependsOn);
            if (dependency != null && !_processHelper.IsAppRunning(dependency.ProcessTarget))
            {
                throw new InvalidOperationException(
                    $"Dependency '{dependency.Name}' is not running for scheduled launch of '{plannedApp.Name}'.");
            }

            var key = plannedApp.ProcessTarget.Key;
            if (launchedKeys.Contains(key) || _processHelper.IsAppRunning(plannedApp.ProcessTarget))
            {
                if (_readiness != null) await _readiness.WaitAsync(plannedApp, ct);
                launchedKeys.Add(key);
                continue;
            }

            if (plannedApp.LaunchDelay > 0)
                await Task.Delay(plannedApp.LaunchDelay, ct);

            await _appLifecycleService.LaunchAsync(plannedApp, ct);
            launchedKeys.Add(key);
        }
    }

    internal static bool TryParseScheduledTime(string? value, out TimeOnly scheduledTime) =>
        TimeOnly.TryParseExact(
            value?.Trim(),
            "HH:mm",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out scheduledTime);

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
    }
}
