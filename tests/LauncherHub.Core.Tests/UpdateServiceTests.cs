using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using LauncherHub.Core.Updates;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class UpdateServiceTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "lh-update-" + Guid.NewGuid().ToString("N"));

    public UpdateServiceTests()
    {
        Directory.CreateDirectory(_temp);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, recursive: true); }
        catch (IOException) { }
    }

    private string CachePath => Path.Combine(_temp, "update.json");

    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _task;

        public Server(int status, string body)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _task = Task.Run(async () =>
            {
                using TcpClient client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                using NetworkStream stream = client.GetStream();
                byte[] buffer = new byte[8 * 1024];
                int total = 0;
                while (total < buffer.Length)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(total)).ConfigureAwait(false);
                    if (read == 0) break;
                    total += read;
                    if (Encoding.ASCII.GetString(buffer, 0, total).Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                }

                byte[] payload = Encoding.UTF8.GetBytes(body);
                string header = "HTTP/1.1 " + status.ToString(System.Globalization.CultureInfo.InvariantCulture) + " X\r\n" +
                                "Content-Type: application/json\r\nContent-Length: " + payload.Length + "\r\nConnection: close\r\n\r\n";
                byte[] head = Encoding.ASCII.GetBytes(header);
                await stream.WriteAsync(head).ConfigureAwait(false);
                await stream.WriteAsync(payload).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            });
        }

        public int Port { get; }

        public Task Complete => _task;

        public string Url => "http://127.0.0.1:" + Port + "/latest";

        public void Dispose()
        {
            _listener.Stop();
        }
    }

    private UpdateOptions Options(string url) => new()
    {
        FeedUrl = url,
        CachePath = CachePath,
        CurrentVersion = "0.18.0",
    };

    [Fact]
    public async Task SelfHostedFeedReportsUpdate()
    {
        using Server server = new(200, "{\"version\":\"0.19.0\",\"url\":\"https://example.test/release\",\"notes\":\"fixes\"}");
        using UpdateService service = new();
        UpdateCheckResult result = await service.CheckAsync(Options(server.Url));
        await server.Complete;
        Assert.True(result.Ok);
        Assert.True(result.HasUpdate);
        Assert.False(result.FromCache);
        Assert.Equal("0.19.0", result.LatestVersion);
        Assert.Equal("https://example.test/release", result.Url);
        Assert.Equal("fixes", result.Notes);

        using Server second = new(200, "{\"version\":\"0.20.0\"}");
        UpdateCheckResult cached = await service.CheckAsync(Options(second.Url));
        Assert.True(cached.FromCache);
        Assert.Equal("0.19.0", cached.LatestVersion);
        Assert.False(second.Complete.IsCompleted);
    }

    [Fact]
    public async Task GithubTagsAreParsedAndPrereleaseIgnored()
    {
        using Server server = new(200, "{\"tag_name\":\"v0.19.0\",\"html_url\":\"https://example.test/gh\",\"body\":\"notes\",\"prerelease\":false}");
        using UpdateService service = new();
        UpdateCheckResult result = await service.CheckAsync(Options(server.Url));
        await server.Complete;
        Assert.True(result.HasUpdate);
        Assert.Equal("v0.19.0", result.LatestVersion);
        Assert.Equal("https://example.test/gh", result.Url);

        File.Delete(CachePath);
        using Server pre = new(200, "{\"tag_name\":\"v1.0.0\",\"prerelease\":true}");
        UpdateCheckResult ignored = await service.CheckAsync(Options(pre.Url));
        await pre.Complete;
        Assert.False(ignored.Ok);
        Assert.False(ignored.HasUpdate);
        Assert.Contains("预发布", ignored.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HttpErrorsUseFriendlyMessages()
    {
        using Server server = new(403, "{}");
        using UpdateService service = new();
        UpdateCheckResult result = await service.CheckAsync(Options(server.Url));
        await server.Complete;
        Assert.False(result.Ok);
        Assert.Contains("令牌", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidJsonAndVersionComparisonAreHandled()
    {
        using Server server = new(200, "not json");
        using UpdateService service = new();
        UpdateCheckResult result = await service.CheckAsync(Options(server.Url));
        await server.Complete;
        Assert.False(result.Ok);
        Assert.Contains("JSON", result.Error, StringComparison.Ordinal);
        Assert.True(VersionComparer.IsNewer("v0.19.0", "0.18.0"));
        Assert.False(VersionComparer.IsNewer("0.18.0", "0.18.0"));
        Assert.False(VersionComparer.IsNewer("0.17.9", "0.18.0"));
    }

    [Fact]
    public void ProxyConfigurationIsValidated()
    {
        Assert.True(UpdateHttp.TryParseProxy(null, out Uri? none, out string? noError));
        Assert.Null(none);
        Assert.Null(noError);
        Assert.True(UpdateHttp.TryParseProxy("http://127.0.0.1:7890", out Uri? http, out _));
        Assert.Equal(7890, http!.Port);
        Assert.True(UpdateHttp.TryParseProxy("socks5://127.0.0.1:1080", out Uri? socks, out _));
        Assert.Equal("socks5", socks!.Scheme);
        Assert.False(UpdateHttp.TryParseProxy("not-a-proxy", out _, out string? error));
        Assert.Contains("代理地址无效", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NonLoopbackFeedUsesConfiguredProxy()
    {
        using Proxy proxy = new("{\"version\":\"0.20.0\",\"url\":\"https://example.test/release\"}");
        using UpdateService service = new();
        UpdateOptions options = new()
        {
            FeedUrl = "http://updates.invalid/latest",
            Proxy = proxy.Url,
            CachePath = CachePath,
            CurrentVersion = "0.19.0",
        };
        UpdateCheckResult result = await service.CheckAsync(options);
        await proxy.Complete;
        Assert.True(result.Ok);
        Assert.True(result.HasUpdate);
        Assert.Equal("0.20.0", result.LatestVersion);
        Assert.True(proxy.SawRequest);
    }

    private sealed class Proxy : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _task;

        public Proxy(string body)
        {
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Url = "http://127.0.0.1:" + port;
            byte[] payload = Encoding.UTF8.GetBytes(body);
            _task = Task.Run(async () =>
            {
                using TcpClient client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                using NetworkStream stream = client.GetStream();
                byte[] buffer = new byte[8 * 1024];
                int total = 0;
                while (total < buffer.Length)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(total)).ConfigureAwait(false);
                    if (read == 0) break;
                    total += read;
                    if (Encoding.ASCII.GetString(buffer, 0, total).Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        SawRequest = true;
                        break;
                    }
                }
                string header = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " +
                                payload.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                                "\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header)).ConfigureAwait(false);
                await stream.WriteAsync(payload).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            });
        }

        public string Url { get; }

        public bool SawRequest { get; private set; }

        public Task Complete => _task;

        public void Dispose()
        {
            _listener.Stop();
        }
    }
}
