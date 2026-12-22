using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LauncherHub.App.ViewModels;
using LauncherHub.Core.IO;

namespace LauncherHub.App.Views;

public partial class AppsView : UserControl
{
    private DispatcherTimer? _logTimer;
    private bool _logPollPending;
    private bool _editOpening;

    public AppsView()
    {
        InitializeComponent();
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
