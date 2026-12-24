using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LauncherHub.Core.Updates;

/// <summary>
/// Downloads a release's Avalonia package, verifies its SHA-256 against SHA256SUMS.txt and
/// extracts it into an empty staging directory. It does not touch the running installation.
/// </summary>
public sealed class SelfUpdateDownloader : IUpdatePackageDownloader, IDisposable
{
    private const int BufferSize = 81920;
    private const long MaxChecksumBytes = 256 * 1024;
    private readonly HttpClient _http;
    private readonly HttpClient? _directHttp;
    private readonly bool _ownsHttp;
    private readonly Dictionary<string, HttpClient> _proxyClients = new(StringComparer.Ordinal);

    public SelfUpdateDownloader(HttpClient? httpClient = null)
    {
        if (httpClient is not null)
        {
            _http = httpClient;
            return;
        }
        _http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        // Local/self-hosted loopback feeds should not be routed through a system proxy.
        _directHttp = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _ownsHttp = true;
    }

    public async Task<StagedUpdate> DownloadAndStageAsync(
        UpdateCheckResult release,
        SelfUpdateDownloadOptions options,
        IProgress<SelfUpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.StagingDirectory))
            throw new ArgumentException("A staging directory is required.", nameof(options));
        if (string.IsNullOrWhiteSpace(options.RuntimeIdentifier))
            throw new ArgumentException("A runtime identifier is required.", nameof(options));
        if (!release.HasUpdate)
            throw new SelfUpdateException("当前没有可用更新");
        if (string.IsNullOrWhiteSpace(release.LatestVersion))
            throw new SelfUpdateException("更新源未返回版本号");

        string staging = Path.GetFullPath(options.StagingDirectory);
        if (Directory.Exists(staging))
        {
            string[] existing = Directory.GetFileSystemEntries(staging);
            if (existing.Length > 0)
                throw new SelfUpdateException("更新暂存目录已存在且不为空: " + staging);
        }
        else
        {
            Directory.CreateDirectory(staging);
        }

        try
        {
            progress?.Report(new SelfUpdateProgress(SelfUpdateStage.Preparing, 0.02, "正在准备更新 v" + VersionComparer.Normalize(release.LatestVersion)));
            UpdateAsset package = UpdateAssetSelector.SelectPackage(release, options.RuntimeIdentifier);
            string safeName = Path.GetFileName(package.Name);
            if (!string.Equals(safeName, package.Name, StringComparison.Ordinal) ||
                safeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new SelfUpdateException("更新包文件名无效: " + package.Name);
            }
            if (package.Size > options.MaxPackageBytes)
                throw new SelfUpdateException("更新包超过允许的最大大小");

            string expectedHash = await ResolveExpectedHashAsync(release, package, options, progress, cancellationToken).ConfigureAwait(false);
            string packagePath = Path.Combine(staging, safeName);
            string partPath = packagePath + ".part";

            progress?.Report(new SelfUpdateProgress(SelfUpdateStage.DownloadingPackage, 0.1, "正在下载 " + safeName));
            string actualHash = await DownloadPackageAsync(package, partPath, options, progress, cancellationToken).ConfigureAwait(false);
            progress?.Report(new SelfUpdateProgress(SelfUpdateStage.Verifying, 0.82, "正在校验 SHA-256"));
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new SelfUpdateException("更新包 SHA-256 校验失败，已取消安装");
            File.Move(partPath, packagePath, overwrite: true);

            progress?.Report(new SelfUpdateProgress(SelfUpdateStage.Extracting, 0.86, "正在解压更新包"));
            UpdateZipExtractor.Extract(packagePath, staging, options.MaxEntries, options.MaxExtractedBytes);
            if (SelfUpdateInstallLayoutDetector.Detect(Path.Combine(staging, "app"), options.RuntimeIdentifier) is null)
                throw new SelfUpdateException("更新包结构不完整: 缺少 app/cli 或平台入口文件");

            progress?.Report(new SelfUpdateProgress(SelfUpdateStage.Staged, 1.0, "更新已下载并通过校验"));
            return new StagedUpdate(VersionComparer.Normalize(release.LatestVersion), staging, packagePath, options.RuntimeIdentifier, actualHash);
        }
        catch
        {
            TryDeleteDirectory(staging);
            throw;
        }
    }

    private async Task<string> ResolveExpectedHashAsync(
        UpdateCheckResult release,
        UpdateAsset package,
        SelfUpdateDownloadOptions options,
        IProgress<SelfUpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        string? manifestUrl = UpdateAssetSelector.ChecksumsUrl(release);
        if (!string.IsNullOrWhiteSpace(manifestUrl))
        {
            progress?.Report(new SelfUpdateProgress(SelfUpdateStage.DownloadingChecksums, 0.04, "正在获取 SHA256SUMS.txt"));
            string text = await DownloadStringAsync(manifestUrl!, "SHA256SUMS.txt", options, cancellationToken).ConfigureAwait(false);
            IReadOnlyDictionary<string, string> checksums = UpdateChecksumManifest.Parse(text);
            if (checksums.TryGetValue(package.Name, out string? hash) && !string.IsNullOrEmpty(hash)) return hash;
            if (!string.IsNullOrWhiteSpace(package.Sha256)) return NormalizeSha256(package.Sha256!);
            throw new SelfUpdateException("SHA256SUMS.txt 中缺少 " + package.Name + " 的校验值");
        }
        if (!string.IsNullOrWhiteSpace(package.Sha256)) return NormalizeSha256(package.Sha256!);
        throw new SelfUpdateException("更新包缺少校验信息: 需要 SHA256SUMS.txt 或文件摘要");
    }

    private static string NormalizeSha256(string value)
    {
        string normalized = value.Trim();
        if (normalized.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            normalized = normalized.Substring("sha256:".Length);
        normalized = normalized.ToLowerInvariant();
        if (normalized.Length != 64 || !IsHex(normalized))
            throw new SelfUpdateException("更新包 SHA-256 摘要格式无效");
        return normalized;
    }

    private static bool IsHex(string value)
    {
        foreach (char c in value)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }

    private async Task<string> DownloadStringAsync(string url, string label, SelfUpdateDownloadOptions options, CancellationToken cancellationToken)
    {
        MirrorResponse fetched = await SendWithFallbackAsync(url, label, options, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using HttpResponseMessage response = fetched.Response;
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using MemoryStream buffer = new();
        byte[] chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxChecksumBytes)
                throw new SelfUpdateException(label + " 超过允许大小");
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
    }

    private async Task<string> DownloadPackageAsync(
        UpdateAsset package,
        string partPath,
        SelfUpdateDownloadOptions options,
        IProgress<SelfUpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        MirrorResponse fetched = await SendWithFallbackAsync(package.Url, package.Name, options, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        using HttpResponseMessage response = fetched.Response;
        string via = fetched.Candidate.Label;
        long contentLength = response.Content.Headers.ContentLength ?? package.Size;
        if (contentLength > options.MaxPackageBytes)
            throw new SelfUpdateException("更新包超过允许的最大大小");
        progress?.Report(new SelfUpdateProgress(SelfUpdateStage.DownloadingPackage, 0.1,
            "正在" + (fetched.Candidate.IsMirror ? "通过 " + via + " " : string.Empty) + "下载 " + package.Name));

        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using FileStream target = new(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[BufferSize];
        long total = 0;
        long lastReported = 0;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > options.MaxPackageBytes)
                throw new SelfUpdateException("更新包超过允许的最大大小");
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer, 0, read);
            if (progress is not null && (total - lastReported >= 256 * 1024 || total == contentLength))
            {
                lastReported = total;
                double fraction = contentLength > 0
                    ? 0.1 + Math.Min(1.0, (double)total / contentLength) * 0.68
                    : 0.45;
                string message = contentLength > 0
                    ? "正在下载 " + Math.Min(100, (int)(total * 100 / contentLength)) + "%" + (fetched.Candidate.IsMirror ? " · " + via : string.Empty)
                    : "正在下载 " + (total / (1024 * 1024 + 1)) + " MB" + (fetched.Candidate.IsMirror ? " · " + via : string.Empty);
                progress.Report(new SelfUpdateProgress(SelfUpdateStage.DownloadingPackage, fraction, message));
            }
        }
        await target.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (contentLength > 0 && total != contentLength)
            throw new SelfUpdateException("更新包下载不完整: 期望 " + contentLength + " 字节，实际 " + total + " 字节");
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private readonly record struct MirrorResponse(HttpResponseMessage Response, DownloadCandidate Candidate);

    /// <summary>
    /// Tries each configured accelerator in order and finally the original URL. A failed mirror
    /// (network error, timeout, non-2xx) is skipped so one dead proxy never blocks an update.
    /// </summary>
    private async Task<MirrorResponse> SendWithFallbackAsync(
        string url,
        string label,
        SelfUpdateDownloadOptions options,
        HttpCompletionOption completion,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new SelfUpdateException("更新地址无效: " + url);
        }

        IReadOnlyList<DownloadCandidate> candidates = DownloadMirrorPolicy.BuildCandidates(uri, options.Mirrors);
        SelfUpdateException? lastError = null;
        List<string> tried = new();
        foreach (DownloadCandidate candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            tried.Add(candidate.Label);
            try
            {
                HttpResponseMessage response = await SendOnceAsync(candidate, options, completion, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return new MirrorResponse(response, candidate);
                lastError = HttpFailure(label, response);
                response.Dispose();
            }
            catch (SelfUpdateException ex)
            {
                lastError = ex;
            }
            catch (HttpRequestException ex)
            {
                lastError = new SelfUpdateException("下载失败: " + ex.Message, ex);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = new SelfUpdateException("下载超时", ex);
            }
        }

        SelfUpdateException failure = lastError ?? new SelfUpdateException("下载 " + label + " 失败");
        if (tried.Count > 1)
        {
            string message = failure.Message + "（已尝试: " + string.Join("、", tried) + "）";
            throw failure.InnerException is null
                ? new SelfUpdateException(message)
                : new SelfUpdateException(message, failure.InnerException);
        }
        throw failure;
    }

    private async Task<HttpResponseMessage> SendOnceAsync(
        DownloadCandidate candidate,
        SelfUpdateDownloadOptions options,
        HttpCompletionOption completion,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, candidate.Url);
        request.Headers.UserAgent.ParseAdd("LauncherHub/" + HubInfo.Version);
        // Never leak a GitHub token to a third-party accelerator.
        if (!string.IsNullOrWhiteSpace(options.Token) && !candidate.IsMirror)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Token);
        using CancellationTokenSource headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        headerTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds)));
        HttpClient client;
        try
        {
            client = ClientFor(candidate.Url, options.Proxy);
        }
        catch (ArgumentException ex)
        {
            throw new SelfUpdateException("更新代理地址无效: " + ex.Message, ex);
        }
        try
        {
            return await client.SendAsync(request, completion, headerTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SelfUpdateException("下载超时", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new SelfUpdateException("下载失败: " + ex.Message, ex);
        }
    }

    private HttpClient ClientFor(Uri uri, string? proxy)
    {
        if (_directHttp is not null && uri.IsLoopback) return _directHttp;
        if (string.IsNullOrWhiteSpace(proxy)) return _http;
        string key = proxy.Trim();
        lock (_proxyClients)
        {
            if (!_proxyClients.TryGetValue(key, out HttpClient? client))
            {
                client = UpdateHttp.CreateClient(key);
                _proxyClients[key] = client;
            }
            return client;
        }
    }

    private static SelfUpdateException HttpFailure(string label, HttpResponseMessage response)
    {
        int code = (int)response.StatusCode;
        string detail = code switch
        {
            401 => "需要访问令牌 (401)",
            403 => "访问被拒绝 (403)，可能触发了限流或仓库仍为私有",
            404 => "资源不存在 (404)",
            _ => "HTTP " + code,
        };
        return new SelfUpdateException("下载 " + label + " 失败: " + detail);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        lock (_proxyClients)
        {
            foreach (HttpClient client in _proxyClients.Values) client.Dispose();
            _proxyClients.Clear();
        }
        if (!_ownsHttp) return;
        _http.Dispose();
        _directHttp?.Dispose();
    }
}

