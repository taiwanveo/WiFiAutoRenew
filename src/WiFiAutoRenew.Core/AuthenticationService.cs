using System.Text.RegularExpressions;
using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.Core;

public sealed record AuthenticationResult(ErrorCode Error, SessionInfo? Session = null)
{
    public bool Success => Error == ErrorCode.None;
}

/// <summary>執行一次登入：確認信任、解析表單、提交、確認 Internet 恢復。本身不重試提交。</summary>
public sealed partial class AuthenticationService(CaptivePortalDetector detector, IAppLog log, TimeProvider time)
{
    /// <summary>提交後入口放行需要一點時間；這裡只重複檢查連線，不會重送帳密。</summary>
    public IReadOnlyList<TimeSpan> VerificationDelays { get; init; } =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4)];

    public async Task<AuthenticationResult> LoginAsync(ProbeResult portal, PortalTrust? trust, PortalCredentials credentials, CancellationToken ct)
    {
        if (portal.PortalUri is not { } portalUri || trust?.IsTrusted(portalUri) != true)
        {
            log.Error("Portal Host Not Trusted, Credentials Not Sent");
            return new(ErrorCode.PortalUntrusted);
        }

        if (portal.Error != ErrorCode.None || portal.Page is not { } page || portal.Session is not { } session)
        {
            log.Error("Portal Detection Failed (login page unavailable)");
            return new(portal.Error == ErrorCode.None ? ErrorCode.PortalUnreachable : portal.Error);
        }

        if (page.StatusCode >= 500)
        {
            log.Error($"Portal Server Error (status {page.StatusCode})");
            return new(ErrorCode.ServerError);
        }

        var parsed = PortalHtmlParser.ParseLoginForm(page.Body, page.Uri);
        if (parsed.Form is not { } form)
        {
            log.Error($"Login Page Parsing Failed ({parsed.Error}: {parsed.Detail})");
            return new(parsed.Error);
        }

        if (!trust.IsTrusted(form.Action) || PortalSession.IsDowngrade(page.Uri, form.Action))
        {
            log.Error("Login Form Target Not Trusted, Credentials Not Sent");
            return new(ErrorCode.PortalUntrusted);
        }

        if (form.Warnings.Count > 0)
        {
            log.Warn($"Script-assigned Fields Left Empty: {string.Join(", ", form.Warnings)}");
        }

        if (form.Action.Scheme == Uri.UriSchemeHttp)
        {
            log.Warn("Portal Uses HTTP, Credentials Are Not Encrypted In Transit");
        }

        log.Info("Authentication Started");
        PortalPage response;
        try
        {
            response = await session.SubmitAsync(form.Action, page.Uri, form.WithCredentials(credentials), trust, ct).ConfigureAwait(false);
        }
        catch (PortalRequestException ex)
        {
            log.Error($"Authentication Request Failed ({ex.Failure})");
            return new(ex.Failure == PortalFailure.Tls ? ErrorCode.TlsValidationFailed : ErrorCode.PortalUnreachable);
        }

        log.Info($"Authentication Submitted (status {response.StatusCode})");
        return await EvaluateAsync(page, response, ct).ConfigureAwait(false);
    }

    private async Task<AuthenticationResult> EvaluateAsync(PortalPage loginPage, PortalPage response, CancellationToken ct)
    {
        var rejection = ClassifyRejection(loginPage, response);
        if (rejection != ErrorCode.None)
        {
            log.Error($"Authentication Rejected ({rejection}, status {response.StatusCode})");
            return new(rejection);
        }

        // 入口頁面說成功還不夠，必須實際連得上 Internet 才算數。
        if (!await VerifyInternetAsync(ct).ConfigureAwait(false))
        {
            log.Error("Internet Verification Failed");
            return new(ErrorCode.InternetNotRestored);
        }

        var session = SessionStatusManager.Parse(response, time.GetUtcNow().ToLocalTime());
        log.Info(SessionStatusManager.LooksLikeSuccessPage(response.Body)
            ? "Authentication Successful"
            : "Authentication Successful (confirmed by Internet access, success page not recognized)");
        log.Info("Internet Restored");
        log.Info(session is null
            ? "Session Length Unknown"
            : $"Session Remaining {(int)session.Remaining.TotalSeconds} seconds (from {session.Source})");
        return new(ErrorCode.None, session);
    }

    private static ErrorCode ClassifyRejection(PortalPage loginPage, PortalPage response)
    {
        if (response.StatusCode >= 500)
        {
            return ErrorCode.ServerError;
        }

        // 登入頁本身的腳本可能就含有錯誤字樣，只有提交後「新出現」的才算。
        var known = CredentialError().Matches(loginPage.Body).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var credentialError = CredentialError().Matches(response.Body).Any(m => !known.Contains(m.Value));
        if (credentialError && !SessionStatusManager.LooksLikeSuccessPage(response.Body))
        {
            return ErrorCode.CredentialsRejected;
        }

        return response.StatusCode >= 400 || PortalHtmlParser.ContainsLoginForm(response.Body)
            ? ErrorCode.LoginRejected
            : ErrorCode.None;
    }

    private async Task<bool> VerifyInternetAsync(CancellationToken ct)
    {
        foreach (var delay in VerificationDelays)
        {
            await Task.Delay(delay, time, ct).ConfigureAwait(false);
            using var probe = await detector.ProbeAsync(ct).ConfigureAwait(false);
            if (probe.Kind == ProbeKind.Online)
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"(?:invalid|incorrect|wrong|bad)\s+(?:user\s*name|username|user|account|password|credentials?|login)|(?:user\s*name|password|credentials?)\s+(?:is|are|was|were)\s+(?:invalid|incorrect|wrong|not\s+(?:correct|valid))|authentication\s+(?:has\s+)?failed|access[-\s]reject|(?:密碼|帳號)[^<>。]{0,8}(?:錯誤|不正確|無效)|(?:認證|驗證|登入)失敗", RegexOptions.IgnoreCase)]
    private static partial Regex CredentialError();
}
