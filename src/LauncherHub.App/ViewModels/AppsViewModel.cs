using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LauncherHub.Core.Dependencies;
using LauncherHub.Core.IO;
using LauncherHub.Core.Logs;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Probing;
using LauncherHub.Core.Processes;
using LauncherHub.Platform;

namespace LauncherHub.App.ViewModels;

public sealed partial class AppsViewModel : ViewModelBase
{
    private readonly IAppCatalog _catalog;
    private readonly IAppPaths _paths;
    private readonly IShellService _shell;
    private readonly IAppStatusProbe _probe;
    private readonly IAppCommandRunner _runner;
    private readonly List<AppItemViewModel> _allApps = new();
    private List<IssueItemViewModel> _allIssues = new();
    private string _summaryText = string.Empty;
    private string _summaryBase = string.Empty;
    private bool _hasSelection;
    private bool _hasSelectedIssues;
    private bool _hasSelectedUrl;
    private bool _hasAppsInFilter;
    private string _issuesTitle = string.Empty;
    private readonly Dictionary<string, CacheEntry> _statusCache = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _refreshCts;
    private int _refreshGeneration;
    private bool _logPolling;
    private int _logGeneration;
    private LogTailer? _logTailer;
    private string? _logSpec;
    private string? _logBaseDirectory;
    private int _logCharacterCount;
    private const int StatusCacheTtlMs = 1500;
    private const int MaxLogCharacters = 200000;
    private const int TrimLogCharacters = 100000;
    private const int MaxLogLines = 3000;
    private const int MaxLogPollLines = 200;

    private readonly record struct CacheEntry(AppStatus Status, long At);

    public AppsViewModel(
        IAppCatalog catalog,
        IAppPaths paths,
        IShellService shell,
        IAppStatusProbe probe,
        IAppCommandRunner runner)
    {
        _catalog = catalog;
        _paths = paths;
        _shell = shell;
        _probe = probe;
        _runner = runner;
        LoadSnapshot();
    }

    public ObservableCollection<AppItemViewModel> Apps { get; } = new();

    public ObservableCollection<IssueItemViewModel> SelectedIssues { get; } = new();

    public ObservableCollection<LogLineViewModel> SelectedLogLines { get; } = new();

    /// <summary>True when the live log currently contains at least one line; drives the copy button.</summary>
    public bool HasLogLines => SelectedLogLines.Count > 0;

    /// <summary>Plain text of every line currently shown in the live log.</summary>
    public string SelectedLogText => SelectedLogLines.Count == 0
        ? string.Empty
        : string.Join(Environment.NewLine, SelectedLogLines.Select(line => line.Text));

    [ObservableProperty]
    private string _logStatusText = "选择一个应用查看实时日志";

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private AppItemViewModel? _selectedApp;

    /// <summary>True when the page is rendered as a single column (list ⇄ detail) on narrow windows.</summary>
    [ObservableProperty]
    private bool _isNarrow;

    /// <summary>Narrow mode only: whether the detail pane is shown instead of the list.</summary>
    [ObservableProperty]
    private bool _isDetailOpen;

    partial void OnIsNarrowChanged(bool value) => NotifyPaneVisibility();

    partial void OnIsDetailOpenChanged(bool value) => NotifyPaneVisibility();

