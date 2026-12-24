using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using WiFiAutoRenew.Core;
using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.App;

/// <summary>系統列圖示、右鍵選單與通知。</summary>
internal sealed partial class TrayIconManager : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new();
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _monitorItem;
    private readonly Dictionary<TrayGlyph, Icon> _icons = [];

    public TrayIconManager()
    {
        _statusItem = Add("目前狀態：尚未檢查", () => StatusRequested?.Invoke());
        _menu.Items.Add(new ToolStripSeparator());
        Add("立即檢查", () => CheckRequested?.Invoke());
        Add("立即重新認證", () => ReauthenticateRequested?.Invoke());
        _monitorItem = Add("暫停監控", () => MonitoringToggled?.Invoke());
        _menu.Items.Add(new ToolStripSeparator());
        Add("查看連線紀錄", () => LogRequested?.Invoke());
        Add("設定", () => SettingsRequested?.Invoke());
        Add("關於", () => AboutRequested?.Invoke());
        _menu.Items.Add(new ToolStripSeparator());
        Add("結束程式", () => ExitRequested?.Invoke());

        _icon = new NotifyIcon { ContextMenuStrip = _menu, Visible = true };
        _icon.DoubleClick += (_, _) => StatusRequested?.Invoke();
    }

    public event Action? StatusRequested;
    public event Action? CheckRequested;
    public event Action? ReauthenticateRequested;
    public event Action? MonitoringToggled;
    public event Action? LogRequested;
    public event Action? SettingsRequested;
    public event Action? AboutRequested;
    public event Action? ExitRequested;

    public void Update(EngineStatus status)
    {
        var text = status.Monitoring ? StatusText.For(status.State) : "監控已暫停";
        _statusItem.Text = $"目前狀態：{text}";
        _monitorItem.Text = status.Monitoring ? "暫停監控" : "開始監控";
        _icon.Icon = GetIcon(GlyphFor(status));

        var tooltip = $"WiFiAutoRenew - {text}";
        if (status is { State: ConnectionState.Online, EstimatedExpiry: { } expiry })
        {
            tooltip += $"\n預估到期 {expiry.ToLocalTime():MM/dd HH:mm}";
        }

        _icon.Text = tooltip;
    }

    public void ShowNotification(EngineNotification notification) =>
        _icon.ShowBalloonTip(5000, notification.Title, notification.Message, notification.Kind switch
        {
            NotificationKind.Success => ToolTipIcon.Info,
            NotificationKind.Warning => ToolTipIcon.Warning,
            _ => ToolTipIcon.Error,
        });

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        foreach (var icon in _icons.Values)
        {
            icon.Dispose();
        }
    }

    private enum TrayGlyph { Online, Busy, Failed, Offline, Idle }

    private static TrayGlyph GlyphFor(EngineStatus status) => status switch
    {
        { Monitoring: false } => TrayGlyph.Idle,
        { State: ConnectionState.Online } => TrayGlyph.Online,
        { State: ConnectionState.Authenticating } => TrayGlyph.Busy,
        { State: ConnectionState.CaptivePortal } => TrayGlyph.Failed,
        { State: ConnectionState.Unknown } => TrayGlyph.Idle,
        _ => TrayGlyph.Offline,
    };

    private ToolStripMenuItem Add(string text, Action action)
    {
        var item = new ToolStripMenuItem(text);
        item.Click += (_, _) => action();
        _menu.Items.Add(item);
        return item;
    }

    private Icon GetIcon(TrayGlyph glyph)
    {
        if (!_icons.TryGetValue(glyph, out var icon))
        {
            _icons[glyph] = icon = Draw(glyph, Math.Max(SystemInformation.SmallIconSize.Width, 16));
        }

        return icon;
    }

    private static Icon Draw(TrayGlyph glyph, int size)
    {
        var color = glyph switch
        {
            TrayGlyph.Online => Color.FromArgb(0x22, 0xB1, 0x4C),
            TrayGlyph.Busy => Color.FromArgb(0x2D, 0x8C, 0xF0),
            TrayGlyph.Failed => Color.FromArgb(0xE5, 0x39, 0x35),
            TrayGlyph.Offline => Color.FromArgb(0xF5, 0xA6, 0x23),
            _ => Color.FromArgb(0x90, 0x90, 0x90),
        };

        using var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var unit = size / 16f;
            using var pen = new Pen(color, 2f * unit) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var brush = new SolidBrush(color);
            float centerX = 8 * unit, baseY = 13 * unit;
            foreach (var radius in (float[])[10f, 6f])
            {
                var r = radius * unit;
                g.DrawArc(pen, centerX - r, baseY - r, r * 2, r * 2, 225, 90);
            }

            g.FillEllipse(brush, centerX - 1.8f * unit, baseY - 1.8f * unit, 3.6f * unit, 3.6f * unit);

            // 失敗與中斷加上驚嘆號，不只靠顏色區分。
            if (glyph is TrayGlyph.Failed or TrayGlyph.Offline)
            {
                using var badge = new Pen(color, 2.2f * unit);
                using var clear = new SolidBrush(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.FillRectangle(clear, 10.5f * unit, 5f * unit, 5.5f * unit, 11f * unit);
                g.CompositingMode = CompositingMode.SourceOver;
                g.DrawLine(badge, 13.5f * unit, 6f * unit, 13.5f * unit, 11.5f * unit);
                g.FillEllipse(brush, 12.3f * unit, 13f * unit, 2.4f * unit, 2.4f * unit);
            }
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(IntPtr handle);
}