public static class UpdateZipExtractor
{
    public static void Extract(string zipPath, string destination, int maxEntries, long maxTotalBytes)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            throw new SelfUpdateException("更新包不存在");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTotalBytes);
        string root = Path.GetFullPath(destination);
        Directory.CreateDirectory(root);
        string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        int count = 0;
        long total = 0;
        try
        {
            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (++count > maxEntries) throw new SelfUpdateException("更新包包含过多文件");
                string normalized = entry.FullName.Replace('\\', '/');
                if (normalized.Length == 0) continue;
                if (normalized.StartsWith('/') || normalized.Contains(':'))
                    throw new SelfUpdateException("更新包包含不安全的路径: " + entry.FullName);
                string[] segments = normalized.Split('/');
                foreach (string segment in segments)
                {
                    if (segment.Length == 0 || segment == ".." || segment == "." )
                    {
                        if (segment == ".." || segment == ".") throw new SelfUpdateException("更新包包含不安全的路径: " + entry.FullName);
                    }
                }
                int unixType = (entry.ExternalAttributes >> 16) & 0xF000;
                if (unixType == 0xA000) throw new SelfUpdateException("更新包不允许包含符号链接: " + entry.FullName);
                bool isDirectory = normalized.EndsWith('/') || string.IsNullOrEmpty(entry.Name);
                string fullPath = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
                if (!fullPath.StartsWith(rootPrefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    throw new SelfUpdateException("更新包包含不安全的路径: " + entry.FullName);
                if (isDirectory)
                {
                    Directory.CreateDirectory(fullPath);
                    continue;
                }
                total += entry.Length;
                if (total > maxTotalBytes) throw new SelfUpdateException("更新包解压后超过允许大小");
                string? directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory!);
                using Stream input = entry.Open();
                using FileStream output = new(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.SequentialScan);
                byte[] buffer = new byte[81920];
                int read;
                long written = 0;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    written += read;
                    if (written > entry.Length)
                        throw new SelfUpdateException("更新包解压大小异常");
                    output.Write(buffer, 0, read);
                }
                if (written != entry.Length)
                    throw new SelfUpdateException("更新包解压大小与目录记录不一致: " + entry.FullName);
                ApplyUnixMode(entry, fullPath);
            }
        }
        catch (InvalidDataException ex)
        {
            throw new SelfUpdateException("更新包不是有效的 ZIP 文件", ex);
        }
        catch (IOException ex)
        {
            throw new SelfUpdateException("解压更新包失败: " + ex.Message, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new SelfUpdateException("解压更新包失败: " + ex.Message, ex);
        }
    }

    private static void ApplyUnixMode(ZipArchiveEntry entry, string path)
    {
        if (OperatingSystem.IsWindows()) return;
        int mode = (entry.ExternalAttributes >> 16) & 0xFFFF;
        if (mode == 0) return;
        try
        {
            File.SetUnixFileMode(path, (UnixFileMode)(mode & 0x1FF));
        }
        catch (IOException) { }
    }
}
