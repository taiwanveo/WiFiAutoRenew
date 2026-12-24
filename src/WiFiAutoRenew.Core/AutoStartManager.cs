using Microsoft.Win32;

namespace WiFiAutoRenew.Core;

/// <summary>以 HKCU Run 機碼管理登入時自動啟動，不需要系統管理員權限。</summary>
public sealed class AutoStartManager(string executablePath, string keyPath = AutoStartManager.RunKey, string valueName = "WiFiAutoRenew")
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private string Command => $"\"{executablePath}\"";

    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath);
            return key?.GetValue(valueName) is string { Length: > 0 };
        }
    }

    public void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(keyPath, writable: true);
        if (enabled)
        {
            key.SetValue(valueName, Command, RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(valueName, throwOnMissingValue: false);
        }
    }

    /// <summary>登記的 EXE 已不存在（被搬移）時，把啟動項目更新到目前位置。</summary>
    public void RepairPath()
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        if (key?.GetValue(valueName) is string { Length: > 0 } command && !File.Exists(command.Trim('"')))
        {
            SetEnabled(true);
        }
    }
}
