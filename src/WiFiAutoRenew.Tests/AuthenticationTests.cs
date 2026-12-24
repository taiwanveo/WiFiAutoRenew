using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WiFiAutoRenew.Core;
using WiFiAutoRenew.Core.Models;
using WiFiAutoRenew.PortalSimulator;

namespace WiFiAutoRenew.Tests;

/// <summary>偵測與登入的整合測試，透過真實 HTTP 對模擬入口進行。</summary>
public class AuthenticationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void AssertNoSecrets(Harness h)
    {
        foreach (var secret in new[] { "demo-pass", "se_enc", "loginvalue", "umac", "portal_sid", "192.0.2.15", "?" })
        {
            Assert.DoesNotContain(secret, h.Log.All);
        }
    }

    [Fact]
    public async Task Normal_internet_is_not_a_portal()
    {
        await using var h = await Harness.StartAsync();
        h.Portal.Authenticate();
        using var probe = await h.Detector.ProbeAsync(Ct);
        Assert.Equal(ProbeKind.Online, probe.Kind);
    }

    [Fact]
    public async Task Redirect_to_login_page_is_detected_with_real_host()
    {
        await using var h = await Harness.StartAsync();
        using var probe = await h.Detector.ProbeAsync(Ct);
        Assert.Equal(ProbeKind.CaptivePortal, probe.Kind);
        Assert.Equal(Harness.PortalHost, probe.PortalUri!.Host);
    }

    [Fact]
    public async Task Internet_failure_and_dns_failure_are_not_portals()
    {
        await using var h = await Harness.StartAsync(new PortalScenario { InternetDown = true });
        using (var down = await h.Detector.ProbeAsync(Ct))
        {
            Assert.Equal(ProbeKind.InternetDown, down.Kind);
        }

        h.Connect = _ => throw new SocketException((int)SocketError.HostNotFound);
        using (var dns = await h.Detector.ProbeAsync(Ct))
        {
            Assert.Equal(ProbeKind.DnsFailure, dns.Kind);
        }

        h.Connect = _ => throw new SocketException((int)SocketError.ConnectionRefused);
        using var refused = await h.Detector.ProbeAsync(Ct);
        Assert.Equal(ProbeKind.InternetDown, refused.Kind);
    }

    [Fact]
    public async Task One_failing_probe_site_does_not_hide_working_internet()
    {
        await using var h = await Harness.StartAsync();
        h.Portal.Authenticate();
        h.Connect = host => host.Contains("msft", StringComparison.Ordinal) ? throw new SocketException((int)SocketError.TimedOut) : Task.CompletedTask;
        using var probe = await h.Detector.ProbeAsync(Ct);
        Assert.Equal(ProbeKind.Online, probe.Kind);
    }

    [Fact]
    public async Task Login_submits_form_with_cookie_and_effective_vlan()
    {
        await using var h = await Harness.StartAsync();
        var result = await h.LoginAsync();

        Assert.Equal(ErrorCode.None, result.Error);
        Assert.Equal(new SessionInfo(TimeSpan.FromSeconds(28800), "time_leftcount"), result.Session);
        var sent = Assert.Single(h.Portal.Submissions);
        Assert.True(sent.HasCookie);
        Assert.Equal("3", sent.Fields["vlan_id"]);
        Assert.Equal("", sent.Fields["accesscode"]);
        Assert.False(sent.Fields.ContainsKey("rememberme"));
        Assert.Contains("Authentication Successful", h.Log.All);
        Assert.DoesNotContain(h.Portal.Requests, r => r.Contains("logout"));
        AssertNoSecrets(h);
    }

    [Fact]
    public async Task Changed_vlan_and_new_hidden_field_are_followed()
    {
        await using var h = await Harness.StartAsync(new PortalScenario { VlanId = "42", ExtraHiddenField = "csrf_token" });
        Assert.True((await h.LoginAsync()).Success);
        var sent = Assert.Single(h.Portal.Submissions);
        Assert.Equal("42", sent.Fields["vlan_id"]);
        Assert.Equal("extra-csrf_token", sent.Fields["csrf_token"]);
    }

    [Fact]
    public async Task Wrong_password_is_identified_and_not_logged()
    {
        await using var h = await Harness.StartAsync();
        h.Credentials.Value = new PortalCredentials("demo", "wrong-secret");
        h.Redactor.SetSecrets("wrong-secret", "demo");
        Assert.Equal(ErrorCode.CredentialsRejected, (await h.LoginAsync()).Error);
        Assert.Single(h.Portal.Submissions);
        Assert.DoesNotContain("wrong-secret", h.Log.All);
        Assert.DoesNotContain("Successful", h.Log.All);
    }

    [Theory]
    [InlineData("帳號或密碼錯誤", ErrorCode.CredentialsRejected)]
    [InlineData("Sorry, your password is incorrect.", ErrorCode.CredentialsRejected)]
    [InlineData("Too many sessions", ErrorCode.LoginRejected)]
    public async Task Rejection_reason_is_classified(string message, ErrorCode expected)
    {
        await using var h = await Harness.StartAsync(new PortalScenario { RejectionMessage = message });
        h.Credentials.Value = new PortalCredentials("demo", "nope");
        Assert.Equal(expected, (await h.LoginAsync()).Error);
    }

    [Theory]
    [InlineData(500, ErrorCode.ServerError)]
    [InlineData(403, ErrorCode.LoginRejected)]
    public async Task Http_error_after_submit_is_not_success(int status, ErrorCode expected)
    {
        await using var h = await Harness.StartAsync(new PortalScenario { SubmitStatusOverride = status });
        Assert.Equal(expected, (await h.LoginAsync()).Error);
    }

    [Fact]
    public async Task Success_page_without_internet_is_not_reported_as_success()
    {
        await using var h = await Harness.StartAsync(new PortalScenario { KeepBlocked = true });
        Assert.Equal(ErrorCode.InternetNotRestored, (await h.LoginAsync()).Error);
        Assert.DoesNotContain("Authentication Successful", h.Log.All);
        Assert.Single(h.Portal.Submissions);
    }

    [Theory]
    [InlineData(true, false, true, ErrorCode.AdditionalVerificationRequired)]
    [InlineData(false, true, true, ErrorCode.LoginPageFormatChanged)]
    [InlineData(false, false, false, ErrorCode.VlanIdUnresolved)]
    public async Task Unparseable_page_sends_nothing(bool captcha, bool removeForm, bool vlanScript, ErrorCode expected)
    {
        await using var h = await Harness.StartAsync(
            new PortalScenario { RequireCaptcha = captcha, RemoveLoginForm = removeForm, EmitVlanScript = vlanScript });
        Assert.Equal(expected, (await h.LoginAsync()).Error);
        Assert.Empty(h.Portal.Submissions);
    }

    [Fact]
    public async Task Unknown_portal_host_never_receives_credentials()
    {
        await using var h = await Harness.StartAsync(new PortalScenario { PortalOrigin = "http://evil.example.net" });
        Assert.Equal(ErrorCode.PortalUntrusted, (await h.LoginAsync()).Error);
        Assert.Equal(ErrorCode.PortalUntrusted, (await h.LoginAsync(trusted: "")).Error);
        Assert.Empty(h.Portal.Submissions);
    }

    [Fact]
    public async Task Form_posting_to_another_host_is_refused()
    {
        await using var h = await Harness.StartAsync(new PortalScenario { FormAction = "http://evil.example.net/loginpages/userlogin.shtml" });
        Assert.Equal(ErrorCode.PortalUntrusted, (await h.LoginAsync()).Error);
        Assert.Empty(h.Portal.Submissions);
    }

    [Theory]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task Redirect_after_submit_to_unknown_host_is_not_followed(int status)
    {
        await using var h = await Harness.StartAsync(new PortalScenario
        {
            RedirectAfterSubmit = "http://evil.example.net/loginpages/userlogin.shtml", RedirectStatus = status,
        });
        Assert.Equal(ErrorCode.InternetNotRestored, (await h.LoginAsync()).Error);
        Assert.Equal(Harness.PortalHost, Assert.Single(h.Portal.Submissions).Host);
        Assert.DoesNotContain(h.Connections, c => c.StartsWith("evil", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invalid_tls_certificate_is_refused()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=gateway.example.com", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using var certificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var receivedRequest = false;
        var server = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(Ct);
                await using var tls = new SslStream(client.GetStream());
                await tls.AuthenticateAsServerAsync(certificate);
                receivedRequest = await tls.ReadAsync(new byte[1], Ct) > 0;
            }
            catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
            {
            }
        }, Ct);

        var sessions = new PortalSessionManager
        {
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(listener.LocalEndpoint, ct);
                return new NetworkStream(socket, ownsSocket: true);
            },
        };
        using var session = sessions.Create();
        var ex = await Assert.ThrowsAsync<PortalRequestException>(() => session.GetAsync(new Uri("https://gateway.example.com/login"), Ct));
        Assert.Equal(PortalFailure.Tls, ex.Failure);
        await server;
        Assert.False(receivedRequest);
    }

    [Fact]
    public void Https_to_http_is_a_downgrade()
    {
        Assert.True(PortalSession.IsDowngrade(new Uri("https://h/"), new Uri("http://h/")));
        Assert.False(PortalSession.IsDowngrade(new Uri("http://h/"), new Uri("https://h/")));
    }

    [Theory]
    [InlineData("<meta http-equiv=\"refresh\" content=\"0; url=http://p/login?a=1&amp;b=2\">", "http://p/login?a=1&b=2")]
    [InlineData("<script>top.location.href = '/login';</script>", "http://probe/login")]
    [InlineData("<script>window.location.replace(\"http://p/x\")</script>", "http://p/x")]
    [InlineData("<script>location='http://a/'; location='http://b/';</script>", null)]
    [InlineData("<script>// location='http://a/'\n</script>", null)]
    [InlineData("<p>nothing</p>", null)]
    public void Client_side_redirects_are_found_only_when_unambiguous(string body, string? expected) =>
        Assert.Equal(expected, ClientSideRedirect.Find(new PortalPage(new Uri("http://probe/t.txt"), 200, body))?.AbsoluteUri);
}
