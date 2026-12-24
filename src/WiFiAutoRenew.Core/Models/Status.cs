namespace WiFiAutoRenew.Core.Models;

public enum ConnectionState
{
    Unknown,
    Online,
    CaptivePortal,
    Authenticating,
    WifiDisconnected,
    NoGateway,
    DnsFailure,
    InternetDown,
}

public enum ErrorCode
{
    None,
    PortalUntrusted,
    PortalUnreachable,
    TlsValidationFailed,
    LoginPageFormatChanged,
    VlanIdUnresolved,
    AdditionalVerificationRequired,
    CredentialsMissing,
    CredentialsUnreadable,
    CredentialsRejected,
    LoginRejected,
    ServerError,
    InternetNotRestored,
    Unexpected,
}

/// <summary>提供給 UI 的狀態快照，不含任何敏感資料。</summary>
public sealed record EngineStatus(
    ConnectionState State,
    ErrorCode LastError,
    bool Monitoring,
    DateTimeOffset? LastSuccessfulLogin,
    DateTimeOffset? EstimatedExpiry,
    DateTimeOffset? NextAttempt,
    bool SuspendedUntilUserAction);

public enum NotificationKind { Success, Warning, Error }

public sealed record EngineNotification(NotificationKind Kind, string Title, string Message);

public enum CheckOutcome { Online, LoggedIn, Failed, NotConnected }

/// <summary>使用者手動操作的結果。</summary>
public sealed record CheckResult(CheckOutcome Outcome, ConnectionState State, ErrorCode Error, string Message);

/// <summary>state.json 的內容。只放時間、狀態與錯誤代碼。</summary>
public sealed record PersistedState
{
    public DateTimeOffset? LastSuccessfulLogin { get; init; }
    public DateTimeOffset? EstimatedExpiryTime { get; init; }
    public string LastAuthenticationStatus { get; init; } = "None";
    public ErrorCode LastErrorCode { get; init; }

    /// <summary>帳密被拒後跨重新啟動保持停用，避免每次開機都再送一次錯誤密碼。</summary>
    public bool SuspendedUntilUserAction { get; init; }
}
