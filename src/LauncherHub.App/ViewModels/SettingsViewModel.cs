using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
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
    private ThemeChoice _selectedTheme;
    private bool _autoStartEnabled;
    private string _autoStartStatus = string.Empty;
    private string _updateStatus = "尚未检查更新";
    private bool _updateChecking;
    private string _releaseUrl = HubInfo.ReleasesUrl;
    private bool _minimizeToTrayOnClose;
    private bool _checkUpdateOnStartup;
    private bool _notifyOnUpdate;
    private string _updateFeed = string.Empty;
    private bool _hasUpdate;
    private string _updateBadgeText = string.Empty;
    private string _latestVersion = string.Empty;
    private string _notifiedVersion = string.Empty;

    public SettingsViewModel(
        IAppPaths paths,
        IPlatformInfo platform,
        IAutoStartService autoStart,
        IShellService shell,
        UserSettingsStore store,
        Action<string> applyTheme)
    {
        _paths = paths;
        _platform = platform;
        _autoStart = autoStart;
        _shell = shell;
        _store = store;
        _applyTheme = applyTheme;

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
        private set => SetProperty(ref _updateChecking, value);
    }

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
                CachePath = UpdateStore.ResolveCachePath(_paths.StateDirectory),
                CurrentVersion = HubInfo.Version,
            };
            using UpdateService service = new();
            UpdateCheckResult result = await service.CheckAsync(options, force: manual).ConfigureAwait(true);
            if (!result.Ok)
            {
                UpdateStatus = "检查更新失败: " + result.Error;
                AppLog.Warn("检查更新失败: " + result.Error);
            }
            else if (result.HasUpdate)
            {
                UpdateStatus = "发现新版本 " + result.LatestVersion + "（当前 " + result.CurrentVersion + "）";
                _releaseUrl = string.IsNullOrWhiteSpace(result.Url) ? HubInfo.ReleasesUrl : result.Url!;
                AppLog.Info("发现新版本 " + result.LatestVersion);
                SetUpdateAvailability(true, result.LatestVersion ?? string.Empty, notify: settings.NotifyOnUpdate);
            }
            else
            {
                UpdateStatus = "已是最新版本 " + result.CurrentVersion;
                _releaseUrl = HubInfo.ReleasesUrl;
                SetUpdateAvailability(false, string.Empty, notify: false);
            }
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

    private void SetUpdateAvailability(bool available, string version, bool notify)
    {
        version ??= string.Empty;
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
