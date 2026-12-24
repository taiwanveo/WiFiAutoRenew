using WiFiAutoRenew.Core;
using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.App;

internal sealed class SettingsForm : Form
{
    private readonly ConfigurationManager _configuration;
    private readonly CredentialManager _credentials;
    private readonly AutoStartManager _autoStart;
    private readonly RenewalEngine _engine;
    private readonly CancellationTokenSource _closing = new();
    private readonly PortalCredentials? _stored;

    private readonly TextBox _username = new() { Dock = DockStyle.Fill, AccessibleName = "帳號" };
    private readonly TextBox _password = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true, AccessibleName = "密碼" };
    private readonly CheckBox _reveal = new() { Text = "顯示", Appearance = Appearance.Button, AutoSize = true, AccessibleName = "顯示密碼" };
    private readonly TextBox _portalHost = new() { Dock = DockStyle.Fill, PlaceholderText = "例如 gateway.example.com", AccessibleName = "認證入口主機" };
    private readonly Button _detect = new() { Text = "自動偵測", AutoSize = true };
    private readonly Button _test = new() { Text = "測試認證", AutoSize = true };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(3, 6, 3, 3) };

    private readonly NumericUpDown _probeInterval = Number(10, 3600, "檢查間隔秒數");
    private readonly NumericUpDown _expiryCheck = Number(0, 600, "到期前檢查秒數");
    private readonly NumericUpDown _fallback = Number(0, 1440, "保底檢查分鐘數");
    private readonly NumericUpDown _attempts = Number(1, 6, "失敗嘗試次數");

    private readonly CheckBox _autoStartBox = Check("登入 Windows 時自動啟動");
    private readonly CheckBox _startMonitoring = Check("啟動後自動開始監控");
    private readonly CheckBox _notifications = Check("顯示 Windows 通知");
    private readonly NumericUpDown _retention = Number(1, 365, "紀錄保存天數");
    private readonly CheckBox _verbose = Check("記錄詳細錯誤資訊（仍會遮蔽敏感資料）");

    public SettingsForm(ConfigurationManager configuration, CredentialManager credentials, AutoStartManager autoStart, RenewalEngine engine)
    {
        _configuration = configuration;
        _credentials = credentials;
        _autoStart = autoStart;
        _engine = engine;
        _stored = credentials.TryLoad(out var stored) == CredentialStatus.Available ? stored : null;

        Text = "設定 - WiFiAutoRenew";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(480, 400);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(BuildAccountPage());
        tabs.TabPages.Add(BuildNetworkPage());
        tabs.TabPages.Add(BuildGeneralPage());

        var save = new Button { Text = "儲存", AutoSize = true };
        var cancel = new Button { Text = "取消", AutoSize = true };
        save.Click += (_, _) => Save();
        cancel.Click += (_, _) => Close();
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(6) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);

        Controls.Add(tabs);
        Controls.Add(buttons);
        AcceptButton = save;
        CancelButton = cancel;

        _reveal.CheckedChanged += (_, _) =>
        {
            _password.UseSystemPasswordChar = !_reveal.Checked;
            _reveal.Text = _reveal.Checked ? "隱藏" : "顯示";
        };
        _detect.Click += async (_, _) => await RunBusyAsync(DetectAsync);
        _test.Click += async (_, _) => await RunBusyAsync(TestAsync);
        LoadValues();
    }

    public event Action? SettingsSaved;

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _closing.Cancel();
        base.OnFormClosed(e);
    }

    private static NumericUpDown Number(int min, int max, string name) =>
        new() { Minimum = min, Maximum = max, Width = 80, AccessibleName = name };

    private static CheckBox Check(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 6, 3, 3) };

    private TabPage BuildAccountPage()
    {
        var table = NewTable(3);
        AddRow(table, "帳號", _username, null);
        AddRow(table, "密碼", _password, _reveal);
        AddRow(table, "認證入口主機", _portalHost, _detect);
        AddWide(table, Hint("帳密只會送往這裡填寫的主機。自動偵測需要在尚未登入 Wi-Fi 時使用。"));
        AddWide(table, new Label
        {
            Text = "目前 Wi-Fi 認證入口使用 HTTP，登入資料在傳輸過程中可能未經加密。請僅在可信任的網路環境使用。",
            AutoSize = true, MaximumSize = new Size(430, 0), ForeColor = Color.FromArgb(0xB0, 0x3A, 0x00), Margin = new Padding(3, 8, 3, 8),
        });
        AddWide(table, _test);
        AddWide(table, _result);
        return Page("帳號與入口", table);
    }

    private TabPage BuildNetworkPage()
    {
        var table = NewTable(3);
        AddRow(table, "網路狀態檢查間隔", WithUnit(_probeInterval, "秒"), null);
        AddRow(table, "預估到期前開始檢查", WithUnit(_expiryCheck, "秒"), null);
        AddRow(table, "無法得知到期時間時，每隔", WithUnit(_fallback, "分鐘檢查"), null);
        AddRow(table, "失敗時最多嘗試", WithUnit(_attempts, "次"), null);
        AddWide(table, Hint("平常只讀取 Windows 的網路狀態，不會發送封包。保底檢查設為 0 可停用。"));
        return Page("網路", table);
    }

    private TabPage BuildGeneralPage()
    {
        var table = NewTable(3);
        AddWide(table, _autoStartBox);
        AddWide(table, _startMonitoring);
        AddWide(table, _notifications);
        AddRow(table, "連線紀錄保存", WithUnit(_retention, "天"), null);
        AddWide(table, _verbose);
        return Page("一般", table);
    }

    private static TabPage Page(string title, Control content)
    {
        var page = new TabPage(title) { Padding = new Padding(10), UseVisualStyleBackColor = true, AutoScroll = true };
        page.Controls.Add(content);
        return page;
    }

    private static TableLayoutPanel NewTable(int columns)
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = columns };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return table;
    }

    private static void AddRow(TableLayoutPanel table, string label, Control input, Control? trailing)
    {
        var row = table.RowCount++;
        table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 8, 6) }, 0, row);
        table.Controls.Add(input, 1, row);
        if (trailing is not null)
        {
            table.Controls.Add(trailing, 2, row);
        }
    }

    private static void AddWide(TableLayoutPanel table, Control control)
    {
        var row = table.RowCount++;
        table.Controls.Add(control, 0, row);
        table.SetColumnSpan(control, table.ColumnCount);
    }

    private static FlowLayoutPanel WithUnit(NumericUpDown number, string unit)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        panel.Controls.Add(number);
        panel.Controls.Add(new Label { Text = unit, AutoSize = true, Anchor = AnchorStyles.Left });
        return panel;
    }

    private static Label Hint(string text) =>
        new() { Text = text, AutoSize = true, MaximumSize = new Size(430, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 4, 3, 4) };

    private void LoadValues()
    {
        var settings = _configuration.Settings;
        _username.Text = _stored?.Username ?? "";
        _password.PlaceholderText = _stored is null ? "" : "已保存，留白表示不變更";
        _portalHost.Text = settings.PortalHost;
        _probeInterval.Value = settings.ProbeIntervalSeconds;
        _expiryCheck.Value = settings.ExpiryCheckSeconds;
        _fallback.Value = settings.FallbackProbeMinutes;
        _attempts.Value = settings.MaxLoginAttempts;

        // 首次設定時預設勾選，但要等使用者按下儲存才會寫入。
        _autoStartBox.Checked = _stored is null || _autoStart.IsEnabled;
        _startMonitoring.Checked = settings.StartMonitoringOnLaunch;
        _notifications.Checked = settings.NotificationEnabled;
        _retention.Value = settings.LogRetentionDays;
        _verbose.Checked = settings.VerboseErrors;
    }

    private async Task RunBusyAsync(Func<Task> action)
    {
        _detect.Enabled = _test.Enabled = false;
        ShowResult("處理中…", isError: false);
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!IsDisposed)
            {
                _detect.Enabled = _test.Enabled = true;
            }
        }
    }

    private async Task DetectAsync()
    {
        var uri = await _engine.DetectPortalAsync(_closing.Token);
        if (uri is null)
        {
            ShowResult("沒有偵測到認證入口。若目前已能上網，請等認證到期後再試，或手動填入主機名稱。", isError: false);
            return;
        }

        _portalHost.Text = PortalTrust.Describe(uri);
        ShowResult($"偵測到 {_portalHost.Text}。請確認這是您的 Wi-Fi 認證主機，再按儲存。", isError: false);
    }

    private async Task TestAsync()
    {
        if (!TryReadCredentials(out var credentials) || !TryReadPortal(allowEmpty: false, out var trust))
        {
            return;
        }

        var result = await _engine.TestAuthenticationAsync(credentials, trust, _closing.Token);
        ShowResult(result.Message, result.Outcome is CheckOutcome.Failed);
    }

    private void Save()
    {
        if (!TryReadCredentials(out var credentials) || !TryReadPortal(allowEmpty: true, out _))
        {
            return;
        }

        try
        {
            if (credentials != _stored)
            {
                _credentials.Save(credentials);
            }

            _configuration.Save(_configuration.Settings with
            {
                PortalHost = _portalHost.Text.Trim(),
                ProbeIntervalSeconds = (int)_probeInterval.Value,
                ExpiryCheckSeconds = (int)_expiryCheck.Value,
                FallbackProbeMinutes = (int)_fallback.Value,
                MaxLoginAttempts = (int)_attempts.Value,
                StartMonitoringOnLaunch = _startMonitoring.Checked,
                NotificationEnabled = _notifications.Checked,
                LogRetentionDays = (int)_retention.Value,
                VerboseErrors = _verbose.Checked,
            });
            _autoStart.SetEnabled(_autoStartBox.Checked);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or System.Security.Cryptography.CryptographicException)
        {
            ShowResult($"無法儲存設定（{ex.GetType().Name}）。", isError: true);
            return;
        }

        SettingsSaved?.Invoke();
        Close();
    }

    private bool TryReadCredentials(out PortalCredentials credentials)
    {
        var password = _password.Text.Length > 0 ? _password.Text : _stored?.Password ?? "";
        credentials = new PortalCredentials(_username.Text.Trim(), password);
        if (credentials.Username.Length > 0 && password.Length > 0)
        {
            return true;
        }

        ShowResult("請輸入帳號與密碼。", isError: true);
        (credentials.Username.Length == 0 ? _username : _password).Focus();
        return false;
    }

    private bool TryReadPortal(bool allowEmpty, out PortalTrust? trust)
    {
        trust = null;
        if (allowEmpty && string.IsNullOrWhiteSpace(_portalHost.Text))
        {
            return true;
        }

        if (PortalTrust.TryParse(_portalHost.Text, out var parsed))
        {
            trust = parsed;
            return true;
        }

        ShowResult("請填入有效的認證入口主機，例如 gateway.example.com。", isError: true);
        _portalHost.Focus();
        return false;
    }

    private void ShowResult(string message, bool isError)
    {
        if (IsDisposed)
        {
            return;
        }

        _result.Text = message;
        _result.ForeColor = isError ? Color.FromArgb(0xC6, 0x28, 0x28) : SystemColors.ControlText;
        if (Controls.OfType<TabControl>().FirstOrDefault() is { } tabs && isError)
        {
            tabs.SelectedIndex = 0;
        }
    }
}