    public string SummaryText
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value);
    }

    public bool HasSelection
    {
        get => _hasSelection;
        private set
        {
            if (SetProperty(ref _hasSelection, value)) NotifyPaneVisibility();
        }
    }

    public bool HasSelectedIssues
    {
        get => _hasSelectedIssues;
        private set => SetProperty(ref _hasSelectedIssues, value);
    }

    public bool HasSelectedUrl
    {
        get => _hasSelectedUrl;
        private set => SetProperty(ref _hasSelectedUrl, value);
    }

    public bool HasAppsInFilter
    {
        get => _hasAppsInFilter;
        private set => SetProperty(ref _hasAppsInFilter, value);
    }

    public string IssuesTitle
    {
        get => _issuesTitle;
        private set => SetProperty(ref _issuesTitle, value);
    }

    public bool ShowEmptySelection => !IsNarrow && !HasSelection;

    /// <summary>Wide: always show the list. Narrow: show the list only while the detail is closed.</summary>
    public bool IsListPaneVisible => !IsNarrow || !IsDetailOpen;

    /// <summary>Wide: show the detail whenever something is selected. Narrow: only when opened from the list.</summary>
    public bool IsDetailPaneVisible => IsNarrow ? IsDetailOpen && HasSelection : HasSelection;

    public bool IsBackButtonVisible => IsNarrow && IsDetailOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionMessage))]
    private string _actionMessage = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    public bool HasActionMessage => ActionMessage.Length > 0;

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedAppChanged(AppItemViewModel? value) => OnSelectionChanged();

    public override Task ActivateAsync() => RefreshStatusesAsync(force: false);

    [RelayCommand]
    private async Task ReloadAsync()
    {
        LoadSnapshot();
        await RefreshStatusesAsync(force: true).ConfigureAwait(true);
    }

    public async Task ReloadAndSelectAsync(string? selectId)
    {
        LoadSnapshot();
        if (!string.IsNullOrEmpty(selectId))
        {
            AppItemViewModel? match = Apps.FirstOrDefault(app =>
                string.Equals(app.Id, selectId, StringComparison.Ordinal));
            if (match is not null) SelectedApp = match;
        }

        await RefreshStatusesAsync(force: true).ConfigureAwait(true);
    }

    private void LoadSnapshot()
    {
        string? selectedId = SelectedApp?.Id;
        _statusCache.Clear();
        _refreshCts?.Cancel();
        AppCatalogSnapshot snapshot = _catalog.Load();
        _allApps.Clear();
        foreach (AppManifest app in snapshot.Apps)
            _allApps.Add(new AppItemViewModel(app));

        _allIssues = snapshot.Issues.Select(issue => new IssueItemViewModel(issue)).ToList();
        int issueCount = snapshot.Issues.Count;
        _issueCountFromSnapshot = issueCount;
        ApplyFilter(selectedId);
    }

    private async Task RefreshStatusesAsync(bool force)
    {
        if (_allApps.Count == 0) return;
        int generation = ++_refreshGeneration;
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        using CancellationTokenSource cts = new();
        _refreshCts = cts;
        try
        {
            await Task.WhenAll(_allApps.Select(item => ProbeItemAsync(item, force, cts.Token))).ConfigureAwait(true);
            if (generation == _refreshGeneration) UpdateSummary();
        }
        catch (OperationCanceledException)
        {
            // A newer refresh or reload superseded this one; keep the newer results.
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

    private void UpdateSummary()
    {
        int running = _allApps.Count(app => app.IsRunning);
        int stopped = _allApps.Count(app => app.IsStopped);
        SummaryText = _summaryBase + "  ·  运行 " + running + "  ·  已停止 " + stopped;
    }

    private int _issueCountFromSnapshot;

    private void ApplyFilter(string? preserveId = null)
    {
        string query = SearchText.Trim();
        string? selectedId = preserveId ?? SelectedApp?.Id;
        List<AppItemViewModel> filtered = _allApps.Where(app => Matches(app, query)).ToList();

        SelectedApp = null;
        Apps.Clear();
        foreach (AppItemViewModel app in filtered)
            Apps.Add(app);

        HasAppsInFilter = Apps.Count > 0;
        int totalGroups = _allApps.Select(app => app.Group).Distinct(StringComparer.Ordinal).Count();
        _summaryBase = query.Length == 0
            ? _allApps.Count + " 个项目  ·  " + totalGroups + " 个分组  ·  " + _issueCountFromSnapshot + " 条清单提示"
            : "匹配 " + Apps.Count + " / " + _allApps.Count + " 个项目";
        UpdateSummary();

        AppItemViewModel? next = null;
        if (!string.IsNullOrEmpty(selectedId))
            next = Apps.FirstOrDefault(app => string.Equals(app.Id, selectedId, StringComparison.Ordinal));
        next ??= Apps.FirstOrDefault();
        SelectedApp = next;
    }

    private static bool Matches(AppItemViewModel app, string query)
    {
        if (query.Length == 0) return true;
        return app.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               app.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               app.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
               app.Description.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void OnSelectionChanged()
    {
        HasSelection = SelectedApp is not null;
        if (SelectedApp is null) IsDetailOpen = false;
        NotifyPaneVisibility();
        HasSelectedUrl = SelectedApp?.HasHomeUrl ?? false;
        SelectedIssues.Clear();
        if (SelectedApp is not null)
        {
            string path = SelectedApp.ManifestPath;
            foreach (IssueItemViewModel issue in _allIssues)
            {
                if (string.Equals(issue.ManifestPath, path, StringComparison.OrdinalIgnoreCase))
                    SelectedIssues.Add(issue);
            }
        }

        HasSelectedIssues = SelectedIssues.Count > 0;
        IssuesTitle = "清单问题  ·  " + SelectedIssues.Count;
        BeginLogForSelection();
    }

    private void BeginLogForSelection()
    {
        int generation = ++_logGeneration;
        _logTailer = null;
        _logSpec = null;
        _logBaseDirectory = null;
        ClearLogLines();

        AppItemViewModel? selected = SelectedApp;
        if (selected is null)
        {
            LogStatusText = "选择一个应用查看实时日志";
            return;
        }

        string? spec = selected.Manifest.Run.Log;
        if (string.IsNullOrWhiteSpace(spec))
        {
            LogStatusText = "该项目没有配置 run.log";
            return;
        }

        _logSpec = spec;
        _logBaseDirectory = selected.Manifest.EffectiveDirectory;
        LogStatusText = "等待日志文件生成…";
        _ = OpenLogAsync(generation);
    }

    private async Task OpenLogAsync(int generation)
    {
        string? spec = _logSpec;
        string? baseDirectory = _logBaseDirectory;
        if (spec is null || baseDirectory is null) return;
        try
        {
            string? path = await Task.Run(() => LogTailer.Resolve(spec, baseDirectory)).ConfigureAwait(true);
            if (generation != _logGeneration || path is null) return;
            if (_logTailer is not null &&
                string.Equals(path, _logTailer.FilePath, StringComparison.OrdinalIgnoreCase)) return;

            LogTailer tailer = new(path);
            List<string> initial = await Task.Run(() => tailer.Tail(200)).ConfigureAwait(true);
            if (generation != _logGeneration) return;
            _logTailer = tailer;
            ClearLogLines();
            AppendLogLines(initial);
            LogStatusText = tailer.FilePath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (generation == _logGeneration) LogStatusText = "读取日志失败: " + ex.Message;
        }
    }

    /// <summary>Polls the selected app's log file off the UI thread; the view calls this from a timer.</summary>
    public async Task TickLogAsync()
    {
        if (_logSpec is null || _logPolling) return;
        int generation = _logGeneration;
        LogTailer? tailer = _logTailer;
        if (tailer is null)
        {
            await OpenLogAsync(generation).ConfigureAwait(true);
            return;
        }

        _logPolling = true;
        try
        {
            (List<string> lines, bool reset) = await Task.Run(() =>
            {
                List<string> read = tailer.ReadNew(MaxLogPollLines);
                return (read, tailer.LastReadReset);
            }).ConfigureAwait(true);
            if (generation != _logGeneration || !ReferenceEquals(tailer, _logTailer)) return;
            if (reset) ClearLogLines();
            if (lines.Count > 0) AppendLogLines(lines);
            LogStatusText = tailer.FilePath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (generation == _logGeneration) LogStatusText = "读取日志失败: " + ex.Message;
        }
        finally
        {
            _logPolling = false;
        }
    }

    private void ClearLogLines()
    {
        SelectedLogLines.Clear();
        _logCharacterCount = 0;
        NotifyLogTextChanged();
    }

    private void AppendLogLines(IEnumerable<string> lines)
    {
        foreach (string line in lines)
        {
            SelectedLogLines.Add(new LogLineViewModel(line, LogText.Classify(line)));
            _logCharacterCount += line.Length + 1;
        }
        if (_logCharacterCount > MaxLogCharacters || SelectedLogLines.Count > MaxLogLines)
        {
            while (SelectedLogLines.Count > 0 &&
                   (_logCharacterCount > TrimLogCharacters || SelectedLogLines.Count > MaxLogLines))
            {
                _logCharacterCount -= SelectedLogLines[0].Text.Length + 1;
                SelectedLogLines.RemoveAt(0);
            }
        }
        NotifyLogTextChanged();
    }

    private void NotifyLogTextChanged()
    {
        OnPropertyChanged(nameof(HasLogLines));
        OnPropertyChanged(nameof(SelectedLogText));
    }

    private void NotifyPaneVisibility()
    {
        OnPropertyChanged(nameof(IsListPaneVisible));
        OnPropertyChanged(nameof(IsDetailPaneVisible));
        OnPropertyChanged(nameof(ShowEmptySelection));
        OnPropertyChanged(nameof(IsBackButtonVisible));
    }

    /// <summary>Narrow mode: open the detail pane for the selected app.</summary>
    [RelayCommand]
    private void OpenDetail()
    {
        if (SelectedApp is not null) IsDetailOpen = true;
    }

    /// <summary>Narrow mode: go back from the detail pane to the list.</summary>
    [RelayCommand]
    private void CloseDetail()
    {
        IsDetailOpen = false;
    }

    [RelayCommand]
    private Task StartSelectedAsync() => RunCommandAsync("启动", (app, ct) => _runner.StartAsync(app, cancellationToken: ct));

    [RelayCommand]
    private Task StopSelectedAsync() => RunCommandAsync("停止", (app, ct) => _runner.StopAsync(app, cancellationToken: ct));

    [RelayCommand]
    private Task RestartSelectedAsync() => RunCommandAsync("重启", (app, ct) => _runner.RestartAsync(app, cancellationToken: ct));

    [RelayCommand]
    private Task StartAllAsync() => RunBatchAsync(start: true);

    [RelayCommand]
    private Task StopAllAsync() => RunBatchAsync(start: false);

    private async Task RunBatchAsync(bool start)
    {
        if (IsBusy || _allApps.Count == 0) return;
        IsBusy = true;
        string prefix = start ? "全部启动" : "全部停止";
        DependencyPlan plan = DependencyPlanner.Build(_allApps.Select(app => app.Manifest));
        Dictionary<string, AppItemViewModel> byId = _allApps.ToDictionary(app => app.Id, StringComparer.Ordinal);
        int done = 0;
        int failed = 0;
        int skipped = 0;
        try
        {
            foreach (AppManifest manifest in start ? plan.StartOrder : plan.StopOrder)
            {
                if (!byId.TryGetValue(manifest.Id, out AppItemViewModel? item)) continue;
                if (start && (item.IsRunning || item.IsDegraded))
                {
                    skipped++;
                    continue;
                }
                if (!start && item.IsStopped)
                {
                    skipped++;
                    continue;
                }
                ActionMessage = prefix + "：" + item.Name + "…";
                try
                {
                    RunResult result = start
                        ? await _runner.StartAsync(manifest, cancellationToken: CancellationToken.None).ConfigureAwait(true)
                        : await _runner.StopAsync(manifest, cancellationToken: CancellationToken.None).ConfigureAwait(true);
                    if (result.Ok) done++;
                    else failed++;
                    await ProbeItemAsync(item, force: true, CancellationToken.None).ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                                               HttpRequestException or TimeoutException or OperationCanceledException)
                {
                    failed++;
                    AppLog.Error(prefix + "失败：" + item.Id, ex);
                }
            }
            UpdateSummary();
        }
        finally
        {
            string note = plan.HasIssues ? "  ·  依赖配置存在提示，已尽量按可用顺序执行" : string.Empty;
            ActionMessage = prefix + "完成：成功 " + done + " · 跳过 " + skipped + " · 失败 " + failed + note;
            AppLog.Info(ActionMessage);
            IsBusy = false;
        }
    }

    private async Task RunCommandAsync(string label, Func<AppManifest, CancellationToken, Task<RunResult>> action)
    {
        AppItemViewModel? selected = SelectedApp;
        if (selected is null || IsBusy) return;
        IsBusy = true;
        ActionMessage = "正在" + label + "…";
        try
        {
            RunResult result = await action(selected.Manifest, CancellationToken.None).ConfigureAwait(true);
            ActionMessage = result.Ok
                ? label + "：" + result.Message
                : label + "失败：" + result.Message;
            if (result.Ok) AppLog.Info(label + " " + selected.Id + "：" + result.Message);
            else AppLog.Warn(label + "失败 " + selected.Id + "：" + result.Message);
            await Task.Delay(400).ConfigureAwait(true);
            await ProbeItemAsync(selected, force: true, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                                       HttpRequestException or TimeoutException or OperationCanceledException)
        {
            ActionMessage = label + "失败：" + ex.Message;
            AppLog.Error(label + "失败 " + selected.Id, ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenAppsDirectory()
    {
        _paths.EnsureDirectory(_paths.AppsDirectory);
        _shell.OpenDirectory(_paths.AppsDirectory);
    }

    [RelayCommand]
    private void OpenSelectedDirectory()
    {
        if (SelectedApp is null) return;
        _shell.OpenDirectory(SelectedApp.WorkingDirectory);
    }

    [RelayCommand]
    private void OpenSelectedUrl()
    {
        if (SelectedApp is null || !SelectedApp.HasHomeUrl) return;
        _shell.OpenUrl(SelectedApp.HomeUrl);
    }
}
