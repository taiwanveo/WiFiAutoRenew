using System.Net;
using System.Text.RegularExpressions;

namespace WiFiAutoRenew.Core;

/// <summary>寫入 Log 前的最後一道遮蔽。呼叫端本來就不應傳入敏感資料，這裡負責兜底。</summary>
public sealed partial class SensitiveDataRedactor
{
    private const string Mask = "[REDACTED]";
    private volatile string[] _secrets = [];

    /// <summary>登記目前使用中的帳密，任何形式（原文、URL 編碼）出現都會被遮蔽。</summary>
    public void SetSecrets(params string?[] secrets) =>
        _secrets = secrets
            .Where(s => !string.IsNullOrEmpty(s))
            .SelectMany(s => new[] { s!, Uri.EscapeDataString(s!), WebUtility.UrlEncode(s!), WebUtility.HtmlEncode(s!) })
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(s => s.Length)
            .ToArray();

    public string Redact(string message)
    {
        foreach (var secret in _secrets)
        {
            message = message.Replace(secret, Mask, StringComparison.Ordinal);
        }

        message = QueryString().Replace(message, "?" + Mask);
        message = CookieHeader().Replace(message, "$1: " + Mask);
        message = SensitivePair().Replace(message, "$1=" + Mask);
        message = MacAddress().Replace(message, Mask);
        message = IPv4().Replace(message, Mask);
        return message.ReplaceLineEndings(" ");
    }

    [GeneratedRegex(@"\?[^\s""'<>]*=[^\s""'<>]*")]
    private static partial Regex QueryString();

    [GeneratedRegex(@"\b(set-cookie|cookie|authorization)\s*:\s*[^\r\n]*", RegexOptions.IgnoreCase)]
    private static partial Regex CookieHeader();

    [GeneratedRegex(@"\b(u?password|passwd|pwd|username|unicodeusername|uname|accesscode|next|next_url|uid|original_uid|se_enc|loginvalue|umac|ip|token|session(?:id)?)\s*[=:]\s*[^\s&;,]+", RegexOptions.IgnoreCase)]
    private static partial Regex SensitivePair();

    [GeneratedRegex(@"\b[0-9a-f]{2}(?:[:-][0-9a-f]{2}){5}\b", RegexOptions.IgnoreCase)]
    private static partial Regex MacAddress();

    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}\b")]
    private static partial Regex IPv4();
}
