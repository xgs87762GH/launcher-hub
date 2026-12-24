using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using LauncherHub.App.Services;
using LauncherHub.App.ViewModels;
using LauncherHub.Core.Updates;
using LauncherHub.Platform;
using Xunit;

namespace LauncherHub.App.Tests;

public sealed class UpdateMirrorSettingsTests
{
    [AvaloniaFact]
    public void DefaultsExposeBuiltInMirrorChainAndPersistChanges()
    {
        using TempHome home = new();
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        SettingsViewModel vm = new(home, new FakePlatform(), new FakeAutoStart(), new FakeShell(), store, _ => { });

        Assert.True(vm.UseUpdateMirrors);
        Assert.Equal(DownloadMirrorPolicy.DefaultConfigText, vm.UpdateMirrors);
        Assert.Contains("gh-proxy.com", vm.MirrorChainText, StringComparison.Ordinal);
        Assert.Contains("ghfast.top", vm.MirrorChainText, StringComparison.Ordinal);
        Assert.EndsWith("直连", vm.MirrorChainText, StringComparison.Ordinal);
        Assert.Contains("加速镜像", vm.MirrorHintText, StringComparison.Ordinal);

        vm.UpdateMirrors = "  https://mirror.example/  \n\n  backup=https://backup.example/  ";
        Assert.Equal("https://mirror.example/\nbackup=https://backup.example/", store.Load().UpdateMirrors);
        Assert.Equal("下载顺序：mirror.example → backup → 直连", vm.MirrorChainText);

        vm.UseUpdateMirrors = false;
        Assert.False(store.Load().UseUpdateMirrors);
        Assert.Empty(vm.ResolveMirrors());
        Assert.Contains("已关闭", vm.MirrorHintText, StringComparison.Ordinal);
        Assert.EndsWith("直连", vm.MirrorChainText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task AutoUpdatePassesMirrorsAndProxyToCheckerAndDownloader()
    {
        using TempHome home = new();
        (SelfUpdateService service, RecordingDownloader downloader) = CreateSelfUpdate(home);
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        store.Save(new DesktopUserSettings
        {
            AutoUpdate = true,
            UpdateProxy = "http://127.0.0.1:7890",
            UpdateMirrors = "https://mirror.example/\nbackup=https://backup.example/",
        });
        IReadOnlyList<DownloadMirror>? checkerMirrors = null;
        string? checkerProxy = null;
        UpdateCheckResult release = Release("0.22.0") with { Via = "mirror.example" };
        SettingsViewModel vm = new(
            home, new FakePlatform(), new FakeAutoStart(), new FakeShell(), store, _ => { },
            selfUpdate: service,
            checkUpdate: (options, force, token) =>
            {
                checkerMirrors = options.Mirrors;
                checkerProxy = options.Proxy;
                return Task.FromResult(release);
            });

        await vm.CheckForUpdatesOnStartupAsync();

        Assert.Equal("http://127.0.0.1:7890", checkerProxy);
        Assert.Equal(new[] { "mirror.example", "backup" }, Names(checkerMirrors));
        Assert.Equal(new[] { "mirror.example", "backup" }, Names(downloader.LastOptions!.Mirrors));
        Assert.Contains("经 mirror.example", vm.UpdateStatus, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task DisabledMirrorsSendNoneAndStatusOmitsMirror()
    {
        using TempHome home = new();
        (SelfUpdateService service, RecordingDownloader downloader) = CreateSelfUpdate(home);
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        store.Save(new DesktopUserSettings { AutoUpdate = true, UseUpdateMirrors = false });
        IReadOnlyList<DownloadMirror>? checkerMirrors = null;
        SettingsViewModel vm = new(
            home, new FakePlatform(), new FakeAutoStart(), new FakeShell(), store, _ => { },
            selfUpdate: service,
            checkUpdate: (options, force, token) =>
            {
                checkerMirrors = options.Mirrors;
                return Task.FromResult(Release("0.22.0"));
            });

        await vm.CheckForUpdatesOnStartupAsync();

        Assert.NotNull(checkerMirrors);
        Assert.Empty(checkerMirrors!);
        Assert.Empty(downloader.LastOptions!.Mirrors!);
        Assert.DoesNotContain("经 ", vm.UpdateStatus, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void EnvironmentOverrideTakesPrecedenceOverSettings()
    {
        using TempHome home = new();
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        store.Save(new DesktopUserSettings { UseUpdateMirrors = true, UpdateMirrors = "https://settings.example/" });
        SettingsViewModel vm = new(home, new FakePlatform(), new FakeAutoStart(), new FakeShell(), store, _ => { });
        string? previous = Environment.GetEnvironmentVariable("LAUNCHERHUB_UPDATE_MIRRORS");
        try
        {
            Environment.SetEnvironmentVariable("LAUNCHERHUB_UPDATE_MIRRORS", "https://env.example/");
            Assert.Equal(new[] { "env.example" }, Names(vm.ResolveMirrors()));

            Environment.SetEnvironmentVariable("LAUNCHERHUB_UPDATE_MIRRORS", "off");
            Assert.Empty(vm.ResolveMirrors());

            Environment.SetEnvironmentVariable("LAUNCHERHUB_UPDATE_MIRRORS", null);
            Assert.Equal(new[] { "settings.example" }, Names(vm.ResolveMirrors()));
        }
        finally
        {
            Environment.SetEnvironmentVariable("LAUNCHERHUB_UPDATE_MIRRORS", previous);
        }
    }

    [Fact]
    public void SettingsStoreNormalizesMirrorLinesAndDefaultsNewFields()
    {
        using TempHome home = new();
        string path = Path.Combine(home.StateDirectory, "desktop.json");
        File.WriteAllText(path, "{\"Theme\":\"Dark\"}");
        UserSettingsStore store = new(path);

        DesktopUserSettings legacy = store.Load();
        Assert.True(legacy.UseUpdateMirrors);
        Assert.Equal(string.Empty, legacy.UpdateMirrors);

        store.Save(new DesktopUserSettings { UpdateMirrors = " https://a.example/ \r\n\r\n https://b.example/ " });
        DesktopUserSettings saved = store.Load();
        Assert.Equal("https://a.example/\nhttps://b.example/", saved.UpdateMirrors);
        Assert.Equal(
            "https://a.example/\nhttps://b.example/",
            UserSettingsStore.NormalizeMirrors(" https://a.example/ \r\n\r\n https://b.example/ "));
        Assert.Equal(string.Empty, UserSettingsStore.NormalizeMirrors("   \r\n  "));
    }

    private static string[] Names(IReadOnlyList<DownloadMirror>? mirrors)
    {
        if (mirrors is null) return Array.Empty<string>();
        string[] names = new string[mirrors.Count];
        for (int i = 0; i < mirrors.Count; i++) names[i] = mirrors[i].Name;
        return names;
    }

    private static (SelfUpdateService Service, RecordingDownloader Downloader) CreateSelfUpdate(TempHome home)
    {
        FakeSelfUpdateLauncher launcher = new();
        string root = Path.Combine(home.DataDirectory, "install");
        string app = Path.Combine(root, "app");
        string cli = Path.Combine(root, "cli");
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(cli);
        File.WriteAllText(Path.Combine(app, "LauncherHub.exe"), string.Empty);
        File.WriteAllText(Path.Combine(cli, "launcher-hub.exe"), string.Empty);
        RecordingDownloader downloader = new(Path.Combine(root, ".launcher-hub-update", "staging", "mirror"), "win-x64");
        SelfUpdateService service = new(
            launcher,
            Path.Combine(home.DataDirectory, "logs"),
            baseDirectory: app,
            runtimeIdentifier: "win-x64",
            downloader: downloader);
        return (service, downloader);
    }

    private static UpdateCheckResult Release(string version)
    {
        string package = UpdateAssetSelector.ExpectedPackageName(version, "win-x64");
        string hash = new('a', 64);
        return new UpdateCheckResult(
            Ok: true,
            FromCache: false,
            HasUpdate: true,
            CurrentVersion: "0.21.1",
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

        public void Start(SelfUpdateLaunchRequest request) => LastRequest = request;
    }

    private sealed class RecordingDownloader : IUpdatePackageDownloader
    {
        private readonly string _staging;
        private readonly string _runtime;

        public RecordingDownloader(string staging, string runtime)
        {
            _staging = staging;
            _runtime = runtime;
        }

        public SelfUpdateDownloadOptions? LastOptions { get; private set; }

        public Task<StagedUpdate> DownloadAndStageAsync(
            UpdateCheckResult release,
            SelfUpdateDownloadOptions options,
            IProgress<SelfUpdateProgress>? progress,
            CancellationToken cancellationToken)
        {
            LastOptions = options;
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
