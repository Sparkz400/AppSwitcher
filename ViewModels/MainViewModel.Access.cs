namespace AppSwitcher.ViewModels;

public partial class MainViewModel
{
    private void SetObservedOperatorScope(OperatorScopeSettings? scope)
    {
        if (_observedOperatorScope != null)
            _observedOperatorScope.PropertyChanged -= OnOperatorScopePropertyChanged;

        _observedOperatorScope = scope ?? new OperatorScopeSettings();
        _observedOperatorScope.PropertyChanged += OnOperatorScopePropertyChanged;
    }

    private void OnOperatorScopePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_suppressSettingsNotifications)
            return;

        if (e.PropertyName == nameof(OperatorScopeSettings.AllowedAppNames)
            || e.PropertyName == nameof(OperatorScopeSettings.AllowedGroupKeys)
            || e.PropertyName == nameof(OperatorScopeSettings.Restricted))
        {
            RebuildGroups();
        }
    }

    private void StartSessionTimeout()
    {
        _sessionTimeoutService.UpdateTimeout(Settings.SessionTimeoutMinutes, OnSessionTimedOut);
        OnPropertyChanged(nameof(IsSessionTimeoutActive));
    }

    private void OnSessionTimedOut()
    {
        // The timer also runs while nobody is signed in; there is no session to end then.
        if (CurrentAccessLevel == AccessLevel.None) return;
        EndSession("Msg_SessionTimedOut");
    }

    [RelayCommand]
    private void SignOut()
    {
        if (CurrentAccessLevel == AccessLevel.None) return;
        RecordAudit("SignOut", CreateAuditActor(CurrentAccessLevel), "Success", "Access");
        IsMenuOpen = false;
        EndSession("Msg_SignedOut");
    }

    private void EndSession(string messageKey)
    {
        CurrentAccessLevel = AccessLevel.None;

        foreach (var window in _privilegedWindows.ToArray())
        {
            try
            {
                window.Close();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not close privileged window {WindowTitle} on session timeout", window.Title);
            }
        }

        _notificationService.Show(LocalizationService.T(messageKey), NotificationType.Warning);
    }

    internal Func<string> AuditUserProvider { get; set; } = GetCurrentWindowsUser;
    internal AuditActor CreateAuditActor(AccessLevel? accessLevelOverride = null)
    {
        var accessLevel = accessLevelOverride ?? CurrentAccessLevel;
        return new AuditActor(MapAccessLevelToAuditRole(accessLevel), AuditUserProvider());
    }

    internal static AuditActor CreateExternalAuditActor() => new("External", "Unknown");

    internal void RecordAudit(string action, AuditActor actor, string outcome, string target, string details = "") =>
        _auditLogService.Record(action, actor, outcome, target, details);

    internal IReadOnlyList<AppItem> GetVisibleAppsForAccess(AccessLevel accessLevel) =>
        ResolveVisibleApps(Apps, accessLevel, Settings.OperatorScope);

    internal IReadOnlyList<GroupDefinition> GetVisibleGroupsForAccess(AccessLevel accessLevel) =>
        ResolveVisibleGroups(Groups, GetVisibleAppsForAccess(accessLevel), accessLevel, Settings.OperatorScope);

    internal bool CanAccessAppForAccessLevel(AppItem? app, AccessLevel accessLevel) =>
        app != null
        && (accessLevel != AccessLevel.Operator
            || ResolveVisibleApps([app], accessLevel, Settings.OperatorScope).Count > 0);

    private bool CanAccessAppForCurrentAccess(AppItem? app) => CanAccessAppForAccessLevel(app, CurrentAccessLevel);

    private bool CanManageAppForCurrentAccess(AppItem? app) =>
        CurrentAccessLevel != AccessLevel.None && CanAccessAppForCurrentAccess(app);

    private bool CanManageGroupForCurrentAccess(AppGroup? group) =>
        group != null && CurrentAccessLevel != AccessLevel.None && group.Apps.Any(CanAccessAppForCurrentAccess);

    internal static IReadOnlyList<AppItem> ResolveVisibleApps(
        IEnumerable<AppItem> apps,
        AccessLevel accessLevel,
        OperatorScopeSettings? scope)
    {
        var appList = apps.ToList();
        if (accessLevel != AccessLevel.Operator || scope == null || !scope.HasRestrictions)
            return appList;

        var allowedAppNames = scope.AllowedAppNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allowedGroupKeys = scope.AllowedGroupKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        return appList
            .Where(app =>
            {
                var appName = OperatorScopeSettings.NormalizeEntry(app.Name);
                var groupKey = OperatorScopeSettings.NormalizeEntry(app.Group);
                return (!string.IsNullOrEmpty(appName) && allowedAppNames.Contains(appName))
                       || (!string.IsNullOrEmpty(groupKey) && allowedGroupKeys.Contains(groupKey));
            })
            .ToList();
    }

    internal static IReadOnlyList<GroupDefinition> ResolveVisibleGroups(
        IEnumerable<GroupDefinition> groups,
        IEnumerable<AppItem> visibleApps,
        AccessLevel accessLevel,
        OperatorScopeSettings? scope)
    {
        var groupList = groups.ToList();
        if (accessLevel != AccessLevel.Operator || scope == null || !scope.HasRestrictions)
            return groupList;

        var visibleGroupKeys = scope.AllowedGroupKeys
            .Concat(visibleApps
                .Select(app => OperatorScopeSettings.NormalizeEntry(app.Group))
                .Where(groupKey => !string.IsNullOrEmpty(groupKey)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return groupList
            .Where(group => visibleGroupKeys.Contains(OperatorScopeSettings.NormalizeEntry(group.Key)))
            .ToList();
    }

    private AccessLevel EnsureAuthenticated(AccessLevel minimumLevel)
    {
        if (CurrentAccessLevel >= minimumLevel)
        {
            _sessionTimeoutService.ResetTimer();
            return CurrentAccessLevel;
        }

        var outcome = _pinSignIn.SignIn(Settings, minimumLevel, PromptPin);
        if (outcome.Message != null)
            _notificationService.Show(outcome.Message, outcome.MessageType);
        if (outcome.Denied)
            RecordAudit("Authentication", CreateAuditActor(AccessLevel.None), "Denied", "Access");
        if (outcome.Level == AccessLevel.None)
            return AccessLevel.None;
        if (outcome.HashesChanged)
            SaveConfigInBackground(new ConfigSaveAuditOptions(ActorOverride: CreateAuditActor(outcome.Level)));

        CurrentAccessLevel = outcome.Level;
        _sessionTimeoutService.ResetTimer();
        return outcome.Level;
    }

    private string? PromptPin(bool setNewPin)
    {
        var dialog = new PasswordDialog { IsSetMode = setNewPin };
        PrepareDialog(dialog);
        return dialog.ShowDialog() == true ? dialog.Password : null;
    }

    private static string MapAccessLevelToAuditRole(AccessLevel accessLevel) =>
        accessLevel switch
        {
            AccessLevel.Admin => "Admin",
            AccessLevel.Operator => "Operator",
            _ => "System"
        };

    private static string GetCurrentWindowsUser()
    {
        var user = Environment.UserName;
        var domain = Environment.UserDomainName;

        if (string.IsNullOrWhiteSpace(user))
            return "Unknown";

        return string.IsNullOrWhiteSpace(domain) ? user : $@"{domain}\{user}";
    }
}
