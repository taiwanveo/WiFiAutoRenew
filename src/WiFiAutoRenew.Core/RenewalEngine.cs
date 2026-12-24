using System.Threading.Channels;
using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.Core;

public enum CheckReason { Startup, Tick, NetworkChanged, Resumed, Manual }

/// <summary>
/// 監控與重新認證的主流程。平常只被動讀取 Windows 網路狀態，符合條件時才發送 HTTP 探測；
/// 確認入口真的要求登入後才提交帳密。同一時間只會有一個檢查或認證在執行。
/// </summary>
public sealed class RenewalEngine : IDisposable
{
    /// <summary>超過預估到期時間多久仍正常時，視為預估不準並回到低頻檢查。</summary>
    public static readonly TimeSpan ExpiryWindow = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan ChangeDebounce = TimeSpan.FromSeconds(3);

    private readonly INetworkMonitor _network;
    private readonly CaptivePortalDetector _detector;
    private readonly AuthenticationService _authentication;
    private readonly ICredentialStore _credentials;
    private readonly ConfigurationManager _configuration;
    private readonly IAppLog _log;
    private readonly TimeProvider _time;
    private readonly RetryGate _gate;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private readonly Channel<CheckReason> _signals = Channel.CreateBounded<CheckReason>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    private PersistedState _persisted;
    private ConnectionState _state = ConnectionState.Unknown;
    private ErrorCode _lastError;
    private DateTimeOffset _lastProbe = DateTimeOffset.MinValue;
    private ErrorCode _notifiedError;
    private volatile bool _monitoring;

    public RenewalEngine(
        INetworkMonitor network, CaptivePortalDetector detector, AuthenticationService authentication,
        ICredentialStore credentials, ConfigurationManager configuration, IAppLog log, TimeProvider time)
    {
        _network = network;
        _detector = detector;
        _authentication = authentication;
        _credentials = credentials;
        _configuration = configuration;
        _log = log;
        _time = time;
        _gate = new RetryGate(time) { MaxAttempts = configuration.Settings.MaxLoginAttempts };
        _persisted = configuration.LoadState();
        _lastError = _persisted.LastErrorCode;
        _monitoring = configuration.Settings.StartMonitoringOnLaunch;
        if (_persisted.SuspendedUntilUserAction)
        {
            _gate.Suspend();
        }

        _network.Changed += OnNetworkChanged;
    }

    /// <summary>在背景執行緒觸發，UI 需自行切回主執行緒。</summary>
    public event Action<EngineStatus>? StatusChanged;

    public event Action<EngineNotification>? Notified;

    public EngineStatus Status => new(
        _state, _lastError, _monitoring, _persisted.LastSuccessfulLogin, _persisted.EstimatedExpiryTime, _gate.NextAttempt, _gate.Suspended);

    public bool Monitoring
    {
        get => _monitoring;
        set
        {
            if (_monitoring == value)
            {
                return;
            }

            _monitoring = value;
            _log.Info(value ? "Monitoring Started" : "Monitoring Paused");
            RaiseStatus();
            Signal(CheckReason.Startup);
        }
    }

    public void Signal(CheckReason reason) => _signals.Writer.TryWrite(reason);

    /// <summary>設定或帳密更新後呼叫：解除停用並立即重新檢查。</summary>
    public async Task ApplySettingsAsync(CancellationToken ct)
    {
        await _mutex.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _gate.MaxAttempts = _configuration.Settings.MaxLoginAttempts;
            ClearBlock();
        }
        finally
        {
            _mutex.Release();
        }

