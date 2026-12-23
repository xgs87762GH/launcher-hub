using System;
using Avalonia.Controls;
using LauncherHub.App.ViewModels;
using LauncherHub.Core.IO;

namespace LauncherHub.App.Views;

public partial class MainWindow : Window
{
    private bool _allowClose;

    /// <summary>Delay before starting background services, used by <c>--autostart --delay N</c>.</summary>
    public int StartDelaySeconds { get; set; }

    /// <summary>False when launched with <c>--no-update</c> (used by local tests).</summary>
    public bool CheckForUpdatesOnStartup { get; set; } = true;

    public MainWindow()
    {
        InitializeComponent();
        AppTextRendering.Apply(this);
    }

    public void PrepareForExit() => _allowClose = true;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _allowClose) return;
        if (DataContext is MainWindowViewModel viewModel && viewModel.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            AppLog.Info("窗口已隐藏到托盘");
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (DataContext is MainWindowViewModel viewModel)
            _ = StartAsync(viewModel);
    }

    private async System.Threading.Tasks.Task StartAsync(MainWindowViewModel viewModel)
    {
        try
        {
            if (StartDelaySeconds > 0)
                await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(StartDelaySeconds));
            await viewModel.StartAsync(CheckForUpdatesOnStartup);
        }
        catch (Exception ex)
        {
            AppLog.Error("启动后台任务失败", ex);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
            viewModel.Shutdown();
        AppLog.Info("主窗口已关闭");
        base.OnClosed(e);
    }
}
