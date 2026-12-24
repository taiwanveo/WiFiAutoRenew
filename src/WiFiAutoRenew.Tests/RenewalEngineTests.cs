using WiFiAutoRenew.Core;
using WiFiAutoRenew.Core.Models;
using WiFiAutoRenew.PortalSimulator;

namespace WiFiAutoRenew.Tests;

/// <summary>監控、到期與重試流程；時鐘由測試控制，HTTP 走模擬入口。</summary>
public class RenewalEngineTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static int Probes(Harness h) => h.Portal.Requests.Count(r => r.Contains(".txt"));

    [Fact]
    public async Task Expired_session_is_renewed_and_new_expiry_recorded()
    {
        await using var h = await Harness.StartAsync();
        using var engine = h.CreateEngine();
        await engine.CheckAsync(CheckReason.Startup, Ct);
        Assert.Equal(ConnectionState.Online, engine.Status.State);
        var firstExpiry = engine.Status.EstimatedExpiry;
        Assert.Equal(h.Clock.GetUtcNow().AddHours(8), firstExpiry);

        // Windows 仍回報有網路，只能靠到期時間觸發檢查。
        h.Clock.Advance(TimeSpan.FromHours(8));
        h.Portal.ExpireSession();
        await engine.CheckAsync(CheckReason.Tick, Ct);

        Assert.Equal(2, h.Portal.Submissions.Count);
        Assert.Equal(ConnectionState.Online, engine.Status.State);
        Assert.Equal(firstExpiry!.Value.AddHours(8), engine.Status.EstimatedExpiry);
        Assert.Equal(2, h.Notifications.Count(n => n.Kind == NotificationKind.Success));
    }

    [Fact]
    public async Task Healthy_connection_is_monitored_without_any_traffic()
    {
        await using var h = await Harness.StartAsync();
        using var engine = h.CreateEngine();
        await engine.CheckAsync(CheckReason.Startup, Ct);
        var before = h.Portal.Requests.Count;
        for (var i = 0; i < 100; i++)
        {
            h.Clock.Advance(TimeSpan.FromSeconds(30));
            await engine.CheckAsync(CheckReason.Tick, Ct);
        }

        Assert.Equal(before, h.Portal.Requests.Count);
    }

    [Fact]
    public async Task Reaching_estimated_expiry_probes_but_does_not_log_in_again()
    {
        await using var h = await Harness.StartAsync();
        using var engine = h.CreateEngine();
        await engine.CheckAsync(CheckReason.Startup, Ct);
        h.Portal.Authenticate();

        h.Clock.Advance(TimeSpan.FromHours(8) - TimeSpan.FromSeconds(31));
        var before = Probes(h);
        await engine.CheckAsync(CheckReason.Tick, Ct);
        Assert.Equal(before, Probes(h));

        h.Clock.Advance(TimeSpan.FromSeconds(1));
        await engine.CheckAsync(CheckReason.Tick, Ct);
        Assert.Equal(before + 1, Probes(h));
        Assert.Single(h.Portal.Submissions);
    }

    [Fact]
    public async Task Unknown_expiry_uses_the_low_frequency_fallback()
    {
        await using var h = await Harness.StartAsync();
        h.Portal.Authenticate();
        using var engine = h.CreateEngine();
        await engine.CheckAsync(CheckReason.Startup, Ct);
        Assert.Equal(1, Probes(h));

        h.Clock.Advance(TimeSpan.FromMinutes(29));
        await engine.CheckAsync(CheckReason.Tick, Ct);
        Assert.Equal(1, Probes(h));

        h.Clock.Advance(TimeSpan.FromMinutes(1));
        await engine.CheckAsync(CheckReason.Tick, Ct);
        Assert.Equal(2, Probes(h));
    }

    [Fact]
    public async Task Wrong_password_is_sent_once_even_across_restart()
    {
        await using var h = await Harness.StartAsync();
        h.Credentials.Value = new PortalCredentials("demo", "wrong");
        h.Network.Snapshot = new(true, true, false);
        using (var engine = h.CreateEngine())
        {
            for (var i = 0; i < 20; i++)
            {
                await engine.CheckAsync(CheckReason.NetworkChanged, Ct);
                h.Clock.Advance(TimeSpan.FromHours(1));
            }

            Assert.True(engine.Status.SuspendedUntilUserAction);
        }

        using var restarted = h.CreateEngine();
        await restarted.CheckAsync(CheckReason.Startup, Ct);
        Assert.Single(h.Portal.Submissions);
        Assert.Single(h.Notifications, n => n.Kind == NotificationKind.Error);

        // 使用者更新密碼後恢復。
        h.Credentials.Value = new PortalCredentials("demo", "demo-pass");
        await restarted.ApplySettingsAsync(Ct);
        await restarted.CheckAsync(CheckReason.Startup, Ct);
        Assert.Equal(ConnectionState.Online, restarted.Status.State);
    }

    [Fact]
    public async Task Transient_failure_retries_on_schedule_and_never_loops()
    {
        await using var h = await Harness.StartAsync(new PortalScenario { KeepBlocked = true });
        h.Network.Snapshot = new(true, true, false);
        using var engine = h.CreateEngine();

        // 模擬每 10 秒檢查一次、持續 30 分鐘；提交時間應為 0、30 秒、+2 分、+5 分。
        for (var second = 0; second < 1800; second += 10)
        {
            await engine.CheckAsync(CheckReason.Tick, Ct);
            h.Clock.Advance(TimeSpan.FromSeconds(10));
        }

        Assert.Equal(4, h.Portal.Submissions.Count);
        Assert.Single(h.Notifications);
    }

    [Theory]
    [InlineData(false, false, ConnectionState.WifiDisconnected)]
    [InlineData(true, false, ConnectionState.NoGateway)]
    public async Task No_wifi_or_gateway_waits_without_probing(bool connected, bool gateway, ConnectionState expected)
    {
        await using var h = await Harness.StartAsync();
        h.Network.Snapshot = new(connected, gateway, false);
        using var engine = h.CreateEngine();
        await engine.CheckAsync(CheckReason.Startup, Ct);
        Assert.Equal(expected, engine.Status.State);
        Assert.Empty(h.Portal.Requests);

        h.Network.Snapshot = new(true, true, false);
        await engine.CheckAsync(CheckReason.NetworkChanged, Ct);
        Assert.Equal(ConnectionState.Online, engine.Status.State);
    }

    [Fact]
    public async Task Internet_outage_notifies_but_sends_no_credentials()
    {
        await using var h = await Harness.StartAsync();
        h.Portal.Authenticate();
        using var engine = h.CreateEngine();
        await engine.CheckAsync(CheckReason.Startup, Ct);
        h.Portal.Scenario.InternetDown = true;
        h.Network.Snapshot = new(true, true, false);
        await engine.CheckAsync(CheckReason.Tick, Ct);
        await engine.CheckAsync(CheckReason.Tick, Ct);
        Assert.Equal(ConnectionState.InternetDown, engine.Status.State);
        Assert.Empty(h.Portal.Submissions);
        Assert.Equal(NotificationKind.Warning, Assert.Single(h.Notifications).Kind);
    }

    [Fact]
    public async Task Manual_reauthentication_while_online_does_not_create_a_session()
    {
        await using var h = await Harness.StartAsync();
        h.Portal.Authenticate();
        using var engine = h.CreateEngine();
        var result = await engine.ReauthenticateAsync(Ct);
        Assert.Equal(CheckOutcome.Online, result.Outcome);
        Assert.Empty(h.Portal.Submissions);
    }

    [Fact]
    public async Task Concurrent_requests_submit_only_once()
    {
        await using var h = await Harness.StartAsync();
        using var engine = h.CreateEngine();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => engine.ReauthenticateAsync(Ct), Ct)));
        Assert.Single(h.Portal.Submissions);
    }

    [Fact]
    public async Task Failed_test_does_not_suspend_saved_credentials()
    {
        await using var h = await Harness.StartAsync();
        using var engine = h.CreateEngine();
        PortalTrust.TryParse(Harness.PortalHost, out var trust);
        var test = await engine.TestAuthenticationAsync(new PortalCredentials("demo", "typo"), trust, Ct);
        Assert.Equal(ErrorCode.CredentialsRejected, test.Error);
        Assert.False(engine.Status.SuspendedUntilUserAction);

        await engine.CheckAsync(CheckReason.Tick, Ct);
        Assert.Equal(ConnectionState.Online, engine.Status.State);
    }

    [Fact]
    public async Task Missing_credentials_and_untrusted_host_are_reported()
    {
        await using var h = await Harness.StartAsync(new PortalScenario { PortalOrigin = "http://evil.example.net" });
        using var engine = h.CreateEngine();
        h.Credentials.Value = null;
        Assert.Equal(ErrorCode.CredentialsMissing, (await engine.ReauthenticateAsync(Ct)).Error);

        h.Credentials.Value = new PortalCredentials("demo", "demo-pass");
        Assert.Equal(ErrorCode.PortalUntrusted, (await engine.ReauthenticateAsync(Ct)).Error);
        Assert.Contains(h.Notifications, n => n.Message.Contains("evil.example.net"));
        Assert.Equal("evil.example.net", (await engine.DetectPortalAsync(Ct))!.Host);
        Assert.Empty(h.Portal.Submissions);
    }

    [Fact]
    public async Task State_file_contains_no_session_data()
    {
        await using var h = await Harness.StartAsync();
        using var engine = h.CreateEngine();
        await engine.CheckAsync(CheckReason.Startup, Ct);
        var state = h.Configuration.LoadState();
        Assert.Equal("Success", state.LastAuthenticationStatus);
        Assert.NotNull(state.EstimatedExpiryTime);
        Assert.Equal(engine.Status.LastSuccessfulLogin, state.LastSuccessfulLogin);
    }

    [Fact]
    public async Task Background_loop_reacts_to_network_change_and_stops_cleanly()
    {
        await using var h = await Harness.StartAsync();
        h.Network.Snapshot = new(false, false, false);
        using var engine = h.CreateEngine();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var online = new TaskCompletionSource();
        var waiting = new TaskCompletionSource();
        engine.StatusChanged += s =>
        {
            if (s.State == ConnectionState.WifiDisconnected) { waiting.TrySetResult(); }
            if (s.State == ConnectionState.Online) { online.TrySetResult(); }
        };
        var loop = Task.Run(() => engine.RunAsync(cts.Token), Ct);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        h.Network.Snapshot = new(true, true, false);
        h.Network.RaiseChanged();
        await online.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop.WaitAsync(TimeSpan.FromSeconds(5), Ct));
    }
}
