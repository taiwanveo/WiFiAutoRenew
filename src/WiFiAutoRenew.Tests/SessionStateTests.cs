using WiFiAutoRenew.Core;

namespace WiFiAutoRenew.Tests;

public class SessionStateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 7, 43, 0, TimeSpan.FromHours(8));

    private static SessionInfo? Parse(string body, string query = "") =>
        SessionStatusManager.Parse(new PortalPage(new Uri("http://gateway.example.com/s" + query), 200, body), Now);

    [Fact]
    public void Prefers_server_reported_remaining_seconds()
    {
        var info = Parse("<script>var sessionlength='28800'; var time_leftcount = 1200;</script>");
        Assert.Equal(new SessionInfo(TimeSpan.FromSeconds(1200), "time_leftcount"), info);
    }

    [Fact]
    public void Reads_values_from_inputs_and_elements()
    {
        Assert.Equal(600, Parse("<input type=hidden name=time_leftcount value=600>")!.Remaining.TotalSeconds);
        Assert.Equal(700, Parse("<span id=time_leftcount>700</span>")!.Remaining.TotalSeconds);
    }

    [Fact]
    public void Parses_expiry_as_epoch_or_local_time()
    {
        var epoch = Now.AddHours(2).ToUnixTimeSeconds();
        Assert.Equal(7200, Parse($"<script>var expiretime='{epoch}';</script>")!.Remaining.TotalSeconds);
        Assert.Equal(7200, Parse($"<script>var expiretime='{epoch * 1000}';</script>")!.Remaining.TotalSeconds);
        Assert.Equal(7200, Parse("<script>var expiretime='2026-12-24 09:43:00';</script>")!.Remaining.TotalSeconds);
    }

    [Fact]
    public void Falls_back_to_session_length_from_page_or_query()
    {
        Assert.Equal("sessionlength", Parse("<script>var sessionlength = 28800;</script>")!.Source);
        Assert.Equal(28800, Parse("", "?uid=x&sessionlength=28800")!.Remaining.TotalSeconds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<script>var expiretime='1200';</script>")]
    [InlineData("<script>var time_leftcount=0;</script>")]
    [InlineData("<script>var sessionlength='99999999999999999';</script>")]
    [InlineData("<script>var expiretime='not a date';</script>")]
    public void Unusable_values_do_not_become_an_assumed_eight_hours(string body) => Assert.Null(Parse(body));

    [Fact]
    public void Distinguishes_success_page_from_login_page()
    {
        Assert.True(SessionStatusManager.LooksLikeSuccessPage("<script>var time_leftcount=5;</script>"));
        Assert.False(SessionStatusManager.LooksLikeSuccessPage("<p>welcome</p>"));
        Assert.False(SessionStatusManager.LooksLikeSuccessPage(
            "<form><input name=username><input type=password name=password></form><script>var time_leftcount=5;</script>"));
    }
}
