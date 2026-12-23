using System.Runtime.InteropServices;

namespace AppSwitcher;

/// <summary>
/// Helper for enumerating monitor work areas via Win32 EnumDisplayMonitors.
/// Returns rectangles in physical pixels (suitable for WPF positioning after DPI conversion).
/// </summary>
public static partial class MonitorHelper
{
    private const int MonitorDefaultToNearest = 2;

    // EnumDisplayMonitors uses a delegate callback and must remain DllImport
    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [LibraryImport("user32.dll")]
    private static partial IntPtr MonitorFromPoint(POINT pt, int flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT lpPoint);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetDC(IntPtr hwnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDeviceCaps(IntPtr hdc, int index);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    /// <summary>
    /// Returns WPF-coordinate work areas for all connected monitors.
    /// </summary>
    public static List<Rect> GetMonitorWorkAreas()
        => GetDisplays().Select(display => display.WpfWorkArea).ToList();

    public static Rect GetCursorWorkArea()
    {
        if (!GetCursorPos(out var cursor))
            return GetMonitorWorkAreas().FirstOrDefault();

        var hMonitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);
        if (hMonitor == IntPtr.Zero)
            return GetMonitorWorkAreas().FirstOrDefault();

        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(hMonitor, ref info))
            return GetMonitorWorkAreas().FirstOrDefault();

        return ToWpfRect(info.rcWork, GetDpiScale());
    }

    private static Rect ToWpfRect(RECT rect, double dpiScale) =>
        new(
            rect.Left / dpiScale,
            rect.Top / dpiScale,
            (rect.Right - rect.Left) / dpiScale,
            (rect.Bottom - rect.Top) / dpiScale);

    private static double GetDpiScale()
    {
        var hdc = GetDC(IntPtr.Zero);
        try
        {
            return GetDeviceCaps(hdc, 88) / 96.0;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }
    }
}