        Signal(CheckReason.Startup);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var reason = CheckReason.Startup;
        while (!ct.IsCancellationRequested)
        {
            if (_monitoring)
            {
                await CheckAsync(reason, ct).ConfigureAwait(false);
            }

            reason = await WaitForNextAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>背景檢查。遵守重試限制，任何例外都不會讓監控停止。</summary>
    public async Task CheckAsync(CheckReason reason, CancellationToken ct)
    {
        await _mutex.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await CheckCoreAsync(reason, null, null, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            HandleUnexpected(ex);
        }
        finally
        {
            _mutex.Release();
        }
    }

    /// <summary>「立即檢查」：重新判斷狀態，仍遵守自動重試限制。</summary>
    public Task<CheckResult> CheckNowAsync(CancellationToken ct) => RunManualAsync(clearBlock: false, null, null, ct);

    /// <summary>「立即重新認證」：解除重試限制。只有入口確實要求登入時才會提交。</summary>
    public Task<CheckResult> ReauthenticateAsync(CancellationToken ct) => RunManualAsync(clearBlock: true, null, null, ct);

    /// <summary>「測試認證」：使用尚未儲存的帳密與入口主機。失敗時不影響已保存帳密的重試狀態。</summary>
    public Task<CheckResult> TestAuthenticationAsync(PortalCredentials credentials, PortalTrust? trust, CancellationToken ct) =>
        RunManualAsync(clearBlock: false, credentials, trust, ct);

    /// <summary>找出目前的入口主機供使用者確認；不送出帳密。</summary>
    public async Task<Uri?> DetectPortalAsync(CancellationToken ct)
    {
        await _mutex.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var probe = await _detector.ProbeAsync(ct).ConfigureAwait(false);
            return probe.Kind == ProbeKind.CaptivePortal ? probe.PortalUri : null;
        }
        finally
        {
            _mutex.Release();
        }
    }

    public void Dispose()
    {
        _network.Changed -= OnNetworkChanged;
        _network.Dispose();
    }

    private async Task<CheckResult> RunManualAsync(bool clearBlock, PortalCredentials? credentials, PortalTrust? trust, CancellationToken ct)
    {
        await _mutex.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (clearBlock)
            {
                ClearBlock();
            }

            return await CheckCoreAsync(CheckReason.Manual, credentials, trust, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            HandleUnexpected(ex);
            return Failed(ErrorCode.Unexpected);
        }
        finally
        {
            _mutex.Release();
        }
    }

    private async Task<CheckResult> CheckCoreAsync(CheckReason reason, PortalCredentials? testCredentials, PortalTrust? testTrust, CancellationToken ct)
    {
        var settings = _configuration.Settings;
        var snapshot = _network.GetSnapshot(settings.RequireWifiAdapter);
        if (!snapshot.Connected || !snapshot.HasGateway)
        {
            SetState(snapshot.Connected ? ConnectionState.NoGateway : ConnectionState.WifiDisconnected);
            return new(CheckOutcome.NotConnected, _state, ErrorCode.None, StatusText.For(_state));
        }

        if (_state is ConnectionState.WifiDisconnected or ConnectionState.NoGateway or ConnectionState.Unknown)
        {
            _log.Info("WiFi Connected");
        }

        if (!NeedsProbe(reason, snapshot))
        {
            return CurrentResult();
        }

        _lastProbe = _time.GetUtcNow();
        using var probe = await _detector.ProbeAsync(ct).ConfigureAwait(false);
        switch (probe.Kind)
        {
            case ProbeKind.Online:
                OnOnline();
                return new(CheckOutcome.Online, _state, ErrorCode.None, "目前可以上網，入口沒有要求登入，因此未送出帳密。");
            case ProbeKind.DnsFailure:
                SetState(ConnectionState.DnsFailure);
                return new(CheckOutcome.NotConnected, _state, ErrorCode.None, "DNS 無法解析，無法判斷是否需要認證。");
            case ProbeKind.InternetDown:
                SetState(ConnectionState.InternetDown);
                return new(CheckOutcome.NotConnected, _state, ErrorCode.None, "Internet 無法使用，但沒有偵測到認證入口。");
            default:
                SetState(ConnectionState.CaptivePortal);
                return await AuthenticateAsync(probe, testCredentials, testTrust, ct).ConfigureAwait(false);
        }
    }

    private bool NeedsProbe(CheckReason reason, NetworkSnapshot snapshot)
    {
        if (reason != CheckReason.Tick)
        {
            return true;
        }

        // 入口仍在但還不能重試：Windows 沒回報恢復就不必一直抓登入頁。
        if (_state == ConnectionState.CaptivePortal && !_gate.CanAttempt && !snapshot.WindowsReportsInternet)
        {
            return false;
        }

        if (!snapshot.WindowsReportsInternet || _state != ConnectionState.Online)
        {
            return true;
        }

        var now = _time.GetUtcNow();
        if (_persisted.EstimatedExpiryTime is { } expiry && now < expiry + ExpiryWindow)
        {
            return now >= expiry - TimeSpan.FromSeconds(_configuration.Settings.ExpiryCheckSeconds);
        }

        var fallback = _configuration.Settings.FallbackProbeMinutes;
        return fallback > 0 && now - _lastProbe >= TimeSpan.FromMinutes(fallback);
    }

