using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LauncherHub.Core.Updates;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class SelfUpdateTests : IDisposable
{
    private readonly string _root;

    public SelfUpdateTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "lh-selfupdate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void AssetSelectorMatchesPlatformPackageAndChecksums()
    {
        const string package = "launcher-hub-0.19.0-avalonia-win-x64.zip";
        UpdateCheckResult release = Release("0.19.0",
            new UpdateAsset("launcher-hub-0.19.0-avalonia-linux-x64.zip", "https://example.test/linux", 100),
            new UpdateAsset("launcher-hub-0.19.0-avalonia-osx-arm64.zip", "https://example.test/osx", 100),
            new UpdateAsset(package, "https://example.test/win", 123),
            new UpdateAsset("SHA256SUMS.txt", "https://example.test/sums", 100));

        UpdateAsset selected = UpdateAssetSelector.SelectPackage(release, "win-x64");
        Assert.Equal(package, selected.Name);
        Assert.Equal("https://example.test/win", selected.Url);
        Assert.Equal("https://example.test/sums", UpdateAssetSelector.ChecksumsUrl(release));
        Assert.Equal("https://example.test/override", UpdateAssetSelector.ChecksumsUrl(release with { ChecksumsUrl = "https://example.test/override" }));
        Assert.Equal("launcher-hub-0.19.0-avalonia-win-x64.zip", UpdateAssetSelector.ExpectedPackageName("v0.19.0", "WIN-X64"));
    }

    [Fact]
    public void AssetSelectorRejectsMissingOrInvalidPackage()
    {
        UpdateCheckResult release = Release("0.19.0",
            new UpdateAsset("launcher-hub-0.19.0-avalonia-linux-x64.zip", "https://example.test/linux", 100));
        SelfUpdateException ex = Assert.Throws<SelfUpdateException>(() => UpdateAssetSelector.SelectPackage(release, "win-x64"));
        Assert.Contains("win-x64", ex.Message, StringComparison.Ordinal);

        UpdateCheckResult bad = Release("0.19.0",
            new UpdateAsset("launcher-hub-0.19.0-avalonia-win-x64.zip", "file:///C:/temp/a.zip", 100));
        Assert.Throws<SelfUpdateException>(() => UpdateAssetSelector.SelectPackage(bad, "win-x64"));

        UpdateCheckResult noAssets = Release("0.19.0");
        Assert.Throws<SelfUpdateException>(() => UpdateAssetSelector.SelectPackage(noAssets, "win-x64"));
    }

    [Fact]
    public void ChecksumManifestParsesTextAndBinaryMarkers()
    {
        string hashA = new string('a', 64);
        string hashB = new string('b', 64);
        string text = "  " + hashA.ToUpperInvariant() + "  launcher-hub-0.19.0-avalonia-win-x64.zip\n" +
                      hashB + " *launcher-hub-0.19.0-avalonia-linux-x64.zip\n" +
                      "not-a-hash some.txt\n\n";
        IReadOnlyDictionary<string, string> parsed = UpdateChecksumManifest.Parse(text);
        Assert.Equal(hashA, parsed["launcher-hub-0.19.0-avalonia-win-x64.zip"]);
        Assert.Equal(hashB, parsed["launcher-hub-0.19.0-avalonia-linux-x64.zip"]);
        Assert.Equal(2, parsed.Count);
        Assert.Throws<SelfUpdateException>(() => UpdateChecksumManifest.Parse(" \n invalid \n"));
    }

    [Fact]
    public void ZipExtractorValidatesLayoutAndRejectsTraversal()
    {
        string zip = Path.Combine(_root, "package.zip");
        CreatePackageZip(zip, "payload");
        string staging = Path.Combine(_root, "staging");
        UpdateZipExtractor.Extract(zip, staging, 100, 1024 * 1024);
        SelfUpdateInstallLayout? layout = SelfUpdateInstallLayoutDetector.Detect(Path.Combine(staging, "app"), "win-x64");
        Assert.NotNull(layout);
        Assert.Equal(staging, layout!.RootDirectory);
        Assert.Equal(Path.Combine("app", "LauncherHub.exe"), layout.AppExecutableRelativePath);
        Assert.Equal(Path.Combine("cli", "launcher-hub.exe"), layout.CliExecutableRelativePath);
        Assert.Equal("payload", File.ReadAllText(Path.Combine(staging, "app", "LauncherHub.exe")));

        string badZip = Path.Combine(_root, "bad.zip");
        using (ZipArchive archive = ZipFile.Open(badZip, ZipArchiveMode.Create))
            WriteEntry(archive, "../escaped.txt", "nope");
        string badStaging = Path.Combine(_root, "bad-staging");
        Assert.Throws<SelfUpdateException>(() => UpdateZipExtractor.Extract(badZip, badStaging, 100, 1024 * 1024));
        Assert.False(File.Exists(Path.Combine(_root, "escaped.txt")));

        string limitedZip = Path.Combine(_root, "limited.zip");
        CreatePackageZip(limitedZip, new string('x', 4096));
        Assert.Throws<SelfUpdateException>(() => UpdateZipExtractor.Extract(limitedZip, Path.Combine(_root, "limited"), 100, 1024));
        Assert.Throws<SelfUpdateException>(() => UpdateZipExtractor.Extract(limitedZip, Path.Combine(_root, "entries"), 1, 1024 * 1024));
    }

    [Fact]
    public void LayoutDetectorRequiresInstalledAppAndCliSiblingDirectories()
    {
        string root = Path.Combine(_root, "install");
        string app = Path.Combine(root, "app");
        string cli = Path.Combine(root, "cli");
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(cli);
        Assert.Null(SelfUpdateInstallLayoutDetector.Detect(app, "win-x64"));
        File.WriteAllText(Path.Combine(app, "LauncherHub.exe"), "");
        File.WriteAllText(Path.Combine(cli, "launcher-hub.exe"), "");
        Assert.NotNull(SelfUpdateInstallLayoutDetector.Detect(app, "win-x64"));
        Assert.Null(SelfUpdateInstallLayoutDetector.Detect(Path.Combine(_root, "dev"), "win-x64"));
    }

    [Fact]
    public async Task DownloaderVerifiesChecksumAndStagesExtractedPackage()
    {
        string zip = Path.Combine(_root, "pkg.zip");
        CreatePackageZip(zip, "binary-content");
        byte[] zipBytes = File.ReadAllBytes(zip);
        string hash = Sha256(zipBytes);
        string packageName = UpdateAssetSelector.ExpectedPackageName("0.19.0", "win-x64");
        string manifest = hash + "  " + packageName + "\n";

        await using LocalFeed feed = new(new Dictionary<string, byte[]>
        {
            ["/SHA256SUMS.txt"] = Encoding.UTF8.GetBytes(manifest),
            ["/" + packageName] = zipBytes,
        });
        using HttpClient client = new(new SocketsHttpHandler { UseProxy = false });
        using SelfUpdateDownloader downloader = new(client);
        string staging = Path.Combine(_root, "dl-staging");
        UpdateCheckResult release = Release("0.19.0",
            new UpdateAsset(packageName, feed.Url(packageName), zipBytes.Length),
            new UpdateAsset("SHA256SUMS.txt", feed.Url("SHA256SUMS.txt"), manifest.Length));
        List<SelfUpdateProgress> reports = new();
        StagedUpdate staged = await downloader.DownloadAndStageAsync(
            release,
            new SelfUpdateDownloadOptions("win-x64", staging, TimeoutSeconds: 10),
            new SyncProgress<SelfUpdateProgress>(reports.Add),
            CancellationToken.None);

        Assert.Equal("0.19.0", staged.Version);
        Assert.Equal(hash, staged.Sha256);
        Assert.Equal(Path.GetFullPath(staging), staged.StagingDirectory);
        Assert.True(File.Exists(staged.PackagePath));
        Assert.NotNull(SelfUpdateInstallLayoutDetector.Detect(Path.Combine(staging, "app"), "win-x64"));
        Assert.Equal(SelfUpdateStage.Staged, reports[^1].Stage);
        Assert.Equal(1.0, reports[^1].Fraction);
    }

    [Fact]
    public async Task DownloaderRejectsBadChecksumAndCleansStaging()
    {
        string zip = Path.Combine(_root, "badhash.zip");
        CreatePackageZip(zip, "binary-content");
        byte[] zipBytes = File.ReadAllBytes(zip);
        string packageName = UpdateAssetSelector.ExpectedPackageName("0.19.0", "win-x64");
        string manifest = new string('0', 64) + "  " + packageName + "\n";

        await using LocalFeed feed = new(new Dictionary<string, byte[]>
        {
            ["/SHA256SUMS.txt"] = Encoding.UTF8.GetBytes(manifest),
            ["/" + packageName] = zipBytes,
        });
        using HttpClient client = new(new SocketsHttpHandler { UseProxy = false });
        using SelfUpdateDownloader downloader = new(client);
        string staging = Path.Combine(_root, "badhash-staging");
        UpdateCheckResult release = Release("0.19.0",
            new UpdateAsset(packageName, feed.Url(packageName), zipBytes.Length),
            new UpdateAsset("SHA256SUMS.txt", feed.Url("SHA256SUMS.txt"), manifest.Length));
        SelfUpdateException ex = await Assert.ThrowsAsync<SelfUpdateException>(() =>
            downloader.DownloadAndStageAsync(
                release,
                new SelfUpdateDownloadOptions("win-x64", staging, TimeoutSeconds: 10),
                progress: null,
                CancellationToken.None));
        Assert.Contains("SHA-256", ex.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(staging));
    }

    private static UpdateCheckResult Release(string version, params UpdateAsset[] assets) => new(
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
        Assets = assets,
        ChecksumsUrl = null,
    };

    private static void CreatePackageZip(string path, string content)
    {
        if (File.Exists(path)) File.Delete(path);
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteEntry(archive, "app/LauncherHub.exe", content);
        WriteEntry(archive, "cli/launcher-hub.exe", content);
    }

    private static void WriteEntry(ZipArchive archive, string name, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Fastest);
        using Stream stream = entry.Open();
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _callback;

        public SyncProgress(Action<T> callback) => _callback = callback;

        public void Report(T value) => _callback(value);
    }

    private sealed class LocalFeed : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Dictionary<string, byte[]> _routes;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private int _served;

        public LocalFeed(Dictionary<string, byte[]> routes)
        {
            _routes = routes;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = "http://127.0.0.1:" + port;
            _loop = Task.Run(ServeAsync);
        }

        public string BaseUrl { get; }

        public string Url(string fileName) => BaseUrl + "/" + fileName;

        public int Served => Volatile.Read(ref _served);

        private async Task ServeAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    using TcpClient client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                    using NetworkStream stream = client.GetStream();
                    using StreamReader reader = new(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                    string? requestLine = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false))) { }
                    string path = "/";
                    if (!string.IsNullOrEmpty(requestLine))
                    {
                        string[] parts = requestLine.Split(' ');
                        if (parts.Length > 1) path = parts[1];
                    }
                    if (_routes.TryGetValue(path, out byte[]? body))
                    {
                        Interlocked.Increment(ref _served);
                        byte[] header = Encoding.ASCII.GetBytes(
                            "HTTP/1.1 200 OK\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(header, _cts.Token).ConfigureAwait(false);
                        await stream.WriteAsync(body, _cts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(header, _cts.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            _listener.Stop();
            try { await _loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            _cts.Dispose();
        }
    }
}
