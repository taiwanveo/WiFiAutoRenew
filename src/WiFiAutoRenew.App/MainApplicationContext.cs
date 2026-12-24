using System.Reflection;
using Microsoft.Win32;
using WiFiAutoRenew.Core;
using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.App;

/// <summary>組裝各服務並管理程式生命週期；沒有主視窗。</summary>
internal sealed class MainApplicationContext : ApplicationContext
{
    private readonly LogManager _log;
    private readonly ConfigurationManager _configuration;
    private readonly CredentialManager _credentials;
    private readonly AutoStartManager _autoStart;
    private readonly RenewalEngine _engine;
    private readonly TrayIconManager _tray;
    private readonly SynchronizationContext _ui;
    private readonly RegisteredWaitHandle _activation;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _engineTask;
    private SettingsForm? _settingsForm;
    private LogForm? _logForm;

    public MainApplicationContext(string dataDirectory, SensitiveDataRedactor redactor, LogManager log, WaitHandle activate)
    {
        _ui = SynchronizationContext.Current!;
        _log = log;
        _configuration = new ConfigurationManager(dataDirectory, log);
        ApplyLogSettings(_configuration.Load());
        _log.Info("Application Started");

        _credentials = new CredentialManager(dataDirectory, redactor, log);
        _autoStart = new AutoStartManager(Environment.ProcessPath ?? Application.ExecutablePath);
        _autoStart.RepairPath();

        var detector = new CaptivePortalDetector(new PortalSessionManager(), () => _configuration.Settings, log);
        _engine = new RenewalEngine(
            new NetworkMonitor(log), detector, new AuthenticationService(detector, log, TimeProvider.System),
            _credentials, _configuration, log, TimeProvider.System);

        _tray = new TrayIconManager();
        _tray.StatusRequested += ShowStatus;
        _tray.CheckRequested += () => RunManual(_engine.CheckNowAsync);
        _tray.ReauthenticateRequested += () => RunManual(_engine.ReauthenticateAsync);
        _tray.MonitoringToggled += () => _engine.Monitoring = !_engine.Monitoring;
        _tray.LogRequested += ShowLog;
        _tray.SettingsRequested += ShowSettings;
        _tray.AboutRequested += ShowAbout;
        _tray.ExitRequested += ExitThread;
        _tray.Update(_engine.Status);

        _engine.StatusChanged += status => _ui.Post(_ => _tray.Update(status), null);
        _engine.Notified += n => _ui.Post(_ => ShowNotification(n), null);

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        _activation = ThreadPool.RegisterWaitForSingleObject(
            activate, (_, _) => _ui.Post(_ => ShowSettings(), null), null, Timeout.Infinite, executeOnlyOnce: false);

        _engineTask = Task.Run(() => _engine.RunAsync(_shutdown.Token));

        if (_credentials.TryLoad(out _) != CredentialStatus.Available)
        {
            _ui.Post(_ => ShowSettings(), null);
        }
    }

    protected override void ExitThreadCore()
    {
        _activation.Unregister(null);
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _settingsForm?.Close();
        _logForm?.Close();
        _tray.Dispose();

        _shutdown.Cancel();
        try
        {
            _engineTask.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException ex) when (ex.InnerExceptions.All(e => e is OperationCanceledException))
        {
        }

        _engine.Dispose();
        _log.Info("Application Stopped");
        base.ExitThreadCore();
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _log.Info("System Resumed");
            _engine.Signal(CheckReason.Resumed);
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            _engine.Signal(CheckReason.Resumed);
        }
    }

    private void ShowNotification(EngineNotification notification)
    {
        if (_configuration.Settings.NotificationEnabled)
        {
            _tray.ShowNotification(notification);
        }
    }

    /// <summary>使用者主動操作的結果一定顯示，不受通知開關影響。</summary>
    private async void RunManual(Func<CancellationToken, Task<CheckResult>> action)
    {
        try
        {
            var result = await action(_shutdown.Token);
            var kind = result.Outcome switch
            {
                CheckOutcome.Online or CheckOutcome.LoggedIn => NotificationKind.Success,
                CheckOutcome.NotConnected => NotificationKind.Warning,
                _ => NotificationKind.Error,
            };
            _tray.ShowNotification(new EngineNotification(kind, StatusText.For(result.State), result.Message));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ShowStatus()
    {
        var status = _engine.Status;
        var lines = new List<string>
        {
            $"監控：{(status.Monitoring ? "進行中" : "已暫停")}",
            $"上次登入成功：{Format(status.LastSuccessfulLogin)}",
            $"預估到期時間：{Format(status.EstimatedExpiry)}",
        };
        if (status.LastError != ErrorCode.None)
        {
            lines.Add("");
            lines.Add(StatusText.For(status.LastError));
            if (status.NextAttempt is { } next)
            {
                lines.Add($"下次自動重試：{next.ToLocalTime():HH:mm:ss}");
            }
        }

        TaskDialog.ShowDialog(new TaskDialogPage
        {
            Caption = "WiFiAutoRenew",
            Heading = StatusText.For(status.State),
            Text = string.Join(Environment.NewLine, lines),
            Icon = status.State == ConnectionState.Online ? TaskDialogIcon.Information : TaskDialogIcon.Warning,
            Buttons = { TaskDialogButton.OK },
        });

        static string Format(DateTimeOffset? time) => time is { } t ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "尚無紀錄";
    }

    private void ShowSettings()
    {
        if (_settingsForm is null)
        {
            _settingsForm = new SettingsForm(_configuration, _credentials, _autoStart, _engine);
            _settingsForm.SettingsSaved += OnSettingsSaved;
            _settingsForm.FormClosed += (_, _) => _settingsForm = null;
            _settingsForm.Show();
        }

        _settingsForm.Activate();
    }

    private async void OnSettingsSaved()
    {
        ApplyLogSettings(_configuration.Settings);
        _log.Info("Settings Updated");
        try
        {
            await _engine.ApplySettingsAsync(_shutdown.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ApplyLogSettings(AppSettings settings)
    {
        _log.RetentionDays = settings.LogRetentionDays;
        _log.Verbose = settings.VerboseErrors;
        _log.Purge();
    }

    private void ShowLog()
    {
        if (_logForm is null)
        {
            _logForm = new LogForm(_log);
            _logForm.FormClosed += (_, _) => _logForm = null;
            _logForm.Show();
        }

        _logForm.Activate();
    }

    private static void ShowAbout()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3);
        TaskDialog.ShowDialog(new TaskDialogPage
        {
            Caption = "關於 WiFiAutoRenew",
            Heading = $"WiFiAutoRenew {version}",
            Text = "在 Wi-Fi 認證到期時，使用您自己的帳號依正常流程重新登入。\n\n"
                + "本程式不會修改伺服器的 Session 期限，也不會略過 CAPTCHA、OTP 或任何認證政策。",
            Icon = TaskDialogIcon.Information,
            Buttons = { TaskDialogButton.OK },
        });
    }
}