    private async Task<CheckResult> AuthenticateAsync(
        ProbeResult probe, PortalCredentials? testCredentials, PortalTrust? testTrust, CancellationToken ct)
    {
        if (testCredentials is null && !_gate.CanAttempt)
        {
            RaiseStatus();
            return Failed(_lastError == ErrorCode.None ? ErrorCode.LoginRejected : _lastError);
        }

        _log.Warn("Captive Portal Detected");
        var credentials = testCredentials;
        if (credentials is null)
        {
            var status = _credentials.TryLoad(out var stored);
            if (status != CredentialStatus.Available)
            {
                return RecordFailure(status == CredentialStatus.Missing ? ErrorCode.CredentialsMissing : ErrorCode.CredentialsUnreadable, probe);
            }

            credentials = stored;
        }

        var trust = testTrust;
        if (trust is null && PortalTrust.TryParse(_configuration.Settings.PortalHost, out var configured))
        {
            trust = configured;
        }

        SetState(ConnectionState.Authenticating);
        var result = await _authentication.LoginAsync(probe, trust, credentials, ct).ConfigureAwait(false);
        if (result.Success)
        {
            return RecordSuccess(result.Session);
        }

        if (testCredentials is not null)
        {
            SetState(ConnectionState.CaptivePortal);
            return Failed(result.Error);
        }

        return RecordFailure(result.Error, probe);
    }

    private CheckResult RecordSuccess(SessionInfo? session)
    {
        var now = _time.GetUtcNow();
        _gate.Reset();
        _lastError = ErrorCode.None;
        _notifiedError = ErrorCode.None;
        SavePersisted(new PersistedState
        {
            LastSuccessfulLogin = now.ToLocalTime(),
            EstimatedExpiryTime = session is null ? null : (now + session.Remaining).ToLocalTime(),
            LastAuthenticationStatus = "Success",
        });
        SetState(ConnectionState.Online);

        var message = _persisted.EstimatedExpiryTime is { } expiry
            ? $"已恢復上網，預估有效至 {expiry:MM/dd HH:mm}。"
            : "已恢復上網。";
        Notify(NotificationKind.Success, "Wi-Fi 認證成功", message);
        return new(CheckOutcome.LoggedIn, _state, ErrorCode.None, "認證成功，" + message);
    }

    private CheckResult RecordFailure(ErrorCode error, ProbeResult? probe)
    {
        _gate.RecordFailure(error);
        _lastError = error;
        SavePersisted(_persisted with
        {
            LastAuthenticationStatus = "Failed",
            LastErrorCode = error,
            SuspendedUntilUserAction = _gate.Suspended,
        });
        if (error is ErrorCode.CredentialsMissing)
        {
            _log.Error("Credentials Not Configured");
        }

        if (_gate.Suspended)
        {
            _log.Error("Automatic Login Suspended Until User Action");
        }

        SetState(ConnectionState.CaptivePortal);

        // 相同錯誤只通知一次，重試期間不洗版。
        if (_notifiedError != error)
        {
            _notifiedError = error;
            var host = error == ErrorCode.PortalUntrusted && probe?.PortalUri is { } uri ? $"（{PortalTrust.Describe(uri)}）" : "";
            Notify(NotificationKind.Error, "Wi-Fi 認證未完成", StatusText.For(error) + host);
        }

        return Failed(error);
    }

    private void OnOnline()
    {
        _gate.Reset();
        _notifiedError = ErrorCode.None;
        var now = _time.GetUtcNow();
        var expired = _persisted.EstimatedExpiryTime is { } expiry && now >= expiry + ExpiryWindow;
        if (expired)
        {
            _log.Info("Session Still Valid Past Estimated Expiry");
        }

        if (expired || _persisted.SuspendedUntilUserAction || _lastError != ErrorCode.None)
        {
            _lastError = ErrorCode.None;
            SavePersisted(_persisted with
            {
                EstimatedExpiryTime = expired ? null : _persisted.EstimatedExpiryTime,
                LastErrorCode = ErrorCode.None,
                SuspendedUntilUserAction = false,
            });
        }

        SetState(ConnectionState.Online);
    }

