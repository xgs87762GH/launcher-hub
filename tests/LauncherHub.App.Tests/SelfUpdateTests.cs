using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using LauncherHub.App.Services;
using LauncherHub.App.ViewModels;
using LauncherHub.Core.Updates;
using LauncherHub.Platform;
using Xunit;

namespace LauncherHub.App.Tests;

public sealed class SelfUpdateTests
{
    [Fact]
    public void ServiceSupportRequiresInstalledAppAndCliLayout()
    {
        using TempHome home = new();
        FakeSelfUpdateLauncher launcher = new();
        string root = Path.Combine(home.DataDirectory, "install");
        string app = Path.Combine(root, "app");
        string cli = Path.Combine(root, "cli");
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(cli);
        File.WriteAllText(Path.Combine(app, "LauncherHub.exe"), string.Empty);
        File.WriteAllText(Path.Combine(cli, "launcher-hub.exe"), string.Empty);

        SelfUpdateService unsupported = new(launcher, Path.Combine(home.DataDirectory, "logs"), baseDirectory: home.DataDirectory, runtimeIdentifier: "win-x64");
        SelfUpdateSupport noLayout = unsupported.CheckSupport();
        Assert.False(noLayout.Supported);
        Assert.NotNull(noLayout.Reason);

        SelfUpdateService supported = new(launcher, Path.Combine(home.DataDirectory, "logs"), baseDirectory: app, runtimeIdentifier: "win-x64");
        SelfUpdateSupport layout = supported.CheckSupport();
        Assert.True(layout.Supported);
        Assert.NotNull(layout.Layout);
        Assert.Equal(Path.GetFullPath(root), layout.Layout!.RootDirectory);
    }

    [Fact]
    public void DisabledLauncherIsReportedUnsupported()
    {
        using TempHome home = new();
        FakeSelfUpdateLauncher launcher = new() { IsSupported = false };
        SelfUpdateService service = new(launcher, Path.Combine(home.DataDirectory, "logs"), baseDirectory: home.DataDirectory, runtimeIdentifier: "win-x64");
        SelfUpdateSupport support = service.CheckSupport();
        Assert.False(support.Supported);
        Assert.Contains("不支持", support.Reason, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task SettingsChecksThenInstallsUpdateAndRequestsRestart()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeAutoStart autoStart = new();
        FakePlatform platform = new();
        FakeSelfUpdateLauncher launcher = new();
        string root = Path.Combine(home.DataDirectory, "install");
        string app = Path.Combine(root, "app");
        string cli = Path.Combine(root, "cli");
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(cli);
        File.WriteAllText(Path.Combine(app, "LauncherHub.exe"), string.Empty);
        File.WriteAllText(Path.Combine(cli, "launcher-hub.exe"), string.Empty);
        string staging = Path.Combine(root, ".launcher-hub-update", "staging", "0.19.0-test");
        FakePackageDownloader downloader = new(staging, "win-x64");
        SelfUpdateService service = new(launcher, Path.Combine(home.DataDirectory, "logs"), baseDirectory: app, runtimeIdentifier: "win-x64", downloader: downloader);
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        UpdateCheckResult release = Release("0.19.0", "win-x64");
        SettingsViewModel vm = new(
            home, platform, autoStart, shell, store, theme => { },
            selfUpdate: service,
            checkUpdate: (options, force, token) => Task.FromResult(release));
        bool restarted = false;
        vm.UpdateRestartRequested += () => restarted = true;

        Assert.True(vm.SelfUpdateSupported);
        Assert.False(vm.CanInstallUpdate);
        await vm.CheckUpdateCommand.ExecuteAsync(null);
        Assert.True(vm.HasUpdate);
        Assert.True(vm.CanInstallUpdate);
        Assert.True(vm.InstallUpdateCommand.CanExecute(null));

        await vm.InstallUpdateCommand.ExecuteAsync(null);

        Assert.True(restarted);
        Assert.NotNull(launcher.LastRequest);
        Assert.Equal("0.19.0", launcher.LastRequest!.Version);
        Assert.Equal(Path.GetFullPath(root), launcher.LastRequest.InstallRoot);
        Assert.Equal(Path.GetFullPath(staging), launcher.LastRequest.StagingDirectory);
        Assert.Equal(Path.Combine("app", "LauncherHub.exe"), launcher.LastRequest.AppExecutableRelativePath);
        Assert.Equal(Path.Combine("cli", "launcher-hub.exe"), launcher.LastRequest.CliExecutableRelativePath);
        Assert.Contains("正在启动更新助手", vm.SelfUpdateStatus, StringComparison.Ordinal);
        Assert.Equal(1.0, vm.SelfUpdateProgress);
        Assert.False(vm.SelfUpdateBusy);
        Assert.Single(downloader.Calls);
    }

    [AvaloniaFact]
    public async Task AutomaticCheckDownloadsAndRestartsWhenEnabled()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeAutoStart autoStart = new();
        FakePlatform platform = new();
        FakeSelfUpdateLauncher launcher = new();
        string root = Path.Combine(home.DataDirectory, "install");
        string app = Path.Combine(root, "app");
        string cli = Path.Combine(root, "cli");
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(cli);
        File.WriteAllText(Path.Combine(app, "LauncherHub.exe"), string.Empty);
        File.WriteAllText(Path.Combine(cli, "launcher-hub.exe"), string.Empty);
        string staging = Path.Combine(root, ".launcher-hub-update", "staging", "0.20.0-test");
        FakePackageDownloader downloader = new(staging, "win-x64");
        SelfUpdateService service = new(launcher, Path.Combine(home.DataDirectory, "logs"), baseDirectory: app, runtimeIdentifier: "win-x64", downloader: downloader);
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        UpdateCheckResult release = Release("0.20.0", "win-x64");
        SettingsViewModel vm = new(
            home, platform, autoStart, shell, store, _ => { },
            selfUpdate: service,
            checkUpdate: (options, force, token) => Task.FromResult(release));
        bool restarted = false;
        vm.UpdateRestartRequested += () => restarted = true;

        Assert.True(vm.AutoUpdate);
        await vm.CheckForUpdatesOnStartupAsync();

        Assert.True(restarted);
        Assert.NotNull(launcher.LastRequest);
        Assert.Equal("0.20.0", launcher.LastRequest!.Version);
        Assert.Single(downloader.Calls);
        Assert.False(vm.SelfUpdateBusy);
    }

