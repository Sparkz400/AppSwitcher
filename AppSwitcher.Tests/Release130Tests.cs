using System.Net;
using System.Net.Http;
using System.Windows;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;

namespace AppSwitcher.Tests;

public class Release130Tests
{
    // 2026-06-01 is a Monday.
    private static readonly DateTime Monday = new(2026, 6, 1, 10, 0, 0);

    [Fact]
    public void Dependencies_Load_From_The_Old_Single_Name_And_Save_As_A_List()
    {
        static string[] Read(string value) => JsonSerializer.Deserialize<AppItem>($"{{\"DependsOn\":{value}}}", AppJsonOptions.Default)!.DependsOn;
        Assert.Equal(["Database"], Read("\"Database\""));
        Assert.Empty(Read("\"\""));
        Assert.Empty(Read("null"));
        Assert.Equal(["A", "B"], Read("[\"A\",\"B\"]"));
        var json = JsonSerializer.Serialize(new AppItem { DependsOn = ["A", "B"] });
        Assert.Equal(["A", "B"], JsonSerializer.Deserialize<AppItem>(json)!.DependsOn);
    }

    [Fact]
    public void Several_Dependencies_Start_First_And_Stop_Last()
    {
        var app = new AppItem { Name = "Client", Path = "client.exe", DependsOn = ["Database", "Server"] };
        var server = new AppItem { Name = "Server", Path = "server.exe", DependsOn = ["Database"] };
        var database = new AppItem { Name = "Database", Path = "db.exe" };
        AppItem[] all = [app, server, database];
        Assert.Equal(["Database", "Server", "Client"], AppDependencyPlanner.BuildLaunchPlan([app], all).Select(item => item.Name));
        Assert.Equal(["Client", "Server", "Database"], AppDependencyPlanner.BuildReverseShutdownOrder(all).Select(item => item.Name));
    }

    [Fact]
    public async Task Schedules_Run_Only_On_Their_Weekdays()
    {
        var lifecycle = new Lifecycle();
        using var scheduler = CreateScheduler(lifecycle);
        var app = new AppItem { Name = "A", Path = "a-not-running.exe", ScheduleTime = "10:00", ScheduleDays = ScheduleDays.Tuesday };
        await scheduler.CheckSchedulesAsync(() => [app], default, Monday);
        Assert.Empty(lifecycle.Launched);
        await scheduler.CheckSchedulesAsync(() => [app], default, Monday.AddDays(1));
        Assert.Equal(["A"], lifecycle.Launched);
    }

