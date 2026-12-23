namespace AppSwitcher.ViewModels;

public partial class MainViewModel
{
    public bool ShouldPreventLauncherClose() => Settings.KioskMode && !_isShuttingDown && !Application.Current.Dispatcher.HasShutdownStarted;

    private async Task RunApplySettingsStateAsync(bool showNotifications)
    {
        try
        {
            await ApplySettingsStateAsync(showNotifications);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply settings state");
            _notificationService.Show(LocalizationService.T("Msg_UnexpectedError", ex.Message), NotificationType.Error);
        }
    }

    private async Task RunApplyKioskStateAsync(bool showNotifications)
    {
        try
        {
            await ApplyKioskStateAsync(showNotifications);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply kiosk state");
            _notificationService.Show(LocalizationService.T("Msg_KioskWarnKeyboardFilterFailed"), NotificationType.Warning);
        }
    }

    private async Task ApplySettingsStateAsync(bool showNotifications)
    {
        SetObservedOperatorScope(Settings.OperatorScope);
        StartSessionTimeout();
        _themeService.ApplyTheme(Settings.Theme);
        _localizationService.ApplyLanguage(Settings.Language);
        _kioskService.Status.DeploymentNotes = LocalizationService.T("Settings_KioskDeploymentNotes");
        await ApplyKioskStateAsync(showNotifications);
        _kioskService.RefreshStatus();
    }

    private async Task ApplyKioskStateAsync(bool showNotifications)
    {
        await _kioskStateLock.WaitAsync();
        try
        {
            var requestedState = Settings.KioskMode;
            if (Settings.KioskMode)
            {
                // The machine-level step needs a UAC prompt. Only a signed-in admin turning kiosk on should see it, never an
                // unattended start: the key blocks it sets already survive reboots.
                var result = await _kioskService.ActivateAsync(applyMachineLockdown: CurrentAccessLevel == AccessLevel.Admin);
                if (showNotifications)
                {
                    _notificationService.Show(LocalizationService.T("Msg_KioskActivated"), NotificationType.Info);
                    ShowKioskLimitationsIfNeeded();
                    RecordAudit(
                        "KioskToggled",
                        CreateAuditActor(),
                        "Success",
                        "Enabled",
                        BuildKioskAuditDetails(requestedState, result.Message));
                    RegisterConfigAuditSuppression("settings.kioskmode");
                }
            }
            else
            {
                var result = await _kioskService.DeactivateAsync();
                if (_kioskService.IsActive)
                {
                    RevertKioskModeSetting();
                    if (showNotifications)
                    {
                        ShowKioskDeactivationWarning();
                        RecordAudit(
                            "KioskToggled",
                            CreateAuditActor(),
                            "Blocked",
                            "Disabled",
                            BuildKioskAuditDetails(requestedState, result.Message));
                    }
                    return;
                }

                if (showNotifications)
                {
                    _notificationService.Show(LocalizationService.T("Msg_KioskDeactivated"), NotificationType.Info);
                    RecordAudit(
                        "KioskToggled",
                        CreateAuditActor(),
                        "Success",
                        "Disabled",
                        BuildKioskAuditDetails(requestedState, result.Message));
                    RegisterConfigAuditSuppression("settings.kioskmode");
                }
            }
        }
        catch (Exception)
        {
            if (showNotifications)
            {
                RecordAudit(
                    "KioskToggled",
                    CreateAuditActor(),
                    "Failed",
                    Settings.KioskMode ? "Enabled" : "Disabled",
                    "The kiosk operation threw an exception.");
            }

            throw;
        }
        finally
        {
            _kioskStateLock.Release();
        }
    }

    private string BuildKioskAuditDetails(bool requestedState, string serviceMessage)
    {
        var result = _kioskService.LastMachineLockdownResult;
        return string.Join("; ", new[]
        {
            $"Requested: {(requestedState ? "Enabled" : "Disabled")}",
            $"MachineState: {result.State}",
            string.IsNullOrWhiteSpace(serviceMessage) ? string.Empty : serviceMessage,
            string.IsNullOrWhiteSpace(result.Message) || string.Equals(result.Message, serviceMessage, StringComparison.Ordinal)
                ? string.Empty
                : result.Message
        }.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private void ShowKioskLimitationsIfNeeded()
    {
        if (!string.IsNullOrWhiteSpace(_kioskService.Status.LimitedProtectionMessage))
        {
            _notificationService.Show(_kioskService.Status.LimitedProtectionMessage, NotificationType.Warning);
        }
    }

    private void ShowKioskDeactivationWarning()
    {
        var message = _kioskService.Status.KeyboardFilterStatusMessage;
        if (string.IsNullOrWhiteSpace(message))
            message = LocalizationService.T("Msg_KioskWarnKeyboardFilterFailed");

        _notificationService.Show(message, NotificationType.Warning);
    }

    private void RevertKioskModeSetting()
    {
        _suppressSettingsNotifications = true;
        try
        {
            Settings.KioskMode = true;
        }
        finally
        {
            _suppressSettingsNotifications = false;
        }
    }
}
