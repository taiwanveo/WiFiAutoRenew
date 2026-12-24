using System.Text;
using Microsoft.Win32;
using WiFiAutoRenew.Core;
using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.Tests;

public class PortalTrustTests
{
    [Theory]
    [InlineData("gateway.example.com", "http://gateway.example.com/a", true)]
    [InlineData("gateway.example.com", "https://GATEWAY.example.com./a", true)]
    [InlineData("gateway.example.com", "http://gateway.example.com:8080/", false)]
    [InlineData("gateway.example.com", "http://gateway.example.com.evil.example.net/", false)]
    [InlineData("gateway.example.com", "http://evil.example.net/gateway.example.com", false)]
    [InlineData("gateway.example.com", "http://gateway.example.com@evil.example.net/", false)]
    [InlineData("gateway.example.com", "ftp://gateway.example.com/", false)]
    [InlineData("gateway.example.com:8080", "http://gateway.example.com:8080/", true)]
    [InlineData("gateway.example.com:8080", "http://gateway.example.com/", false)]
    [InlineData("https://gateway.example.com", "http://gateway.example.com/", false)]
    [InlineData("https://gateway.example.com/loginpages/x", "https://gateway.example.com/y", true)]
    public void Matches_only_the_configured_origin(string configured, string uri, bool expected)
    {
        Assert.True(PortalTrust.TryParse(configured, out var trust));
        Assert.Equal(expected, trust.IsTrusted(new Uri(uri)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("ftp://host")]
    [InlineData("user@host")]
    [InlineData("bad host")]
    public void Rejects_invalid_configuration(string? text) => Assert.False(PortalTrust.TryParse(text, out _));

    [Theory]
    [InlineData("http://gateway.example.com/p?uid=1")]
    [InlineData("http://192.0.2.1:8080/p?uid=1")]
    [InlineData("https://gateway.example.com/p?uid=1")]
    public void Described_origin_round_trips(string uri)
    {
        var text = PortalTrust.Describe(new Uri(uri));
        Assert.DoesNotContain("uid", text);
        Assert.True(PortalTrust.TryParse(text, out var trust));
        Assert.True(trust.IsTrusted(new Uri(uri)));
    }
}

public class SensitiveDataTests
{
    [Fact]
    public void Redacts_urls_tokens_addresses_and_registered_secrets()
    {
        var redactor = new SensitiveDataRedactor();
        redactor.SetSecrets("p@ss word", "alice");
        var text = redactor.Redact(
            "GET http://h/p?uid=U1&se_enc=S1 for alice with p@ss word p%40ss%20word p%40ss+word\n"
            + "Cookie: sid=C1; other=C2\numac=00:00:5e:00:53:01 ip=192.0.2.15 at 198.51.100.7 mac 00-00-5E-00-53-02 loginvalue=L1");

        foreach (var secret in new[] { "U1", "S1", "alice", "p@ss", "p%40ss", "C1", "C2", "00:00:5e", "192.0.2", "198.51", "00-00-5E", "L1", "\n" })
        {
            Assert.DoesNotContain(secret, text);
        }
    }

    [Fact]
    public void Leaves_ordinary_messages_untouched() =>
        Assert.Equal("Authentication Submitted (status 200)", new SensitiveDataRedactor().Redact("Authentication Submitted (status 200)"));

    [Fact]
    public void Credentials_do_not_print_themselves() =>
        Assert.DoesNotContain("secret", $"{new PortalCredentials("alice", "secret")}");
}

public class CredentialManagerTests
{
    [Fact]
    public void Dpapi_round_trip_leaves_no_plaintext_on_disk()
    {
        using var directory = new TempDirectory();
        var expected = new PortalCredentials("alice-user", "S3cret-密碼");
        new CredentialManager(directory.Path, new SensitiveDataRedactor(), new MemoryLog()).Save(expected);

        var reopened = new CredentialManager(directory.Path, new SensitiveDataRedactor(), new MemoryLog());
        Assert.Equal(CredentialStatus.Available, reopened.TryLoad(out var actual));
        Assert.Equal(expected, actual);

        foreach (var file in Directory.GetFiles(directory.Path, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode })
            {
                Assert.Equal(-1, bytes.AsSpan().IndexOf(encoding.GetBytes("S3cret")));
                Assert.Equal(-1, bytes.AsSpan().IndexOf(encoding.GetBytes("alice-user")));
            }
        }
    }

    [Fact]
    public void Missing_and_corrupted_files_are_distinguished()
    {
        using var directory = new TempDirectory();
        var log = new MemoryLog();
        var manager = new CredentialManager(directory.Path, new SensitiveDataRedactor(), log);
        Assert.Equal(CredentialStatus.Missing, manager.TryLoad(out _));

        File.WriteAllBytes(Path.Combine(directory.Path, "credentials.dat"), [1, 2, 3, 4]);
        Assert.Equal(CredentialStatus.Unreadable, manager.TryLoad(out _));
        Assert.Contains("Credential Decryption Failed", log.All);
    }
}

public class ConfigurationManagerTests
{
    [Fact]
    public void Settings_round_trip_and_out_of_range_values_are_clamped()
    {
        using var directory = new TempDirectory();
        new ConfigurationManager(directory.Path, new MemoryLog()).Save(
            new AppSettings { PortalHost = " gateway.example.com ", ProbeIntervalSeconds = 0, MaxLoginAttempts = 999 });

        var loaded = new ConfigurationManager(directory.Path, new MemoryLog()).Load();
        Assert.Equal("gateway.example.com", loaded.PortalHost);
        Assert.Equal(10, loaded.ProbeIntervalSeconds);
        Assert.Equal(6, loaded.MaxLoginAttempts);
        Assert.Equal(2, loaded.ProbeEndpoints.Count);
    }

