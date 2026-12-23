namespace AppSwitcher.ViewModels;

public partial class MainViewModel
{
    private void RunStartupDiagnostics(ConfigRoot config)
    {
        var validation = _configValidationService.Validate(config);
        if (validation.Warnings.Count > 0)
        {
            _notificationService.Show(
                LocalizationService.T("Msg_DiagWarnings", validation.Warnings.Count),
                NotificationType.Warning);
        }

        _logger.LogInformation(
            "Startup diagnostics: {Warnings} warnings, {Errors} errors",
            validation.Warnings.Count,
            validation.Errors.Count);
    }

    private void StartProcessMonitor()
    {
        if (_monitorCts != null)
            return;

        _monitorCts = new CancellationTokenSource();
        var token = _monitorCts.Token;
        _monitorTask = Task.Run(() => ProcessMonitorLoop(token));
    }

    private async Task ProcessMonitorLoop(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var interval = (GetAppsSnapshot().Any(a => a.WatchdogEnabled) || IsMenuOpen)
                    ? TimeSpan.FromSeconds(1)
                    : TimeSpan.FromSeconds(5);

                await _processHelper.WaitForProcessChangeAsync(interval, ct);
                await CheckProcessesAsync(ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task CheckProcessesAsync(CancellationToken ct)
    {
        if (_isChecking) return;
        _isChecking = true;

        try
        {
            var appsToCheck = GetAppsSnapshot();
            _responsiveness.Retain(appsToCheck.Select(a => a.ProcessTarget.Key).ToHashSet());
            _processHelper.RetainObservedTargets(appsToCheck.Select(a => a.ProcessTarget.Key).ToHashSet());

            await Parallel.ForEachAsync(appsToCheck, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, (app, token) =>
            {
                ct.ThrowIfCancellationRequested();

                var websitePresence = app.IsWebsite ? _processHelper.GetWebsitePresence(app.ProcessTarget) : WebsitePresence.Absent;
                if (app.IsWebsite && websitePresence is WebsitePresence.Unknown or WebsitePresence.Conflict)
                {
                    UiDispatcher.TryBeginInvoke(() =>
                    {
                        app.State = AppState.Recovering;
                        app.IsResponding = false;
                        app.HealthStatus = LocalizationService.T(websitePresence == WebsitePresence.Conflict ? "Browser_IdentityConflict" : "Browser_Recovering");
                    });
                    // Missing bridge telemetry is not a crash and must not trigger the watchdog.
                    return ValueTask.CompletedTask;
                }

                bool isRunning;
                using (_processHelper.ObserveProcesses()) isRunning = _processHelper.IsAppRunning(app.ProcessTarget);
                var wasRunning = app.IsRunning;
                var stopExpected = wasRunning && !isRunning && _watchdogService.IsStopExpected(app.ProcessTarget);
                var unexpectedExit = !stopExpected && _processHelper.GetLastExitKind(app.ProcessTarget) == ProcessExitKind.Unexpected;

                if (wasRunning != isRunning || app.State == AppState.Recovering)
                {
                    if (isRunning && !wasRunning)
                        _windowPolicyEnforcementService.RequestImmediateApply(app);

                    UiDispatcher.TryBeginInvoke(() =>
                    {
                        app.IsRunning = isRunning;

                        if (isRunning && !wasRunning)
                            app.LastStartTime = DateTime.Now;

                        if (isRunning)
                            app.State = AppState.Running;
                        else if (wasRunning)
                            app.State = unexpectedExit ? AppState.Crashed : AppState.Stopped;
                        else
                            app.State = AppState.Stopped;

                        if (string.IsNullOrWhiteSpace(app.HealthCheckUrl))
                        {
                            app.HealthStatus = isRunning
                                ? LocalizationService.T("Status_Ok")
                                : LocalizationService.T("Status_Stopped");
                        }
                    });
                }

                if (isRunning)
                {
                    var target = app.ProcessTarget;
                    _responsiveness.Queue(target.Key, TimeSpan.FromSeconds(IsTelemetryVisible ? 1 : 5),
                        () => { using var observation = _processHelper.ObserveProcesses(); return _processHelper.IsAppResponding(target); },
                        responding => UiDispatcher.TryBeginInvoke(() =>
                        {
                            if (app.IsRunning && app.ProcessTarget == target) app.IsResponding = responding;
                        }), ct);
                }
                else if (app.State == AppState.Stopped)
                {
                    UiDispatcher.TryBeginInvoke(() =>
                    {
                        app.HealthStatus = string.IsNullOrWhiteSpace(app.HealthCheckUrl)
                            ? LocalizationService.T("Status_Stopped")
                            : LocalizationService.T("Status_Unknown");
                    });
                }

                QueueWatchdogCheck(app, wasRunning, isRunning, ct);

                var (crashesToday, totalRestarts) = _watchdogService.GetCrashStats(app.ProcessTarget);
                var watchdogStatus = app.WatchdogEnabled
                    ? _watchdogService.GetStatus(app.ProcessTarget)
                    : WatchdogStatus.None;

                UiDispatcher.TryBeginInvoke(() =>
                {
                    if (app.CrashCountToday != crashesToday)
                        app.CrashCountToday = crashesToday;
                    if (app.TotalRestarts != totalRestarts)
                        app.TotalRestarts = totalRestarts;

                    ApplyWatchdogUiState(app, watchdogStatus);
                });
                return ValueTask.CompletedTask;
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in process monitoring");
        }
        finally
        {
            _isChecking = false;
        }
    }

    [RelayCommand]
    private void AcknowledgeWatchdog(AppItem? app)
    {
        if (app is null || !CanManageAppForCurrentAccess(app) || !app.RequiresWatchdogAcknowledgement)
            return;

        if (!ConfirmOperation(LocalizationService.T("UI_ConfirmAcknowledge", app.Name), app.WatchdogStatusText)) return;

        _watchdogService.AcknowledgeCircuit(app.ProcessTarget);
        ApplyWatchdogUiState(app, _watchdogService.GetStatus(app.ProcessTarget));
        _notificationService.Show(LocalizationService.T("Msg_WatchdogAcknowledged", app.Name), NotificationType.Info);
        RecordAudit("WatchdogAcknowledged", CreateAuditActor(), "Success", app.Name);
        _logger.LogInformation("Watchdog circuit acknowledged for {Name}", app.Name);
    }

    private void ApplyWatchdogUiState(AppItem app, WatchdogStatus status)
    {
        app.RequiresWatchdogAcknowledgement = status.RequiresAcknowledgement;
        app.WatchdogNextRestartAt = status.NextRestartAt;
        app.WatchdogStatusText = BuildWatchdogStatusText(app, status);

        if (!app.IsRunning)
        {
            if (status.NextRestartAt != null)
                app.State = AppState.Restarting;
            else if (app.State == AppState.Restarting)
                app.State = AppState.Crashed;
        }
    }

    private string BuildWatchdogStatusText(AppItem app, WatchdogStatus status)
    {
        if (!app.WatchdogEnabled)
            return string.Empty;

        if (status.RequiresAcknowledgement)
            return LocalizationService.T("Watchdog_StatusAcknowledgementRequired", status.AttemptCount, app.MaxRestarts);

        if (status.NextRestartAt is DateTime nextRestartAt)
        {
            var secondsRemaining = Math.Max(0, (int)Math.Ceiling((nextRestartAt - DateTime.UtcNow).TotalSeconds));
            return LocalizationService.T("Watchdog_StatusPendingRestart", secondsRemaining, status.AttemptCount, app.MaxRestarts);
        }

        return string.Empty;
    }

    private async Task StopProcessMonitorAsync()
    {
        var cts = _monitorCts;
        var monitorTask = _monitorTask;

        _monitorCts = null;
        _monitorTask = null;

        if (cts == null)
            return;

        cts.Cancel();
        _autoLaunchLifetime.Cancel();
        try
        {
            if (_autoLaunchTask != null) await _autoLaunchTask;
            if (monitorTask != null)
                await monitorTask;
            await Task.WhenAll(_watchdogChecks.Values);
            await _responsiveness.DrainAsync();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            cts.Dispose();
        }
    }

    private void RefreshLocalizedRuntimeState()
    {
        OnPropertyChanged(nameof(UpdateNotice));
        foreach (var app in Apps)
        {
            if (app.State == AppState.Recovering)
            {
                app.HealthStatus = LocalizationService.T("Browser_Recovering");
                continue;
            }
            if (!app.IsRunning)
            {
                app.HealthStatus = string.IsNullOrWhiteSpace(app.HealthCheckUrl)
                    ? LocalizationService.T("Status_Stopped")
                    : LocalizationService.T("Status_Unknown");
                continue;
            }

            if (string.IsNullOrWhiteSpace(app.HealthCheckUrl))
            {
                app.HealthStatus = LocalizationService.T("Status_Ok");
                continue;
            }

            app.HealthStatus = IsLocalizedOrLegacyStatus(app.HealthStatus, "Status_Unhealthy", "Unhealthy")
                               || app.State == AppState.Unhealthy
                ? LocalizationService.T("Status_Unhealthy")
                : LocalizationService.T("Status_Healthy");
        }

        _kioskService.Status.DeploymentNotes =
            LocalizationService.T("Settings_KioskDeploymentNotes");
        _kioskService.RefreshStatus();
    }

    private static bool IsLocalizedOrLegacyStatus(string value, string resourceKey, string legacyValue) =>
        string.Equals(value, LocalizationService.T(resourceKey), StringComparison.CurrentCulture)
        || string.Equals(value, legacyValue, StringComparison.Ordinal);
}
