using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.Core;

/// <summary>
/// 限制自動認證的頻率，避免無限登入或造成帳號鎖定。
/// 暫時性錯誤：立即、30 秒、2 分、5 分，然後冷卻。帳密被拒：停用到使用者處理。
/// </summary>
public sealed class RetryGate(TimeProvider time)
{
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(30);

    /// <summary>沒有送出帳密的阻擋狀態（未信任、格式改變等）重新檢查的間隔。</summary>
    public static readonly TimeSpan BlockedRecheck = TimeSpan.FromMinutes(5);

    private const int MaxRejections = 3;
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5)];

    private int _attempts;
    private int _rejections;

    public int MaxAttempts { get; set; } = 4;
    public bool Suspended { get; private set; }
    public DateTimeOffset? NextAttempt { get; private set; }

    public bool CanAttempt => !Suspended && (NextAttempt is not { } next || time.GetUtcNow() >= next);

    public void Suspend()
    {
        Suspended = true;
        NextAttempt = null;
    }

    public void Reset()
    {
        _attempts = 0;
        _rejections = 0;
        Suspended = false;
        NextAttempt = null;
    }

    public void RecordFailure(ErrorCode error)
    {
        switch (error)
        {
            case ErrorCode.CredentialsRejected:
                Suspend();
                return;

            // 入口拒絕但沒有明說原因，可能是密碼錯誤，也可能是伺服器暫時不允許：放慢並設上限。
            case ErrorCode.LoginRejected:
                if (++_rejections >= MaxRejections)
                {
                    Suspend();
                    return;
                }

                Schedule(Cooldown);
                return;

            case ErrorCode.PortalUnreachable or ErrorCode.ServerError or ErrorCode.InternetNotRestored or ErrorCode.Unexpected:
                _attempts++;
                if (_attempts >= MaxAttempts)
                {
                    _attempts = 0;
                    Schedule(Cooldown);
                }
                else
                {
                    Schedule(RetryDelays[Math.Min(_attempts, RetryDelays.Length) - 1]);
                }

                return;

            default:
                Schedule(BlockedRecheck);
                return;
        }
    }

    private void Schedule(TimeSpan delay) => NextAttempt = time.GetUtcNow() + delay;
}
