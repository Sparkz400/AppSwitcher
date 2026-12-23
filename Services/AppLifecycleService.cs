using System.Collections.Concurrent;

namespace AppSwitcher.Services;

public enum AppStopMode
{
    ForceKill,
    Restart,
    Shutdown,
    /// <summary>Asks the app to close; throws <see cref="AppStillOpenException"/> instead of killing it.</summary>
    Close,
    /// <summary>Kills an app that stayed open after <see cref="Close"/>; its pre-stop hook has already run.</summary>
    ForceKillAfterClose
}

public enum AppLaunchKind
{
    ActivatedExisting,
    StartedNewProcess
}

public readonly record struct AppLaunchResult(AppLaunchKind Kind, bool FocusSucceeded = true)
{
    public bool StartedNewProcess => Kind == AppLaunchKind.StartedNewProcess;
}

internal enum AppLifecycleHookStage
{
    PreLaunch,
    PostLaunch,
    PreStop,
    PostStop
}

internal readonly record struct AppHookDefinition(string Path, string Args)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Path);
}

internal interface IAppHookRunner
{
    Task RunAsync(AppItem app, AppLifecycleHookStage stage, CancellationToken ct = default);
}

public interface IAppLifecycleService
{
    Task LaunchAsync(AppItem app, CancellationToken ct = default);
    Task StopAsync(AppItem app, AppStopMode mode, CancellationToken ct = default);
}

internal abstract class AppLifecycleException : InvalidOperationException
{
    protected AppLifecycleException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

internal sealed class AppHookExecutionException : AppLifecycleException
{
    public AppHookExecutionException(AppItem app, AppLifecycleHookStage stage, string reason, Exception? innerException = null)
        : base(
            LocalizationService.T("Msg_LifecycleHookFailed", app.Name, LocalizationService.T(stage.ToResourceKey()), reason),
            innerException)
    {
        App = app;
        Stage = stage;
        Reason = reason;
    }

    public AppItem App { get; }
    public AppLifecycleHookStage Stage { get; }
    public string Reason { get; }
}

internal sealed class AppStoppedBeforeReadyException(AppItem app)
    : AppLifecycleException(LocalizationService.T("Readiness_Stopped", app.Name));

/// <summary>The app was asked to close but is still open, for example because it asks whether to save.</summary>
internal sealed class AppStillOpenException(AppItem app)
    : AppLifecycleException(LocalizationService.T("Msg_StopFailed", app.Name, LocalizationService.T("Msg_StopStillRunning")));

internal sealed class AppStopFailedException : AppLifecycleException
{
    public AppStopFailedException(AppItem app, string reason, Exception? innerException = null)
        : base(LocalizationService.T("Msg_StopFailed", app.Name, reason), innerException)
    {
        App = app;
        Reason = reason;
    }

    public AppItem App { get; }
    public string Reason { get; }
}

internal sealed class ProcessHookRunner : IAppHookRunner
{
    private static readonly TimeSpan HookTimeout = TimeSpan.FromSeconds(30);

