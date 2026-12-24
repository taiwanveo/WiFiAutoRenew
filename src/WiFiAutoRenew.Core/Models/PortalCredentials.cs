namespace WiFiAutoRenew.Core.Models;

/// <summary>入口帳密。覆寫 ToString，避免被字串插值意外寫進 Log。</summary>
public sealed record PortalCredentials(string Username, string Password)
{
    public override string ToString() => "PortalCredentials [REDACTED]";
}
