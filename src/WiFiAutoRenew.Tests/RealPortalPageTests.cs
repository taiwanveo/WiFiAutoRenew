using WiFiAutoRenew.Core;
using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.Tests;

/// <summary>以正式入口的登入頁結構驗證。測試頁節錄自使用者提供的原始碼，已移除地點資訊與無關區塊。</summary>
public class RealPortalPageTests
{
    private static readonly Uri Page = new("http://gateway.example.com/loginpages/login.shtml?uid=abc");
    private static readonly string Html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "portal-login.html")).ReplaceLineEndings("\n");

    [Fact]
    public void Login_form_wrapped_around_table_rows_is_parsed()
    {
        Assert.True(PortalHtmlParser.ContainsLoginForm(Html));
        var result = PortalHtmlParser.ParseLoginForm(Html, Page);

        Assert.Equal((ErrorCode.None, ""), (result.Error, result.Detail));
        var form = result.Form!;
        Assert.Equal("http://gateway.example.com/loginpages/userlogin.shtml", form.Action.AbsoluteUri);
        Assert.Equal(
            [new("username", "u"), new("password", "p"), new("accesscode", ""), new("vlan_id", "3")],
            form.WithCredentials(new PortalCredentials("u", "p")));
        Assert.Empty(form.Warnings);
    }

    [Fact]
    public void Login_page_is_neither_a_success_page_nor_a_redirect()
    {
        Assert.False(SessionStatusManager.LooksLikeSuccessPage(Html));
        Assert.Null(ClientSideRedirect.Find(new PortalPage(Page, 200, Html)));
    }

    [Fact]
    public void Windows_line_endings_give_the_same_fields() =>
        Assert.Equal(
            PortalHtmlParser.ParseLoginForm(Html.ReplaceLineEndings("\n"), Page).Form!.Fields,
            PortalHtmlParser.ParseLoginForm(Html.ReplaceLineEndings("\r\n"), Page).Form!.Fields);

    [Fact]
    public void Challenge_between_table_rows_still_stops_submission()
    {
        var html = Html.Replace("<INPUT type=\"hidden\" name=\"vlan_id\"", "<tr><td><img src='captcha.png'></td></tr><INPUT type=\"hidden\" name=\"vlan_id\"");
        Assert.NotEqual(Html, html);
        Assert.Equal(ErrorCode.AdditionalVerificationRequired, PortalHtmlParser.ParseLoginForm(html, Page).Error);
    }

    [Fact]
    public void Controls_after_the_closing_tag_do_not_belong_to_the_form()
    {
        var html = Html.Replace("</FORM>\n\n                    <tr id=\"ulfree\"", "<script>var s = '</form>';</script><tr><td><input type=hidden name=inside value=1></td></tr></FORM>"
            + "<tr><td><input type=hidden name=outside value=1></td></tr><tr id=\"ulfree\"");
        Assert.NotEqual(Html, html);
        var names = PortalHtmlParser.ParseLoginForm(html, Page).Form!.Fields.Select(f => f.Key).ToArray();
        Assert.Contains("inside", names);
        Assert.DoesNotContain("outside", names);
        Assert.DoesNotContain("nullname", names);
    }
}
