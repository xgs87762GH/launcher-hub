using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LauncherHub.App.ViewModels;
using LauncherHub.Core.IO;
using LauncherHub.Core.Registration;

namespace LauncherHub.App.Views;

public partial class MainWindow : Window
{
    private const double CompactBreakpoint = 1180;
    private const double NarrowBreakpoint = 860;

    private bool _allowClose;
    private bool _dropBusy;
    private bool _layoutReady;
    private bool _compactLayout;
    private bool _narrowLayout;

    /// <summary>Delay before starting background services, used by <c>--autostart --delay N</c>.</summary>
    public int StartDelaySeconds { get; set; }

    /// <summary>False when launched with <c>--no-update</c> (used by local tests).</summary>
    public bool CheckForUpdatesOnStartup { get; set; } = true;

    public MainWindow()
    {
        InitializeComponent();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnDragOver, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
        AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty || change.Property == DataContextProperty)
            ApplyResponsiveLayout();
    }

    /// <summary>
    /// Adapts the shell to three width bands (Aurora layout): full rail (&gt; 1180),
    /// compact icon rail (&lt;= 1180) and bottom navigation (&lt;= 860).
    /// </summary>
    private void ApplyResponsiveLayout()
    {
        double width = Bounds.Width > 0 ? Bounds.Width : Width;
        if (double.IsNaN(width) || width <= 0) return;
        bool narrow = width <= NarrowBreakpoint;
        bool compact = !narrow && width <= CompactBreakpoint;
        if (_layoutReady && narrow == _narrowLayout && compact == _compactLayout) return;
        _layoutReady = true;
        _narrowLayout = narrow;
        _compactLayout = compact;

        Root.ColumnDefinitions = narrow
            ? new ColumnDefinitions("*")
            : new ColumnDefinitions(compact ? "76,*" : "236,*");
        Rail.IsVisible = !narrow;
        BottomNav.IsVisible = narrow;
        Grid.SetColumn(PageHost, narrow ? 0 : 1);
        Grid.SetColumn(BottomNav, 0);
        Grid.SetColumnSpan(BottomNav, narrow ? 1 : 2);

        BrandText.IsVisible = !compact;
        NavLabel.IsVisible = !compact;
        AutoStartChip.IsVisible = !compact;
        RailVersion.IsVisible = !compact;
        UpdateBadgeWide.IsVisible = !compact;
        UpdateBadgeCompact.IsVisible = compact;
        BrandRow.HorizontalAlignment = compact ? Avalonia.Layout.HorizontalAlignment.Center : Avalonia.Layout.HorizontalAlignment.Left;
        Rail.Padding = compact ? new Thickness(10, 20, 10, 16) : new Thickness(14, 20, 14, 16);
        if (compact) NavList.Classes.Add("compact");
        else NavList.Classes.Remove("compact");
    }

    private static List<string> GetDroppedPaths(DragEventArgs e)
    {
        List<string> paths = new();
        try
        {
            IReadOnlyList<IStorageItem>? files = e.DataTransfer?.TryGetFiles();
            if (files is null) return paths;
            foreach (IStorageItem item in files)
            {
                string? local = item.TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(local)) paths.Add(local);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("读取拖入内容失败: " + ex.Message);
        }
        return paths;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (_dropBusy) return;
        List<string> paths = GetDroppedPaths(e);
        if (paths.Count == 0) return;
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        List<string> paths = GetDroppedPaths(e);
        if (paths.Count == 0) return;
        e.Handled = true;
        e.DragEffects = DragDropEffects.Copy;
        try
        {
            await ImportPathsAsync(paths);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Error("处理拖入内容失败", ex);
        }
    }

    /// <summary>Shared page import flow used by drag-and-drop and the file picker button.</summary>
    internal async Task<bool> ImportPathsAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || _dropBusy) return false;
        if (DataContext is not MainWindowViewModel viewModel || viewModel.Registration is null)
        {
            AppLog.Warn("导入不可用：未配置注册服务");
            return false;
        }

        _dropBusy = true;
        try
        {
            AppLog.Info("导入预览 " + paths.Count + " 项");
            List<RegisterResult> results = await viewModel.Registration.PreviewAsync(paths);
            int importable = results.Count(result => !result.Fatal);
            if (importable == 0)
            {
                string reason = results.FirstOrDefault(result => !string.IsNullOrWhiteSpace(result.Reason))?.Reason ?? "无法识别";
                AppLog.Warn("导入没有可注册项目: " + reason);
                viewModel.AppsPage.ActionMessage = "无法识别导入内容：" + reason;
                viewModel.SelectedNavItem = viewModel.NavItems[1];
                return false;
            }

            RegistrationPreviewWindow preview = new(results);
            if (!await preview.ShowDialog<bool>(this)) return false;
            List<RegisterResult> committed = await viewModel.Registration.CommitAsync(preview.SelectedPaths, preview.Overwrite);
            List<RegisterResult> saved = committed.Where(result => result.Registered).ToList();
            string? firstId = saved.FirstOrDefault()?.Id;
            if (firstId is not null)
            {
                viewModel.SelectedNavItem = viewModel.NavItems[1];
                await viewModel.AppsPage.ReloadAndSelectAsync(firstId);
            }
            int failed = committed.Count(result => result.Fatal || (!result.Registered && !result.Skipped));
            string message = "已导入 " + saved.Count + " 项" + (failed > 0 ? "，失败 " + failed + " 项" : string.Empty);
            viewModel.AppsPage.ActionMessage = message;
            AppLog.Info(message);
            return saved.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            viewModel.AppsPage.ActionMessage = "导入失败：" + ex.Message;
            AppLog.Error("导入失败", ex);
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            viewModel.AppsPage.ActionMessage = "导入失败：" + ex.Message;
            AppLog.Error("导入失败", ex);
            return false;
        }
        finally
        {
            _dropBusy = false;
        }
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

    private async Task StartAsync(MainWindowViewModel viewModel)
    {
        try
        {
            if (StartDelaySeconds > 0)
                await Task.Delay(TimeSpan.FromSeconds(StartDelaySeconds));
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
