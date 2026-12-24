using System.Globalization;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;

namespace WiFiAutoRenew.Core;

/// <summary><paramref name="Source"/> 是採用的欄位名稱，供 Log 記錄。</summary>
public sealed record SessionInfo(TimeSpan Remaining, string Source);

/// <summary>從登入成功頁取得伺服器回報的剩餘時間。</summary>
public static partial class SessionStatusManager
{
    private static readonly TimeSpan MaxPlausible = TimeSpan.FromDays(7);

    private static readonly string[] SuccessMarkers = ["time_leftcount", "timestring", "sessiontime", "expiretime"];

    /// <summary>頁面帶有成功頁特有的 Session 欄位，而且不是登入表單。</summary>
    public static bool LooksLikeSuccessPage(string html) =>
        !PortalHtmlParser.ContainsLoginForm(html) && SuccessMarkers.Any(m => ReadValue(html, m) is not null);

    /// <summary>
    /// 依可信度取值：剩餘秒數、到期時間、總時長。無法判讀時回傳 null，由排程改用低頻檢查，不假設 8 小時。
    /// </summary>
    public static SessionInfo? Parse(PortalPage page, DateTimeOffset now)
    {
        var length = Seconds(ReadValue(page.Body, "sessionlength") ?? ReadQuery(page, "sessionlength"));

        var left = Seconds(ReadValue(page.Body, "time_leftcount"));
        if (left is not null && (length is null || left <= length))
        {
            return new SessionInfo(left.Value, "time_leftcount");
        }

        if (ParseExpiry(ReadValue(page.Body, "expiretime"), now) is { } remaining)
        {
            return new SessionInfo(remaining, "expiretime");
        }

        return length is null ? null : new SessionInfo(length.Value, "sessionlength");
    }

    private static TimeSpan? Seconds(string? text) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            ? Plausible(TimeSpan.FromSeconds(Math.Min(seconds, (long)TimeSpan.FromDays(3650).TotalSeconds)))
            : null;

    private static TimeSpan? ParseExpiry(string? text, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            // 10 位數是 epoch 秒、13 位數是毫秒；更小的數字意義不明，不採用。
            return number switch
            {
                >= 1_000_000_000 and < 10_000_000_000 => Plausible(DateTimeOffset.FromUnixTimeSeconds(number) - now),
                >= 1_000_000_000_000 and < 10_000_000_000_000 => Plausible(DateTimeOffset.FromUnixTimeMilliseconds(number) - now),
                _ => null,
            };
        }

        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? Plausible(local - now.DateTime)
            : null;
    }

    private static TimeSpan? Plausible(TimeSpan value) =>
        value > TimeSpan.Zero && value <= MaxPlausible ? value : null;

    private static string? ReadValue(string html, string name)
    {
        var document = new HtmlParser().ParseDocument(html);
        var script = JavaScriptText.StripComments(string.Join('\n',
            document.QuerySelectorAll("script:not([src])").Select(s => s.TextContent)));
        if (JavaScriptText.LiteralAssignments(script, name).FirstOrDefault(v => v.Length > 0) is { } assigned)
        {
            return assigned;
        }

        var element = document.QuerySelector($"[name='{name}'], #{name}");
        var value = element?.GetAttribute("value") ?? element?.TextContent;
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string? ReadQuery(PortalPage page, string name)
    {
        var match = QueryNumber().Matches($"{page.Uri.Query} {page.Body}").FirstOrDefault(m => m.Groups["n"].Value == name);
        return match?.Groups["v"].Value;
    }

    [GeneratedRegex(@"[?&;](?<n>\w+)=(?<v>\d+)\b")]
    private static partial Regex QueryNumber();
}