    [Fact]
    public void Corrupted_settings_fall_back_to_defaults_and_keep_a_copy()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "settings.json");
        File.WriteAllText(path, "{ not json");
        Assert.Equal(30, new ConfigurationManager(directory.Path, new MemoryLog()).Load().ProbeIntervalSeconds);
        Assert.True(File.Exists(path + ".bad"));
    }
}

public class LogManagerTests
{
    [Fact]
    public void Writes_redacted_lines_and_hides_debug_unless_verbose()
    {
        using var directory = new TempDirectory();
        var redactor = new SensitiveDataRedactor();
        redactor.SetSecrets("hunter2");
        var log = new LogManager(directory.Path, redactor);
        log.Debug("hidden");
        log.Info("password is hunter2");
        log.Verbose = true;
        log.Debug("visible");

        var text = LogManager.Read(Assert.Single(log.ListFiles()));
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d INFO password is \[REDACTED\]\r?\n", text);
        Assert.DoesNotContain("hidden", text);
        Assert.Contains("DEBUG visible", text);
    }

    [Fact]
    public void Purge_deletes_only_expired_log_files()
    {
        using var directory = new TempDirectory();
        var log = new LogManager(directory.Path, new SensitiveDataRedactor()) { RetentionDays = 30 };
        var old = Path.Combine(directory.Path, $"{DateTime.Now.AddDays(-31):yyyy-MM-dd}.log");
        var recent = Path.Combine(directory.Path, $"{DateTime.Now.AddDays(-30):yyyy-MM-dd}.log");
        var unrelated = Path.Combine(directory.Path, "notes.log");
        foreach (var file in new[] { old, recent, unrelated })
        {
            File.WriteAllText(file, "x");
        }

        log.Purge();
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));

        log.Clear();
        Assert.False(File.Exists(recent));
        Assert.True(File.Exists(unrelated));
    }
}

public class AutoStartManagerTests
{
    [Fact]
    public void Toggles_a_quoted_run_entry_and_repairs_only_missing_targets()
    {
        // 使用專屬測試機碼，不碰真正的 Run。
        var key = $@"Software\WiFiAutoRenewTests\{Guid.NewGuid():N}";
        try
        {
            var existing = Environment.ProcessPath!;
            var manager = new AutoStartManager(existing, key);
            Assert.False(manager.IsEnabled);
            manager.RepairPath();
            Assert.False(manager.IsEnabled);

            manager.SetEnabled(true);
            Assert.Equal($"\"{existing}\"", Read(key));

            new AutoStartManager(@"C:\other\WiFiAutoRenew.exe", key).RepairPath();
            Assert.Equal($"\"{existing}\"", Read(key));

            new AutoStartManager(@"C:\gone\WiFiAutoRenew.exe", key).SetEnabled(true);
            manager.RepairPath();
            Assert.Equal($"\"{existing}\"", Read(key));

            manager.SetEnabled(false);
            Assert.False(manager.IsEnabled);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }
    }

    private static string? Read(string key)
    {
        using var opened = Registry.CurrentUser.OpenSubKey(key);
        return opened?.GetValue("WiFiAutoRenew") as string;
    }
}

public class RetryGateTests
{
    [Fact]
    public void Transient_failures_follow_the_schedule_then_cool_down()
    {
        var clock = new ManualClock();
        var gate = new RetryGate(clock) { MaxAttempts = 4 };
        foreach (var seconds in new[] { 30, 120, 300, (int)RetryGate.Cooldown.TotalSeconds })
        {
            Assert.True(gate.CanAttempt);
            gate.RecordFailure(ErrorCode.PortalUnreachable);
            clock.Advance(TimeSpan.FromSeconds(seconds - 1));
            Assert.False(gate.CanAttempt);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.True(gate.CanAttempt);
    }

    [Fact]
    public void Rejected_credentials_suspend_until_reset()
    {
        var clock = new ManualClock();
        var gate = new RetryGate(clock);
        gate.RecordFailure(ErrorCode.CredentialsRejected);
        clock.Advance(TimeSpan.FromDays(30));
        Assert.False(gate.CanAttempt);
        gate.Reset();
        Assert.True(gate.CanAttempt);
    }

    [Fact]
    public void Unexplained_rejections_are_limited_to_three()
    {
        var clock = new ManualClock();
        var gate = new RetryGate(clock);
        for (var i = 0; i < 3; i++)
        {
            Assert.True(gate.CanAttempt);
            gate.RecordFailure(ErrorCode.LoginRejected);
            clock.Advance(RetryGate.Cooldown);
        }

        Assert.True(gate.Suspended);
    }
}
