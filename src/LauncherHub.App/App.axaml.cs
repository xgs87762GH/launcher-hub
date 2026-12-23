using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using LauncherHub.App.ViewModels;
using LauncherHub.App.Views;
using LauncherHub.Core.IO;

namespace LauncherHub.App;

/// <summary>
/// Applies high-DPI text rendering quality settings to every top-level window. Windows subpixel
/// antialiasing adds coloured fringes to the small Chinese UI glyphs at 125–200% scaling, so the
/// UI uses grayscale antialiasing while keeping Avalonia's platform hinting defaults.
/// </summary>
internal static class AppTextRendering
{
    public static void Apply(Window window)
    {
        var options = new TextOptions
        {
            TextRenderingMode = TextRenderingMode.Antialias,
            TextHintingMode = TextHintingMode.Unspecified,
            BaselinePixelAlignment = BaselinePixelAlignment.Unspecified,
        };
        TextOptions.SetTextOptions(window, options);
        // TextOptions is not a styled/inherited property on Avalonia 12: push to every visual
        // once the window has built its visual tree so all TextBlocks pick it up.
        window.Opened += (_, _) => ApplyToTree(window, options);
    }

    private static void ApplyToTree(Visual root, TextOptions options)
    {
        TextOptions.SetTextOptions(root, options);
        foreach (var child in Avalonia.VisualTree.VisualExtensions.GetVisualChildren(root))
            ApplyToTree(child, options);
    }
}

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
                InstallTray(desktop, window, viewModel);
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
