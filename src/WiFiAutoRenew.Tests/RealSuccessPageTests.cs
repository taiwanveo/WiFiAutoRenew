using WiFiAutoRenew.Core;

namespace WiFiAutoRenew.Tests;

/// <summary>以正式入口的登入成功頁結構驗證。測試頁為節錄，帳號、密碼、Token、MAC 與組織資訊均已換成假值。</summary>
public class RealSuccessPageTests
{
    private static readonly Uri Page = new("http://gateway.example.com/loginpages/popup1.shtml");
    private static readonly DateTimeOffset LoggedIn = new(2026, 12, 24, 8, 8, 0, TimeSpan.FromHours(8));
    private static readonly string Html =
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "portal-success.html")).ReplaceLineEndings("\n");

    private static string Without(params string[] names) =>
        string.Join('\n', Html.Split('\n').Where(line => !names.Any(n => line.StartsWith($"var {n} ", StringComparison.Ordinal))));

    private static SessionInfo? Parse(string html, DateTimeOffset now) => SessionStatusManager.Parse(new PortalPage(Page, 200, html), now);

    [Fact]
    public void Is_recognized_as_success() => Assert.True(SessionStatusManager.LooksLikeSuccessPage(Html));

    [Fact]
    public void Remaining_time_comes_from_time_leftcount() =>
        Assert.Equal(new SessionInfo(TimeSpan.FromHours(8), "time_leftcount"), Parse(Html, LoggedIn));

    [Fact]
    public void Shorter_remaining_time_is_respected()
    {
        var html = Html.Replace("time_leftcount = \"28800\"", "time_leftcount = \"5400\"");
        Assert.Equal(new SessionInfo(TimeSpan.FromMinutes(90), "time_leftcount"), Parse(html, LoggedIn));
    }

    [Theory]
    [InlineData(0, 8 * 60)]
    [InlineData(90, 6 * 60 + 30)]
    public void Expiry_with_minute_precision_is_used_when_the_counter_is_missing(int minutesLater, int expectedMinutes) =>
        Assert.Equal(new SessionInfo(TimeSpan.FromMinutes(expectedMinutes), "expiretime"),
            Parse(Without("time_leftcount"), LoggedIn.AddMinutes(minutesLater)));

    [Fact]
    public void Session_length_is_the_last_resort_and_sessiontime_is_not_elapsed_time() =>
        Assert.Equal(new SessionInfo(TimeSpan.FromHours(8), "sessionlength"), Parse(Without("time_leftcount", "expiretime"), LoggedIn));

    [Theory]
    [InlineData("")]
    [InlineData("window.location.assign(\"http://1.1.1.1\");")]
    [InlineData("window.location.href = './logoff.shtml?uid='+uid;")]
    public void Log_off_links_are_never_followed(string removed)
    {
        var html = removed.Length == 0 ? Html : Html.Replace(removed, "");
        Assert.True(removed.Length == 0 || html != Html);
        Assert.Null(ClientSideRedirect.Find(new PortalPage(Page, 200, html)));
    }

    [Theory]
    [InlineData("<script>location.href = './logoff.shtml?uid=1';</script>")]
    [InlineData("<script>function a() { location.href = 'logout.shtml'; } location.href = '/next';</script>")]
    public void Pages_that_mention_log_off_are_not_treated_as_redirects(string html) =>
        Assert.Null(ClientSideRedirect.Find(new PortalPage(Page, 200, html)));

    [Fact]
    public void Regex_literals_in_one_script_do_not_disturb_the_next()
    {
        // 反引號出現在正規表示式中，不能讓後面腳本的註解被當成有效設定。
        var html = Html.Replace("var ok = \"1\";", "// var idle_left = '1';\nvar ok = \"1\";") + "<script>/* var time_total = 5; */</script>";
        var scripts = JavaScriptText.InlineScripts(new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html));
        Assert.Empty(JavaScriptText.LiteralAssignments(scripts, "idle_left"));
        Assert.Empty(JavaScriptText.LiteralAssignments(scripts, "time_total"));
        Assert.Equal(["28800"], JavaScriptText.LiteralAssignments(scripts, "time_leftcount"));
    }

    [Fact]
    public void Page_variables_are_redacted_if_they_ever_reach_the_log()
    {
        var text = new SensitiveDataRedactor().Redact(string.Join(' ', Html.Split('\n').Where(l => l.StartsWith("var ", StringComparison.Ordinal))));
        foreach (var secret in new[] { "sample-pass", "sample-user", "TOKEN-LOGINVALUE", "TOKEN-NEXTURL", "00:00:5E" })
        {
            Assert.DoesNotContain(secret, text);
        }
    }
}