    public async Task RunAsync(AppItem app, AppLifecycleHookStage stage, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(app);

        var hook = stage.GetHook(app);
        if (!hook.IsConfigured)
            return;

        Process? process = null;
        try
        {
            var startInfo = BuildStartInfo(app, hook);
            process = Process.Start(startInfo);
            if (process == null)
            {
                throw new AppHookExecutionException(
                    app,
                    stage,
                    LocalizationService.T("Msg_LifecycleHookNoProcess"));
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(HookTimeout);

            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                TryKill(process);
                throw new AppHookExecutionException(
                    app,
                    stage,
                    LocalizationService.T("Msg_LifecycleHookTimedOut", (int)HookTimeout.TotalSeconds));
            }

            if (process.ExitCode != 0)
            {
                throw new AppHookExecutionException(
                    app,
                    stage,
                    LocalizationService.T("Msg_LifecycleHookExitCode", process.ExitCode));
            }
        }
        catch (OperationCanceledException)
        {
            if (process != null)
            {
                TryKill(process);
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
                catch (Exception ex) when (ex is TimeoutException or InvalidOperationException) { }
            }
            throw;
        }
        catch (AppHookExecutionException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AppHookExecutionException(app, stage, ex.Message, ex);
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static ProcessStartInfo BuildStartInfo(AppItem app, AppHookDefinition hook)
    {
        var configuredHookPath = hook.Path.Trim();
        var resolvedHookPath = ResolveConfiguredPath(configuredHookPath);
        var workingDirectory = ResolveWorkingDirectory(app, resolvedHookPath, configuredHookPath);
        var extension = Path.GetExtension(resolvedHookPath ?? configuredHookPath);

        var startInfo = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = workingDirectory
        };

        if (extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.FileName = "powershell.exe";
            startInfo.Arguments = string.Join(
                ' ',
                "-NoProfile",
                "-ExecutionPolicy",
                "Bypass",
                "-File",
                QuoteArgument(resolvedHookPath ?? configuredHookPath),
                hook.Args ?? string.Empty).Trim();
            return startInfo;
        }

        if (extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bat", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.FileName = "cmd.exe";
            // /s keeps cmd from stripping the first and last quote of a line that holds more than two.
            startInfo.Arguments = $"/d /s /c \"{QuoteArgument(resolvedHookPath ?? configuredHookPath)} {hook.Args}\"";
            return startInfo;
        }

        startInfo.FileName = resolvedHookPath ?? configuredHookPath;
        startInfo.Arguments = hook.Args ?? string.Empty;
        return startInfo;
    }

    private static string ResolveWorkingDirectory(AppItem app, string? resolvedHookPath, string configuredHookPath)
    {
        if (!string.IsNullOrWhiteSpace(app.WorkingDirectory))
            return app.WorkingDirectory;

        var hookDirectory = TryGetPathDirectory(resolvedHookPath)
                            ?? TryGetPathDirectory(configuredHookPath);
        if (!string.IsNullOrWhiteSpace(hookDirectory))
            return hookDirectory;

        var appDirectory = TryGetPathDirectory(app.Path);
        return appDirectory ?? Environment.CurrentDirectory;
    }

    private static string? TryGetPathDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        try
        {
            return Path.GetDirectoryName(Path.GetFullPath(path));
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveConfiguredPath(string configuredPath)
    {
        try
        {
            if (Path.IsPathRooted(configuredPath))
                return Path.GetFullPath(configuredPath);

            if (configuredHookPathHasDirectory(configuredPath))
                return Path.GetFullPath(configuredPath);

            var localCandidate = Path.GetFullPath(configuredPath);
            return File.Exists(localCandidate) ? localCandidate : null;
        }
        catch
        {
            return null;
        }

        static bool configuredHookPathHasDirectory(string path) =>
            path.Contains(Path.DirectorySeparatorChar) || path.Contains(Path.AltDirectorySeparatorChar);
    }

    private static string QuoteArgument(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "\"\"";

        return $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
    }
}

internal sealed class AppLifecycleService : IAppLifecycleService
{
    private static readonly TimeSpan ForceKillWaitTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CloseWaitTimeout = TimeSpan.FromSeconds(10);
    private readonly ProcessHelper _processHelper;
    private readonly IAppHookRunner _hookRunner;
    private readonly IServiceProvider _services;
    private readonly NotificationService _notifications;
    private readonly ILogger<AppLifecycleService> _logger;
    private readonly BoundedOperationGates _appLocks = new();
    // Cancelled by a stop, so a launch still waiting for readiness ends at once instead of polling a stopped app.
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _stopSignals = new(StringComparer.Ordinal);

    public AppLifecycleService(
        ProcessHelper processHelper,
        IAppHookRunner hookRunner,
        IServiceProvider services,
        NotificationService notifications,
        ILogger<AppLifecycleService> logger)
    {
        _processHelper = processHelper;
        _hookRunner = hookRunner;
        _services = services;
        _notifications = notifications;
        _logger = logger;
    }

    public async Task LaunchAsync(AppItem app, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(app);

        var focusDenied = false;
        var gate = await _appLocks.EnterAsync(app.ProcessTarget.Key, ct);
        var stopped = _stopSignals.GetOrAdd(app.ProcessTarget.Key, _ => new CancellationTokenSource()).Token;
        try
        {
            if (app.IsWebsite)
            {
                var result = await _processHelper.StartWebsiteAsync(app,
                    () => RunPreHookAsync(app, AppLifecycleHookStage.PreLaunch, ct), ct);
                if (result.StartedNewProcess)
                    await RunPostHookBestEffortAsync(app, AppLifecycleHookStage.PostLaunch, ct);
                focusDenied = !result.FocusSucceeded;
            }
            else if (_processHelper.IsAppRunning(app.ProcessTarget))
                await _processHelper.StartAppAsync(app, ct);
            else
            {
                await RunPreHookAsync(app, AppLifecycleHookStage.PreLaunch, ct);
                var launchResult = await _processHelper.StartAppAsync(app, ct);
                if (launchResult.StartedNewProcess)
                    await RunPostHookBestEffortAsync(app, AppLifecycleHookStage.PostLaunch, ct);
            }
        }
        finally
        {
            gate.Release();
        }

        // Readiness only observes; waiting outside the gate lets Stop and Kill act on an app that never becomes ready.
        using (var readiness = CancellationTokenSource.CreateLinkedTokenSource(ct, stopped))
        {
            try { await WaitForReadinessAsync(app, readiness.Token); }
            catch (OperationCanceledException) when (stopped.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new AppStoppedBeforeReadyException(app);
            }
        }
        if (focusDenied) throw BrowserBridgeService.Failure("FocusDenied");
    }

    private async Task WaitForReadinessAsync(AppItem app, CancellationToken ct)
    {
        if (app.Readiness == ReadinessMode.None) return;
        var readiness = _services.GetService<AppReadinessService>();
        if (readiness != null) await readiness.WaitAsync(app, ct);
        else { using var fallback = new AppReadinessService(_processHelper); await fallback.WaitAsync(app, ct); }
    }

    public async Task StopAsync(AppItem app, AppStopMode mode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(app);

        var gate = await _appLocks.EnterAsync(app.ProcessTarget.Key, ct);
        // Not disposed: a launch may still link to it, and it holds no timer.
        if (_stopSignals.TryRemove(app.ProcessTarget.Key, out var stopSignal)) stopSignal.Cancel();
        try
        {
            if (app.IsWebsite)
            {
                await RunPreHookAsync(app, AppLifecycleHookStage.PreStop, ct);
                ct.ThrowIfCancellationRequested();
                MarkExpectedStop(app);
                await _processHelper.StopWebsiteAsync(app, ct);
                await RunPostHookBestEffortAsync(app, AppLifecycleHookStage.PostStop, ct);
                return;
            }
            if (!_processHelper.IsAppRunning(app.ProcessTarget))
                return;

            if (mode != AppStopMode.ForceKillAfterClose)
                await RunPreHookAsync(app, AppLifecycleHookStage.PreStop, ct);
            ct.ThrowIfCancellationRequested();
            MarkExpectedStop(app);

            switch (mode)
            {
                case AppStopMode.Close:
                    // Without a window nothing can receive the request, so ask at once instead of waiting.
                    if (_processHelper.GetMainWindowHandle(app.ProcessTarget) != IntPtr.Zero)
                    {
                        _processHelper.CloseApp(app.ProcessTarget);
                        await WaitUntilAsync(() => !_processHelper.IsAppRunning(app.ProcessTarget), CloseWaitTimeout, ct);
                    }
                    if (_processHelper.IsAppRunning(app.ProcessTarget)) throw new AppStillOpenException(app);
                    break;
                case AppStopMode.ForceKill:
                case AppStopMode.ForceKillAfterClose:
                    _processHelper.KillApp(app.ProcessTarget);
                    await WaitForStoppedAsync(app, ForceKillWaitTimeout, ct);
                    break;
                case AppStopMode.Restart:
                    await StopGracefullyAsync(app, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1), ct);
                    break;
                case AppStopMode.Shutdown:
                    await StopGracefullyAsync(app, TimeSpan.FromSeconds(5), TimeSpan.Zero, ct);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
            }

            await RunPostHookBestEffortAsync(app, AppLifecycleHookStage.PostStop, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task StopGracefullyAsync(AppItem app, TimeSpan gracefulWait, TimeSpan waitAfterKill, CancellationToken ct)
    {
        _processHelper.CloseApp(app.ProcessTarget);
        await WaitUntilAsync(() => !_processHelper.IsAppRunning(app.ProcessTarget), gracefulWait, ct);

        if (_processHelper.IsAppRunning(app.ProcessTarget))
        {
            _logger.LogWarning("App {Name} did not exit gracefully, killing", app.Name);
            _processHelper.KillApp(app.ProcessTarget);

            if (waitAfterKill > TimeSpan.Zero)
                await Task.Delay(waitAfterKill, ct);

            await WaitForStoppedAsync(app, ForceKillWaitTimeout, ct);
        }
    }

    private async Task WaitForStoppedAsync(AppItem app, TimeSpan timeout, CancellationToken ct)
    {
        await WaitUntilAsync(() => !_processHelper.IsAppRunning(app.ProcessTarget), timeout, ct);

        if (_processHelper.IsAppRunning(app.ProcessTarget))
            throw new AppStopFailedException(app, LocalizationService.T("Msg_StopStillRunning"));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = Monotonic.Now + timeout;
        while (Monotonic.Now < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (condition())
                return;

            await Task.Delay(250, ct);
        }
    }

    private async Task RunPreHookAsync(AppItem app, AppLifecycleHookStage stage, CancellationToken ct)
    {
        try
        {
            await _hookRunner.RunAsync(app, stage, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AppHookExecutionException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AppHookExecutionException(app, stage, ex.Message, ex);
        }
    }

    private async Task RunPostHookBestEffortAsync(AppItem app, AppLifecycleHookStage stage, CancellationToken ct)
    {
        try
        {
            await _hookRunner.RunAsync(app, stage, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var hookException = ex as AppHookExecutionException
                                ?? new AppHookExecutionException(app, stage, ex.Message, ex);
            _logger.LogWarning(ex, "Lifecycle hook {Stage} failed for {Name}", stage, app.Name);
            _notifications.Show(hookException.Message, NotificationType.Error);
        }
    }

    private void MarkExpectedStop(AppItem app)
    {
        if (string.IsNullOrWhiteSpace(app.ProcessTarget.Path))
            return;

        if (_services.GetService(typeof(WatchdogService)) is WatchdogService watchdogService)
            watchdogService.ExpectStop(app.ProcessTarget);
    }
}

internal static class AppLifecycleHookExtensions
{
    public static AppHookDefinition GetHook(this AppLifecycleHookStage stage, AppItem app) =>
        stage switch
        {
            AppLifecycleHookStage.PreLaunch => new AppHookDefinition(app.PreLaunchHookPath, app.PreLaunchHookArgs),
            AppLifecycleHookStage.PostLaunch => new AppHookDefinition(app.PostLaunchHookPath, app.PostLaunchHookArgs),
            AppLifecycleHookStage.PreStop => new AppHookDefinition(app.PreStopHookPath, app.PreStopHookArgs),
            AppLifecycleHookStage.PostStop => new AppHookDefinition(app.PostStopHookPath, app.PostStopHookArgs),
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, null)
        };

    public static string ToResourceKey(this AppLifecycleHookStage stage) =>
        stage switch
        {
            AppLifecycleHookStage.PreLaunch => "Settings_PreLaunchHook",
            AppLifecycleHookStage.PostLaunch => "Settings_PostLaunchHook",
            AppLifecycleHookStage.PreStop => "Settings_PreStopHook",
            AppLifecycleHookStage.PostStop => "Settings_PostStopHook",
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, null)
        };
}
