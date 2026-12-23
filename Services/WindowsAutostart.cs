using Microsoft.Win32;

namespace AppSwitcher.Services;

/// <summary>The current user's Windows sign-in entry. Windows owns this state, so it is read live and never stored in the configuration.</summary>
internal static class WindowsAutostart
{
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ValueName = "AppSwitcher";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool IsEnabled(RegistryKey user)
    {
        using var run = user.OpenSubKey(RunKey);
        if (!string.Equals(run?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase)) return false;
        // Task Manager keeps the Run value and marks a disabled entry with an odd first byte.
        using var approved = user.OpenSubKey(ApprovedKey);
        return approved?.GetValue(ValueName) is not byte[] { Length: > 0 } state || (state[0] & 1) == 0;
    }

    public static void SetEnabled(RegistryKey user, bool enabled)
    {
        using var run = user.CreateSubKey(RunKey);
        if (enabled) run.SetValue(ValueName, Command);
        else run.DeleteValue(ValueName, throwOnMissingValue: false);
        using var approved = user.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
