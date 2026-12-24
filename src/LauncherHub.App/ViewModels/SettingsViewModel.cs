using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using LauncherHub.App.Services;
using LauncherHub.Core;
using LauncherHub.Core.IO;
using LauncherHub.Core.Updates;
using LauncherHub.Platform;

namespace LauncherHub.App.ViewModels;

public sealed record ThemeChoice(string Value, string Label);

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly IAppPaths _paths;
    private readonly IPlatformInfo _platform;
    private readonly IAutoStartService _autoStart;
    private readonly IShellService _shell;
    private readonly UserSettingsStore _store;
    private readonly Action<string> _applyTheme;
    private readonly SelfUpdateService? _selfUpdate;
    private readonly Func<UpdateOptions, bool, CancellationToken, Task<UpdateCheckResult>> _checkUpdate;
    private ThemeChoice _selectedTheme;
    private bool _autoStartEnabled;
    private string _autoStartStatus = string.Empty;
    private string _updateStatus = "尚未检查更新";
    private bool _updateChecking;
    private string _releaseUrl = HubInfo.ReleasesUrl;
    private bool _minimizeToTrayOnClose;
    private bool _checkUpdateOnStartup;
    private bool _notifyOnUpdate;
    private bool _autoUpdate;
    private bool _useUpdateMirrors = true;
    private string _updateMirrors = string.Empty;
    private string _updateProxy = string.Empty;
    private string _autoAppliedVersion = string.Empty;
    private string _updateFeed = string.Empty;
    private bool _hasUpdate;
    private string _updateBadgeText = string.Empty;
    private string _latestVersion = string.Empty;
    private string _notifiedVersion = string.Empty;
    private UpdateCheckResult? _lastUpdate;
    private bool _selfUpdateSupported;
    private string _selfUpdateHint = string.Empty;
    private string _selfUpdateStatus = string.Empty;
    private bool _selfUpdateBusy;
    private double _selfUpdateProgress;

    public SettingsViewModel(
        IAppPaths paths,
        IPlatformInfo platform,
        IAutoStartService autoStart,
        IShellService shell,
        UserSettingsStore store,
        Action<string> applyTheme,
        SelfUpdateService? selfUpdate = null,
        Func<UpdateOptions, bool, CancellationToken, Task<UpdateCheckResult>>? checkUpdate = null)
    {
        _paths = paths;
        _platform = platform;
        _autoStart = autoStart;
        _shell = shell;
        _store = store;
        _applyTheme = applyTheme;
        _selfUpdate = selfUpdate;
        _checkUpdate = checkUpdate ?? (async (options, force, cancellationToken) =>
        {
            using UpdateService service = new();
            return await service.CheckAsync(options, force, cancellationToken).ConfigureAwait(false);
        });
        if (selfUpdate is null)
        {
            _selfUpdateHint = "当前运行方式不支持自动更新，请使用发布包手动覆盖安装。";
        }
        else
        {
            SelfUpdateSupport support = selfUpdate.CheckSupport();
            _selfUpdateSupported = support.Supported;
            _selfUpdateHint = support.Supported ? string.Empty : support.Reason;
        }

        ThemeOptions = new List<ThemeChoice>
        {
            new("System", "跟随系统"),
            new("Light", "浅色"),
            new("Dark", "深色"),
        };
        DesktopUserSettings settings = store.Load();
        _selectedTheme = ThemeOptions.First(option => option.Value == settings.Theme);
        _minimizeToTrayOnClose = settings.MinimizeToTrayOnClose;
        _checkUpdateOnStartup = settings.CheckUpdateOnStartup;
        _notifyOnUpdate = settings.NotifyOnUpdate;
        _autoUpdate = settings.AutoUpdate;
        _useUpdateMirrors = settings.UseUpdateMirrors;
        _updateMirrors = string.IsNullOrWhiteSpace(settings.UpdateMirrors)
            ? DownloadMirrorPolicy.DefaultConfigText
            : settings.UpdateMirrors;
        _updateProxy = string.IsNullOrWhiteSpace(settings.UpdateProxy) ? string.Empty : settings.UpdateProxy;
        _updateFeed = string.IsNullOrWhiteSpace(settings.UpdateFeed) ? string.Empty : settings.UpdateFeed;
        _autoStartEnabled = autoStart.IsSupported && autoStart.IsEnabled;
        AutoStartStatus = !autoStart.IsSupported
            ? "当前平台暂不支持开机自启"
            : (_autoStartEnabled ? "开机后自动启动 Launcher Hub" : "未启用开机自启");
        UpdateCache? cached = UpdateStore.Load(UpdateStore.ResolveCachePath(paths.StateDirectory));
        if (cached is not null && !string.IsNullOrWhiteSpace(cached.LatestVersion))
        {
            bool newer = VersionComparer.IsNewer(cached.LatestVersion, HubInfo.Version);
            string checkedAt = cached.CheckedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            UpdateStatus = newer ? "发现新版本 " + cached.LatestVersion : "最近检查: " + checkedAt + "，已是最新";
            if (!string.IsNullOrWhiteSpace(cached.Url)) _releaseUrl = cached.Url!;
            SetUpdateAvailability(newer, cached.LatestVersion ?? string.Empty, notify: false);
        }
    }

    public event Action? AutoStartChanged;

    /// <summary>Raised when a newer version is found or cleared (true, version) / (false, "").</summary>
    public event Action<bool, string>? UpdateAvailableChanged;

    /// <summary>Raised once per version and session when an update should be called out.</summary>
    public event Action<string>? UpdateNotificationRequested;

    /// <summary>Raised after the platform helper has been started; the App must now exit.</summary>
    public event Action? UpdateRestartRequested;

    public IReadOnlyList<ThemeChoice> ThemeOptions { get; }

    public ThemeChoice SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            if (value is null || ReferenceEquals(value, _selectedTheme)) return;
            _selectedTheme = value;
            OnPropertyChanged();
            DesktopUserSettings settings = _store.Load();
            settings.Theme = value.Value;
            _store.Save(settings);
            _applyTheme(value.Value);
        }
    }

    public bool AutoStartSupported => _autoStart.IsSupported;

    public bool AutoStartEnabled
    {
        get => _autoStartEnabled;
        set
        {
            if (!_autoStart.IsSupported || value == _autoStartEnabled) return;
            try
            {
                _autoStart.SetEnabled(value);
                _autoStartEnabled = value;
                OnPropertyChanged();
                AutoStartStatus = value ? "开机后自动启动 Launcher Hub" : "未启用开机自启";
                AutoStartChanged?.Invoke();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException or System.Security.SecurityException)
            {
                AutoStartStatus = "无法修改开机自启: " + ex.Message;
                AppLog.Error("修改开机自启失败", ex);
                OnPropertyChanged(nameof(AutoStartEnabled));
            }
        }
    }

    public string AutoStartStatus
    {
        get => _autoStartStatus;
        private set => SetProperty(ref _autoStartStatus, value);
    }

    public bool MinimizeToTrayOnClose
    {
        get => _minimizeToTrayOnClose;
        set
        {
            if (!SetProperty(ref _minimizeToTrayOnClose, value)) return;
            SavePreferences(preferences => preferences.MinimizeToTrayOnClose = value);
        }
    }

    public bool CheckUpdateOnStartup
    {
        get => _checkUpdateOnStartup;
        set
        {
            if (!SetProperty(ref _checkUpdateOnStartup, value)) return;
            SavePreferences(preferences => preferences.CheckUpdateOnStartup = value);
        }
    }

    public bool NotifyOnUpdate
    {
        get => _notifyOnUpdate;
        set
        {
            if (!SetProperty(ref _notifyOnUpdate, value)) return;
            SavePreferences(preferences => preferences.NotifyOnUpdate = value);
        }
    }

    public bool AutoUpdate
    {
        get => _autoUpdate;
        set
        {
            if (!SetProperty(ref _autoUpdate, value)) return;
            SavePreferences(preferences => preferences.AutoUpdate = value);
        }
    }

    public string UpdateProxy
    {
        get => _updateProxy;
        set
        {
            if (!SetProperty(ref _updateProxy, value ?? string.Empty)) return;
            SavePreferences(preferences => preferences.UpdateProxy = value ?? string.Empty);
        }
    }

    /// <summary>Whether GitHub release downloads try the accelerator mirrors first.</summary>
    public bool UseUpdateMirrors
    {
        get => _useUpdateMirrors;
        set
        {
            if (!SetProperty(ref _useUpdateMirrors, value)) return;
            SavePreferences(preferences => preferences.UseUpdateMirrors = value);
            OnPropertyChanged(nameof(MirrorChainText));
            OnPropertyChanged(nameof(MirrorHintText));
        }
    }

    /// <summary>Editable mirror list: one prefix or <c>name=url</c> per line, tried top to bottom.</summary>
    public string UpdateMirrors
    {
        get => _updateMirrors;
        set
        {
            if (!SetProperty(ref _updateMirrors, value ?? string.Empty)) return;
            SavePreferences(preferences => preferences.UpdateMirrors = value ?? string.Empty);
            OnPropertyChanged(nameof(MirrorChainText));
        }
    }

    /// <summary>Resolved download order shown under the mirror editor, e.g. <c>gh-proxy.com → ghfast.top → 直连</c>.</summary>
    public string MirrorChainText => "下载顺序：" + DownloadMirrorPolicy.Describe(ResolveMirrors());

    public string MirrorHintText => _useUpdateMirrors
        ? "GitHub 发布包与校验文件会按上方顺序尝试加速镜像，全部失败后自动回退直连。"
        : "已关闭加速镜像，更新将直接从 GitHub 下载。";

    /// <summary>
    /// Resolves effective mirrors from the environment override, then user settings.
    /// <c>LAUNCHERHUB_UPDATE_MIRRORS</c> accepts a list, or <c>off</c>/<c>none</c>/<c>0</c> to disable.
    /// </summary>
    public IReadOnlyList<DownloadMirror> ResolveMirrors()
    {
        string? env = Environment.GetEnvironmentVariable("LAUNCHERHUB_UPDATE_MIRRORS");
        if (!string.IsNullOrWhiteSpace(env))
        {
            string value = env!.Trim();
            if (value.Equals("off", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                value == "0")
            {
                return Array.Empty<DownloadMirror>();
            }
            return DownloadMirrorPolicy.Resolve(value, enabled: true);
        }
        DesktopUserSettings settings = _store.Load();
        return DownloadMirrorPolicy.Resolve(settings.UpdateMirrors, settings.UseUpdateMirrors);
    }

    public string UpdateFeed
    {
        get => _updateFeed;
        set
        {
            if (!SetProperty(ref _updateFeed, value ?? string.Empty)) return;
            SavePreferences(preferences => preferences.UpdateFeed = value ?? string.Empty);
        }
    }

    public bool HasUpdate => _hasUpdate;

    public string UpdateBadgeText => _updateBadgeText;

    public string LatestVersion => _latestVersion;

    public string UpdateStatus
    {
        get => _updateStatus;
        private set => SetProperty(ref _updateStatus, value);
    }

    public bool UpdateChecking
    {
        get => _updateChecking;
        private set
        {
            if (SetProperty(ref _updateChecking, value)) RefreshUpdateCommands();
        }
    }

    public bool SelfUpdateSupported => _selfUpdateSupported;

    public string SelfUpdateHint => _selfUpdateHint;

    public bool HasSelfUpdateHint => _selfUpdateHint.Length > 0;

    public string SelfUpdateStatus
    {
        get => _selfUpdateStatus;
        private set
        {
            if (SetProperty(ref _selfUpdateStatus, value))
                OnPropertyChanged(nameof(HasSelfUpdateStatus));
        }
    }

    public bool HasSelfUpdateStatus => _selfUpdateStatus.Length > 0;

    public bool SelfUpdateBusy
    {
        get => _selfUpdateBusy;
        private set
        {
            if (SetProperty(ref _selfUpdateBusy, value)) RefreshUpdateCommands();
        }
    }

    public double SelfUpdateProgress
    {
        get => _selfUpdateProgress;
        private set => SetProperty(ref _selfUpdateProgress, value);
    }

    public bool CanInstallUpdate =>
        _hasUpdate && _selfUpdateSupported && !_updateChecking && !_selfUpdateBusy;

    public string PlatformText => _platform.OperatingSystem;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Bound by the UI.")]
    public string VersionText => "v" + HubInfo.Version;

    public string DataDirectory => _paths.DataDirectory;

    public string AppsDirectory => _paths.AppsDirectory;

    public string StateDirectory => _paths.StateDirectory;

    public string LogsDirectory => _paths.LogsDirectory;

    [RelayCommand]
    private void OpenLogsDirectory()
    {
        Directory.CreateDirectory(_paths.LogsDirectory);
        _shell.OpenDirectory(_paths.LogsDirectory);
    }

    [RelayCommand]
    private void OpenDataDirectory()
    {
        Directory.CreateDirectory(_paths.DataDirectory);
        _shell.OpenDirectory(_paths.DataDirectory);
    }

    [RelayCommand]
    private void OpenAppsDirectory()
    {
        Directory.CreateDirectory(_paths.AppsDirectory);
        _shell.OpenDirectory(_paths.AppsDirectory);
    }

    [RelayCommand]
    private void OpenStateDirectory()
    {
        Directory.CreateDirectory(_paths.StateDirectory);
        _shell.OpenDirectory(_paths.StateDirectory);
    }

    [RelayCommand]
    private void OpenReleases()
    {
        _shell.OpenUrl(_releaseUrl);
    }

    [RelayCommand]
    private Task CheckUpdateAsync()
    {
        return CheckForUpdatesAsync(manual: true);
    }

    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private async Task InstallUpdateAsync()
    {
        if (_selfUpdate is null || _updateChecking || _selfUpdateBusy) return;
        if (_lastUpdate is null || !_lastUpdate.HasUpdate)
        {
            await CheckForUpdatesAsync(manual: true).ConfigureAwait(true);
            if (_lastUpdate is null || !_lastUpdate.HasUpdate) return;
        }

        await InstallUpdateCoreAsync(_lastUpdate).ConfigureAwait(true);
    }

    private async Task InstallUpdateCoreAsync(UpdateCheckResult release)
    {
        if (_selfUpdate is null || _selfUpdateBusy) return;
        SelfUpdateBusy = true;
        SelfUpdateProgress = 0;
        SelfUpdateStatus = "正在准备更新…";
        try
        {
            string? token = Environment.GetEnvironmentVariable("LAUNCHERHUB_UPDATE_TOKEN");
            Progress<SelfUpdateProgress> progress = new(report =>
            {
                SelfUpdateProgress = Math.Max(0, Math.Min(1, report.Fraction));
                SelfUpdateStatus = report.Message;
            });
            StagedUpdate staged = await _selfUpdate
                .PrepareAsync(release, token, progress, CancellationToken.None, ResolveProxy(), ResolveMirrors())
                .ConfigureAwait(true);
            SelfUpdateProgress = 1;
            SelfUpdateStatus = "更新已下载并通过校验，正在启动更新助手并重启…";
            AppLog.Info("开始应用更新 v" + staged.Version);
            _selfUpdate.Apply(staged);
            _autoAppliedVersion = VersionComparer.Normalize(staged.Version);
            UpdateRestartRequested?.Invoke();
        }
        catch (Exception ex) when (ex is SelfUpdateException or IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Net.Http.HttpRequestException or TaskCanceledException or
            TimeoutException or PlatformNotSupportedException or ArgumentException)
        {
            SelfUpdateStatus = "更新失败: " + ex.Message;
            AppLog.Error("应用更新失败", ex);
        }
        finally
        {
            SelfUpdateBusy = false;
        }
    }

    private string ResolveProxy()
    {
        string? env = Environment.GetEnvironmentVariable("LAUNCHERHUB_UPDATE_PROXY");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
        return (_store.Load().UpdateProxy ?? string.Empty).Trim();
    }

    public Task CheckForUpdatesOnStartupAsync()
    {
        return CheckUpdateOnStartup ? CheckForUpdatesAsync(manual: false) : Task.CompletedTask;
    }

    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (UpdateChecking) return;
        DesktopUserSettings settings = _store.Load();
        string? envFeed = Environment.GetEnvironmentVariable("LAUNCHERHUB_UPDATE_URL");
        string feed = !string.IsNullOrWhiteSpace(envFeed)
            ? envFeed!.Trim()
            : !string.IsNullOrWhiteSpace(settings.UpdateFeed)
                ? settings.UpdateFeed.Trim()
                : HubInfo.UpdateFeedUrl;
        if (!Uri.TryCreate(feed, UriKind.Absolute, out Uri? feedUri) ||
            (feedUri.Scheme != Uri.UriSchemeHttp && feedUri.Scheme != Uri.UriSchemeHttps))
        {
            UpdateStatus = "更新源地址无效: 需要 http 或 https 地址";
            AppLog.Warn("更新源地址无效");
            return;
        }

        UpdateChecking = true;
        UpdateStatus = "正在检查更新…";
        try
        {
            UpdateOptions options = new()
            {
                FeedUrl = feed,
                Token = Environment.GetEnvironmentVariable("LAUNCHERHUB_UPDATE_TOKEN"),
                Proxy = ResolveProxy(),
                Mirrors = ResolveMirrors(),
                CachePath = UpdateStore.ResolveCachePath(_paths.StateDirectory),
                CurrentVersion = HubInfo.Version,
            };
            UpdateCheckResult result = await _checkUpdate(options, manual, CancellationToken.None).ConfigureAwait(true);
            _lastUpdate = result;
            if (!result.Ok)
            {
                UpdateStatus = "检查更新失败: " + result.Error;
                AppLog.Warn("检查更新失败: " + result.Error);
            }
            else if (result.HasUpdate)
            {
                string via = string.IsNullOrWhiteSpace(result.Via) || result.Via == "直连" ? string.Empty : " · 经 " + result.Via;
                UpdateStatus = "发现新版本 " + result.LatestVersion + "（当前 " + result.CurrentVersion + "）" + via;
                _releaseUrl = string.IsNullOrWhiteSpace(result.Url) ? HubInfo.ReleasesUrl : result.Url!;
                AppLog.Info("发现新版本 " + result.LatestVersion);
                SetUpdateAvailability(true, result.LatestVersion ?? string.Empty, notify: settings.NotifyOnUpdate);
                string normalized = VersionComparer.Normalize(result.LatestVersion);
                if (!manual && AutoUpdate && _selfUpdateSupported &&
                    !string.Equals(_autoAppliedVersion, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    await InstallUpdateCoreAsync(result).ConfigureAwait(true);
                }
            }
            else
            {
                UpdateStatus = "已是最新版本 " + result.CurrentVersion;
                _releaseUrl = HubInfo.ReleasesUrl;
                SelfUpdateStatus = string.Empty;
                SetUpdateAvailability(false, string.Empty, notify: false);
            }
            RefreshUpdateCommands();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Net.Http.HttpRequestException or TaskCanceledException or TimeoutException)
        {
            UpdateStatus = "检查更新失败: " + ex.Message;
            AppLog.Warn("检查更新失败: " + ex.Message);
        }
        finally
        {
            UpdateChecking = false;
        }
    }

    private void RefreshUpdateCommands()
    {
        OnPropertyChanged(nameof(CanInstallUpdate));
        InstallUpdateCommand.NotifyCanExecuteChanged();
    }

    private void SetUpdateAvailability(bool available, string version, bool notify)
    {
        version ??= string.Empty;
        if (available && version.Length > 0) version = VersionComparer.Normalize(version);
        bool changed = _hasUpdate != available || !string.Equals(_latestVersion, version, StringComparison.Ordinal);
        _hasUpdate = available;
        _latestVersion = version;
        _updateBadgeText = available && version.Length > 0 ? "发现新版本 v" + version : string.Empty;
        if (changed)
        {
            OnPropertyChanged(nameof(HasUpdate));
            OnPropertyChanged(nameof(UpdateBadgeText));
            OnPropertyChanged(nameof(LatestVersion));
            UpdateAvailableChanged?.Invoke(available, version);
            RefreshUpdateCommands();
        }
        if (notify && available && version.Length > 0 &&
            !string.Equals(_notifiedVersion, version, StringComparison.OrdinalIgnoreCase))
        {
            _notifiedVersion = version;
            UpdateNotificationRequested?.Invoke(version);
        }
    }

    private void SavePreferences(Action<DesktopUserSettings> mutate)
    {
        try
        {
            DesktopUserSettings settings = _store.Load();
            mutate(settings);
            _store.Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            UpdateStatus = "保存设置失败: " + ex.Message;
            AppLog.Error("保存设置失败", ex);
        }
    }
}
