using System;
using System.Net;
using System.Net.Http;

namespace LauncherHub.Core.Updates;

/// <summary>Shared HTTP client construction for update feeds and self-update downloads.</summary>
public static class UpdateHttp
{
    /// <summary>Validates a user-configured proxy URL. Empty means "use the system proxy".</summary>
    public static bool TryParseProxy(string? value, out Uri? proxy, out string? error)
    {
        proxy = null;
        error = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? parsed) ||
            parsed.Host.Length == 0 ||
            (parsed.Scheme != Uri.UriSchemeHttp &&
             parsed.Scheme != Uri.UriSchemeHttps &&
             !string.Equals(parsed.Scheme, "socks5", StringComparison.OrdinalIgnoreCase)))
        {
            error = "代理地址无效，需要 http://、https:// 或 socks5:// 开头的完整地址";
            return false;
        }
        proxy = parsed;
        return true;
    }

    public static Uri ParseProxy(string? value)
    {
        if (!TryParseProxy(value, out Uri? proxy, out string? error))
            throw new ArgumentException(error, nameof(value));
        return proxy ?? throw new ArgumentException("代理地址为空", nameof(value));
    }

    public static HttpClient CreateClient(string? proxy)
    {
        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
        };
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            Uri uri = ParseProxy(proxy);
            WebProxy webProxy = new(uri);
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                string userInfo = uri.UserInfo;
                int colon = userInfo.IndexOf(':');
                string user = colon >= 0 ? userInfo[..colon] : userInfo;
                string password = colon >= 0 ? userInfo[(colon + 1)..] : string.Empty;
                webProxy.Credentials = new NetworkCredential(Uri.UnescapeDataString(user), Uri.UnescapeDataString(password));
            }
            handler.Proxy = webProxy;
            handler.UseProxy = true;
        }
        return new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    }
}
