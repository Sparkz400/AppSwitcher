namespace AppSwitcher.Services;

/// <summary>Time since boot. Use it for durations: it does not jump when the wall clock is changed or synced.</summary>
internal static class Monotonic
{
    public static TimeSpan Now => TimeSpan.FromMilliseconds(Environment.TickCount64);
}
