using System.Diagnostics;
using WiFiAutoRenew.Core;

namespace WiFiAutoRenew.App;

/// <summary>檢視每日連線紀錄。</summary>
internal sealed class LogForm : Form
{
    private readonly LogManager _log;
    private readonly ComboBox _files = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, AccessibleName = "紀錄日期" };
    private readonly TextBox _text = new()
    {
        Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill,
        Font = new Font("Consolas", 10F), BackColor = SystemColors.Window, AccessibleName = "紀錄內容",
    };

    public LogForm(LogManager log)
    {
        _log = log;
        Text = "連線紀錄 - WiFiAutoRenew";
        ClientSize = new Size(760, 460);
        MinimumSize = new Size(480, 300);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6), WrapContents = false };
        bar.Controls.Add(_files);
        bar.Controls.Add(MakeButton("重新整理", ReloadFiles));
        bar.Controls.Add(MakeButton("開啟資料夾", OpenFolder));
        bar.Controls.Add(MakeButton("清除紀錄", ClearLogs));
        Controls.Add(_text);
        Controls.Add(bar);

        _files.SelectedIndexChanged += (_, _) => ShowSelected();
        Shown += (_, _) => ReloadFiles();
    }

    private static Button MakeButton(string text, Action action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += (_, _) => action();
        return button;
    }

    private void ReloadFiles()
    {
        var selected = _files.SelectedItem as string;
        _files.Items.Clear();
        foreach (var file in _log.ListFiles())
        {
            _files.Items.Add(Path.GetFileNameWithoutExtension(file));
        }

        if (_files.Items.Count == 0)
        {
            _text.Text = "目前沒有紀錄。";
            return;
        }

        var index = selected is null ? 0 : _files.Items.IndexOf(selected);
        _files.SelectedIndex = Math.Max(index, 0);
    }

    private void ShowSelected()
    {
        if (_files.SelectedItem is not string name)
        {
            return;
        }

        try
        {
            _text.Text = LogManager.Read(Path.Combine(_log.DirectoryPath, name + ".log"));
            _text.Select(_text.TextLength, 0);
            _text.ScrollToCaret();
        }
        catch (IOException)
        {
            _text.Text = "無法讀取這份紀錄，檔案可能已被清除。";
        }
    }

    private void OpenFolder()
    {
        Directory.CreateDirectory(_log.DirectoryPath);
        Process.Start(new ProcessStartInfo(_log.DirectoryPath) { UseShellExecute = true })?.Dispose();
    }

    private void ClearLogs()
    {
        if (MessageBox.Show(this, "要刪除所有連線紀錄嗎？刪除後無法復原。", "清除紀錄",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK)
        {
            _log.Clear();
            ReloadFiles();
        }
    }
}
