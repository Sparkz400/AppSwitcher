namespace AppSwitcher.Services;

public static class AppPaths
{
    // Set only by the friend test executable, never by production startup arguments.
    internal static string? IsolatedDataDirectory { get; set; }
    private const string AppDirectoryName = "AppSwitcher";

    public static string DataDirectory
    {
        get
        {
            if (IsolatedDataDirectory is { } isolated)
            {
                Directory.CreateDirectory(isolated);
                return isolated;
            }
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                AppDirectoryName);
            Directory.CreateDirectory(path);
            return path;
        }
    }

    public static string ConfigFilePath => Path.Combine(DataDirectory, "app_config.json");

    public static string ConfigBackupDirectory
    {
        get
        {
            var path = Path.Combine(DataDirectory, "config_backups");
            Directory.CreateDirectory(path);
            return path;
        }
    }

    public static string LogDirectory
    {
        get
        {
            var path = Path.Combine(DataDirectory, "logs");
            Directory.CreateDirectory(path);
            return path;
        }
    }

    public static string AuditLogPath => Path.Combine(DataDirectory, "audit_log.csv");

    // Not created here: a folder created by the non-elevated app would be owned by, and writable for, the operator.
    // Only the elevated kiosk helper creates it, with an administrators-only ACL.
    public static string MachineDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        AppDirectoryName);

    public static string KioskMachineStateFilePath => Path.Combine(MachineDataDirectory, "kiosk-machine-state.json");

    public static string WatchdogCircuitFilePath => Path.Combine(DataDirectory, "watchdog_circuits.json");

    public static string PinAttemptsFilePath => Path.Combine(DataDirectory, "pin_attempts");

    public static string ScheduledLaunchesFilePath => Path.Combine(DataDirectory, "scheduled_launches.json");

    // Only the folder next to the exe: the working directory is whatever a shortcut or shell says and is not ours.
    public static IEnumerable<string> GetLegacyConfigPaths() =>
        new[] { Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app_config.json") }
            .Where(path => !string.Equals(path, ConfigFilePath, StringComparison.OrdinalIgnoreCase));
}
