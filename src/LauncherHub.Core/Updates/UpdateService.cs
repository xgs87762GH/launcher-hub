using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LauncherHub.Core.IO;

namespace LauncherHub.Core.Updates;

public sealed record UpdateAsset(string Name, string Url, long Size, string? Sha256 = null);

public sealed record UpdateCheckResult(
    bool Ok,
    bool FromCache,
    bool HasUpdate,
    string CurrentVersion,
    string? LatestVersion,
    string? Url,
    string? Notes,
    DateTimeOffset? PublishedAt,
    string? Error,
    DateTimeOffset CheckedAt,
    DateTimeOffset AttemptedAt)
{
    /// <summary>Release assets advertised by the feed; empty when the feed or cache has none.</summary>
    public IReadOnlyList<UpdateAsset> Assets { get; init; } = Array.Empty<UpdateAsset>();

    /// <summary>URL of the SHA256SUMS.txt asset, when the release publishes one.</summary>
    public string? ChecksumsUrl { get; init; }
}

public sealed class UpdateOptions
{
    public string FeedUrl { get; set; } = string.Empty;
    public string? Token { get; set; }
    public string? Proxy { get; set; }
    public string? CachePath { get; set; }
    public string CurrentVersion { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 8;
    public int MaxResponseBytes { get; set; } = 256 * 1024;
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(12);
}

public sealed record UpdateCache(
    string Feed,
    DateTimeOffset CheckedAt,
    DateTimeOffset AttemptedAt,
    string? LatestVersion,
    string? Url,
    string? Notes,
    DateTimeOffset? PublishedAt,
    string? Error)
{
    public List<UpdateAsset>? Assets { get; init; }

    public string? ChecksumsUrl { get; init; }
}

public static class UpdateStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string ResolveCachePath(string stateDirectory) => Path.Combine(stateDirectory, "update.json");

    public static UpdateCache? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<UpdateCache>(File.ReadAllText(path), Options);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static void Save(string? path, UpdateCache cache)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        AtomicFile.WriteAllText(Path.GetFullPath(path), JsonSerializer.Serialize(cache, Options));
    }
}

public static class VersionComparer
{
    public static bool TryParse(string? text, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string cleaned = text.Trim().TrimStart('v', 'V');
        for (int i = 0; i < cleaned.Length; i++)
        {
            if (cleaned[i] is '-' or '+' or ' ')
            {
                cleaned = cleaned[..i];
                break;
            }
        }
        if (!Version.TryParse(cleaned, out Version? parsed)) return false;
        version = parsed;
        return true;
    }

    public static int Compare(string? left, string? right)
    {
        if (!TryParse(left, out Version? a) || !TryParse(right, out Version? b))
            return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
        return a!.CompareTo(b!);
    }

    public static bool IsNewer(string? candidate, string current) => Compare(candidate, current) > 0;

    /// <summary>Strips a leading v and any pre-release/build suffix, matching release asset names.</summary>
    public static string Normalize(string? text)
    {
        if (!TryParse(text, out Version? parsed) || parsed is null) return (text ?? string.Empty).Trim().TrimStart('v', 'V');
        return parsed.Build >= 0
            ? parsed.Major.ToString(CultureInfo.InvariantCulture) + "." + parsed.Minor.ToString(CultureInfo.InvariantCulture) + "." + parsed.Build.ToString(CultureInfo.InvariantCulture)
            : parsed.Major.ToString(CultureInfo.InvariantCulture) + "." + parsed.Minor.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Checks the configured release feed and exposes release assets. Downloading and staging an
/// update is handled separately by <see cref="SelfUpdateDownloader"/>.
/// </summary>
public sealed class UpdateService : IDisposable
{
    private readonly HttpClient _client;
    private readonly HttpClient? _directClient;
    private readonly bool _ownsClient;

    public UpdateService(HttpClient? client = null)
    {
        if (client is not null)
        {
            _client = client;
            _ownsClient = false;
            return;
        }
        _client = new HttpClient();
        // System proxies sometimes route loopback requests to a dead proxy; local feeds
        // should always be reachable directly, just like the updater's downloader.
        _directClient = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.All,
        });
        _ownsClient = true;
    }

