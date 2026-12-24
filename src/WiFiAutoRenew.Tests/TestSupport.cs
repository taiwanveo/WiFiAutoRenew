using System.Collections.Concurrent;
using System.Net.Sockets;
using WiFiAutoRenew.Core;
using WiFiAutoRenew.Core.Models;
using WiFiAutoRenew.PortalSimulator;

namespace WiFiAutoRenew.Tests;

internal sealed class MemoryLog(SensitiveDataRedactor? redactor = null) : IAppLog
{
    public ConcurrentQueue<string> Lines { get; } = new();
    public string All => string.Join('\n', Lines);
    public void Write(LogLevel level, string message) => Lines.Enqueue($"{level} {redactor?.Redact(message) ?? message}");
}

/// <summary>只控制「現在幾點」；計時器仍使用真實時間。</summary>
internal sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

internal sealed class FakeNetwork : INetworkMonitor
{
    public NetworkSnapshot Snapshot { get; set; } = new(true, true, true);
    public event Action? Changed;
    public void RaiseChanged() => Changed?.Invoke();
    public NetworkSnapshot GetSnapshot(bool requireWifi) => Snapshot;
    public void Dispose() { }
}

internal sealed class FakeCredentials(PortalCredentials? value) : ICredentialStore
{
    public PortalCredentials? Value { get; set; } = value;
    public CredentialStatus TryLoad(out PortalCredentials credentials)
    {
        credentials = Value!;
        return Value is null ? CredentialStatus.Missing : CredentialStatus.Available;
    }
}

internal sealed class TempDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("WiFiAutoRenewTests-").FullName;
    public void Dispose() => Directory.Delete(Path, recursive: true);
}

/// <summary>把所有主機名稱都接到本機模擬入口，讓測試使用與正式環境相同的網址。</summary>
internal sealed class Harness : IAsyncDisposable
{
    public const string PortalHost = "gateway.example.com";
    private readonly TempDirectory _directory = new();

    private Harness(SimulatedPortal portal)
    {
        Portal = portal;
        Redactor = new SensitiveDataRedactor();
        Redactor.SetSecrets(portal.Scenario.Password, portal.Scenario.Username);
        Log = new MemoryLog(Redactor);
        Configuration = new ConfigurationManager(_directory.Path, Log);
        Configuration.Save(new AppSettings { PortalHost = PortalHost });
        Sessions = new PortalSessionManager
        {
            RequestTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = async (context, ct) =>
            {
                Connections.Enqueue($"{context.DnsEndPoint.Host}:{context.DnsEndPoint.Port}");
                if (Connect is not null)
                {
                    await Connect(context.DnsEndPoint.Host);
                }

                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                await socket.ConnectAsync("127.0.0.1", Portal.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            },
        };
        Detector = new CaptivePortalDetector(Sessions, () => Configuration.Settings, Log);
        Authentication = new AuthenticationService(Detector, Log, Clock) { VerificationDelays = [TimeSpan.Zero, TimeSpan.Zero] };
        Credentials = new FakeCredentials(new PortalCredentials(portal.Scenario.Username, portal.Scenario.Password));
    }

    public SimulatedPortal Portal { get; }
    public SensitiveDataRedactor Redactor { get; }
    public MemoryLog Log { get; }
    public ManualClock Clock { get; } = new();
    public ConfigurationManager Configuration { get; }
    public PortalSessionManager Sessions { get; }
    public CaptivePortalDetector Detector { get; }
    public AuthenticationService Authentication { get; }
    public FakeCredentials Credentials { get; }
    public FakeNetwork Network { get; } = new();
    public ConcurrentQueue<string> Connections { get; } = new();
    public ConcurrentQueue<EngineNotification> Notifications { get; } = new();

    /// <summary>連線前的攔截點，可拋出例外模擬 DNS 失敗。</summary>
    public Func<string, Task>? Connect { get; set; }

    public static async Task<Harness> StartAsync(PortalScenario? scenario = null) => new(await SimulatedPortal.StartAsync(scenario));

    public RenewalEngine CreateEngine()
    {
        var engine = new RenewalEngine(Network, Detector, Authentication, Credentials, Configuration, Log, Clock);
        engine.Notified += Notifications.Enqueue;
        return engine;
    }

    public async Task<AuthenticationResult> LoginAsync(string trusted = PortalHost)
    {
        var ct = TestContext.Current.CancellationToken;
        using var probe = await Detector.ProbeAsync(ct);
        Assert.Equal(ProbeKind.CaptivePortal, probe.Kind);
        PortalTrust.TryParse(trusted, out var trust);
        return await Authentication.LoginAsync(probe, trust, Credentials.Value!, ct);
    }

    public async ValueTask DisposeAsync()
    {
        await Portal.DisposeAsync();
        _directory.Dispose();
    }
}