    [AvaloniaFact]
    public async Task AutoUpdatePassesConfiguredProxyToCheckerAndDownloader()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeAutoStart autoStart = new();
        FakePlatform platform = new();
        FakeSelfUpdateLauncher launcher = new();
        string root = Path.Combine(home.DataDirectory, "install");
        string app = Path.Combine(root, "app");
        string cli = Path.Combine(root, "cli");
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(cli);
        File.WriteAllText(Path.Combine(app, "LauncherHub.exe"), string.Empty);
        File.WriteAllText(Path.Combine(cli, "launcher-hub.exe"), string.Empty);
        FakePackageDownloader downloader = new(Path.Combine(root, ".launcher-hub-update", "staging", "proxy"), "win-x64");
        SelfUpdateService service = new(launcher, Path.Combine(home.DataDirectory, "logs"), baseDirectory: app, runtimeIdentifier: "win-x64", downloader: downloader);
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        store.Save(new DesktopUserSettings { AutoUpdate = true, UpdateProxy = "http://127.0.0.1:7890" });
        string? checkerProxy = null;
        UpdateCheckResult release = Release("0.20.0", "win-x64");
        SettingsViewModel vm = new(
            home, platform, autoStart, shell, store, _ => { },
            selfUpdate: service,
            checkUpdate: (options, force, token) =>
            {
                checkerProxy = options.Proxy;
                return Task.FromResult(release);
            });

        await vm.CheckForUpdatesOnStartupAsync();

