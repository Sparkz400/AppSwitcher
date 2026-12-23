namespace AppSwitcher.Services;

/// <summary>Starts an app after everything it depends on. The launcher, auto-launch, workspaces and schedules all use it.</summary>
internal sealed class DependencyLauncher(ProcessHelper processHelper, IAppLifecycleService lifecycle, AppReadinessService? readiness)
{
    /// <param name="launchedKeys">Targets already started by the same operation, so apps sharing a dependency start it once.</param>
    /// <param name="onStarted">Called for every app this call started; the exception is null when the start succeeded.</param>
    public async Task LaunchAsync(AppItem requestedApp, IReadOnlyList<AppItem> allApps, ISet<string> launchedKeys, CancellationToken ct,
        bool activateIfAlreadyRunning = false, Func<AppItem, bool>? canLaunchApp = null, Action<AppItem, Exception?>? onStarted = null)
    {
        foreach (var plannedApp in AppDependencyPlanner.BuildLaunchPlan([requestedApp], allApps))
        {
            ct.ThrowIfCancellationRequested();

            if (canLaunchApp != null && !canLaunchApp(plannedApp))
                throw new InvalidOperationException(LocalizationService.T("Launch_OutsideScope", plannedApp.Name));

            foreach (var name in plannedApp.DependsOn)
                if (AppDependencyPlanner.FindByName(allApps, name) is { } dependency && !processHelper.IsAppRunning(dependency.ProcessTarget))
                    throw new InvalidOperationException(LocalizationService.T("Launch_DependencyNotRunning", dependency.Name));

            var key = plannedApp.ProcessTarget.Key;
            if (processHelper.IsAppRunning(plannedApp.ProcessTarget))
            {
                if (readiness != null) await readiness.WaitAsync(plannedApp, ct);
                launchedKeys.Add(key);

                if (activateIfAlreadyRunning && ReferenceEquals(plannedApp, requestedApp))
                    await lifecycle.LaunchAsync(plannedApp, ct);
                continue;
            }

            if (launchedKeys.Contains(key))
                continue;

            if (plannedApp.LaunchDelay > 0)
                await Task.Delay(plannedApp.LaunchDelay, ct);

            try { await lifecycle.LaunchAsync(plannedApp, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                onStarted?.Invoke(plannedApp, ex);
                throw;
            }
            launchedKeys.Add(key);
            onStarted?.Invoke(plannedApp, null);
        }
    }
}
