using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.Core;

/// <summary>狀態與錯誤代碼的使用者文字。</summary>
public static class StatusText
{
    public static string For(ConnectionState state) => state switch
    {
        ConnectionState.Online => "連線正常",
        ConnectionState.CaptivePortal => "需要重新認證",
        ConnectionState.Authenticating => "正在認證…",
        ConnectionState.WifiDisconnected => "Wi-Fi 未連線",
        ConnectionState.NoGateway => "等待網路就緒",
        ConnectionState.DnsFailure => "DNS 異常",
        ConnectionState.InternetDown => "Internet 無法使用",
        _ => "尚未檢查",
    };

    public static string For(ErrorCode error) => error switch
    {
        ErrorCode.None => "",
        ErrorCode.PortalUntrusted => "被導向尚未信任的認證主機，未送出帳密。確認主機正確後，請在設定中填入認證入口主機。",
        ErrorCode.PortalUnreachable => "認證入口沒有回應，稍後會再試。",
        ErrorCode.TlsValidationFailed => "認證入口的 TLS 憑證無效，未送出帳密。",
        ErrorCode.LoginPageFormatChanged => "登入頁格式與預期不同，已停止自動登入。請先用瀏覽器登入。",
        ErrorCode.VlanIdUnresolved => "無法從登入頁確認 VLAN ID，已停止自動登入。請先用瀏覽器登入。",
        ErrorCode.AdditionalVerificationRequired => "登入頁要求額外驗證（例如 CAPTCHA 或 OTP），請用瀏覽器手動登入。",
        ErrorCode.CredentialsMissing => "尚未設定帳號密碼，請開啟設定輸入。",
        ErrorCode.CredentialsUnreadable => "無法解密已保存的帳密，請在設定中重新輸入。",
        ErrorCode.CredentialsRejected => "帳號或密碼被拒絕，已停止自動登入以免帳號被鎖定。請在設定中更新帳密。",
        ErrorCode.LoginRejected => "認證入口拒絕登入，但沒有說明原因。",
        ErrorCode.ServerError => "認證伺服器發生錯誤，稍後會再試。",
        ErrorCode.InternetNotRestored => "已送出登入，但 Internet 尚未恢復。",
        _ => "發生未預期的錯誤，詳情請見連線紀錄。",
    };
}
