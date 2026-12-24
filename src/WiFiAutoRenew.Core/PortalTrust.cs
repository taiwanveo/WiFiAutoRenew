namespace WiFiAutoRenew.Core;

/// <summary>
/// 判斷某個 URI 是否為使用者信任的認證入口。帳密只會送往通過 <see cref="IsTrusted"/> 的位址。
/// </summary>
public sealed class PortalTrust
{
    private readonly string? _scheme;
    private readonly string _host;
    private readonly int? _port;

    private PortalTrust(string? scheme, string host, int? port)
    {
        _scheme = scheme;
        _host = host;
        _port = port;
    }

    /// <summary>
    /// 接受 <c>host</c>、<c>host:port</c>、<c>http(s)://host[:port][/path]</c>。
    /// 有寫通訊協定時必須完全相符；沒寫時允許 http/https 的預設連接埠。
    /// </summary>
    public static bool TryParse(string? text, out PortalTrust trust)
    {
        trust = null!;
        text = text?.Trim() ?? "";
        if (text.Length == 0)
        {
            return false;
        }

        var hasScheme = text.Contains("://", StringComparison.Ordinal);
        if (!Uri.TryCreate(hasScheme ? text : "http://" + text, UriKind.Absolute, out var uri)
            || !IsHttp(uri)
            || uri.Host.Length == 0
            || uri.UserInfo.Length > 0)
        {
            return false;
        }

        int? port = hasScheme || !uri.IsDefaultPort ? uri.Port : null;
        trust = new PortalTrust(hasScheme ? uri.Scheme : null, Canonical(uri), port);
        return true;
    }

    public bool IsTrusted(Uri uri)
    {
        if (!uri.IsAbsoluteUri || !IsHttp(uri) || uri.UserInfo.Length > 0
            || !string.Equals(Canonical(uri), _host, StringComparison.Ordinal))
        {
            return false;
        }

        if (_scheme is not null && !string.Equals(uri.Scheme, _scheme, StringComparison.Ordinal))
        {
            return false;
        }

        return _port is { } port ? uri.Port == port : uri.IsDefaultPort;
    }

    /// <summary>產生可存入設定的入口文字（不含路徑與 Query String）。</summary>
    public static string Describe(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps ? $"https://{uri.Authority}" : uri.Authority;

    public static bool IsHttp(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

    private static string Canonical(Uri uri) => uri.IdnHost.TrimEnd('.').ToLowerInvariant();
}
