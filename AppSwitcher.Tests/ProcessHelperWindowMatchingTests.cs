namespace AppSwitcher.Tests;

public class ProcessHelperWindowMatchingTests
{
    [Fact]
    public void MatchesWindowSnapshot_Returns_True_For_Matching_Process_And_Title()
    {
        var snapshot = new KioskWindowSnapshot(
            (IntPtr)10,
            "Chrome_WidgetWin_1",
            "Operations Dashboard",
            "dashboard",
            @"C:\Apps\dashboard.exe");

        var target = new AppProcessTarget(@"C:\Apps\dashboard.exe", "Dashboard");

        Assert.True(ProcessHelper.MatchesWindowSnapshot(snapshot, target));
    }

    [Fact]
    public void MatchesWindowSnapshot_Returns_False_When_Window_Title_Does_Not_Match()
    {
        var snapshot = new KioskWindowSnapshot(
            (IntPtr)10,
            "Chrome_WidgetWin_1",
            "Operations Console",
            "dashboard",
            @"C:\Apps\dashboard.exe");

        var target = new AppProcessTarget(@"C:\Apps\dashboard.exe", "Dashboard");

        Assert.False(ProcessHelper.MatchesWindowSnapshot(snapshot, target));
    }

    [Fact]
    public void Matching_Ignores_Copies_Running_In_Another_Windows_Session()
    {
        // Windows runs one csrss.exe per session, so session 0 always holds a copy that is not ours.
        var current = System.Diagnostics.Process.GetCurrentProcess().SessionId;
        var all = System.Diagnostics.Process.GetProcessesByName("csrss");
        Assert.Contains(all, process => process.SessionId != current);
        using var helper = new ProcessHelper(Microsoft.Extensions.Logging.Abstractions.NullLogger<ProcessHelper>.Instance);
        var matches = helper.GetMatchingProcesses(new AppProcessTarget(Path.Combine(Environment.SystemDirectory, "csrss.exe")));
        // Without the session filter the copies are ambiguous and none would be returned.
        Assert.Equal(current, Assert.Single(matches).SessionId);
    }
}