        Assert.Equal("http://127.0.0.1:7890", checkerProxy);
        Assert.Equal("http://127.0.0.1:7890", downloader.LastOptions!.Proxy);
    }

    [Fact]
    public void CleanupStaleRemovesLegacyBackupDirectories()
    {
        using TempHome home = new();
        FakeSelfUpdateLauncher launcher = new();
        string root = Path.Combine(home.DataDirectory, "install");
        string app = Path.Combine(root, "app");
        string cli = Path.Combine(root, "cli");
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(cli);
        File.WriteAllText(Path.Combine(app, "LauncherHub.exe"), "current");
        File.WriteAllText(Path.Combine(cli, "launcher-hub.exe"), "current");
        string oldApp = Path.Combine(root, "app.bak-20261223-110026");
        string oldCli = Path.Combine(root, "cli.bak-20261223-122606");
        string oldHelper = Path.Combine(root, ".launcher-hub-update-backup-old");
        Directory.CreateDirectory(oldApp);
        Directory.CreateDirectory(oldCli);
        Directory.CreateDirectory(oldHelper);
        File.WriteAllText(Path.Combine(oldApp, "LauncherHub.exe"), "old");
        File.WriteAllText(Path.Combine(oldCli, "launcher-hub.exe"), "old");
        SelfUpdateService service = new(launcher, Path.Combine(home.DataDirectory, "logs"), baseDirectory: app, runtimeIdentifier: "win-x64");

        service.CleanupStale(DateTime.UtcNow);

        Assert.False(Directory.Exists(oldApp));
        Assert.False(Directory.Exists(oldCli));
        Assert.False(Directory.Exists(oldHelper));
        Assert.True(File.Exists(Path.Combine(app, "LauncherHub.exe")));
        Assert.True(File.Exists(Path.Combine(cli, "launcher-hub.exe")));
    }

    [AvaloniaFact]
    public async Task InstallFailureIsShownWithoutRestart()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeAutoStart autoStart = new();
        FakePlatform platform = new();
        FakeSelfUpdateLauncher launcher = new();
        string root = Path.Combine(home.DataDirectory, "install");
        string app = Path.Combine(root, "app");
        string cli = Path.Combine(root, "cli");
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(cli);
        File.WriteAllText(Path.Combine(app, "LauncherHub.exe"), string.Empty);
        File.WriteAllText(Path.Combine(cli, "launcher-hub.exe"), string.Empty);
        FakePackageDownloader downloader = new(Path.Combine(root, ".launcher-hub-update", "staging", "fail"), "win-x64", new SelfUpdateException("网络下载失败"));
        SelfUpdateService service = new(launcher, Path.Combine(home.DataDirectory, "logs"), baseDirectory: app, runtimeIdentifier: "win-x64", downloader: downloader);
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        UpdateCheckResult release = Release("0.19.0", "win-x64");
        SettingsViewModel vm = new(
            home, platform, autoStart, shell, store, theme => { },
            selfUpdate: service,
            checkUpdate: (options, force, token) => Task.FromResult(release));
        bool restarted = false;
        vm.UpdateRestartRequested += () => restarted = true;

        await vm.CheckUpdateCommand.ExecuteAsync(null);
        await vm.InstallUpdateCommand.ExecuteAsync(null);

        Assert.False(restarted);
        Assert.Null(launcher.LastRequest);
        Assert.Contains("更新失败", vm.SelfUpdateStatus, StringComparison.Ordinal);
        Assert.Contains("网络下载失败", vm.SelfUpdateStatus, StringComparison.Ordinal);
        Assert.False(vm.SelfUpdateBusy);
        Assert.True(vm.CanInstallUpdate);
    }

    [AvaloniaFact]
    public async Task UnsupportedLayoutDoesNotOfferInstall()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeAutoStart autoStart = new();
        FakePlatform platform = new();
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        SettingsViewModel vm = new(
            home, platform, autoStart, shell, store, theme => { },
            checkUpdate: (options, force, token) => Task.FromResult(Release("0.19.0", "win-x64")));

        Assert.False(vm.SelfUpdateSupported);
        Assert.True(vm.HasSelfUpdateHint);
        await vm.CheckUpdateCommand.ExecuteAsync(null);
        Assert.True(vm.HasUpdate);
        Assert.False(vm.CanInstallUpdate);
        Assert.False(vm.InstallUpdateCommand.CanExecute(null));
        Assert.False(File.Exists(Path.Combine(home.DataDirectory, "logs", "update.log")));
    }

    [AvaloniaFact]
    public async Task DefaultUpdateCheckUsesFeedAndShowsSingleVersionPrefix()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeAutoStart autoStart = new();
        FakePlatform platform = new();
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        string? previous = Environment.GetEnvironmentVariable("LAUNCHERHUB_UPDATE_URL");
        using FeedServer server = new("99.0.0", "win-x64");
        Environment.SetEnvironmentVariable("LAUNCHERHUB_UPDATE_URL", server.Url);
        try
        {
            SettingsViewModel vm = new(home, platform, autoStart, shell, store, _ => { });
            string? notified = null;
            vm.UpdateNotificationRequested += version => notified = version;

            await vm.CheckUpdateCommand.ExecuteAsync(null);
            await server.Complete;

            Assert.True(vm.HasUpdate);
            Assert.Equal("99.0.0", vm.LatestVersion);
            Assert.Equal("发现新版本 v99.0.0", vm.UpdateBadgeText);
            Assert.DoesNotContain("vv", vm.UpdateStatus, StringComparison.Ordinal);
            Assert.Contains("发现新版本", vm.UpdateStatus, StringComparison.Ordinal);
            Assert.Equal("99.0.0", notified);
        }
        finally
        {
            Environment.SetEnvironmentVariable("LAUNCHERHUB_UPDATE_URL", previous);
        }
    }

    private sealed class FeedServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _task;

        public FeedServer(string version, string runtime)
        {
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            string package = UpdateAssetSelector.ExpectedPackageName(version, runtime);
            string body = "{\"tag_name\":\"v" + version + "\",\"html_url\":\"https://example.test/release\"," +
                          "\"assets\":[{\"name\":\"" + package + "\",\"size\":1024,\"browser_download_url\":\"http://127.0.0.1:" +
                          port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + package + "\"}]}";
            byte[] payload = Encoding.UTF8.GetBytes(body);
            _task = Task.Run(async () =>
            {
                using TcpClient client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                using NetworkStream stream = client.GetStream();
                byte[] buffer = new byte[8192];
                int total = 0;
                while (total < buffer.Length)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(total)).ConfigureAwait(false);
                    if (read == 0) break;
                    total += read;
                    if (Encoding.ASCII.GetString(buffer, 0, total).Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                }
                string header = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " +
                                payload.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                                "\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header)).ConfigureAwait(false);
                await stream.WriteAsync(payload).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            });
            Url = "http://127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/latest";
        }

        public string Url { get; }

        public Task Complete => _task;

        public void Dispose()
        {
            _listener.Stop();
        }
    }

    private static UpdateCheckResult Release(string version, string runtimeIdentifier)
    {
        string package = UpdateAssetSelector.ExpectedPackageName(version, runtimeIdentifier);
        string hash = new('a', 64);
        return new UpdateCheckResult(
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
                new UpdateAsset(package, "https://example.test/" + package, 1024, hash),
                new UpdateAsset("SHA256SUMS.txt", "https://example.test/SHA256SUMS.txt", 100),
            },
        };
    }

    private sealed class FakeSelfUpdateLauncher : ISelfUpdateLauncher
    {
        public bool IsSupported { get; set; } = true;

        public SelfUpdateLaunchRequest? LastRequest { get; private set; }

        public int Starts { get; private set; }

        public void Start(SelfUpdateLaunchRequest request)
        {
            Starts++;
            LastRequest = request;
        }
    }

    private sealed class FakePackageDownloader : IUpdatePackageDownloader
    {
        private readonly string _staging;
        private readonly string _runtime;
        private readonly Exception? _failure;

        public FakePackageDownloader(string staging, string runtime, Exception? failure = null)
        {
            _staging = staging;
            _runtime = runtime;
            _failure = failure;
        }

        public List<string> Calls { get; } = new();

        public SelfUpdateDownloadOptions? LastOptions { get; private set; }

        public Task<StagedUpdate> DownloadAndStageAsync(
            UpdateCheckResult release,
            SelfUpdateDownloadOptions options,
            IProgress<SelfUpdateProgress>? progress,
            CancellationToken cancellationToken)
        {
            Calls.Add(release.LatestVersion ?? string.Empty);
            LastOptions = options;
            if (_failure is not null) return Task.FromException<StagedUpdate>(_failure);
            Directory.CreateDirectory(Path.Combine(_staging, "app"));
            Directory.CreateDirectory(Path.Combine(_staging, "cli"));
            File.WriteAllText(Path.Combine(_staging, "app", "LauncherHub.exe"), "new");
            File.WriteAllText(Path.Combine(_staging, "cli", "launcher-hub.exe"), "new");
            progress?.Report(new SelfUpdateProgress(SelfUpdateStage.Staged, 1.0, "更新已下载并通过校验"));
            return Task.FromResult(new StagedUpdate(
                VersionComparer.Normalize(release.LatestVersion!),
                _staging,
                Path.Combine(_staging, "package.zip"),
                _runtime,
                new string('a', 64)));
        }
    }
}
