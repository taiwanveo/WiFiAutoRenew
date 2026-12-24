using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.Core;

/// <summary>建立入口流程。每次偵測或認證都用全新的 Cookie 與連線，不沿用過期的 Session。</summary>
public sealed class PortalSessionManager
{
    /// <summary>測試用：改變實際連線目標，讓真實主機名稱能指到本機模擬入口。</summary>
    public Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? ConnectCallback { get; init; }

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public PortalSession Create()
    {
        var handler = new SocketsHttpHandler
        {
            // Redirect 一律自行處理，才能在每一跳檢查主機；TLS 驗證維持系統預設，不提供略過選項。
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = RequestTimeout,
        };
        if (ConnectCallback is not null)
        {
            handler.ConnectCallback = ConnectCallback;
        }

        return new PortalSession(handler, RequestTimeout);
    }
}

public sealed record PortalPage(Uri Uri, int StatusCode, string Body, Uri? BlockedRedirect = null);

public enum PortalFailure { Dns, Connection, Timeout, Tls, TooManyRedirects }

/// <summary>訊息刻意不含 URL，避免 Query String 流進 Log。</summary>
public sealed class PortalRequestException(PortalFailure failure, Uri uri, Exception? inner = null)
    : Exception($"Portal request failed: {failure}", inner)
{
    public PortalFailure Failure { get; } = failure;
    public Uri Uri { get; } = uri;
}

/// <summary>單次入口流程：共用 Cookie、手動處理 Redirect。</summary>
public sealed class PortalSession : IDisposable
{
    private const int MaxRedirects = 8;
    private readonly HttpClient _client;

    internal PortalSession(SocketsHttpHandler handler, TimeSpan timeout)
    {
        _client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = timeout,
            MaxResponseContentBufferSize = 2 * 1024 * 1024,
        };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) WiFiAutoRenew/1.0");
        _client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,*/*;q=0.8");
        _client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-TW,zh;q=0.9,en;q=0.7");
        _client.DefaultRequestHeaders.CacheControl = new() { NoCache = true };
    }

    /// <summary>以 GET 取得頁面並跟隨 Redirect。GET 不攜帶帳密，因此可以跟到未知主機以便辨識。</summary>
    public async Task<PortalPage> GetAsync(Uri uri, CancellationToken ct)
    {
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            var (page, location) = await SendAsync(HttpMethod.Get, uri, null, null, ct).ConfigureAwait(false);
            var next = location ?? (hop < MaxRedirects ? ClientSideRedirect.Find(page) : null);
            if (next is null || next == uri)
            {
                return page;
            }

            uri = next;
        }

        throw new PortalRequestException(PortalFailure.TooManyRedirects, uri);
    }

    /// <summary>
    /// 提交登入表單。呼叫端必須先確認 <paramref name="action"/> 受信任；
    /// 之後的 Redirect 只在受信任主機內跟隨，而且只有 307/308 會重送表單。
    /// </summary>
    public async Task<PortalPage> SubmitAsync(
        Uri action, Uri referrer, IReadOnlyList<KeyValuePair<string, string>> fields, PortalTrust trust, CancellationToken ct)
    {
        var uri = action;
        var method = HttpMethod.Post;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!trust.IsTrusted(uri))
            {
                throw new InvalidOperationException("Refusing to send a portal request to an untrusted host.");
            }

            var (page, location) = await SendAsync(method, uri, method == HttpMethod.Post ? fields : null, referrer, ct).ConfigureAwait(false);
            if (location is null)
            {
                return page;
            }

            if (!trust.IsTrusted(location) || IsDowngrade(uri, location))
            {
                return page with { BlockedRedirect = location };
            }

            if (page.StatusCode is not (307 or 308))
            {
                method = HttpMethod.Get;
            }

            uri = location;
        }

        throw new PortalRequestException(PortalFailure.TooManyRedirects, uri);
    }

    public static bool IsDowngrade(Uri from, Uri to) =>
        from.Scheme == Uri.UriSchemeHttps && to.Scheme == Uri.UriSchemeHttp;

    public void Dispose() => _client.Dispose();

    private async Task<(PortalPage Page, Uri? Location)> SendAsync(
        HttpMethod method, Uri uri, IReadOnlyList<KeyValuePair<string, string>>? fields, Uri? referrer, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Referrer = referrer;
        if (fields is not null)
        {
            request.Content = new FormUrlEncodedContent(fields);
            request.Headers.TryAddWithoutValidation("Origin", referrer!.GetLeftPart(UriPartial.Authority));
        }

        try
        {
            using var response = await _client.SendAsync(request, ct).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var body = await ReadTextAsync(response.Content, ct).ConfigureAwait(false);
            Uri? location = null;
            if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } target)
            {
                location = new Uri(uri, target);
                if (!PortalTrust.IsHttp(location))
                {
                    location = null;
                }
            }

            return (new PortalPage(uri, status, body), location);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new PortalRequestException(PortalFailure.Timeout, uri, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new PortalRequestException(Classify(ex), uri, ex);
        }
    }

    private static async Task<string> ReadTextAsync(HttpContent content, CancellationToken ct)
    {
        try
        {
            return await content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // 入口宣告了 .NET 不支援的 charset（例如 big5）；欄位與腳本都是 ASCII，用 Latin1 讀取即可。
            return System.Text.Encoding.Latin1.GetString(await content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        }
    }

    private static PortalFailure Classify(HttpRequestException ex)
    {
        if (ex.HttpRequestError == HttpRequestError.SecureConnectionError || ex.InnerException is AuthenticationException)
        {
            return PortalFailure.Tls;
        }

        return ex.HttpRequestError == HttpRequestError.NameResolutionError
            || ex.InnerException is SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain }
                ? PortalFailure.Dns
                : PortalFailure.Connection;
    }
}
