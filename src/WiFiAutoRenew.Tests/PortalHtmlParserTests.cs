using WiFiAutoRenew.Core;
using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.Tests;

public class PortalHtmlParserTests
{
    private static readonly Uri Page = new("http://gateway.example.com/loginpages/popup1.shtml?uid=abc");

    private static string Html(string script = "var vlan_id = '3';", string extra = "", string vlan = "<input type=hidden name=vlan_id value=0>",
        string form = "id='Enter' name='Enter' method='POST' action='userlogin.shtml'") => $"""
        <html><body><form {form}>
          <input type="text" name="username" value="prefilled"><input type="password" name="password">
          {vlan}<input type="password" name="accesscode"><input type="checkbox" name="rememberme" value="1">
          {extra}<input type="submit" name="go" value="Login">
        </form><script>{script}</script></body></html>
        """;

    private static LoginForm Parse(string html)
    {
        var result = PortalHtmlParser.ParseLoginForm(html, Page);
        Assert.Equal(ErrorCode.None, result.Error);
        return result.Form!;
    }

    private static string? Value(LoginForm form, string name) =>
        form.Fields.Where(f => f.Key == name).Select(f => f.Value).SingleOrDefault();

    [Fact]
    public void Resolves_relative_action_against_page_and_drops_query()
    {
        Assert.Equal("http://gateway.example.com/loginpages/userlogin.shtml", Parse(Html()).Action.AbsoluteUri);
    }

    [Theory]
    [InlineData("/auth/login", "http://gateway.example.com/auth/login")]
    [InlineData("https://gateway.example.com/x", "https://gateway.example.com/x")]
    public void Resolves_rooted_and_absolute_action(string action, string expected) =>
        Assert.Equal(expected, Parse(Html(form: $"id=Enter method=post action='{action}'")).Action.AbsoluteUri);

    [Fact]
    public void Collects_exactly_the_fields_a_browser_would_submit()
    {
        var form = Parse(Html(extra: "<input type=hidden name=csrf_token value=t1><input type=hidden name=off value=x disabled>"));
        Assert.Equal(["username", "password", "vlan_id", "accesscode", "csrf_token"], form.Fields.Select(f => f.Key));
        Assert.Equal("t1", Value(form, "csrf_token"));
        Assert.Equal("", Value(form, "accesscode"));
    }

    [Fact]
    public void Fills_credentials_and_ignores_prefilled_username()
    {
        var form = Parse(Html());
        Assert.Equal("", Value(form, "username"));
        var fields = form.WithCredentials(new PortalCredentials("u", "p&=1")).ToDictionary();
        Assert.Equal("u", fields["username"]);
        Assert.Equal("p&=1", fields["password"]);
        Assert.Equal("3", fields["vlan_id"]);
    }

    [Theory]
    [InlineData("var vlan_id = '3';", "3")]
    [InlineData("var vlan_id=\"12\";", "12")]
    [InlineData("let vlan_id = 7;", "7")]
    [InlineData("document.forms['Enter'].vlan_id.value = '8';", "8")]
    [InlineData("document.getElementById('vlan_id').value = \"9\";", "9")]
    [InlineData("// var vlan_id = '99';\nvar vlan_id = '3';", "3")]
    [InlineData("/* var vlan_id = '99'; */ var u = 'http://x/'; var vlan_id = '3';", "3")]
    [InlineData("var vlan_id = '3'; if (vlan_id == '0') { alert('x'); } form.vlan_id.value = vlan_id;", "3")]
    public void Vlan_id_from_script_overrides_hidden_zero(string script, string expected)
    {
        var form = Parse(Html(script));
        Assert.Equal(expected, form.VlanId);
        Assert.Equal(expected, Value(form, "vlan_id"));
    }

    [Fact]
    public void Vlan_id_uses_html_value_when_script_does_not_set_it() =>
        Assert.Equal("5", Parse(Html("", vlan: "<input type=hidden name=vlan_id value=5>")).VlanId);

    [Theory]
    [InlineData("")]
    [InlineData("var vlan_id = '0';")]
    [InlineData("var vlan_id = getVlan();")]
    [InlineData("var vlan_id = '3'; vlan_id = '4';")]
    public void Vlan_id_that_cannot_be_determined_stops_submission(string script) =>
        Assert.Equal(ErrorCode.VlanIdUnresolved, PortalHtmlParser.ParseLoginForm(Html(script), Page).Error);

    [Fact]
    public void Missing_vlan_field_stops_submission() =>
        Assert.Equal(ErrorCode.VlanIdUnresolved, PortalHtmlParser.ParseLoginForm(Html(vlan: ""), Page).Error);

    [Theory]
    [InlineData("<input type=text name=captcha>")]
    [InlineData("<input type=text name=otp>")]
    [InlineData("<img src='/captcha.png'>")]
    [InlineData("<div class='g-recaptcha'></div>")]
    [InlineData("<input type=text name=employee_no>")]
    public void Extra_verification_stops_submission(string extra) =>
        Assert.Equal(ErrorCode.AdditionalVerificationRequired, PortalHtmlParser.ParseLoginForm(Html(extra: extra), Page).Error);

    [Theory]
    [InlineData("<html><body>Hello</body></html>")]
    [InlineData("<form method=post><input name=q></form>")]
    public void Page_without_login_form_is_reported(string html) =>
        Assert.Equal(ErrorCode.LoginPageFormatChanged, PortalHtmlParser.ParseLoginForm(html, Page).Error);

    [Fact]
    public void Get_form_is_refused_so_password_never_enters_a_url() =>
        Assert.Equal(ErrorCode.LoginPageFormatChanged,
            PortalHtmlParser.ParseLoginForm(Html(form: "id=Enter method=get action=x"), Page).Error);

    [Fact]
    public void Form_with_different_id_is_still_found() =>
        Assert.Equal("3", Parse(Html(form: "id=signin method=post action=userlogin.shtml")).VlanId);

    [Fact]
    public void Script_assigned_hidden_field_is_resolved_or_reported()
    {
        var literal = Parse(Html("var vlan_id='3'; form.mode.value = 'web';", "<input type=hidden name=mode>"));
        Assert.Equal("web", Value(literal, "mode"));
        Assert.Empty(literal.Warnings);

        var dynamic = Parse(Html("var vlan_id='3'; form.mode.value = compute();", "<input type=hidden name=mode>"));
        Assert.Equal(["mode"], dynamic.Warnings);
    }
}
