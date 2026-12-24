using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.Core;

public enum ProbeKind { Online, CaptivePortal, DnsFailure, InternetDown }

/// <summary>
/// 探測結果。偵測到入口時持有同一個 <see cref="Session"/>，讓登入沿用取得登入頁時的 Cookie。
/// </summary>
public sealed class ProbeResult(ProbeKind kind, PortalSession? session = null, PortalPage? page = null, Uri? portalUri = null, ErrorCode error = ErrorCode.None)
    : IDisposable
{
    public ProbeKind Kind { get; } = kind;
    public PortalSession? Session { get; } = session;
    public PortalPage? Page { get; } = page;

    /// <summary>被導向的位置。導向後連線失敗時沒有 <see cref="Page"/>，但仍有這個值。</summary>
    public Uri? PortalUri { get; } = portalUri ?? page?.Uri;
    public ErrorCode Error { get; } = error;

    public void Dispose() => Session?.Dispose();
}

/// <summary>以多個公開探測點區分正常網路、認證入口、DNS 異常與網路故障。</summary>
public sealed class CaptivePortalDetector(PortalSessionManager sessions, Func<AppSettings> settings, IAppLog log)
{
    public async Task<ProbeResult> ProbeAsync(CancellationToken ct)
    {
        var current = settings();
        var hasTrust = PortalTrust.TryParse(current.PortalHost, out var trust);
        ProbeResult? candidate = null;
        var dnsFailures = 0;

        try
        {
            foreach (var endpoint in current.ProbeEndpoints)
            {
                var result = await ProbeEndpointAsync(endpoint, ct).ConfigureAwait(false);
                switch (result.Kind)
                {
                    case ProbeKind.Online:
                        return result;
                    case ProbeKind.CaptivePortal when IsConclusive(result, hasTrust ? trust : null):
                        return result;
                    case ProbeKind.CaptivePortal when candidate is null:
                        candidate = result;
                        break;
                    case ProbeKind.DnsFailure:
                        dnsFailures++;
                        result.Dispose();
                        break;
                    default:
                        result.Dispose();
                        break;
                }
            }

            // 所有探測點都沒有回報正常，才接受證據較弱的導向結果。
            if (candidate is not null)
            {
                var accepted = candidate;
                candidate = null;
                return accepted;
            }

            return new ProbeResult(dnsFailures == current.ProbeEndpoints.Count ? ProbeKind.DnsFailure : ProbeKind.InternetDown);
        }
        finally
        {
            candidate?.Dispose();
        }
    }

    private static bool IsConclusive(ProbeResult result, PortalTrust? trust) =>
        (result.Page is { } page && PortalHtmlParser.ContainsLoginForm(page.Body))
        || (result.PortalUri is { } uri && trust?.IsTrusted(uri) == true);

    private async Task<ProbeResult> ProbeEndpointAsync(ProbeEndpoint endpoint, CancellationToken ct)
    {
        var probeUri = new Uri(endpoint.Url);
        var session = sessions.Create();
        var keepSession = false;
        try
        {
            var page = await session.GetAsync(probeUri, ct).ConfigureAwait(false);
            if (page.StatusCode == 200 && page.Body.Trim() == endpoint.ExpectedBody.Trim())
            {
                return new ProbeResult(ProbeKind.Online);
            }

            var redirected = page.Uri.Host != probeUri.Host;
            if (redirected || PortalHtmlParser.ContainsLoginForm(page.Body))
            {
                keepSession = true;
                return new ProbeResult(ProbeKind.CaptivePortal, session, page);
            }

            log.Debug($"Probe Unexpected Response (status {page.StatusCode})");
            return new ProbeResult(ProbeKind.InternetDown);
        }
        catch (PortalRequestException ex)
        {
            log.Debug($"Probe Failed ({ex.Failure})");
            if (ex.Uri.Host != probeUri.Host)
            {
                // 已被導向其他主機，但那台主機連不上或憑證無效。
                return new ProbeResult(ProbeKind.CaptivePortal, portalUri: ex.Uri,
                    error: ex.Failure == PortalFailure.Tls ? ErrorCode.TlsValidationFailed : ErrorCode.PortalUnreachable);
            }

            return new ProbeResult(ex.Failure == PortalFailure.Dns ? ProbeKind.DnsFailure : ProbeKind.InternetDown);
        }
        finally
        {
            if (!keepSession)
            {
                session.Dispose();
            }
        }
    }
}
