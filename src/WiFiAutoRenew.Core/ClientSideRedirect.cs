using System.Text.RegularExpressions;

namespace WiFiAutoRenew.Core;

/// <summary>
/// 部分入口以 200 加上 meta refresh 或 JavaScript 導向登入頁。只用在偵測階段；
/// 登入後的頁面可能含有登出連結，因此不在那裡使用。
/// </summary>
internal static partial class ClientSideRedirect
{
    public static Uri? Find(PortalPage page)
    {
        if (page.StatusCode != 200 || PortalHtmlParser.ContainsLoginForm(page.Body))
        {
            return null;
        }

        var body = JavaScriptText.StripHtmlComments(page.Body);
        var targets = MetaRefresh().Matches(body)
            .Concat(LocationAssignment().Matches(JavaScriptText.StripComments(body)))
            .Select(m => System.Net.WebUtility.HtmlDecode(m.Groups["url"].Value.Trim()))
            .Where(t => t.Length > 0 && !t.Contains("logout", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .Take(2)
            .ToArray();

        // 有多個候選目標時無法判斷哪個會執行，不猜測。
        return targets.Length == 1 && Uri.TryCreate(page.Uri, targets[0], out var uri) && PortalTrust.IsHttp(uri) ? uri : null;
    }

    [GeneratedRegex(@"<meta\b[^>]*http-equiv\s*=\s*[""']?refresh\b[^>]*\burl\s*=\s*['""]?(?<url>[^""'>\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MetaRefresh();

    [GeneratedRegex(@"\blocation(?:\.href)?\s*(?:=\s*|\.(?:replace|assign)\s*\(\s*)(['""])(?<url>[^'""\r\n]+)\1", RegexOptions.IgnoreCase)]
    private static partial Regex LocationAssignment();
}
