namespace AppSwitcher.ViewModels;

public partial class MainViewModel
{
    internal string DescribeConfigChanges(ConfigRoot incoming) =>
        _configDiffService.Compute(new ConfigRoot { Settings = Settings, Apps = [.. Apps], Groups = [.. Groups], Layouts = [.. Layouts] }, incoming)
            .BuildDetails(Environment.NewLine);

    private void OnConfigHotReloaded(ConfigRoot config)
    {
        if (!UiDispatcher.TryBeginInvoke(() => _ = ApplyHotReloadedConfigAsync(config)))
        {
            _logger.LogDebug("Ignoring config hot-reload because the UI dispatcher is shutting down");
        }
    }

    internal async Task ApplyHotReloadedConfigAsync(ConfigRoot config)
    {
        try
        {
            var validation = _configValidationService.Validate(config);
            if (validation.HasErrors)
            {
                _configValidationService.LogIssues(validation);
                _notificationService.Show(
                    LocalizationService.T(
                        "Msg_ConfigHotReloadRejected",
                        ConfigValidationService.BuildSummary(validation.Errors)),
                    NotificationType.Error);
                _logger.LogWarning("Rejected hot-reloaded configuration because of blocking validation errors");
                return;
            }

            if (HasUnsavedLocalConfigChanges())
            {
                _notificationService.Show(
                    LocalizationService.T("Msg_ConfigHotReloadSkippedDirty"),
                    NotificationType.Warning);
                _logger.LogWarning("Skipped hot-reloaded configuration because local unsaved changes are present");
                return;
            }

            var oldConfig = BuildCurrentConfigRoot();
            var diff = _configDiffService.Compute(oldConfig, config);
            _configDiffService.Log(diff);

            // The config file is writable by the signed-in Windows user, so a file edit is not proof of PIN access.
            if (diff.TouchesProtectedSettings)
            {
                RecordAudit("ConfigChanged", CreateExternalAuditActor(), "Denied", "Configuration", diff.BuildDetails());
                // Put the last saved file back; otherwise the refused edit would simply load at the next start.
                await _configService.SaveAsync(CloneConfigRoot(_persistedConfigSnapshot ?? oldConfig), createBackup: false);
                _notificationService.Show(LocalizationService.T("Msg_ConfigHotReloadProtected"), NotificationType.Error);
                _logger.LogWarning("Rejected hot-reloaded configuration because it changes PINs, kiosk mode, operator scope or hooks");
                return;
            }

            // Nothing changed (e.g. a scanner touched the file): keep live app state instead of rebuilding it.
            if (!diff.HasChanges)
                return;

            await ApplyConfigAsync(config, showNotifications: false);
            MarkConfigAsPersisted(config);

            if (diff.HasChanges)
            {
                RecordAudit(
                    "ConfigChanged",
                    CreateExternalAuditActor(),
                    "Success",
                    "Configuration",
                    diff.BuildDetails());
            }

            var diffSummary = diff.BuildSummary();
            var message = string.IsNullOrEmpty(diffSummary)
                ? LocalizationService.T("Msg_ConfigHotReloaded")
                : $"{LocalizationService.T("Msg_ConfigHotReloaded")}: {diffSummary}";

            _notificationService.Show(message, NotificationType.Info);
            _logger.LogInformation("Config hot-reloaded and applied");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply hot-reloaded configuration");
        }
    }

    private void RegisterConfigAuditSuppression(params string[] keys)
    {
        foreach (var key in keys.Where(key => !string.IsNullOrWhiteSpace(key)))
            _pendingConfigAuditSuppressionKeys.Add(key);
    }

    public sealed record ConfigSaveAuditOptions(
        AuditActor? ActorOverride = null,
        bool SuppressGenericConfigAudit = false,
        IReadOnlyCollection<string>? SuppressedChangeKeys = null);

    public async Task SaveConfigAsync(ConfigSaveAuditOptions? auditOptions = null, bool createBackup = true)
    {
        try
        {
            for (int i = 0; i < Apps.Count; i++)
                Apps[i].SortOrder = i;

            // Freeze the saved version before awaiting I/O. Edits made while saving
            // must remain dirty instead of being mistaken for persisted changes.
            var root = CloneConfigRoot(BuildCurrentConfigRoot());
            EnsureConfigCanBeApplied(root, notifyFailure: true);
            var diff = BuildPersistedConfigDiff(root);
            await _configService.SaveAsync(root, createBackup);
            RecordConfigSaveAudit(root, diff, auditOptions);
            MarkConfigAsPersisted(root);
            _pendingConfigAuditSuppressionKeys.Clear();
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Configuration save blocked by validation");
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save configuration");
            _notificationService.Show(LocalizationService.T("Msg_SaveFailed"), NotificationType.Error);
            throw;
        }
    }

    public void SaveConfigInBackground(ConfigSaveAuditOptions? auditOptions = null)
    {
        // Background changes join the preview; only explicit Save persists it.
        if (_openEditors > 0) return;
        _ = SaveConfigInBackgroundCore(auditOptions);
    }

