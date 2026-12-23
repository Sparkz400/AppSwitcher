namespace AppSwitcher.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    public IReadOnlyList<BrowserProfileChoice> BrowserProfiles => _processHelper.BrowserProfiles;
    private readonly ConfigService _configService;
    private readonly ProcessHelper _processHelper;
    private readonly IAppLifecycleService _appLifecycleService;
    private readonly KioskService _kioskService;
    private readonly WatchdogService _watchdogService;
    private readonly NotificationService _notificationService;
    private readonly SecurityService _securityService;
    private readonly ThemeService _themeService;
    private readonly LocalizationService _localizationService;
    private readonly SchedulerService _schedulerService;
    private readonly ConfigDiffService _configDiffService;
    private readonly AuditLogService _auditLogService;
    private readonly SessionTimeoutService _sessionTimeoutService;
    private readonly HealthCheckService _healthCheckService;
    private readonly ResourceMonitorService _resourceMonitorService;
    private readonly ScreenLayoutService _screenLayoutService;
    private readonly WindowPolicyEnforcementService _windowPolicyEnforcementService;
    private readonly ConfigValidationService _configValidationService;
    private readonly CrashHistoryService _crashHistoryService;
    private readonly AppVersionService _appVersionService;
    private readonly ILogger<MainViewModel> _logger;
    private readonly DependencyLauncher _launcher;
    private readonly UpdateCheckService? _updateCheckService;
    public MaintenanceService? Maintenance { get; }

    private readonly HashSet<Window> _privilegedWindows = [];
    private readonly PinSignIn _pinSignIn;
    internal PinSignIn PinSignIn => _pinSignIn;
    private readonly SemaphoreSlim _kioskStateLock = new(1, 1);
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;
    private ObservableCollection<AppItem>? _observedApps;
    private ObservableCollection<GroupDefinition>? _observedGroups;
    private OperatorScopeSettings? _observedOperatorScope;
    private ConfigRoot? _persistedConfigSnapshot;
    private string _persistedConfigSignature = string.Empty;
    private readonly HashSet<string> _pendingConfigAuditSuppressionKeys = new(StringComparer.OrdinalIgnoreCase);
    private AppItem[] _appsSnapshot = [];
    private bool _isChecking;
    private bool _suppressSettingsNotifications;
    // True while Undo, Discard, import or restore copies saved values onto the live objects.
    internal bool IsRestoringConfig => _suppressSettingsNotifications;
    private bool _isShuttingDown;
    private int _shutdownState;
    private AppSettings? _observedSettings;
    private SettingsWindow? _settingsWindow;
    private int _openEditors;
    internal void BeginEditing() => _openEditors++;
    internal void EndEditing() => _openEditors = Math.Max(0, _openEditors - 1);
    private HealthDashboardWindow? _dashboardWindow;

    [ObservableProperty] private AppSettings _settings = new();
    [ObservableProperty] private ObservableCollection<AppItem> _apps = [];
    [ObservableProperty] private ObservableCollection<GroupDefinition> _groups = [];
    [ObservableProperty] private ObservableCollection<AppGroup> _groupedApps = [];
    [ObservableProperty] private ObservableCollection<AppItem> _pinnedApps = [];
    [ObservableProperty] private ObservableCollection<AppItem> _dashboardApps = [];
    [ObservableProperty] private ObservableCollection<AppItem> _monitoringApps = [];
    [ObservableProperty] private bool _showNeedsAttentionOnly;
    [ObservableProperty] private ObservableCollection<ScreenLayout> _layouts = [];
    [ObservableProperty] private bool _isMenuOpen;
    [ObservableProperty] private AccessLevel _currentAccessLevel = AccessLevel.None;

    internal AuditLogService AuditLogService => _auditLogService;
    internal KioskService KioskService => _kioskService;
    public bool IsSessionTimeoutActive => Settings.SessionTimeoutMinutes > 0;
    public bool CanManageApps => CurrentAccessLevel != AccessLevel.None;

    internal MainViewModel(
        ConfigService configService,
        ProcessHelper processHelper,
        IAppLifecycleService appLifecycleService,
        KioskService kioskService,
        WatchdogService watchdogService,
        NotificationService notificationService,
        SecurityService securityService,
        ThemeService themeService,
        LocalizationService localizationService,
        SchedulerService schedulerService,
        ConfigDiffService configDiffService,
        AuditLogService auditLogService,
        SessionTimeoutService sessionTimeoutService,
        HealthCheckService healthCheckService,
        ResourceMonitorService resourceMonitorService,
        ScreenLayoutService screenLayoutService,
        WindowPolicyEnforcementService windowPolicyEnforcementService,
        ConfigValidationService configValidationService,
        CrashHistoryService crashHistoryService,
        AppVersionService appVersionService,
        ILogger<MainViewModel> logger,
        MaintenanceService? maintenance = null, AppReadinessService? readiness = null, UpdateCheckService? updateCheckService = null)
    {
        _configService = configService;
        _processHelper = processHelper;
        _appLifecycleService = appLifecycleService;
        _kioskService = kioskService;
        _watchdogService = watchdogService;
        _notificationService = notificationService;
        _securityService = securityService;
        _pinSignIn = new PinSignIn(securityService);
        _themeService = themeService;
        _localizationService = localizationService;
        _schedulerService = schedulerService;
        _configDiffService = configDiffService;
        _auditLogService = auditLogService;
        _sessionTimeoutService = sessionTimeoutService;
        _healthCheckService = healthCheckService;
        _resourceMonitorService = resourceMonitorService;
        _screenLayoutService = screenLayoutService;
        _windowPolicyEnforcementService = windowPolicyEnforcementService;
        _configValidationService = configValidationService;
        _crashHistoryService = crashHistoryService;
        _appVersionService = appVersionService;
        _logger = logger;
        Maintenance = maintenance;
        _launcher = new DependencyLauncher(processHelper, appLifecycleService, readiness);
        _updateCheckService = updateCheckService;
        if (Maintenance != null) Maintenance.Changed += OnMaintenanceChanged;

        _kioskService.SetConfiguredAppTargetProvider(() =>
            Apps
                .Where(app => !string.IsNullOrWhiteSpace(app.Path))
                .Select(app => app.ProcessTarget)
                .ToArray());

        OnAppsChanged(Apps);
    }

    partial void OnCurrentAccessLevelChanged(AccessLevel value)
    {
        OnPropertyChanged(nameof(CanManageApps));
        OnPropertyChanged(nameof(CanAdminister));
        RebuildGroups();
    }

    partial void OnAppsChanged(ObservableCollection<AppItem> value)
    {
        if (_observedApps != null)
        {
            _observedApps.CollectionChanged -= OnAppsCollectionChanged;
            foreach (var app in _observedApps)
                app.PropertyChanged -= OnAppPropertyChanged;
        }

        _observedApps = value;
        _observedApps.CollectionChanged += OnAppsCollectionChanged;
        foreach (var app in _observedApps)
            app.PropertyChanged += OnAppPropertyChanged;
        RefreshAppsSnapshot();
    }

    partial void OnGroupsChanged(ObservableCollection<GroupDefinition> value)
    {
        if (_observedGroups != null)
            _observedGroups.CollectionChanged -= OnGroupsCollectionChanged;

        _observedGroups = value;
        _observedGroups.CollectionChanged += OnGroupsCollectionChanged;
    }

    public async Task InitializeAsync()
    {
        var config = await _configService.LoadAsync();
        await ApplyConfigAsync(config, showNotifications: false);
        MarkConfigAsPersisted(config);

        if (_securityService.NeedsRehash(Settings.AdminPasswordHash))
            _logger.LogInformation("Legacy password hash detected, will re-hash on next verification");

        RunStartupDiagnostics(config);
        StartProcessMonitor();

        _schedulerService.Start(GetAppsSnapshot);
        _healthCheckService.Start(GetAppsSnapshot);
        _resourceMonitorService.Start(GetAppsSnapshot, () => IsTelemetryVisible);
        _windowPolicyEnforcementService.Start(GetAppsSnapshot);

        StartSessionTimeout();

        _configService.ConfigChanged += OnConfigHotReloaded;
        _configService.StartWatching();

        _appVersionService.Start(() => [.. GetAppsSnapshot()]);

        _updateCheckService?.Start(() => Settings.CheckForUpdates, OnUpdateAvailable);

        // Startup actions begin after the launcher is visible; readiness waits must not hide the UI.
    }

    public void RegisterMainWindow(Window window)
    {
        PrepareWindow(window, privileged: false);
    }

    public void PrepareWindow(Window window, bool privileged)
    {
        AttachActivityTracking(window);
        _kioskService.RegisterOwnedWindow(window);

        if (privileged)
        {
            _privilegedWindows.Add(window);
            window.Closed += PrivilegedWindow_Closed;
        }
    }

    public void PrepareDialog(Window dialog, Window? owner = null, bool privileged = false)
    {
        PrepareWindow(dialog, privileged);
        if (owner != null)
            dialog.Owner = owner;
        else if (Application.Current?.MainWindow is Window mainWindow && dialog != mainWindow)
            dialog.Owner = mainWindow;
    }

    internal bool ConfirmOperation(string message, string details = "", bool destructive = false, string? confirmLabel = null)
    {
        if (CurrentAccessLevel == AccessLevel.None) return false;
        if (Application.Current is null) return true;
        var dialog = new ConfirmationDialog(message, details, destructive: destructive, confirmLabel: confirmLabel);
        PrepareDialog(dialog, (Window?)_settingsWindow ?? _dashboardWindow, privileged: true);
        return dialog.ShowDialog() == true && CurrentAccessLevel != AccessLevel.None;
    }

    private void PrivilegedWindow_Closed(object? sender, EventArgs e)
    {
        if (sender is not Window window)
            return;

        window.Closed -= PrivilegedWindow_Closed;
        _privilegedWindows.Remove(window);

        if (ReferenceEquals(window, _settingsWindow))
            _settingsWindow = null;
        if (ReferenceEquals(window, _dashboardWindow))
            _dashboardWindow = null;
    }

    private void AttachActivityTracking(Window window)
    {
        window.PreviewMouseDown += OnTrackedWindowActivity;
        window.PreviewMouseWheel += OnTrackedWindowActivity;
        window.PreviewKeyDown += OnTrackedWindowActivity;
        window.TouchDown += OnTrackedTouchActivity;
    }

    private void OnTrackedWindowActivity(object? sender, RoutedEventArgs e) => _sessionTimeoutService.ResetTimer();

    private void OnTrackedTouchActivity(object? sender, TouchEventArgs e) => _sessionTimeoutService.ResetTimer();

    partial void OnSettingsChanged(AppSettings value)
    {
        if (_observedSettings != null)
            _observedSettings.PropertyChanged -= OnSettingsPropertyChanged;

        if (_observedOperatorScope != null)
            _observedOperatorScope.PropertyChanged -= OnOperatorScopePropertyChanged;

        _observedSettings = value;
        _observedSettings.PropertyChanged += OnSettingsPropertyChanged;
        SetObservedOperatorScope(_observedSettings.OperatorScope);

        if (!_suppressSettingsNotifications)
            _ = RunApplySettingsStateAsync(showNotifications: false);
    }

    private void OnSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_suppressSettingsNotifications)
            return;

        if (e.PropertyName == nameof(AppSettings.KioskMode))
        {
            _ = RunApplyKioskStateAsync(showNotifications: true);
        }
        else if (e.PropertyName == nameof(AppSettings.Theme))
        {
            _themeService.ApplyTheme(Settings.Theme);
        }
        else if (e.PropertyName == nameof(AppSettings.Language))
        {
            _localizationService.ApplyLanguage(Settings.Language);
            RefreshLocalizedRuntimeState();
            RebuildGroups();
        }
        else if (e.PropertyName == nameof(AppSettings.OperatorScope))
        {
            SetObservedOperatorScope(Settings.OperatorScope);
            RebuildGroups();
        }
        else if (e.PropertyName == nameof(AppSettings.SessionTimeoutMinutes))
        {
            StartSessionTimeout();
            OnPropertyChanged(nameof(IsSessionTimeoutActive));
        }
    }

    public void RebuildGroups()
    {
        var visibleApps = GetVisibleAppsForAccess(CurrentAccessLevel);
        DashboardApps = new ObservableCollection<AppItem>(visibleApps);
        RefreshMonitoringApps();
        visibleApps = FilterLauncherApps(visibleApps, QuickFilter, Groups, Settings.Language);
        var expanded = GroupedApps.ToDictionary(g => g.Key, g => g.IsExpanded);
        var groups = new ObservableCollection<AppGroup>();

        var pinned = visibleApps.Where(a => a.IsPinned).OrderBy(a => a.SortOrder).ThenBy(a => a.Name).ToList();
        PinnedApps = new ObservableCollection<AppItem>(pinned);

        var ungrouped = visibleApps.Where(a => string.IsNullOrEmpty(a.Group) && !a.IsPinned)
            .OrderBy(a => a.SortOrder).ThenBy(a => a.Name).ToList();
        if (ungrouped.Count > 0)
            groups.Add(new AppGroup("", "") { Apps = new(ungrouped) });

        foreach (var g in visibleApps.Where(a => !string.IsNullOrEmpty(a.Group) && !a.IsPinned)
                     .GroupBy(a => a.Group, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var sorted = g.OrderBy(a => a.SortOrder).ThenBy(a => a.Name).ToList();
            var groupDef = Groups.FirstOrDefault(gd => string.Equals(gd.Key, g.Key, StringComparison.OrdinalIgnoreCase));
            var displayName = groupDef?.GetDisplayName(Settings.Language) ?? g.Key;
            groups.Add(new AppGroup(g.Key, displayName) { Apps = new(sorted) });
        }

        foreach (var group in groups)
            group.IsExpanded = !string.IsNullOrWhiteSpace(QuickFilter) || expanded.GetValueOrDefault(group.Key, true);
        GroupedApps = groups;
        OnPropertyChanged(nameof(HasLauncherMatches));
    }

    partial void OnShowNeedsAttentionOnlyChanged(bool value) => RefreshMonitoringApps();

    private void RefreshMonitoringApps()
    {
        var visible = DashboardApps.Where(app => !ShowNeedsAttentionOnly || app.NeedsAttention).ToArray();
        if (!MonitoringApps.SequenceEqual(visible)) MonitoringApps = new(visible);
    }

    [RelayCommand]
    private void ToggleMenu() => IsMenuOpen = !IsMenuOpen;

    [RelayCommand]
    private void TogglePin(AppItem? app)
    {
        if (app is null || !CanManageAppForCurrentAccess(app)) return;
        app.IsPinned = !app.IsPinned;
        RebuildGroups();
        SaveConfigInBackground();
    }

    [RelayCommand]
    private void OpenDashboard()
    {
        IsMenuOpen = false;
        var accessLevel = EnsureAuthenticated(AccessLevel.Operator);
        if (accessLevel == AccessLevel.None)
            return;

        if (_dashboardWindow?.IsLoaded == true)
        {
            _dashboardWindow.Activate();
            _dashboardWindow.Focus();
            return;
        }

        var dashboard = new HealthDashboardWindow { DataContext = this };
        PrepareWindow(dashboard, privileged: true);
        _dashboardWindow = dashboard;
        dashboard.Show();
    }

    [RelayCommand]
    private async Task OpenSettings()
    {
        IsMenuOpen = false;
        var accessLevel = EnsureAuthenticated(AccessLevel.Operator);
        if (accessLevel == AccessLevel.None)
            return;

        if (_settingsWindow?.IsLoaded == true)
        {
            _settingsWindow.Activate();
            _settingsWindow.Focus();
            return;
        }

        var vm = new SettingsViewModel(
            this,
            _configService,
            _securityService,
            _notificationService,
            _screenLayoutService,
            _sessionTimeoutService,
            accessLevel);

        var win = new SettingsWindow { DataContext = vm };
        PrepareWindow(win, privileged: true);
        _settingsWindow = win;
        win.ShowDialog();

        RebuildGroups();
        await Task.CompletedTask;
    }

    public async Task ShutdownAsync(CancellationToken ct = default, bool stopManagedApps = true)
    {
        if (Interlocked.Exchange(ref _shutdownState, 1) != 0)
            return;

        _isShuttingDown = true;
        _configService.ConfigChanged -= OnConfigHotReloaded;
        _configService.StopWatching();

        await StopBackgroundServicesAsync(ct);
        if (stopManagedApps) await ShutdownManagedAppsAsync(ct);
    }

    private async Task StopBackgroundServicesAsync(CancellationToken ct)
    {
        await StopServiceAsync("scheduler", () => _schedulerService.StopAsync());
        await StopProcessMonitorAsync();
        await StopServiceAsync("health checks", () => _healthCheckService.StopAsync());
        await StopServiceAsync("resource monitor", () => _resourceMonitorService.StopAsync());
        await StopServiceAsync("window policy enforcement", () => _windowPolicyEnforcementService.StopAsync());
        await StopServiceAsync("version monitor", () => _appVersionService.StopAsync());
        if (_updateCheckService != null) await StopServiceAsync("update check", _updateCheckService.StopAsync);
        await StopServiceAsync("session timeout", () => _sessionTimeoutService.StopAsync());

        ct.ThrowIfCancellationRequested();
    }

    private async Task StopServiceAsync(string serviceName, Func<Task> stopAsync)
    {
        try
        {
            await stopAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to stop {ServiceName}", serviceName);
        }
    }

    private IReadOnlyList<AppItem> GetAppsSnapshot() => _appsSnapshot;

    private void RefreshAppsSnapshot()
    {
        _appsSnapshot = [.. Apps];
    }

    private void OnAppsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (var app in e.OldItems.OfType<AppItem>())
                app.PropertyChanged -= OnAppPropertyChanged;
        }

        if (e.NewItems != null)
        {
            foreach (var app in e.NewItems.OfType<AppItem>())
                app.PropertyChanged += OnAppPropertyChanged;
        }

        RefreshAppsSnapshot();

        if (!_suppressSettingsNotifications)
            RebuildGroups();
    }

    private void OnGroupsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (!_suppressSettingsNotifications)
            RebuildGroups();
    }

    private void OnAppPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_suppressSettingsNotifications)
            return;

        if (e.PropertyName == nameof(AppItem.NeedsAttention)) RefreshMonitoringApps();

        if (e.PropertyName == nameof(AppItem.Group)
            || e.PropertyName == nameof(AppItem.IsPinned)
            || e.PropertyName == nameof(AppItem.SortOrder)
            || e.PropertyName == nameof(AppItem.Name))
        {
            RebuildGroups();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _autoLaunchLifetime.Cancel();
        _autoLaunchLifetime.Dispose();
        _monitorCts?.Cancel();
        if (Maintenance != null) Maintenance.Changed -= OnMaintenanceChanged;
        if (_observedSettings != null)
            _observedSettings.PropertyChanged -= OnSettingsPropertyChanged;
        if (_observedOperatorScope != null)
            _observedOperatorScope.PropertyChanged -= OnOperatorScopePropertyChanged;
        if (_observedApps != null)
        {
            _observedApps.CollectionChanged -= OnAppsCollectionChanged;
            foreach (var app in _observedApps)
                app.PropertyChanged -= OnAppPropertyChanged;
        }
        if (_observedGroups != null)
            _observedGroups.CollectionChanged -= OnGroupsCollectionChanged;
        _monitorCts?.Dispose();
        _schedulerService.Dispose();
        _sessionTimeoutService.Dispose();
        _healthCheckService.Dispose();
        _resourceMonitorService.Dispose();
        _appVersionService.Dispose();
    }
}
