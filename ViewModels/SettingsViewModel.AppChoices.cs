using Microsoft.Win32;

namespace AppSwitcher.ViewModels;

public partial class SettingsViewModel
{
    private bool _syncingAppChoices;
    public ObservableCollection<OperatorScopeOption> DependencyChoices { get; } = [];
    public ObservableCollection<OperatorScopeOption> ScheduleDayChoices { get; } = [];

    private void RefreshAppChoices()
    {
        if (_syncingAppChoices) return;
        _syncingAppChoices = true;
        try
        {
            var dependsOn = SelectedApp?.DependsOn ?? [];
            // Names that no longer exist stay listed, so they can be unticked.
            ReplaceScopeEntries(DependencyChoices,
                SelectedApp == null ? [] : Apps.Where(app => app != SelectedApp).Select(app => app.Name.Trim()).Concat(dependsOn)
                    .Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)
                    .Select(name => new OperatorScopeOption { Key = name, Label = name, IsSelected = dependsOn.Contains(name, StringComparer.OrdinalIgnoreCase) }),
                OnDependencyChoiceChanged);

            var format = CultureInfo.GetCultureInfo(Settings.Language == "de" ? "de" : "en").DateTimeFormat;
            var days = SelectedApp?.ScheduleDays ?? ScheduleDays.All;
            ReplaceScopeEntries(ScheduleDayChoices,
                Enumerable.Range(1, 7).Select(offset => (DayOfWeek)(offset % 7)).Select(day => new OperatorScopeOption
                {
                    Key = day.ToString(), Label = format.GetDayName(day), IsSelected = SchedulerService.RunsOn(days, day)
                }),
                OnScheduleDayChoiceChanged);
        }
        finally { _syncingAppChoices = false; }
    }

    private void OnDependencyChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_syncingAppChoices || !CanEditApps || SelectedApp == null || sender is not OperatorScopeOption choice) return;
        _syncingAppChoices = true;
        try
        {
            var others = SelectedApp.DependsOn.Where(name => !name.Equals(choice.Key, StringComparison.OrdinalIgnoreCase));
            SelectedApp.DependsOn = choice.IsSelected ? [.. others, choice.Key] : [.. others];
        }
        finally { _syncingAppChoices = false; }
    }

    private void OnScheduleDayChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_syncingAppChoices || !CanEditApps || SelectedApp == null) return;
        _syncingAppChoices = true;
        try
        {
            SelectedApp.ScheduleDays = ScheduleDayChoices.Where(choice => choice.IsSelected)
                .Aggregate(ScheduleDays.None, (days, choice) => days | Enum.Parse<ScheduleDays>(choice.Key));
        }
        finally { _syncingAppChoices = false; }
    }

    /// <summary>Takes effect at once, like every Windows setting; it is not part of Save or Undo.</summary>
    public bool StartWithWindows
    {
        get => WindowsAutostart.IsEnabled(Registry.CurrentUser);
        set
        {
            if (!CanEditApps || !_mainVm.CanAdminister || value == StartWithWindows) return;
            try
            {
                WindowsAutostart.SetEnabled(Registry.CurrentUser, value);
                _mainVm.RecordAudit("AutostartChanged", _mainVm.CreateAuditActor(), "Success", value ? "Enabled" : "Disabled");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                _notificationService.Show(LocalizationService.T("Msg_UnexpectedError", ex.Message), NotificationType.Error);
            }
            OnPropertyChanged();
        }
    }
}
