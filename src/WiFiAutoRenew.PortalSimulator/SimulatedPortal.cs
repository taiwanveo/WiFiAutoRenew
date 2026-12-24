using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace WiFiAutoRenew.PortalSimulator;

/// <summary>模擬入口的行為開關。登入頁與成功頁沿用正式入口的結構，包含成功頁會帶出明文密碼的特性。</summary>
public sealed class PortalScenario
{
    public string Username { get; set; } = "demo";
    public string Password { get; set; } = "demo-pass";
    public int SessionSeconds { get; set; } = 28800;
    public string VlanId { get; set; } = "3";

    /// <summary>false 時移除腳本中的 vlan_id 設定，只留下隱藏欄位的 0。</summary>
    public bool EmitVlanScript { get; set; } = true;
    public string? ExtraHiddenField { get; set; }
    public bool RequireCaptcha { get; set; }
    public bool RemoveLoginForm { get; set; }

    /// <summary>探測請求被導向的來源位址（scheme://host[:port]）。</summary>
    public string PortalOrigin { get; set; } = "http://gateway.example.com";
    public string FormAction { get; set; } = "userlogin.shtml";

    /// <summary>提交後改為導向這個位址。</summary>
    public string? RedirectAfterSubmit { get; set; }
    public int RedirectStatus { get; set; } = 302;
    public string RejectionMessage { get; set; } = "Invalid username or password";
    public int? SubmitStatusOverride { get; set; }

    /// <summary>接受登入但不放行 Internet。</summary>
    public bool KeepBlocked { get; set; }

    /// <summary>探測請求回應 503，模擬 Internet 故障而非入口。</summary>
    public bool InternetDown { get; set; }
}

public sealed record PortalSubmission(string Host, IReadOnlyDictionary<string, string> Fields, bool HasCookie);

public sealed class SimulatedPortal : IAsyncDisposable
{
    private const string CookieName = "portal_sid";
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, bool> _tokens = new();
    private DateTimeOffset _expiresAt = DateTimeOffset.MinValue;

    private SimulatedPortal(WebApplication app, PortalScenario scenario)
    {
        _app = app;
        Scenario = scenario;
    }

    public PortalScenario Scenario { get; }
    public int Port { get; private set; }
    public ConcurrentQueue<PortalSubmission> Submissions { get; } = new();
    public ConcurrentQueue<string> Requests { get; } = new();
    public bool Authenticated => DateTimeOffset.UtcNow < _expiresAt;

