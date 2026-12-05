namespace AppSwitcher.Services;

public class CrashHistoryService
{
    private readonly ILogger<CrashHistoryService> _logger;
    private readonly string _crashLogPath;
    private readonly object _sync = new();

    public CrashHistoryService(ILogger<CrashHistoryService> logger)
    {
        _logger = logger;
        _crashLogPath = Path.Combine(AppPaths.DataDirectory, "crash_history.csv");
    }

    public virtual void RecordCrash(string appName, string appPath)
    {
        WriteEntry(appName, appPath, "Crash");
    }

    public virtual void RecordRestart(string appName, string appPath, int attemptNumber)
    {
        WriteEntry(appName, appPath, $"Restart (attempt {attemptNumber})");
    }

    public virtual void RecordEvent(string appName, string appPath, string eventType)
    {
        WriteEntry(appName, appPath, eventType);
    }

    private void WriteEntry(string appName, string appPath, string eventType)
    {
        try
        {
            lock (_sync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_crashLogPath)!);
                AuditLogService.RotateIfNeeded(_crashLogPath);
                var needsHeader = !File.Exists(_crashLogPath);
                using var writer = new StreamWriter(_crashLogPath, append: true);
                if (needsHeader)
                    writer.WriteLine("Timestamp,AppName,AppPath,Event");
                writer.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss},{AuditLogService.EscapeCsv(appName)},{AuditLogService.EscapeCsv(appPath)},{AuditLogService.EscapeCsv(eventType)}");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to record {Event} for {App}", eventType, appName);
        }
    }
}
