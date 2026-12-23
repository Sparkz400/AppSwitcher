namespace AppSwitcher.ViewModels;

public partial class MainViewModel
{
    public void StartAutoLaunch()
    {
        var token = _autoLaunchLifetime.Token;
        _autoLaunchTask ??= Task.Run(() => AutoLaunchApps(token));
    }

    private async Task AutoLaunchApps(CancellationToken shutdown)
    {
        if (Maintenance?.IsPaused == true) return;
        using var automatic = CancellationTokenSource.CreateLinkedTokenSource(shutdown, Maintenance?.AutomaticToken ?? CancellationToken.None);
        var automaticToken = automatic.Token;
        var appsToLaunch = GetAppsSnapshot().Where(a => a.AutoLaunch).ToList();
        if (appsToLaunch.Count == 0) return;

        _logger.LogInformation("Auto-launching {Count} apps with dependency ordering", appsToLaunch.Count);

        var allApps = GetAppsSnapshot().ToList();
        var launchedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in appsToLaunch)
        {
            try
            {
                await _launcher.LaunchAsync(app, allApps, launchedKeys, automaticToken, onStarted: AuditStart(CreateAuditActor(AccessLevel.None), "Auto-launch"));
            }
            catch (OperationCanceledException) when (automaticToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to auto-launch {Name}", app.Name);
                _notificationService.Show(GetOperationFailureMessage(ex, "Msg_AutostartFailed", app), NotificationType.Error);
            }
        }
    }

    private Action<AppItem, Exception?> AuditStart(AuditActor actor, string source) => (app, error) =>
    {
        if (error == null) _logger.LogInformation("{Source}: launched {Name}", source, app.Name);
        RecordAudit("AppStarted", actor, error == null ? "Success" : "Failed", app.Name, error == null ? source : $"{source}; {error.Message}");
    };

    [RelayCommand]
    private async Task LaunchApp(AppItem? app)
    {
        if (app is null || !CanAccessAppForCurrentAccess(app)) return;

        try
        {
            if (Settings.AutoClose || app.IsWebsite) IsMenuOpen = false;
            await _launcher.LaunchAsync(app, Apps.ToList(), new HashSet<string>(StringComparer.OrdinalIgnoreCase), CancellationToken.None,
                activateIfAlreadyRunning: true, canLaunchApp: CanAccessAppForCurrentAccess, onStarted: AuditStart(CreateAuditActor(), "Launcher"));
            if (Settings.AutoClose)
                IsMenuOpen = false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to launch {Name}", app.Name);
            _notificationService.Show(GetOperationFailureMessage(ex, "Msg_LaunchFailed", app), NotificationType.Error);
        }
    }

    [RelayCommand]
    private async Task BringToFront(AppItem? app)
    {
        if (app is null || !CanAccessAppForCurrentAccess(app) || !app.IsRunning) return;
        if (app.IsWebsite)
        {
            IsMenuOpen = false;
            try { await _processHelper.ActivateWebsiteAsync(app); }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to activate website {Name}", app.Name);
                _notificationService.Show(GetOperationFailureMessage(ex, "Msg_LaunchFailed", app), NotificationType.Error);
            }
            return;
        }
        if (Settings.AutoClose) IsMenuOpen = false;
        _processHelper.BringToFront(app.ProcessTarget);
        _windowPolicyEnforcementService.RequestImmediateApply(app);
    }

    [RelayCommand]
    private async Task KillApp(AppItem? app)
    {
        if (app is null || !CanManageAppForCurrentAccess(app) || !app.IsRunning) return;

        if (app.RequireConfirmation)
        {
            var dialog = new ConfirmationDialog(app.Name);
            PrepareDialog(dialog, privileged: true);
            if (dialog.ShowDialog() != true || !CanManageAppForCurrentAccess(app)) return;
        }

        await StopAppsAsync([app], string.IsNullOrWhiteSpace(app.Path) ? string.Empty : $"Path: {app.Path}");
    }

    /// <summary>Asks the apps to close; whatever stays open is ended only after the operator confirms the data loss.</summary>
    private async Task StopAppsAsync(IReadOnlyList<AppItem> apps, string auditDetails)
    {
        var closed = await Task.WhenAll(apps.Select(app => TryStopAsync(app, AppStopMode.Close, auditDetails)));
        var open = apps.Where((_, index) => !closed[index]).ToList();
        if (open.Count == 0 || !ConfirmOperation(
                LocalizationService.T("Msg_StillOpen", string.Join(", ", open.Select(app => app.Name))),
                LocalizationService.T("Msg_StillOpenDetails"), destructive: true, confirmLabel: LocalizationService.T("Main_KillNow")))
            return;

        foreach (var app in open.Where(CanManageAppForCurrentAccess))
            await TryStopAsync(app, AppStopMode.ForceKillAfterClose, string.Join("; ", new[] { "Forced", auditDetails }.Where(part => part.Length > 0)));
    }

    /// <returns>False only if the app was asked to close and is still open.</returns>
    private async Task<bool> TryStopAsync(AppItem app, AppStopMode mode, string auditDetails)
    {
        var actor = CreateAuditActor();
        try
        {
            await _appLifecycleService.StopAsync(app, mode);
            _logger.LogInformation("Stopped {Name} ({Mode})", app.Name, mode);
            RecordAudit("AppStopped", actor, "Success", app.Name, auditDetails);
        }
        catch (AppStillOpenException) { return false; }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to stop {Name}", app.Name);
            RecordAudit("AppStopped", actor, "Failed", app.Name, ex.Message);
            _notificationService.Show(GetOperationFailureMessage(ex, "Msg_StopFailed", app), NotificationType.Error);
        }
        return true;
    }

    [RelayCommand]
    private async Task StartGroup(AppGroup? group)
    {
        if (group is null || !CanManageGroupForCurrentAccess(group)) return;
        if (!ConfirmOperation(LocalizationService.T("UI_ConfirmStartGroup", group.Name), string.Join(Environment.NewLine, group.Apps.Select(app => app.Name)))) return;

        var actor = CreateAuditActor();
        var allApps = GetAppsSnapshot().ToList();
        var launchedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in group.Apps.Where(CanManageAppForCurrentAccess))
        {
            try
            {
                await _launcher.LaunchAsync(app, allApps, launchedKeys, CancellationToken.None,
                    canLaunchApp: CanAccessAppForCurrentAccess, onStarted: AuditStart(actor, $"Group: {group.Name}"));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Group start: failed to launch {Name}", app.Name);
                _notificationService.Show(GetOperationFailureMessage(ex, "Msg_LaunchFailed", app), NotificationType.Error);
            }
        }
    }

    [RelayCommand]
    private async Task StopGroup(AppGroup? group)
    {
        if (group is null || !CanManageGroupForCurrentAccess(group)) return;
        if (!ConfirmOperation(LocalizationService.T("UI_ConfirmStopGroup", group.Name), string.Join(Environment.NewLine, group.Apps.Where(app => app.IsRunning).Select(app => app.Name)), destructive: true)) return;

        await StopAppsAsync(group.Apps.Where(app => app.IsRunning && CanManageAppForCurrentAccess(app)).ToList(), $"Group: {group.Name}");
    }

    public async Task ShutdownManagedAppsAsync(CancellationToken ct = default)
    {
        _isShuttingDown = true;

        var managedApps = GetAppsSnapshot().Where(a => a.AutoLaunch || a.WatchdogEnabled).ToList();
        if (managedApps.Count == 0) return;

        _logger.LogInformation("Graceful shutdown: stopping {Count} managed apps in reverse-dependency order", managedApps.Count);
        var shutdownOrder = AppDependencyPlanner.BuildReverseShutdownOrder(managedApps);

        foreach (var app in shutdownOrder)
        {
            app.WatchdogEnabled = false;

            try
            {
                ct.ThrowIfCancellationRequested();

                if (!_processHelper.IsAppRunning(app.ProcessTarget)) continue;

                _logger.LogInformation("Shutting down: {Name}", app.Name);
                await _appLifecycleService.StopAsync(app, AppStopMode.Shutdown, ct);
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("Managed app shutdown cancelled while stopping {Name}", app.Name);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error shutting down {Name}", app.Name);
            }
        }

        _logger.LogInformation("Graceful shutdown complete");
    }

    private static string GetOperationFailureMessage(Exception ex, string fallbackResourceKey, AppItem app) =>
        ex is AppLifecycleException lifecycleException
            ? lifecycleException.Message
            : LocalizationService.T(fallbackResourceKey, app.Name, ex.Message);
}
