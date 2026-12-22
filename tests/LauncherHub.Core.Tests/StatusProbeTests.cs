using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Probing;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class StatusProbeTests
{
    [Fact]
    public async Task Probe_HttpsHealth_ReturnsRunningAndDetail()
    {
        using LoopbackHttpServer server = new();
        server.Start();
        AppManifest app = App();
        app.Health = new ProbeSpec { Kind = ProbeSpec.KindHttp, Url = server.Url } ;

        using StatusProbe probe = new();
        AppStatus result = await probe.ProbeAsync(app);

        Assert.Equal(AppRunState.Running, result.State);
        Assert.Contains("200", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Probe_HttpsHealth_HonorsExpectedStatus()
    {
        using LoopbackHttpServer server = new() { StatusCode = 503 };
        server.Start();
        AppManifest app = App();
        app.Health = new ProbeSpec { Kind = ProbeSpec.KindHttp, Url = server.Url, ExpectStatus = 503 };

        using StatusProbe probe = new();
        AppStatus result = await probe.ProbeAsync(app);

        Assert.Equal(AppRunState.Running, result.State);
        Assert.Contains("503", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Probe_HttpsHealth_ReportsDegradedWhenHttpFailsButPortListens()
    {
        using LoopbackHttpServer server = new() { StatusCode = 500 };
        server.Start();
        AppManifest app = App();
        app.Health = new ProbeSpec { Kind = ProbeSpec.KindHttp, Url = server.Url };
        app.Ports.Add(server.Port);

        using StatusProbe probe = new();
        AppStatus result = await probe.ProbeAsync(app);

        Assert.Equal(AppRunState.Degraded, result.State);
        Assert.Contains("500", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Probe_HttpsHealth_ReturnsStoppedWhenEndpointFails()
    {
        int port = FreePort();
        AppManifest app = App();
        app.Health = new ProbeSpec { Kind = ProbeSpec.KindHttp, Url = "http://127.0.0.1:" + port + "/" };

        using StatusProbe probe = new(250);
        AppStatus result = await probe.ProbeAsync(app);

        Assert.Equal(AppRunState.Stopped, result.State);
        Assert.Contains("http", result.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Probe_TcpHealth_ChecksConnection()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            AppManifest app = App();
            app.Health = new ProbeSpec { Kind = ProbeSpec.KindTcp, Host = "127.0.0.1", Port = port };

            using StatusProbe probe = new();
            Assert.Equal(AppRunState.Running, (await probe.ProbeAsync(app)).State);

            listener.Stop();
            Assert.Equal(AppRunState.Stopped, (await probe.ProbeAsync(app)).State);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Probe_Ports_ReportsListenerState()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            AppManifest app = App();
            app.Ports.Add(port);

            using StatusProbe probe = new();
            AppStatus running = await probe.ProbeAsync(app);
            Assert.Equal(AppRunState.Running, running.State);
            Assert.Contains(port.ToString(System.Globalization.CultureInfo.InvariantCulture), running.Detail, StringComparison.Ordinal);

            listener.Stop();
            Assert.Equal(AppRunState.Stopped, (await probe.ProbeAsync(app)).State);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Probe_Process_MatchesCurrentProcessNameAndPath()
    {
        using Process current = Process.GetCurrentProcess();
        AppManifest app = App();
        app.ExpectProcess.Add(current.ProcessName);

        using StatusProbe probe = new();
        Assert.Equal(AppRunState.Running, (await probe.ProbeAsync(app)).State);

        app.ExpectPath.Add(Environment.ProcessPath!);
        Assert.Equal(AppRunState.Running, (await probe.ProbeAsync(app)).State);

        app.ExpectProcess.Clear();
        app.ExpectProcess.Add("lh-process-that-does-not-exist");
        Assert.Equal(AppRunState.Stopped, (await probe.ProbeAsync(app)).State);
    }

    [Fact]
    public async Task Probe_WithoutDeclaredProbe_ReturnsUnknown()
    {
        using StatusProbe probe = new();
        AppStatus result = await probe.ProbeAsync(App());
        Assert.Equal(AppRunState.Unknown, result.State);
    }

    [Fact]
    public async Task Probe_HttpsAndProcessBothDeclared_PrefersHttp()
    {
        using LoopbackHttpServer server = new();
        server.Start();
        AppManifest app = App();
        app.Health = new ProbeSpec { Kind = ProbeSpec.KindHttp, Url = server.Url };
        app.ExpectProcess.Add("lh-process-that-does-not-exist");

        using StatusProbe probe = new();
        Assert.Equal(AppRunState.Running, (await probe.ProbeAsync(app)).State);
    }

    [Fact]
    public void ProcessInspector_ReadsCurrentCommandLine()
    {
        string? commandLine = ProcessInspector.TryGetCommandLine(Environment.ProcessId);
        Assert.False(string.IsNullOrWhiteSpace(commandLine));
    }

    private static AppManifest App()
    {
        return new AppManifest
        {
            Id = "probe-test",
            Name = "Probe Test",
            ManifestPath = Path.Combine(Path.GetTempPath(), "launcher-hub-probe-test.json"),
            WorkingDirectory = Path.GetTempPath(),
        };
    }

    private static int FreePort()
    {
        TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private sealed class LoopbackHttpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private Task? _loop;

        public int StatusCode { get; set; } = 200;

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public string Url => "http://127.0.0.1:" + Port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/health";

        public void Start()
        {
            _listener.Start();
            _loop = Task.Run(AcceptLoop);
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try
            {
                _loop?.Wait(1000);
            }
            catch (AggregateException)
            {
            }

            _cts.Dispose();
        }

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    using TcpClient client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    await Serve(client);
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
                {
                    break;
                }
            }
        }

        private async Task Serve(TcpClient client)
        {
            using NetworkStream stream = client.GetStream();
            byte[] request = new byte[1024];
            _ = await stream.ReadAsync(request, _cts.Token);
            string body = "ok";
            string response = "HTTP/1.1 " + StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                              " Test\r\nContent-Type: text/plain\r\nContent-Length: " + body.Length +
                              "\r\nConnection: close\r\n\r\n" + body;
            byte[] bytes = Encoding.ASCII.GetBytes(response);
            await stream.WriteAsync(bytes, _cts.Token);
            await stream.FlushAsync(_cts.Token);
        }
    }
}
