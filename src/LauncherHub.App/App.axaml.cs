using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using LauncherHub.App.ViewModels;
using LauncherHub.App.Views;
using LauncherHub.Core.IO;

namespace LauncherHub.App;

public partial class App : Application, IDisposable
{
    private TrayIcon? _tray;

    public void Dispose()
    {
        _tray?.Dispose();
        _tray = null;
        GC.SuppressFinalize(this);
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                AppLog.Error("UI 未处理异常", e.Exception);
                e.Handled = true;
            };
            try
            {
                MainWindowViewModel viewModel = AppComposition.CreateMainViewModel();
                AppLaunchOptions options = AppLaunchOptions.Current;
                MainWindow window = new()
                {
                    DataContext = viewModel,
                    StartDelaySeconds = options.AutoStart ? options.DelaySeconds : 0,
                    CheckForUpdatesOnStartup = !options.NoUpdate,
                };
                desktop.MainWindow = window;
                desktop.Exit += (_, _) =>
                {
                    AppLog.Info("桌面会话结束");
                    Dispose();
                };
                try
                {
                    InstallTray(desktop, window, viewModel);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("托盘初始化失败: " + ex.Message);
                }
                viewModel.Settings.UpdateRestartRequested += () =>
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        AppLog.Info("收到自更新重启请求，准备退出以完成文件替换");
                        window.PrepareForExit();
                        desktop.Shutdown();
                    });
                };
                AppLog.Info("主窗口初始化完成");
            }
            catch (Exception ex)
            {
                AppLog.Error("初始化主窗口失败", ex);
                throw;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void InstallTray(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window, MainWindowViewModel viewModel)
    {
        _tray = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://LauncherHub/Assets/hub.ico"))),
            ToolTipText = "Launcher Hub",
            Menu = BuildTrayMenu(desktop, window, viewModel),
            IsVisible = true,
        };
        _tray.Clicked += (_, _) => ShowMainWindow(window);
        TrayIcon.SetIcons(this, new TrayIcons { _tray });
        viewModel.UpdateNotificationRequested += version =>
        {
            _tray.ToolTipText = "Launcher Hub · 发现新版本 v" + version;
            AppLog.Info("托盘提示新版本 v" + version);
        };
    }

    private static NativeMenu BuildTrayMenu(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window, MainWindowViewModel viewModel)
    {
        NativeMenu menu = new()
        {
            Items =
            {
                Item("显示主窗口", () => ShowMainWindow(window)),
                Item("设置", () =>
                {
                    SelectPage(viewModel, 3);
                    ShowMainWindow(window);
                }),
                Item("检查更新", () =>
                {
                    SelectPage(viewModel, 3);
                    ShowMainWindow(window);
                    viewModel.Settings.CheckUpdateCommand.Execute(null);
                }),
                new NativeMenuItemSeparator(),
                Item("退出", () =>
                {
                    window.PrepareForExit();
                    desktop.Shutdown();
                }),
            },
        };
        return menu;
    }

    private static NativeMenuItem Item(string header, Action run)
    {
        NativeMenuItem item = new() { Header = header };
        item.Click += (_, _) => run();
        return item;
    }

    private static void SelectPage(MainWindowViewModel viewModel, int index)
    {
        if (index >= 0 && index < viewModel.NavItems.Count)
            viewModel.SelectedNavItem = viewModel.NavItems[index];
    }

    private static void ShowMainWindow(MainWindow window)
    {
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }
}
