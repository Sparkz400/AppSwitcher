using System.Net.Http;

namespace AppSwitcher.Services;

/// <summary>Asks GitHub once a day for the newest release number. It never downloads or installs anything.</summary>
public sealed class UpdateCheckService : IDisposable
{
    private const string LatestRelease = "https://api.github.com/repos/Sparkz400/AppSwitcher/releases/latest";
    private readonly ILogger<UpdateCheckService> _logger;
    private readonly HttpClient _client;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public UpdateCheckService(ILogger<UpdateCheckService> logger) : this(logger, new HttpClient { Timeout = TimeSpan.FromSeconds(15) }) { }

    internal UpdateCheckService(ILogger<UpdateCheckService> logger, HttpClient client)
    {
        _logger = logger;
        _client = client;
    }

    public void Start(Func<bool> isEnabled, Action<Version> onAvailable)
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Run(() => RunLoop(isEnabled, onAvailable, token));
    }

    private async Task RunLoop(Func<bool> isEnabled, Action<Version> onAvailable, CancellationToken ct)
    {
        var current = typeof(UpdateCheckService).Assembly.GetName().Version!;
        TimeSpan? lastSuccess = null;
        Version? reported = null;
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
            while (true)
            {
                // Hourly, so a newly enabled check or a returning network does not wait a whole day.
                if (isEnabled() && (lastSuccess is not { } last || Monotonic.Now - last >= TimeSpan.FromHours(24)))
                {
                    try
                    {
                        var newer = await FindNewerAsync(current, ct);
                        lastSuccess = Monotonic.Now;
                        if (newer != null && newer != reported) onAvailable(reported = newer);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        // Offline workstations are normal; the hint simply stays away.
                        _logger.LogInformation("Update check failed: {Reason}", ex.Message);
                    }
                }
                await Task.Delay(TimeSpan.FromHours(1), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>The newest stable release if it is newer than <paramref name="current"/>.</summary>
    internal async Task<Version?> FindNewerAsync(Version current, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease);
        request.Headers.UserAgent.ParseAdd("AppSwitcher");
        using var response = await _client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var release = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return Version.TryParse(release.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v'), out var latest)
            && latest > new Version(current.Major, current.Minor, Math.Max(0, current.Build)) ? latest : null;
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        if (_loop != null) await _loop;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _client.Dispose();
    }
}
