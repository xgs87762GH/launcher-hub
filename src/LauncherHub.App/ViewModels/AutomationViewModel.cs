using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LauncherHub.Core;
using LauncherHub.Core.Automation;
using LauncherHub.Core.IO;
using LauncherHub.Core.Manifests;
using LauncherHub.Platform;

namespace LauncherHub.App.ViewModels;

public sealed partial class AutomationViewModel : ViewModelBase
{
    private readonly string _stateDirectory;
    private readonly IShellService _shell;
    private readonly AutomationRuntime _runtime;
    private readonly IAppCatalog _catalog;
    private bool _hasRules;
    private bool _hasScenes;
    private bool _hasError;
    private string _stateText = string.Empty;
    private string _pausedText = string.Empty;
    private string _errorText = string.Empty;
    private string _subtitle = string.Empty;
    private string _engineText = string.Empty;
    private string _actionMessage = string.Empty;
    private bool _isBusy;

    public AutomationViewModel(IAppPaths paths, IShellService shell, AutomationRuntime runtime,
        IAppCatalog catalog)
    {
        _stateDirectory = paths.StateDirectory;
        _shell = shell;
        _runtime = runtime;
        _catalog = catalog;
        _runtime.Changed += OnRuntimeChanged;
        Reload();
    }

    /// <summary>Returns a detached copy for the editor dialog; runtime config is never handed out.</summary>
    public AutomationConfig CurrentConfig() => _runtime.CopyConfiguration();

    public IReadOnlyList<AppManifest> LoadApps() => _catalog.Load().Apps;

    public string ConfigPath => Path.Combine(_stateDirectory, "automation.json");

    public ObservableCollection<AutomationItemSummary> Rules { get; } = new();

    public ObservableCollection<AutomationItemSummary> Scenes { get; } = new();

    public bool HasRules
    {
        get => _hasRules;
        private set => SetProperty(ref _hasRules, value);
    }

    public bool HasScenes
    {
        get => _hasScenes;
        private set => SetProperty(ref _hasScenes, value);
    }

    public bool HasError
    {
        get => _hasError;
        private set => SetProperty(ref _hasError, value);
    }

    public string StateText
    {
        get => _stateText;
        private set
        {
            if (!SetProperty(ref _stateText, value)) return;
            OnPropertyChanged(nameof(IsEnabledState));
            OnPropertyChanged(nameof(IsPausedState));
            OnPropertyChanged(nameof(IsDisabledState));
        }
    }

    public bool IsEnabledState => StateText == "已启用";

    public bool IsPausedState => StateText == "已暂停";

    public bool IsDisabledState => StateText == "已停用";

    public string PausedText
    {
        get => _pausedText;
        private set => SetProperty(ref _pausedText, value);
    }

    public string ErrorText
    {
        get => _errorText;
        private set => SetProperty(ref _errorText, value);
    }

    public string Subtitle
    {
        get => _subtitle;
        private set => SetProperty(ref _subtitle, value);
    }

    public string EngineText
    {
        get => _engineText;
        private set => SetProperty(ref _engineText, value);
    }

    public string ActionMessage
    {
        get => _actionMessage;
        private set
        {
            if (SetProperty(ref _actionMessage, value))
                OnPropertyChanged(nameof(HasActionMessage));
        }
    }

    public bool HasActionMessage => !string.IsNullOrEmpty(_actionMessage);

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public override Task ActivateAsync()
    {
        Reload();
        return Task.CompletedTask;
    }

    private void OnRuntimeChanged()
    {
        // Timer callbacks arrive on a worker thread; only refresh when the page is read later.
    }

    [RelayCommand]
    private void Reload()
    {
        AutomationConfigSnapshot snapshot = _runtime.Snapshot();
        Rules.Clear();
        foreach (AutomationRuleInfo rule in snapshot.Rules)
        {
            Rules.Add(new AutomationItemSummary(rule.Id, rule.Name, rule.Enabled, rule.Trigger, rule.Targets,
                rule.Action));
        }
        Scenes.Clear();
        foreach (AutomationSceneInfo scene in snapshot.Scenes)
        {
            Scenes.Add(new AutomationItemSummary(scene.Id, scene.Name, scene.Enabled, "手动", scene.Targets, "场景"));
        }

        HasRules = Rules.Count > 0;
        HasScenes = Scenes.Count > 0;
        AutomationSummary summary = AutomationSummary.Load(ConfigPath);
        HasError = snapshot.Issues.Count > 0 || summary.Error is not null;
        ErrorText = summary.Error ?? (snapshot.Issues.Count > 0 ? AutomationStoreText(snapshot) : string.Empty);
        StateText = !snapshot.Enabled ? "已停用" : snapshot.PausedUntil is null ? "已启用" : "已暂停";
        PausedText = snapshot.PausedUntil is null ? "未设置暂停" : "暂停至 " + snapshot.PausedUntil;
        EngineText = _runtime.IsStarted ? "自动化引擎运行中" : "自动化引擎未启动";
        Subtitle = summary.Exists
            ? "配置来自 " + ConfigPath
            : "还没有自动化配置  ·  " + ConfigPath;
    }

