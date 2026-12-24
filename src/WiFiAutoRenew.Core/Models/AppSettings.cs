namespace WiFiAutoRenew.Core.Models;

/// <summary>非敏感設定，對應 settings.json。帳號與密碼不屬於這裡。</summary>
public sealed record AppSettings
{
    /// <summary>使用者信任的認證入口，例如 <c>gateway.example.com</c> 或 <c>http://10.0.0.1:8080</c>。</summary>
    public string PortalHost { get; init; } = "";

    public int ProbeIntervalSeconds { get; init; } = 30;

    /// <summary>預估到期前多久開始主動檢查。</summary>
    public int ExpiryCheckSeconds { get; init; } = 30;

    /// <summary>
    /// 無法得知到期時間時的低頻保底檢查。預設 30 分鐘，刻意大於入口的 20 分鐘閒置參數，
    /// 避免形成 keepalive。設為 0 可停用。
    /// </summary>
    public int FallbackProbeMinutes { get; init; } = 30;

    public int MaxLoginAttempts { get; init; } = 4;

    public bool StartMonitoringOnLaunch { get; init; } = true;

    public bool NotificationEnabled { get; init; } = true;

    public int LogRetentionDays { get; init; } = 30;

    public bool VerboseErrors { get; init; }

    /// <summary>只在 Wi-Fi 介面連線時才動作。有線網路使用同類入口時可設為 false。</summary>
    public bool RequireWifiAdapter { get; init; } = true;

    public IReadOnlyList<ProbeEndpoint> ProbeEndpoints { get; init; } = DefaultProbeEndpoints;

    public static IReadOnlyList<ProbeEndpoint> DefaultProbeEndpoints { get; } =
    [
        new("http://www.msftconnecttest.com/connecttest.txt", "Microsoft Connect Test"),
        new("http://detectportal.firefox.com/success.txt", "success"),
    ];

    /// <summary>把手動編輯過的設定檔拉回安全範圍。</summary>
    public AppSettings Normalize()
    {
        var endpoints = (ProbeEndpoints ?? [])
            .Where(e => e is not null
                && !string.IsNullOrWhiteSpace(e.ExpectedBody)
                && Uri.TryCreate(e.Url, UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttp)
            .ToArray();

        return this with
        {
            PortalHost = (PortalHost ?? "").Trim(),
            ProbeIntervalSeconds = Math.Clamp(ProbeIntervalSeconds, 10, 3600),
            ExpiryCheckSeconds = Math.Clamp(ExpiryCheckSeconds, 0, 600),
            FallbackProbeMinutes = Math.Clamp(FallbackProbeMinutes, 0, 1440),
            MaxLoginAttempts = Math.Clamp(MaxLoginAttempts, 1, 6),
            LogRetentionDays = Math.Clamp(LogRetentionDays, 1, 365),
            ProbeEndpoints = endpoints.Length > 0 ? endpoints : DefaultProbeEndpoints,
        };
    }
}

public sealed record ProbeEndpoint(string Url, string ExpectedBody);
