using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LauncherHub.Core
{
    /// <summary>
    /// Last result of an update lookup. Kept in state\update.json so a restart does not
    /// hit the network again and the tray balloon is shown once per version.
    /// </summary>
    internal sealed class UpdateState
    {
        public const string Schema = "launcher-hub/update/v1";

        public string Feed = "";
        public DateTime CheckedAt = DateTime.MinValue;
        public DateTime AttemptedAt = DateTime.MinValue;
        public string LatestVersion = "";
        public string Url = "";
        public string Notes = "";
        public string PublishedAt = "";
        public string Error = "";
        public string NotifiedVersion = "";

        public bool HasResult { get { return LatestVersion.Length > 0; } }

        public static UpdateState FromMap(Dictionary<string, object> map)
        {
            var s = new UpdateState();
            if (map == null) return s;
            s.Feed = Json.Str(map, "feed", "");
            s.LatestVersion = Json.Str(map, "latestVersion", "");
            s.Url = Json.Str(map, "url", "");
            s.Notes = Json.Str(map, "notes", "");
            s.PublishedAt = Json.Str(map, "publishedAt", "");
            s.Error = Json.Str(map, "error", "");
            s.NotifiedVersion = Json.Str(map, "notifiedVersion", "");
            s.CheckedAt = ParseTime(Json.Str(map, "checkedAt", null));
            s.AttemptedAt = ParseTime(Json.Str(map, "attemptedAt", null));
            return s;
        }

        public Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object>
            {
                { "schema", Schema },
                { "feed", Feed },
                { "checkedAt", CheckedAt == DateTime.MinValue ? "" : CheckedAt.ToString("o", CultureInfo.InvariantCulture) },
                { "attemptedAt", AttemptedAt == DateTime.MinValue ? "" : AttemptedAt.ToString("o", CultureInfo.InvariantCulture) },
                { "latestVersion", LatestVersion },
                { "url", Url },
                { "notes", Notes },
                { "publishedAt", PublishedAt },
                { "error", Error },
                { "notifiedVersion", NotifiedVersion }
            };
        }

        private static DateTime ParseTime(string text)
        {
            DateTime value;
            if (!string.IsNullOrEmpty(text) &&
                DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out value))
                return value;
            return DateTime.MinValue;
        }
    }

    internal static class UpdateStore
    {
        public static string PathFor(string settingsPath)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(settingsPath));
            return Path.Combine(directory ?? "", "update.json");
        }

        public static UpdateState Load(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return new UpdateState();
                return UpdateState.FromMap(Json.ParseObject(File.ReadAllText(path, Encoding.UTF8)));
            }
            catch
            {
                // A corrupt cache must never block the hub; the next check rewrites it.
                return new UpdateState();
            }
        }

        public static void Save(string path, UpdateState state)
        {
            if (string.IsNullOrEmpty(path) || state == null) return;
            AtomicFile.WriteAllText(path, JsonWriter.Pretty(state.ToMap()) + Environment.NewLine,
                new UTF8Encoding(false));
        }
    }

    internal sealed class UpdateCheckResult
    {
        public bool Ok;
        public bool FromCache;
        public bool HasUpdate;
        public string CurrentVersion = "";
        public string LatestVersion = "";
        public string Url = "";
        public string Notes = "";
        public string PublishedAt = "";
        public string Error = "";
        public DateTime CheckedAt = DateTime.MinValue;
        public DateTime AttemptedAt = DateTime.MinValue;
    }

    /// <summary>
    /// Checks a GitHub release endpoint or a tiny self-hosted manifest:
    /// { "version": "0.16.0", "url": "...", "notes": "..." }.
    /// Network access belongs here, never in a form's paint or constructor path.
    /// </summary>
    internal static class UpdateService
    {
        public const string FeedEnv = "LAUNCHERHUB_UPDATE_URL";
        public const string TokenEnv = "LAUNCHERHUB_UPDATE_TOKEN";
        public const int DefaultTimeoutMs = 8000;
        public const int DefaultMaxResponseBytes = 256 * 1024;
        public static readonly TimeSpan DefaultInterval = TimeSpan.FromHours(12);

        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; }
            catch { }
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        }

        public static string FeedUrl(HubSettings settings)
        {
            var env = Environment.GetEnvironmentVariable(FeedEnv);
            if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
            if (settings != null && settings.Update != null && !string.IsNullOrWhiteSpace(settings.Update.Feed))
                return settings.Update.Feed.Trim();
            return HubInfo.UpdateFeedUrl;
        }

        public static string Token()
        {
            return (Environment.GetEnvironmentVariable(TokenEnv) ?? "").Trim();
        }

        /// <summary>
        /// Optional read-only GitHub token for a private release feed. The environment variable
        /// wins; otherwise state\update-token.dat holds the token encrypted with the current
        /// Windows user's DPAPI key, so plaintext never lands in settings.json.
        /// </summary>
        public static string TokenFor(string cachePath)
        {
            var env = Token();
            if (env.Length > 0) return env;
            try
            {
                var path = TokenPath(cachePath);
                if (!File.Exists(path)) return "";
                var bytes = Convert.FromBase64String(File.ReadAllText(path, Encoding.UTF8).Trim());
                var plain = ProtectedData.Unprotect(bytes, TokenEntropy(), DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plain).Trim();
            }
            catch
            {
                return "";
            }
        }

        public static void SaveToken(string cachePath, string token)
        {
            if (string.IsNullOrEmpty(cachePath)) return;
            var path = TokenPath(cachePath);
            token = (token ?? "").Trim();
            if (token.Length == 0)
            {
                try { if (File.Exists(path)) File.Delete(path); }
                catch { }
                return;
            }
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), TokenEntropy(),
                DataProtectionScope.CurrentUser);
            AtomicFile.WriteAllText(path, Convert.ToBase64String(bytes), new UTF8Encoding(false));
        }

        private static string TokenPath(string cachePath)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(cachePath));
            return Path.Combine(directory ?? "", "update-token.dat");
        }

        private static byte[] TokenEntropy()
        {
            return Encoding.UTF8.GetBytes("LauncherHub.UpdateToken.v1");
        }

        public static UpdateCheckResult FromState(UpdateState state, bool fromCache)
        {
            var result = new UpdateCheckResult();
            if (state == null) state = new UpdateState();
            result.FromCache = fromCache;
            result.Ok = string.IsNullOrEmpty(state.Error);
            result.Error = state.Error ?? "";
            result.CurrentVersion = HubInfo.Version;
            result.CheckedAt = state.CheckedAt;
            result.AttemptedAt = state.AttemptedAt;
            result.LatestVersion = state.LatestVersion ?? "";
            result.Url = state.Url ?? "";
            result.Notes = state.Notes ?? "";
            result.PublishedAt = state.PublishedAt ?? "";
            int order;
            result.HasUpdate = result.LatestVersion.Length > 0 &&
                TryCompareVersions(result.CurrentVersion, result.LatestVersion, out order) && order < 0;
            return result;
        }

        public static bool IsDue(UpdateState state, string feed, TimeSpan interval)
        {
            if (state == null || state.AttemptedAt == DateTime.MinValue) return true;
            if (!string.Equals(state.Feed ?? "", feed ?? "", StringComparison.OrdinalIgnoreCase)) return true;
            var age = DateTime.Now - state.AttemptedAt;
            return age < TimeSpan.Zero || age >= interval;
        }

        public static async Task<UpdateCheckResult> CheckAsync(string feed, string token, string cachePath,
            bool force, TimeSpan minInterval, int timeoutMs)
        {
            if (string.IsNullOrWhiteSpace(feed)) throw new ArgumentException("更新源为空", "feed");
            var state = UpdateStore.Load(cachePath);
            var sameFeed = string.Equals(state.Feed ?? "", feed, StringComparison.OrdinalIgnoreCase);
            if (!force && sameFeed && !IsDue(state, feed, minInterval))
                return FromState(state, true);

            if (!sameFeed)
            {
                state = new UpdateState { Feed = feed };
            }
            else
            {
                state.Feed = feed;
            }

            state.AttemptedAt = DateTime.Now;
            try
            {
                var parsed = await FetchAsync(feed, token, timeoutMs).ConfigureAwait(false);
                state.CheckedAt = DateTime.Now;
                state.LatestVersion = parsed.Version;
                state.Url = parsed.Url;
                state.Notes = parsed.Notes;
                state.PublishedAt = parsed.PublishedAt;
                state.Error = "";
            }
            catch (Exception ex)
            {
                state.Error = FriendlyError(ex);
            }

            try { UpdateStore.Save(cachePath, state); }
            catch
            {
                // Cache write failures must not turn a successful network answer into an error.
            }
            return FromState(state, false);
        }

        public static void MarkNotified(string cachePath, string version)
        {
            if (string.IsNullOrEmpty(cachePath) || string.IsNullOrEmpty(version)) return;
            var state = UpdateStore.Load(cachePath);
            if (string.Equals(state.NotifiedVersion ?? "", version, StringComparison.OrdinalIgnoreCase)) return;
            state.NotifiedVersion = version;
            try { UpdateStore.Save(cachePath, state); }
            catch { }
        }

        public static string NotifiedVersion(string cachePath)
        {
            return UpdateStore.Load(cachePath).NotifiedVersion ?? "";
        }

        private static string FriendlyError(Exception ex)
        {
            if (ex is OperationCanceledException) return "检查更新超时";
            var task = ex as AggregateException;
            if (task != null)
            {
                var inner = task.Flatten().InnerException;
                if (inner != null) return FriendlyError(inner);
            }
            if (ex is HttpRequestException)
            {
                return "无法连接更新源: " + ex.Message;
            }
            return ex.Message;
        }

        private sealed class FeedData
        {
            public string Version = "";
            public string Url = "";
            public string Notes = "";
            public string PublishedAt = "";
        }

        private static async Task<FeedData> FetchAsync(string feed, string token, int timeoutMs)
        {
            if (timeoutMs <= 0) timeoutMs = DefaultTimeoutMs;
            Uri uri;
            if (!Uri.TryCreate(feed, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException("更新源必须是 http(s) 地址");

            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                {
                    request.Headers.TryAddWithoutValidation("User-Agent",
                        "LauncherHub/" + HubInfo.Version + " (+" + HubInfo.RepositoryUrl + ")");
                    request.Headers.TryAddWithoutValidation("Accept",
                        "application/vnd.github+json, application/json");
                    if (!string.IsNullOrEmpty(token))
                        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);

                    using (var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                        .ConfigureAwait(false))
                    {
                        var status = (int)response.StatusCode;
                        if (!response.IsSuccessStatusCode)
                        {
                            if (status == 404)
                                throw new InvalidOperationException("更新源返回 404（仓库可能是私有的，可运行 hub-cli update token <令牌> 或设置 " + TokenEnv + "）");
                            if (status == 403)
                                throw new InvalidOperationException("更新源拒绝访问（403，可能触发了 GitHub 限流或令牌权限不足）");
                            if (status == 401)
                                throw new InvalidOperationException("更新源令牌无效（401）");
                            throw new InvalidOperationException("更新源返回 HTTP " + status);
                        }

                        var length = response.Content.Headers.ContentLength;
                        if (length.HasValue && length.Value > DefaultMaxResponseBytes)
                            throw new InvalidOperationException("更新响应过大");

                        string text;
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            text = await ReadBoundedAsync(stream, DefaultMaxResponseBytes, cts.Token).ConfigureAwait(false);
                        return ParseFeed(text);
                    }
                }
            }
        }

        private static async Task<string> ReadBoundedAsync(Stream stream, int limit, CancellationToken cancel)
        {
            var buffer = new byte[8192];
            var memory = new MemoryStream();
            while (true)
            {
                var count = await stream.ReadAsync(buffer, 0, buffer.Length, cancel).ConfigureAwait(false);
                if (count <= 0) break;
                if (memory.Length + count > limit)
                    throw new InvalidOperationException("更新响应过大");
                memory.Write(buffer, 0, count);
            }
            return Encoding.UTF8.GetString(memory.ToArray()).TrimStart('\uFEFF');
        }

        private static FeedData ParseFeed(string text)
        {
            Dictionary<string, object> map;
            try { map = Json.ParseObject(text); }
            catch { throw new InvalidOperationException("更新源返回的不是有效 JSON"); }
            if (map == null || map.Count == 0)
                throw new InvalidOperationException("更新源返回了空响应");

            // GitHub releases/latest uses tag_name/html_url/body; the self-hosted
            // manifest uses version/url/notes. Accept both from one endpoint.
            var isGitHub = map.ContainsKey("tag_name") || map.ContainsKey("html_url");
            var rawVersion = Json.Str(map, isGitHub ? "tag_name" : "version", null)
                ?? Json.Str(map, "version", null)
                ?? Json.Str(map, "tag_name", null);
            if (string.IsNullOrWhiteSpace(rawVersion))
                throw new InvalidOperationException("更新源缺少版本号");

            var prerelease = Json.Bool(map, "prerelease", false) || Json.Bool(map, "draft", false);
            var version = NormalizeVersion(rawVersion);
            int[] ignored;
            if (!TryParseVersion(version, out ignored))
                throw new InvalidOperationException("版本号无法识别: " + rawVersion);

            var url = Json.Str(map, isGitHub ? "html_url" : "url", null)
                ?? Json.Str(map, "url", null)
                ?? Json.Str(map, "html_url", null)
                ?? "";
            if (prerelease)
            {
                // A pre-release is never offered as the stable update.
                version = "";
                url = "";
            }
            else if (!string.IsNullOrEmpty(url) && !IsWebUrl(url))
            {
                url = "";
            }
            if (version.Length == 0 && !prerelease)
                version = NormalizeVersion(rawVersion);

            var notes = Json.Str(map, "notes", null) ?? Json.Str(map, "body", null) ?? "";
            notes = notes.Trim();
            if (notes.Length > 4000) notes = notes.Substring(0, 4000);
            var published = Json.Str(map, isGitHub ? "published_at" : "publishedAt", null)
                ?? Json.Str(map, "published_at", null)
                ?? Json.Str(map, "publishedAt", null)
                ?? "";

            var data = new FeedData();
            data.Version = version;
            data.Url = url;
            data.Notes = notes;
            data.PublishedAt = published;
            return data;
        }

        private static bool IsWebUrl(string text)
        {
            Uri uri;
            return Uri.TryCreate(text, UriKind.Absolute, out uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        public static string NormalizeVersion(string text)
        {
            if (text == null) return "";
            var s = text.Trim();
            if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
            var cut = s.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut >= 0) s = s.Substring(0, cut);
            return s.Trim();
        }

        public static bool TryCompareVersions(string left, string right, out int result)
        {
            result = 0;
            int[] a, b;
            if (!TryParseVersion(NormalizeVersion(left), out a)) return false;
            if (!TryParseVersion(NormalizeVersion(right), out b)) return false;
            for (int i = 0; i < 4; i++)
            {
                if (a[i] != b[i]) { result = a[i] < b[i] ? -1 : 1; return true; }
            }
            return true;
        }

        private static bool TryParseVersion(string text, out int[] numbers)
        {
            numbers = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var parts = text.Split('.');
            if (parts.Length == 0 || parts.Length > 4) return false;
            var parsed = new int[4];
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0) return false;
                int n;
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out n)) return false;
                parsed[i] = n;
            }
            numbers = parsed;
            return true;
        }
    }
}
