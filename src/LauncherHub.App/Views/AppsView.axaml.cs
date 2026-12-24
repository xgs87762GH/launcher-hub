using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LauncherHub.App.ViewModels;
using LauncherHub.Core.IO;

namespace LauncherHub.App.Views;

public partial class AppsView : UserControl
{
    private const double NarrowBreakpoint = 900;
    private const double SingleColumnMetaBreakpoint = 620;

    private DispatcherTimer? _logTimer;
    private bool _logPollPending;
    private bool _editOpening;

    public AppsView()
    {
        InitializeComponent();
        AppList.AddHandler(PointerReleasedEvent, OnAppListPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty || change.Property == DataContextProperty)
            ApplyLayout();
    }

    /// <summary>
    /// Wide layout shows list + detail side by side; below 900px the page becomes a single
    /// column that switches between list and detail (with a back button).
    /// </summary>
    private void ApplyLayout()
    {
        if (DataContext is not AppsViewModel viewModel) return;
        double width = Bounds.Width;
        if (width <= 0) return;
        bool narrow = width < NarrowBreakpoint;
        viewModel.IsNarrow = narrow;
        if (narrow)
        {
            AppsBody.ColumnDefinitions = new ColumnDefinitions("*");
            Grid.SetColumn(ListCard, 0);
            Grid.SetColumn(DetailScroll, 0);
            Grid.SetColumn(EmptyCard, 0);
        }
        else
        {
            AppsBody.ColumnDefinitions = new ColumnDefinitions("330,16,*");
            Grid.SetColumn(ListCard, 0);
            Grid.SetColumn(DetailScroll, 2);
            Grid.SetColumn(EmptyCard, 2);
            viewModel.IsDetailOpen = false;
        }
        int metaColumns = width < SingleColumnMetaBreakpoint ? 1 : 2;
        if (MetaGrid.Columns != metaColumns) MetaGrid.Columns = metaColumns;
    }

    private void OnAppListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        if (DataContext is not AppsViewModel viewModel || !viewModel.IsNarrow || viewModel.SelectedApp is null) return;
        if (e.Source is not Visual source) return;
        if (FindListBoxItem(source) is null) return;
        viewModel.OpenDetailCommand.Execute(null);
    }

    private static ListBoxItem? FindListBoxItem(Visual source)
    {
        for (Visual? current = source; current is not null; current = current.GetVisualParent())
        {
            if (current is ListBoxItem item) return item;
        }
        return null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _logTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _logTimer.Tick += OnLogTick;
        _logTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_logTimer is not null)
        {
            _logTimer.Stop();
            _logTimer.Tick -= OnLogTick;
            _logTimer = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    private async void OnLogTick(object? sender, EventArgs e)
    {
        if (_logPollPending || DataContext is not AppsViewModel viewModel) return;
        _logPollPending = true;
        try
        {
            int before = viewModel.SelectedLogLines.Count;
            await viewModel.TickLogAsync();
            if (viewModel.SelectedLogLines.Count != before && viewModel.SelectedLogLines.Count > 0)
            {
                LogLineViewModel last = viewModel.SelectedLogLines[^1];
                Dispatcher.UIThread.Post(() => LogList.ScrollIntoView(last), DispatcherPriority.Background);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("刷新实时日志失败", ex);
        }
        finally
        {
            _logPollPending = false;
        }
    }

    private async void OnCopyLogClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AppsViewModel viewModel) return;
        string text = viewModel.SelectedLogText;
        if (text.Length == 0) return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                viewModel.ActionMessage = "无法访问剪贴板";
                return;
            }
            await clipboard.SetTextAsync(text);
            viewModel.ActionMessage = "已复制 " + viewModel.SelectedLogLines.Count + " 行日志";
        }
        catch (Exception ex)
        {
            AppLog.Error("复制实时日志失败", ex);
            viewModel.ActionMessage = "复制日志失败：" + ex.Message;
        }
    }

    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || owner is not MainWindow main) return;
        try
        {
            IReadOnlyList<IStorageFile> files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择要导入的应用、脚本、快捷方式或清单",
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("可导入项目")
                    {
                        Patterns = new[] { "*.lnk", "*.json", "*.cmd", "*.bat", "*.ps1", "*.exe" },
                    },
                },
            });
            List<string> paths = new();
            foreach (IStorageFile file in files)
            {
                string? local = file.TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(local)) paths.Add(local);
            }
            if (paths.Count > 0) await main.ImportPathsAsync(paths);
        }
        catch (Exception ex)
        {
            AppLog.Error("打开导入选择器失败", ex);
        }
    }

    private async void OnEditClick(object? sender, RoutedEventArgs e)
    {
        if (_editOpening || DataContext is not AppsViewModel viewModel || viewModel.SelectedApp is null) return;
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        _editOpening = true;
        try
        {
            // Let the pressed button paint before the modal window is constructed.
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Render);
            if (DataContext is not AppsViewModel current || current.SelectedApp is null) return;
            ManifestEditorWindow dialog = new(current.SelectedApp.Manifest);
            bool saved = await dialog.ShowDialog<bool>(owner);
            if (!saved) return;

            string savedId = dialog.SavedId ?? current.SelectedApp.Id;
            AppLog.Info("已保存应用清单 " + savedId);
            await current.ReloadAndSelectAsync(savedId);
        }
        catch (Exception ex)
        {
            AppLog.Error("编辑应用失败", ex);
            if (DataContext is AppsViewModel current)
                current.ActionMessage = "编辑应用失败：" + ex.Message;
        }
        finally
        {
            _editOpening = false;
        }
    }
}