    private static string AutomationStoreText(AutomationConfigSnapshot snapshot)
    {
        System.Text.StringBuilder builder = new();
        foreach (AutomationIssue issue in snapshot.Issues)
        {
            if (builder.Length > 0) builder.AppendLine();
            builder.Append(issue.Severity == IssueSeverity.Error ? "错误: " : "提示: ");
            builder.Append(issue.Message);
        }
        return builder.ToString();
    }

    [RelayCommand]
    private async Task ToggleEnabledAsync()
    {
        await RunWithMessageAsync(async () =>
        {
            await _runtime.SetEnabledAsync(!_runtime.Enabled).ConfigureAwait(true);
            Reload();
            return _runtime.Enabled ? "自动化已启用" : "自动化已停用";
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task PauseAsync()
    {
        await RunWithMessageAsync(async () =>
        {
            await _runtime.PauseAsync(TimeSpan.FromHours(1)).ConfigureAwait(true);
            Reload();
            return "已暂停 1 小时";
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ResumeAsync()
    {
        await RunWithMessageAsync(async () =>
        {
            await _runtime.ResumeAsync().ConfigureAwait(true);
            Reload();
            return "已恢复自动化";
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RunRuleAsync(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        await RunWithMessageAsync(async () =>
        {
            AutomationRunResult result = await _runtime.RunRuleAsync(id).ConfigureAwait(true);
            Reload();
            return result.Detail;
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RunSceneAsync(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        await RunWithMessageAsync(async () =>
        {
            AutomationRunResult result = await _runtime.RunSceneAsync(id).ConfigureAwait(true);
            Reload();
            return result.Detail;
        }).ConfigureAwait(true);
    }

    public async Task<bool> SaveRuleAsync(AutomationRule rule)
    {
        bool ok = false;
        await RunWithMessageAsync(async () =>
        {
            AutomationRunResult result = await _runtime.SaveRuleAsync(rule).ConfigureAwait(true);
            ok = result.Ok;
            Reload();
            return result.Detail;
        }).ConfigureAwait(true);
        return ok;
    }

    public async Task<bool> DeleteRuleAsync(string id)
    {
        bool ok = false;
        await RunWithMessageAsync(async () =>
        {
            AutomationRunResult result = await _runtime.DeleteRuleAsync(id).ConfigureAwait(true);
            ok = result.Ok;
            Reload();
            return result.Detail;
        }).ConfigureAwait(true);
        return ok;
    }

    public async Task<bool> SaveSceneAsync(AutomationScene scene)
    {
        bool ok = false;
        await RunWithMessageAsync(async () =>
        {
            AutomationRunResult result = await _runtime.SaveSceneAsync(scene).ConfigureAwait(true);
            ok = result.Ok;
            Reload();
            return result.Detail;
        }).ConfigureAwait(true);
        return ok;
    }

    public async Task<bool> DeleteSceneAsync(string id)
    {
        bool ok = false;
        await RunWithMessageAsync(async () =>
        {
            AutomationRunResult result = await _runtime.DeleteSceneAsync(id).ConfigureAwait(true);
            ok = result.Ok;
            Reload();
            return result.Detail;
        }).ConfigureAwait(true);
        return ok;
    }

    private async Task RunWithMessageAsync(Func<Task<string>> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            ActionMessage = await action().ConfigureAwait(true);
            AppLog.Info("自动化: " + ActionMessage);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ActionMessage = "操作失败: " + ex.Message;
            AppLog.Error("自动化操作失败: " + ex.Message, ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenConfigDirectory()
    {
        Directory.CreateDirectory(_stateDirectory);
        _shell.OpenDirectory(_stateDirectory);
    }
}