    public async Task<UpdateCheckResult> CheckAsync(UpdateOptions options, bool force = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.FeedUrl))
            return Failure(options, "未配置更新源（update.feed 或 LAUNCHERHUB_UPDATE_URL）", null);

        UpdateCache? cached = UpdateStore.Load(options.CachePath);
        DateTimeOffset now = DateTimeOffset.Now;
        if (!force && cached is not null && cached.CheckedAt != default &&
            now - cached.CheckedAt < options.Interval && !string.IsNullOrEmpty(cached.LatestVersion))
        {
            return Build(options, cached, fromCache: true, cached.Error);
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 120)));
        HttpClient? proxyClient = null;
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, options.FeedUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.UserAgent.ParseAdd("LauncherHub/" + options.CurrentVersion);
            if (!string.IsNullOrWhiteSpace(options.Token))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
            bool feedIsLoopback = Uri.TryCreate(options.FeedUrl, UriKind.Absolute, out Uri? feedUri) && feedUri.IsLoopback;
            if (_ownsClient && !feedIsLoopback && !string.IsNullOrWhiteSpace(options.Proxy))
                proxyClient = UpdateHttp.CreateClient(options.Proxy);
            HttpClient client = _directClient is not null && feedIsLoopback
                ? _directClient
                : (proxyClient ?? _client);
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string message = (int)response.StatusCode switch
                {
                    401 or 403 => "更新源拒绝访问（私有仓库请配置令牌或 LAUNCHERHUB_UPDATE_TOKEN）",
                    404 => "更新源不存在（404）",
                    _ => "更新源返回 HTTP " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture),
                };
                return Failure(options, message, cached);
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            byte[] buffer = new byte[Math.Min(Math.Max(options.MaxResponseBytes, 1024), 4096)];
            using MemoryStream payload = new();
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (payload.Length + read > options.MaxResponseBytes)
                    return Failure(options, "更新源响应超过大小上限", cached);
                payload.Write(buffer, 0, read);
            }

            using JsonDocument document = JsonDocument.Parse(payload.ToArray());
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Failure(options, "更新源返回了无法识别的数据", cached);
            if (root.TryGetProperty("draft", out JsonElement draft) && draft.ValueKind == JsonValueKind.True)
                return Failure(options, "更新源返回的是草稿版本", cached);
            if (root.TryGetProperty("prerelease", out JsonElement prerelease) && prerelease.ValueKind == JsonValueKind.True)
                return Failure(options, "更新源返回的是预发布版本，已忽略", cached);

            string? latest = ReadString(root, "tag_name") ?? ReadString(root, "version");
            if (string.IsNullOrWhiteSpace(latest)) return Failure(options, "更新源缺少版本号", cached);
            string? url = ReadString(root, "html_url") ?? ReadString(root, "url");
            string? notes = ReadString(root, "body") ?? ReadString(root, "notes");
            DateTimeOffset? published = null;
            if (DateTimeOffset.TryParse(ReadString(root, "published_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed))
                published = parsed;

            List<UpdateAsset> assets = ReadAssets(root);
            string? checksumsUrl = assets.FirstOrDefault(asset =>
                string.Equals(asset.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(asset.Name, "SHA256SUMS", StringComparison.OrdinalIgnoreCase))?.Url;

            UpdateCache fresh = new(options.FeedUrl, now, now, latest, url, notes, published, null)
            {
                Assets = assets,
                ChecksumsUrl = checksumsUrl,
            };
            UpdateStore.Save(options.CachePath, fresh);
            return Build(options, fresh, fromCache: false, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure(options, "检查更新超时", cached);
        }
        catch (HttpRequestException ex)
        {
            return Failure(options, "网络错误: " + ex.Message, cached);
        }
        catch (JsonException)
        {
            return Failure(options, "更新源返回了无效 JSON", cached);
        }
        catch (ArgumentException ex)
        {
            return Failure(options, "更新代理无效: " + ex.Message, cached);
        }
        finally
        {
            proxyClient?.Dispose();
        }
    }

    private static string? ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement property) || property.ValueKind != JsonValueKind.String) return null;
        string? value = property.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static List<UpdateAsset> ReadAssets(JsonElement root)
    {
        List<UpdateAsset> assets = new();
        if (!root.TryGetProperty("assets", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
            return assets;

        foreach (JsonElement item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string? name = ReadString(item, "name");
            string? url = ReadString(item, "browser_download_url") ?? ReadString(item, "url");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;
            long size = 0;
            if (item.TryGetProperty("size", out JsonElement length) && length.ValueKind == JsonValueKind.Number)
                length.TryGetInt64(out size);
            string? sha256 = null;
            string? digest = ReadString(item, "digest");
            if (!string.IsNullOrWhiteSpace(digest) && digest!.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                sha256 = digest.Substring("sha256:".Length).ToLowerInvariant();
            else
                sha256 = ReadString(item, "sha256")?.ToLowerInvariant();
            assets.Add(new UpdateAsset(name!, url!, Math.Max(0, size), sha256));
        }
        return assets;
    }

    private static UpdateCheckResult Failure(UpdateOptions options, string error, UpdateCache? cached)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        if (cached is not null)
        {
            UpdateCheckResult result = Build(options, cached, fromCache: false, error);
            UpdateStore.Save(options.CachePath, cached with { AttemptedAt = now, Error = error });
            return result;
        }

        UpdateStore.Save(options.CachePath, new UpdateCache(options.FeedUrl, now, now, null, null, null, null, error));
        return new UpdateCheckResult(false, false, false, options.CurrentVersion, null, null, null, null, error, now, now);
    }

    private static UpdateCheckResult Build(UpdateOptions options, UpdateCache cache, bool fromCache, string? error)
    {
        bool hasUpdate = !string.IsNullOrWhiteSpace(cache.LatestVersion) &&
                         VersionComparer.IsNewer(cache.LatestVersion, options.CurrentVersion);
        return new UpdateCheckResult(error is null, fromCache, hasUpdate, options.CurrentVersion, cache.LatestVersion,
            cache.Url, cache.Notes, cache.PublishedAt, error, cache.CheckedAt, cache.AttemptedAt)
        {
            Assets = cache.Assets ?? (IReadOnlyList<UpdateAsset>)Array.Empty<UpdateAsset>(),
            ChecksumsUrl = cache.ChecksumsUrl,
        };
    }

    public void Dispose()
    {
        if (!_ownsClient) return;
        _client.Dispose();
        _directClient?.Dispose();
    }
}