    private void ClearBlock()
    {
        _gate.Reset();
        _notifiedError = ErrorCode.None;
        if (_persisted.SuspendedUntilUserAction)
        {
            SavePersisted(_persisted with { SuspendedUntilUserAction = false });
        }
    }

    private void HandleUnexpected(Exception ex)
    {
        // 例外訊息可能帶有 URL，只記錄型別；詳細模式再附上經遮蔽的訊息。
        _log.Error($"Unexpected Error ({ex.GetType().Name})");
        _log.Debug(ex.Message);
        _gate.RecordFailure(ErrorCode.Unexpected);
        _lastError = ErrorCode.Unexpected;
        SetState(_state == ConnectionState.Authenticating ? ConnectionState.CaptivePortal : _state);
    }

    private void SetState(ConnectionState state)
    {
        if (_state != state)
        {
            var previous = _state;
            _state = state;
            switch (state)
            {
                case ConnectionState.Online when previous != ConnectionState.Authenticating:
                    _log.Info("Internet Available");
                    break;
                case ConnectionState.WifiDisconnected:
                    _log.Warn("WiFi Disconnected");
                    break;
                case ConnectionState.NoGateway:
                    _log.Warn("No Default Gateway");
                    break;
                case ConnectionState.DnsFailure:
                    _log.Error("DNS Resolution Failed");
                    break;
                case ConnectionState.InternetDown:
                    _log.Error("Internet Unavailable, No Captive Portal Found");
                    break;
            }

            // 只在原本正常時中斷才通知，開機與切換網路期間的過渡狀態不打擾使用者。
            if (previous == ConnectionState.Online && state is ConnectionState.DnsFailure or ConnectionState.InternetDown)
            {
                Notify(NotificationKind.Warning, "網路異常", StatusText.For(state) + "，恢復後會自動重新檢查。");
            }
        }

        RaiseStatus();
    }

    private CheckResult CurrentResult() =>
        _state == ConnectionState.Online
            ? new(CheckOutcome.Online, _state, ErrorCode.None, StatusText.For(_state))
            : Failed(_lastError);

    private CheckResult Failed(ErrorCode error) => new(CheckOutcome.Failed, _state, error, StatusText.For(error));

    private void SavePersisted(PersistedState state)
    {
        _persisted = state;
        _configuration.SaveState(state);
    }

    private void Notify(NotificationKind kind, string title, string message) => Notified?.Invoke(new(kind, title, message));

    private void RaiseStatus() => StatusChanged?.Invoke(Status);

    private void OnNetworkChanged() => Signal(CheckReason.NetworkChanged);

    private async Task<CheckReason> WaitForNextAsync(CancellationToken ct)
    {
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var signal = _signals.Reader.WaitToReadAsync(delayCts.Token).AsTask();
        var delay = Task.Delay(NextDelay(), _time, delayCts.Token);
        var signalled = await Task.WhenAny(signal, delay).ConfigureAwait(false) == signal;
        await delayCts.CancelAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!signalled)
        {
            return CheckReason.Tick;
        }

        _signals.Reader.TryRead(out var reason);
        if (reason is CheckReason.NetworkChanged or CheckReason.Resumed)
        {
            // 切換網路時事件會連發，且 DHCP 需要時間完成。
            await Task.Delay(ChangeDebounce, _time, ct).ConfigureAwait(false);
            _signals.Reader.TryRead(out _);
        }

        return reason;
    }

    /// <summary>一般間隔、到期檢查時間、下次重試時間三者取最近的。</summary>
    internal TimeSpan NextDelay()
    {
        var settings = _configuration.Settings;
        var now = _time.GetUtcNow();
        var delay = TimeSpan.FromSeconds(settings.ProbeIntervalSeconds);
        DateTimeOffset?[] deadlines = [_persisted.EstimatedExpiryTime - TimeSpan.FromSeconds(settings.ExpiryCheckSeconds), _gate.NextAttempt];
        foreach (var deadline in deadlines)
        {
            if (deadline is { } at && at > now && at - now < delay)
            {
                delay = at - now;
            }
        }

        return delay < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : delay;
    }
}
