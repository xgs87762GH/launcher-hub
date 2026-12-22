using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Probing;
using LauncherHub.Platform;

namespace LauncherHub.App.ViewModels;

public sealed partial class DashboardViewModel : ViewModelBase
{
    private readonly IAppCatalog _catalog;
    private readonly IAppPaths _paths;
    private readonly IShellService _shell;
    private readonly IAutoStartService _autoStart;
    private readonly IPlatformInfo _platform;
    private readonly IAppStatusProbe _probe;
    private string _subtitle = string.Empty;
    private bool _hasApps;
    private bool _hasIssues;
    private string _issuesSummary = string.Empty;
    private string _appsMetricHint = "尚未添加清单";
    private readonly Dictionary<string, CacheEntry> _statusCache = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _refreshCts;
    private int _refreshGeneration;
    private const int StatusCacheTtlMs = 1500;

    private readonly record struct CacheEntry(AppStatus Status, long At);

    public DashboardViewModel(
        IAppCatalog catalog,
        IAppPaths paths,
        IShellService shell,
        IAutoStartService autoStart,
        IPlatformInfo platform,
        IAppStatusProbe probe)
    {
        _catalog = catalog;
        _paths = paths;
        _shell = shell;
        _autoStart = autoStart;
        _platform = platform;
        _probe = probe;
        LoadSnapshot();
    }

    public ObservableCollection<MetricItem> Metrics { get; } = new();

    public ObservableCollection<AppItemViewModel> Apps { get; } = new();

    public ObservableCollection<IssueItemViewModel> Issues { get; } = new();

    public string Subtitle
    {
        get => _subtitle;
        private set => SetProperty(ref _subtitle, value);
    }

    public bool HasApps
    {
        get => _hasApps;
        private set => SetProperty(ref _hasApps, value);
    }

    public bool HasIssues
    {
        get => _hasIssues;
        private set => SetProperty(ref _hasIssues, value);
    }

    public string IssuesSummary
    {
        get => _issuesSummary;
        private set => SetProperty(ref _issuesSummary, value);
    }

    public override Task ActivateAsync() => RefreshStatusesAsync(force: false);

    [RelayCommand]
    private async Task ReloadAsync()
    {
        LoadSnapshot();
        await RefreshStatusesAsync(force: true).ConfigureAwait(true);
    }

    private async Task RefreshStatusesAsync(bool force)
    {
        if (Apps.Count == 0) return;
        int generation = ++_refreshGeneration;
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        using CancellationTokenSource cts = new();
        _refreshCts = cts;
        try
        {
            await Task.WhenAll(Apps.Select(item => ProbeItemAsync(item, force, cts.Token))).ConfigureAwait(true);
            if (generation == _refreshGeneration) UpdateAppsMetric();
        }
        catch (OperationCanceledException)
        {
            // A newer refresh superseded this one.
        }
        finally
        {
            if (ReferenceEquals(_refreshCts, cts)) _refreshCts = null;
        }
    }

    private async Task ProbeItemAsync(AppItemViewModel item, bool force, CancellationToken cancellationToken)
    {
        if (!force && _statusCache.TryGetValue(item.Id, out CacheEntry cached) &&
            Environment.TickCount64 - cached.At < StatusCacheTtlMs)
        {
            ApplyStatus(item, cached.Status);
            return;
        }

        try
        {
            AppStatus status = await _probe.ProbeAsync(item.Manifest, cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            _statusCache[item.Id] = new CacheEntry(status, Environment.TickCount64);
            ApplyStatus(item, status);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                                       HttpRequestException or TimeoutException)
        {
            item.State = AppRunState.Unknown;
            item.StateDetail = "探测失败: " + ex.Message;
        }
    }

    private static void ApplyStatus(AppItemViewModel item, AppStatus status)
    {
        item.State = status.State;
        item.StateDetail = status.Detail;
    }

    private void UpdateAppsMetric()
    {
        string value = Apps.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        int running = Apps.Count(app => app.IsRunning);
        int stopped = Apps.Count(app => app.IsStopped);
        string hint = Apps.Count == 0
            ? _appsMetricHint
            : "运行 " + running + "  ·  已停止 " + stopped;
        if (Metrics.Count > 0)
            Metrics[0] = new MetricItem("应用", value, hint);
    }

    private void LoadSnapshot()
    {
        _statusCache.Clear();
        _refreshCts?.Cancel();
        AppCatalogSnapshot snapshot = _catalog.Load();
        Apps.Clear();
        foreach (AppManifest app in snapshot.Apps)
            Apps.Add(new AppItemViewModel(app));

        Issues.Clear();
        foreach (ManifestIssue issue in snapshot.Issues)
            Issues.Add(new IssueItemViewModel(issue));

        HasApps = Apps.Count > 0;
        HasIssues = Issues.Count > 0;
        IssuesSummary = Issues.Count == 0
            ? "所有清单都已通过校验"
            : "共 " + Issues.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 条提示或错误";

        int groups = Apps.Select(app => app.Group).Distinct(StringComparer.Ordinal).Count();
        string autoStart = !_autoStart.IsSupported
            ? "不可用"
            : (_autoStart.IsEnabled ? "已开启" : "已关闭");
        _appsMetricHint = groups == 0 ? "尚未添加清单" : groups + " 个分组";
        Metrics.Clear();
        Metrics.Add(new MetricItem("应用", Apps.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), _appsMetricHint));
        Metrics.Add(new MetricItem("清单问题", Issues.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), HasIssues ? "需要检查" : "全部正常"));
        Metrics.Add(new MetricItem("应用分组", groups.ToString(System.Globalization.CultureInfo.InvariantCulture), groups == 0 ? "尚未分组" : "按分组组织应用"));
        Metrics.Add(new MetricItem("开机自启", autoStart, _platform.OperatingSystem));

        Subtitle = _platform.OperatingSystem + "  ·  应用目录 " + _paths.AppsDirectory;
    }

    [RelayCommand]
    private void OpenAppsDirectory()
    {
        _paths.EnsureDirectory(_paths.AppsDirectory);
        _shell.OpenDirectory(_paths.AppsDirectory);
    }

    [RelayCommand]
    private void OpenDataDirectory()
    {
        _paths.EnsureDirectory(_paths.DataDirectory);
        _shell.OpenDirectory(_paths.DataDirectory);
    }
}
