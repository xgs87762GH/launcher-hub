using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LauncherHub.Core.Updates;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class UpdateMirrorFallbackTests : IDisposable
{
    private readonly string _root;

    public UpdateMirrorFallbackTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "lh-mirror-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task DownloaderFallsBackToNextMirrorWhenPrimaryFails()
    {
        (byte[] zip, string packageName, string manifest, string hash) = BuildRelease("0.19.0");
        StubHandler handler = new(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://gh-proxy.com/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (url.StartsWith("https://ghfast.top/", StringComparison.Ordinal))
                return url.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)
                    ? Bytes(Encoding.UTF8.GetBytes(manifest))
                    : Bytes(zip);
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        });
        using HttpClient client = new(handler);
        using SelfUpdateDownloader downloader = new(client);
        UpdateCheckResult release = Release("0.19.0", packageName,
            "https://github.com/xgs87762GH/launcher-hub/releases/download/v0.19.0/" + packageName);
        List<SelfUpdateProgress> reports = new();

        StagedUpdate staged = await downloader.DownloadAndStageAsync(
            release,
            new SelfUpdateDownloadOptions("win-x64", Path.Combine(_root, "staging"), TimeoutSeconds: 10, Mirrors: DownloadMirrorPolicy.Defaults),
            new SyncProgress<SelfUpdateProgress>(reports.Add),
            CancellationToken.None);

        Assert.Equal(hash, staged.Sha256);
        Assert.True(File.Exists(staged.PackagePath));
        Assert.Contains(handler.Requests, request => request.StartsWith("https://gh-proxy.com/https://github.com/", StringComparison.Ordinal));
        Assert.Contains(handler.Requests, request => request.StartsWith("https://ghfast.top/https://github.com/", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Requests, request => request.StartsWith("https://github.com/", StringComparison.Ordinal));
        Assert.Contains(reports, report => report.Message.Contains("ghfast.top", StringComparison.Ordinal));
        Assert.Equal(SelfUpdateStage.Staged, reports[^1].Stage);
    }

    [Fact]
    public async Task DownloaderFallsBackToDirectWhenEveryMirrorFails()
    {
        (byte[] zip, string packageName, string manifest, string hash) = BuildRelease("0.19.0");
        StubHandler handler = new(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
            {
                return url.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)
                    ? Bytes(Encoding.UTF8.GetBytes(manifest))
                    : Bytes(zip);
            }
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        });
        using HttpClient client = new(handler);
        using SelfUpdateDownloader downloader = new(client);
        UpdateCheckResult release = Release("0.19.0", packageName,
            "https://github.com/xgs87762GH/launcher-hub/releases/download/v0.19.0/" + packageName);

        StagedUpdate staged = await downloader.DownloadAndStageAsync(
            release,
            new SelfUpdateDownloadOptions("win-x64", Path.Combine(_root, "staging"), TimeoutSeconds: 10, Mirrors: DownloadMirrorPolicy.Defaults),
            progress: null,
            CancellationToken.None);

        Assert.Equal(hash, staged.Sha256);
        Assert.Equal(3, handler.Requests.Count(request => request.EndsWith(packageName, StringComparison.Ordinal)));
        Assert.EndsWith("https://github.com/xgs87762GH/launcher-hub/releases/download/v0.19.0/" + packageName, handler.Requests[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task DownloaderReportsWholeChainWhenAllCandidatesFail()
    {
        (byte[] _, string packageName, string manifest, string _) = BuildRelease("0.19.0");
        StubHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using HttpClient client = new(handler);
        using SelfUpdateDownloader downloader = new(client);
        UpdateCheckResult release = Release("0.19.0", packageName,
            "https://github.com/xgs87762GH/launcher-hub/releases/download/v0.19.0/" + packageName);
        string staging = Path.Combine(_root, "failing-staging");

        SelfUpdateException ex = await Assert.ThrowsAsync<SelfUpdateException>(() =>
            downloader.DownloadAndStageAsync(
                release,
                new SelfUpdateDownloadOptions("win-x64", staging, TimeoutSeconds: 10, Mirrors: DownloadMirrorPolicy.Defaults),
                progress: null,
                CancellationToken.None));

        Assert.Contains("已尝试", ex.Message, StringComparison.Ordinal);
        Assert.Contains("gh-proxy.com", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ghfast.top", ex.Message, StringComparison.Ordinal);
        Assert.Contains("直连", ex.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(staging));
    }

    [Fact]
    public async Task DownloaderNeverSendsTokenToMirrors()
    {
        (byte[] zip, string packageName, string manifest, string _) = BuildRelease("0.19.0");
        List<string?> authorizations = new();
        StubHandler handler = new(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            authorizations.Add(request.Headers.Authorization?.ToString());
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
            {
                return url.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)
                    ? Bytes(Encoding.UTF8.GetBytes(manifest))
                    : Bytes(zip);
            }
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        });
        using HttpClient client = new(handler);
        using SelfUpdateDownloader downloader = new(client);
        UpdateCheckResult release = Release("0.19.0", packageName,
            "https://github.com/xgs87762GH/launcher-hub/releases/download/v0.19.0/" + packageName);

        await downloader.DownloadAndStageAsync(
            release,
            new SelfUpdateDownloadOptions("win-x64", Path.Combine(_root, "staging"), Token: "secret-token", TimeoutSeconds: 10, Mirrors: DownloadMirrorPolicy.Defaults),
            progress: null,
            CancellationToken.None);

        Assert.NotEmpty(authorizations);
        for (int i = 0; i < authorizations.Count; i++)
        {
            bool isDirect = handler.Requests[i].StartsWith("https://github.com/", StringComparison.Ordinal);
            if (isDirect) Assert.Equal("Bearer secret-token", authorizations[i]);
            else Assert.Null(authorizations[i]);
        }
        Assert.Contains(authorizations, value => value == "Bearer secret-token");
    }

    [Fact]
    public async Task UpdateCheckUsesMirrorsForGithubFeedAndReportsVia()
    {
        StubHandler handler = new(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://gh-proxy.com/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.BadGateway);
            if (url.StartsWith("https://ghfast.top/", StringComparison.Ordinal))
                return Bytes(Encoding.UTF8.GetBytes("{\"version\":\"0.20.0\",\"url\":\"https://example.test/release\"}"));
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using HttpClient client = new(handler);
        using UpdateService service = new(client);
        UpdateOptions options = new()
        {
            FeedUrl = "https://github.com/xgs87762GH/launcher-hub/releases/latest/download/update.json",
            Mirrors = DownloadMirrorPolicy.Defaults,
            CachePath = Path.Combine(_root, "update.json"),
            CurrentVersion = "0.19.0",
        };

        UpdateCheckResult result = await service.CheckAsync(options);

        Assert.True(result.Ok);
        Assert.True(result.HasUpdate);
        Assert.Equal("0.20.0", result.LatestVersion);
        Assert.Equal("ghfast.top", result.Via);
        Assert.DoesNotContain(handler.Requests, request => request.StartsWith("https://github.com/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UpdateCheckFallsBackToDirectAndKeepsProxyValidation()
    {
        StubHandler handler = new(request =>
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
                return Bytes(Encoding.UTF8.GetBytes("{\"version\":\"0.21.0\"}"));
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        });
        using HttpClient client = new(handler);
        using UpdateService service = new(client);
        UpdateOptions options = new()
        {
            FeedUrl = "https://github.com/xgs87762GH/launcher-hub/releases/latest/download/update.json",
            Mirrors = DownloadMirrorPolicy.Defaults,
            CachePath = Path.Combine(_root, "update.json"),
            CurrentVersion = "0.19.0",
        };

        UpdateCheckResult result = await service.CheckAsync(options);

        Assert.True(result.Ok);
        Assert.Equal("0.21.0", result.LatestVersion);
        Assert.Equal("直连", result.Via);
        Assert.Equal(3, handler.Requests.Count);
    }

    private static (byte[] Zip, string PackageName, string Manifest, string Hash) BuildRelease(string version)
    {
        using MemoryStream buffer = new();
        using (ZipArchive archive = new(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "app/LauncherHub.exe", "binary");
            WriteEntry(archive, "cli/launcher-hub.exe", "binary");
        }
        byte[] zip = buffer.ToArray();
        string hash = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
        string packageName = UpdateAssetSelector.ExpectedPackageName(version, "win-x64");
        return (zip, packageName, hash + "  " + packageName + "\n", hash);
    }

    private static void WriteEntry(ZipArchive archive, string name, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Fastest);
        using Stream stream = entry.Open();
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static UpdateCheckResult Release(string version, string packageName, string packageUrl) => new(
        Ok: true,
        FromCache: false,
        HasUpdate: true,
        CurrentVersion: "0.18.2",
        LatestVersion: version,
        Url: "https://example.test/release",
        Notes: string.Empty,
        PublishedAt: DateTimeOffset.UtcNow,
        Error: null,
        CheckedAt: DateTimeOffset.UtcNow,
        AttemptedAt: DateTimeOffset.UtcNow)
    {
        Assets = new[]
        {
            new UpdateAsset(packageName, packageUrl, 1024),
            new UpdateAsset("SHA256SUMS.txt", "https://github.com/xgs87762GH/launcher-hub/releases/download/v" + version + "/SHA256SUMS.txt", 128),
        },
        ChecksumsUrl = "https://github.com/xgs87762GH/launcher-hub/releases/download/v" + version + "/SHA256SUMS.txt",
    };

    private static HttpResponseMessage Bytes(byte[] payload) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(payload),
    };

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        public List<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(_responder(request));
        }
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _callback;

        public SyncProgress(Action<T> callback) => _callback = callback;

        public void Report(T value) => _callback(value);
    }
}