    [Fact]
    public async Task A_Missed_Start_Is_Caught_Up_Once_Even_Across_A_Restart()
    {
        var path = Path.GetTempFileName();
        File.Delete(path);
        try
        {
            var lifecycle = new Lifecycle();
            AppItem[] apps =
            [
                new() { Name = "Missed", Path = "a-not-running.exe", ScheduleTime = "08:00", CatchUpMissedLaunch = true },
                new() { Name = "Not enabled", Path = "b-not-running.exe", ScheduleTime = "08:00" },
                new() { Name = "Already over", Path = "c-not-running.exe", ScheduleTime = "08:00", ScheduleShutdownTime = "09:30", CatchUpMissedLaunch = true },
                new() { Name = "Later", Path = "d-not-running.exe", ScheduleTime = "11:00", CatchUpMissedLaunch = true }
            ];
            using (var first = CreateScheduler(lifecycle, path)) await first.CheckSchedulesAsync(() => apps, default, Monday);
            Assert.Equal(["Missed"], lifecycle.Launched);
            using (var restarted = CreateScheduler(lifecycle, path)) await restarted.CheckSchedulesAsync(() => apps, default, Monday.AddMinutes(10));
            Assert.Equal(["Missed"], lifecycle.Launched);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Catch_Up_Covers_Sleep_But_Not_A_Time_Edited_While_Running()
    {
        var lifecycle = new Lifecycle();
        using var scheduler = CreateScheduler(lifecycle);
        var app = new AppItem { Name = "A", Path = "a-not-running.exe", CatchUpMissedLaunch = true };
        await scheduler.CheckSchedulesAsync(() => [app], default, Monday);
        app.ScheduleTime = "08:00";
        await scheduler.CheckSchedulesAsync(() => [app], default, Monday.AddMinutes(1));
        Assert.Empty(lifecycle.Launched);
        app.ScheduleTime = "10:30";
        await scheduler.CheckSchedulesAsync(() => [app], default, Monday.AddHours(2));
        Assert.Equal(["A"], lifecycle.Launched);
    }

    [Fact]
    public void Windows_Autostart_Respects_The_Task_Manager_Switch()
    {
        var name = @"Software\AppSwitcher.Tests." + Guid.NewGuid().ToString("N");
        using var user = Registry.CurrentUser.CreateSubKey(name);
        try
        {
            Assert.False(WindowsAutostart.IsEnabled(user));
            WindowsAutostart.SetEnabled(user, true);
            Assert.True(WindowsAutostart.IsEnabled(user));
            using (var approved = user.CreateSubKey(WindowsAutostart.ApprovedKey)) approved.SetValue("AppSwitcher", new byte[] { 3, 0, 0, 0 });
            Assert.False(WindowsAutostart.IsEnabled(user));
            WindowsAutostart.SetEnabled(user, true);
            Assert.True(WindowsAutostart.IsEnabled(user));
            WindowsAutostart.SetEnabled(user, false);
            Assert.False(WindowsAutostart.IsEnabled(user));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(name); }
    }

    [Theory]
    [InlineData("v1.3.1", true)]
    [InlineData("v1.10.0", true)]
    [InlineData("v1.3.0", false)]
    [InlineData("v1.2.9", false)]
    [InlineData("nightly", false)]
    public async Task Update_Check_Reports_Only_Newer_Releases(string tag, bool newer)
    {
        using var service = new UpdateCheckService(NullLogger<UpdateCheckService>.Instance, new HttpClient(new Handler($"{{\"tag_name\":\"{tag}\"}}")));
        Assert.Equal(newer, await service.FindNewerAsync(new Version(1, 3, 0, 0), default) != null);
    }

    [Fact]
    public async Task Ticking_Dependencies_And_Days_Edits_Only_The_Selected_App()
    {
        using var harness = await MainViewModelAuditTests.CreateHarnessAsync(new ConfigRoot
        {
            Settings = new AppSettings(),
            Apps = [new() { Name = "A", Path = "a.exe" }, new() { Name = "B", Path = "b.exe" }, new() { Name = "C", Path = "c.exe" }]
        });
        harness.ViewModel.CurrentAccessLevel = AccessLevel.Admin;
        using var editor = new SettingsViewModel(harness.ViewModel, harness.ConfigService, new SecurityService(), harness.NotificationService,
            new ScreenLayoutService(NullLogger<ScreenLayoutService>.Instance, harness.ProcessHelper),
            new SessionTimeoutService(NullLogger<SessionTimeoutService>.Instance), AccessLevel.Admin);
        editor.Apps[0].DependsOn = ["Gone"];
        editor.SelectedApp = editor.Apps[0];

        Assert.Equal(["B", "C", "Gone"], editor.DependencyChoices.Select(choice => choice.Key));
        editor.DependencyChoices[2].IsSelected = false;
        editor.DependencyChoices[0].IsSelected = true;
        editor.DependencyChoices[1].IsSelected = true;
        editor.ScheduleDayChoices.Single(choice => choice.Key == "Sunday").IsSelected = false;

        Assert.Equal(["B", "C"], editor.Apps[0].DependsOn);
        Assert.Equal(ScheduleDays.All & ~ScheduleDays.Sunday, editor.Apps[0].ScheduleDays);
        editor.SelectedApp = editor.Apps[1];
        Assert.All(editor.DependencyChoices, choice => Assert.False(choice.IsSelected));
        Assert.All(editor.ScheduleDayChoices, choice => Assert.True(choice.IsSelected));
        Assert.Empty(editor.Apps[1].DependsOn);
    }

    private static SchedulerService CreateScheduler(Lifecycle lifecycle, string? path = null) =>
        new(NullLogger<SchedulerService>.Instance, new ProcessHelper(NullLogger<ProcessHelper>.Instance), lifecycle, new NotificationService(),
            null, null, null, path);

    private sealed class Lifecycle : IAppLifecycleService
    {
        public List<string> Launched { get; } = [];
        public Task LaunchAsync(AppItem app, CancellationToken ct = default) { Launched.Add(app.Name); return Task.CompletedTask; }
        public Task StopAsync(AppItem app, AppStopMode mode, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Handler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }
}