    private async Task SaveConfigInBackgroundCore(ConfigSaveAuditOptions? auditOptions)
    {
        try
        {
            await SaveConfigAsync(auditOptions, createBackup: false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Background config save failure already surfaced");
        }
    }

    public async Task ApplyConfigAsync(ConfigRoot config, bool showNotifications = false)
    {
        ArgumentNullException.ThrowIfNull(config);
        EnsureConfigCanBeApplied(config, notifyFailure: false);

        // Import and restore can switch kiosk; announce and audit that like a direct toggle (not the first load at startup).
        var kioskSwitched = _observedSettings != null && config.Settings.KioskMode != Settings.KioskMode;
        showNotifications |= kioskSwitched;
        _suppressSettingsNotifications = true;
        try
        {
            if (_observedSettings == null)
                Settings = config.Settings;
            else
                CopySettings(config.Settings, Settings);

            SyncCollection(Apps, MergeAppsById(config.Apps));
            SyncCollection(Groups, config.Groups);
            SyncCollection(Layouts, config.Layouts ?? []);
            RefreshAppsSnapshot();
            RebuildGroups();
        }
        finally
        {
            _suppressSettingsNotifications = false;
        }

        await ApplySettingsStateAsync(showNotifications);
    }

    private ConfigRoot BuildCurrentConfigRoot() =>
        new()
        {
            Settings = Settings,
            Groups = [.. Groups],
            Apps = [.. Apps],
            Layouts = [.. Layouts]
        };

    public void MarkConfigAsPersisted(ConfigRoot? config = null)
    {
        var snapshot = CloneConfigRoot(config ?? BuildCurrentConfigRoot());
        _persistedConfigSnapshot = snapshot;
        _persistedConfigSignature = CreateConfigSignature(snapshot);
        OnPropertyChanged(nameof(HasUnsavedConfiguration));
    }

    private void EnsureConfigCanBeApplied(ConfigRoot config, bool notifyFailure)
    {
        var validation = _configValidationService.Validate(config);
        if (!validation.HasErrors)
            return;

        _configValidationService.LogIssues(validation);
        var summary = ConfigValidationService.BuildSummary(validation.Errors);

        if (notifyFailure)
        {
            _notificationService.Show(
                LocalizationService.T("Msg_ConfigValidationFailed", summary),
                NotificationType.Error);
        }

        throw new InvalidOperationException(summary);
    }

    private bool HasUnsavedLocalConfigChanges() =>
        !string.Equals(_persistedConfigSignature, CreateConfigSignature(BuildCurrentConfigRoot()), StringComparison.Ordinal);

    internal bool HasUnsavedConfiguration => HasUnsavedLocalConfigChanges();

    private static string CreateConfigSignature(ConfigRoot config) =>
        JsonSerializer.Serialize(config, AppJsonOptions.Default);

    private ConfigDiffResult BuildPersistedConfigDiff(ConfigRoot currentConfig)
    {
        var baseline = _persistedConfigSnapshot ?? CloneConfigRoot(currentConfig);
        return _configDiffService.Compute(baseline, currentConfig);
    }

    private void RecordConfigSaveAudit(ConfigRoot savedConfig, ConfigDiffResult diff, ConfigSaveAuditOptions? auditOptions)
    {
        ArgumentNullException.ThrowIfNull(savedConfig);
        ArgumentNullException.ThrowIfNull(diff);

        if (auditOptions?.SuppressGenericConfigAudit == true)
            return;

        var actor = auditOptions?.ActorOverride;
        if (actor == null && CurrentAccessLevel != AccessLevel.None)
            actor = CreateAuditActor();

        if (actor == null)
            return;

        var suppressedKeys = _pendingConfigAuditSuppressionKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (auditOptions?.SuppressedChangeKeys != null)
            suppressedKeys.UnionWith(auditOptions.SuppressedChangeKeys.Where(key => !string.IsNullOrWhiteSpace(key)));

        var filteredDiff = diff.WithoutKeys(suppressedKeys);
        if (!filteredDiff.HasChanges)
            return;

        RecordAudit(
            "ConfigChanged",
            actor,
            "Success",
            "Configuration",
            filteredDiff.BuildDetails());
    }

    private static ConfigRoot CloneConfigRoot(ConfigRoot config)
    {
        var json = JsonSerializer.Serialize(config, AppJsonOptions.Default);
        return JsonSerializer.Deserialize<ConfigRoot>(json, AppJsonOptions.Default)
               ?? throw new InvalidOperationException("Could not clone configuration snapshot.");
    }

    private static void SyncCollection<T>(ObservableCollection<T> target, IEnumerable<T> source)
    {
        target.Clear();
        foreach (var item in source)
            target.Add(item);
    }

    private static void CopySettings(AppSettings source, AppSettings target)
    {
        foreach (var property in typeof(AppSettings).GetProperties()
                     .Where(property => property.CanRead && property.CanWrite))
        {
            property.SetValue(target, property.GetValue(source));
        }
    }
}