    public static async Task<SimulatedPortal> StartAsync(PortalScenario? scenario = null, int port = 0)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, port));
        var app = builder.Build();
        var portal = new SimulatedPortal(app, scenario ?? new PortalScenario());
        app.Run(portal.HandleAsync);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        portal.Port = new Uri(address).Port;
        return portal;
    }

    public void Authenticate() => _expiresAt = DateTimeOffset.UtcNow.AddSeconds(Scenario.SessionSeconds);

    public void ExpireSession() => _expiresAt = DateTimeOffset.MinValue;

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private async Task HandleAsync(HttpContext context)
    {
        Requests.Enqueue($"{context.Request.Method} {context.Request.Host}{context.Request.Path}");
        switch (context.Request.Path.Value)
        {
            case "/connecttest.txt":
                await ProbeAsync(context, "Microsoft Connect Test");
                break;
            case "/success.txt":
                await ProbeAsync(context, "success\n");
                break;
            case "/loginpages/login.shtml":
                await LoginPageAsync(context, message: null);
                break;
            case "/loginpages/userlogin.shtml" when HttpMethods.IsPost(context.Request.Method):
                await SubmitAsync(context);
                break;
            case "/loginpages/popup1.shtml":
                await SuccessPageAsync(context);
                break;
            default:
                context.Response.StatusCode = 404;
                break;
        }
    }

    private async Task ProbeAsync(HttpContext context, string body)
    {
        if (Scenario.InternetDown)
        {
            context.Response.StatusCode = 503;
        }
        else if (Authenticated)
        {
            await context.Response.WriteAsync(body);
        }
        else
        {
            var token = Guid.NewGuid().ToString("N");
            context.Response.Redirect(
                $"{Scenario.PortalOrigin}/loginpages/login.shtml?next=http%3A%2F%2Fexample.com%2F&uid=u-{token}&original_uid=u-{token}"
                + $"&utype=RADIUS&se_enc={token}&ip=192.0.2.15&umac=00:00:5e:00:53:01&sessionlength={Scenario.SessionSeconds}"
                + $"&loginvalue={token}&initplm=0&split_tunnel=0");
        }
    }

    private async Task LoginPageAsync(HttpContext context, string? message)
    {
        var sid = Guid.NewGuid().ToString("N");
        _tokens[sid] = true;
        context.Response.Cookies.Append(CookieName, sid);
        context.Response.ContentType = "text/html; charset=utf-8";
        var vlanScript = Scenario.EmitVlanScript
            ? $"// var vlan_id = '99';\n      var vlan_id = '{Scenario.VlanId}';\n      $(function() {{ $(\"[name='vlan_id']\").each(function() {{ $(this).val(vlan_id); }}) }});"
            : "";
        var extra = Scenario.ExtraHiddenField is { } name ? $"<input type=\"hidden\" name=\"{name}\" value=\"extra-{name}\">" : "";
        var captcha = Scenario.RequireCaptcha ? "<img src=\"captcha.png\"><input type=\"text\" name=\"captcha\">" : "";
        var form = Scenario.RemoveLoginForm
            ? "<p>Please use the new sign-in portal.</p>"
            : $"""
              <table>
                <FORM action="{Scenario.FormAction}" method="post" name="Enter" id="Enter">
                <tr><td>Username</td><td><input name="username" id="username" type='text' /></td></tr>
                <tr><td>Password</td><td><input name="password" id="password" type='password' /></td></tr>
                <tr style="display:none;"><td>Access code</td><td><input name="accesscode" id="accesscode" type='password' /></td></tr>
                <tr><td colspan="2">{captcha}<a href="#" onclick="Form_Submit('Enter');">Login</a></td></tr>
                <tr style="display:none;"><td colspan="2"><INPUT type="checkbox" name="rememberme" id="rememberme"></td></tr>
                {extra}<INPUT type="hidden" name="vlan_id" id="vlan_id" value="0">
                </FORM>
                <tr style="display:none;"><td colspan="2">
                  <FORM action="userlogin.shtml" method="post" name="nullogin" id="nullogin"><input type='text' name="nullname"></FORM>
                </td></tr>
              </table>
              """;
        await context.Response.WriteAsync($$"""
            <!DOCTYPE html>
            <html><head><title>Login</title></head><body>
            <script>var msg = "{{WebUtility.HtmlEncode(message ?? "")}}";</script>
            {{form}}
            <script>
              {{vlanScript}}
              function Before_Submit(i) {
                var form = document.forms['Enter'];
                if (form.username.value == '') { alert('Please enter username'); return false; }
                if (form.password.value == '') { alert('Please enter password'); return false; }
                return true;
              }
              function Form_Submit(name) { if (Before_Submit(0)) document.forms[name].submit(); }
            </script>
            </body></html>
            """);
    }

    private async Task SubmitAsync(HttpContext context)
    {
        var form = await context.Request.ReadFormAsync();
        var fields = form.ToDictionary(f => f.Key, f => f.Value.ToString());
        var hasCookie = context.Request.Cookies.TryGetValue(CookieName, out var sid) && sid is not null && _tokens.TryRemove(sid, out _);
        Submissions.Enqueue(new PortalSubmission(context.Request.Host.Value ?? "", fields, hasCookie));

        if (Scenario.SubmitStatusOverride is { } status)
        {
            context.Response.StatusCode = status;
            return;
        }

        if (Scenario.RedirectAfterSubmit is { } target)
        {
            context.Response.StatusCode = Scenario.RedirectStatus;
            context.Response.Headers.Location = target;
            return;
        }

        var valid = hasCookie
            && fields.GetValueOrDefault("vlan_id") == Scenario.VlanId
            && (Scenario.ExtraHiddenField is not { } extra || fields.GetValueOrDefault(extra) == $"extra-{extra}");
        if (!valid)
        {
            await LoginPageAsync(context, "Request could not be processed");
            return;
        }

        if (fields.GetValueOrDefault("username") != Scenario.Username || fields.GetValueOrDefault("password") != Scenario.Password)
        {
            await LoginPageAsync(context, Scenario.RejectionMessage);
            return;
        }

        if (!Scenario.KeepBlocked)
        {
            Authenticate();
        }

        context.Response.Redirect($"/loginpages/popup1.shtml?sessionlength={Scenario.SessionSeconds}");
    }

    private async Task SuccessPageAsync(HttpContext context)
    {
        var now = DateTime.Now;
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync($$"""
            <!DOCTYPE html>
            <html><head><title>Login Successfully</title><script language="javascript">
            var loginvalue = "token-loginvalue";
            var timestring = "{{now:yyyy-MM-dd HH:mm}}";
            var sessiontime = "{{Scenario.SessionSeconds}}";
            var uid = "{{Scenario.Username}}@.";
            var umac = "00:00:5E:00:53:01";
            var upassword = "{{Scenario.Password}}";
            var sessionlength = "{{Scenario.SessionSeconds}}";
            var expiretime =  "{{now.AddSeconds(Scenario.SessionSeconds):yyyy-MM-dd HH:mm}}";
            var time_leftcount = "{{Scenario.SessionSeconds}}";
            function logoff() {
              if (split_tunnel == 1) window.location.assign("http://1.1.1.1");
              else window.location.href = './logoff.shtml?uid=' + uid;
            }
            </script></head><body>
            <a href="#" onclick="logoff();">Logout</a>
            </body></html>
            """);
    }
}
