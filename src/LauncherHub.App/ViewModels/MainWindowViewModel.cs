using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using LauncherHub.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LauncherHub.Core;
using LauncherHub.Core.IO;

namespace LauncherHub.App.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase, IDisposable
{
    private readonly SettingsViewModel _settings;
    private readonly AutomationRuntime _automationRuntime;
    private readonly AppsViewModel _apps;
    private readonly RegistrationCoordinator? _registration;
    private CancellationTokenSource? _updateLoop;
    private bool _shutdown;
    private string _autoStartText;
    private NavItem _selectedNavItem;

    public MainWindowViewModel(
        DashboardViewModel dashboard,
        AppsViewModel apps,
        AutomationViewModel automation,
        SettingsViewModel settings,
        AutomationRuntime automationRuntime,
        RegistrationCoordinator? registration = null)
    {
        _settings = settings;
        _automationRuntime = automationRuntime;
        _apps = apps;
        _registration = registration;
        NavItems = new List<NavItem>
        {
            new("仪表盘", dashboard, StreamGeometry.Parse("M3 13h8V3H3v10zm0 8h8v-6H3v6zm10 0h8V11h-8v10zm0-18v6h8V3h-8z")),
            new("应用", apps, StreamGeometry.Parse("M4 4h7v7H4V4zm9 0h7v7h-7V4zM4 13h7v7H4v-7zm9 0h7v7h-7v-7z")),
            new("自动化", automation, StreamGeometry.Parse("M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm1 17h-2v-6h2v6zm0-8h-2V7h2v2z")),
            new("设置", settings, StreamGeometry.Parse("M3 17v2h6v-2H3zM3 5v2h10V5H3zm10 16v-2h8v-2h-8v-2h-2v6h2zM7 9v2H3v2h4v2h2V9H7zm14 4v-2H11v2h10zm-6-4h2V7h4V5h-4V3h-2v6z")),
        };
        _selectedNavItem = NavItems[0];
        _autoStartText = ComputeAutoStartText();
        settings.AutoStartChanged += () => AutoStartText = ComputeAutoStartText();
        settings.UpdateAvailableChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasUpdate));
            OnPropertyChanged(nameof(UpdateBadgeText));
        };
        settings.UpdateNotificationRequested += version => UpdateNotificationRequested?.Invoke(version);
    }

    public event Action<string>? UpdateNotificationRequested;

    public IReadOnlyList<NavItem> NavItems { get; }

    public SettingsViewModel Settings => _settings;

    public AppsViewModel AppsPage => _apps;

    public RegistrationCoordinator? Registration => _registration;

    public bool HasUpdate => _settings.HasUpdate;

    public string UpdateBadgeText => _settings.UpdateBadgeText;

    public bool MinimizeToTrayOnClose => _settings.MinimizeToTrayOnClose;

    public NavItem SelectedNavItem
    {
        get => _selectedNavItem;
        set
        {
            if (SetProperty(ref _selectedNavItem, value))
            {
                OnPropertyChanged(nameof(CurrentPage));
                _ = value.Page.ActivateSafeAsync();
            }
        }
    }

    public ViewModelBase CurrentPage => _selectedNavItem.Page;

    public Task StartAsync(bool checkForUpdates = true)
    {
        _automationRuntime.Start();
        Task activation = _selectedNavItem.Page.ActivateSafeAsync();
        if (checkForUpdates)
        {
            _ = _settings.CheckForUpdatesOnStartupAsync();
            _updateLoop?.Cancel();
            _updateLoop = new CancellationTokenSource();
            _ = RunUpdateLoopAsync(_updateLoop.Token);
        }
        return activation;
    }

    private async Task RunUpdateLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // Keep the Avalonia UI synchronization context: the settings view model
                // raises bound-property notifications and restarts from the UI thread.
                await Task.Delay(TimeSpan.FromHours(6), cancellationToken);
                if (cancellationToken.IsCancellationRequested) return;
                await _settings.CheckForUpdatesOnStartupAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Net.Http.HttpRequestException or TaskCanceledException or TimeoutException)
        {
            AppLog.Warn("后台更新检查失败: " + ex.Message);
        }
    }

    [RelayCommand]
    private void OpenUpdatePage()
    {
        SelectedNavItem = NavItems[3];
    }

    public void Shutdown()
    {
        if (_shutdown) return;
        _shutdown = true;
        CancellationTokenSource? loop = _updateLoop;
        _updateLoop = null;
        if (loop is not null)
        {
            try { loop.Cancel(); } catch (ObjectDisposedException) { }
            loop.Dispose();
        }
        _automationRuntime.Dispose();
    }

    public void Dispose()
    {
        Shutdown();
        GC.SuppressFinalize(this);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Bound by the UI.")]
    public string VersionText => "v" + HubInfo.Version;

    public string AutoStartText
    {
        get => _autoStartText;
        private set => SetProperty(ref _autoStartText, value);
    }

    private string ComputeAutoStartText()
    {
        if (!_settings.AutoStartSupported) return "开机自启 · 当前平台暂不支持";
        return _settings.AutoStartEnabled ? "开机自启 · 已开启" : "开机自启 · 已关闭";
    }
}
