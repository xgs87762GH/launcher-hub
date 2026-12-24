using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LauncherHub.App.ViewModels;
using LauncherHub.Core;
using LauncherHub.Core.Automation;
using LauncherHub.Core.IO;
using LauncherHub.Core.Manifests;

namespace LauncherHub.App.Views;

public partial class AutomationView : UserControl
{
    public AutomationView()
    {
        InitializeComponent();
    }

    private void RunRule_Click(object? sender, RoutedEventArgs e)
    {
        RunItem(sender, isScene: false);
    }

    private void RunScene_Click(object? sender, RoutedEventArgs e)
    {
        RunItem(sender, isScene: true);
    }

    private void RunItem(object? sender, bool isScene)
    {
        if (sender is not Button { DataContext: AutomationItemSummary item }) return;
        if (DataContext is not AutomationViewModel viewModel) return;
        if (isScene) _ = viewModel.RunSceneCommand.ExecuteAsync(item.Id);
        else _ = viewModel.RunRuleCommand.ExecuteAsync(item.Id);
    }

    private async void OnAddRuleClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AutomationViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner) return;
        try
        {
            AutomationConfig config = viewModel.CurrentConfig();
            RuleEditorWindow dialog = new(null, viewModel.LoadApps(), config.Rules);
            if (await dialog.ShowDialog<bool>(owner) && dialog.SavedRule is not null)
                await viewModel.SaveRuleAsync(dialog.SavedRule);
        }
        catch (Exception ex)
        {
            AppLog.Error("新建规则失败", ex);
        }
    }

    private async void OnEditRuleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AutomationItemSummary item }) return;
        if (DataContext is not AutomationViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner) return;
        try
        {
            AutomationConfig config = viewModel.CurrentConfig();
            AutomationRule? rule = config.Rules.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, item.Id, StringComparison.OrdinalIgnoreCase));
            if (rule is null) return;
            RuleEditorWindow dialog = new(rule, viewModel.LoadApps(), config.Rules);
            if (await dialog.ShowDialog<bool>(owner) && dialog.SavedRule is not null)
                await viewModel.SaveRuleAsync(dialog.SavedRule);
        }
        catch (Exception ex)
        {
            AppLog.Error("编辑规则失败", ex);
        }
    }

    private async void OnDeleteRuleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AutomationItemSummary item }) return;
        if (DataContext is not AutomationViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner) return;
        try
        {
            ConfirmWindow confirm = new("删除规则", "确定删除规则“" + item.Name + "”吗？此操作只修改自动化配置，不会停止正在运行的应用。", "删除");
            if (await confirm.ShowDialog<bool>(owner)) await viewModel.DeleteRuleAsync(item.Id);
        }
        catch (Exception ex)
        {
            AppLog.Error("删除规则失败", ex);
        }
    }

    private async void OnAddSceneClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AutomationViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner) return;
        try
        {
            AutomationConfig config = viewModel.CurrentConfig();
            SceneEditorWindow dialog = new(null, viewModel.LoadApps(), config.Scenes);
            if (await dialog.ShowDialog<bool>(owner) && dialog.SavedScene is not null)
                await viewModel.SaveSceneAsync(dialog.SavedScene);
        }
        catch (Exception ex)
        {
            AppLog.Error("新建场景失败", ex);
        }
    }

    private async void OnEditSceneClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AutomationItemSummary item }) return;
        if (DataContext is not AutomationViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner) return;
        try
        {
            AutomationConfig config = viewModel.CurrentConfig();
            AutomationScene? scene = config.Scenes.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, item.Id, StringComparison.OrdinalIgnoreCase));
            if (scene is null) return;
            SceneEditorWindow dialog = new(scene, viewModel.LoadApps(), config.Scenes);
            if (await dialog.ShowDialog<bool>(owner) && dialog.SavedScene is not null)
                await viewModel.SaveSceneAsync(dialog.SavedScene);
        }
        catch (Exception ex)
        {
            AppLog.Error("编辑场景失败", ex);
        }
    }

    private async void OnDeleteSceneClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AutomationItemSummary item }) return;
        if (DataContext is not AutomationViewModel viewModel || TopLevel.GetTopLevel(this) is not Window owner) return;
        try
        {
            ConfirmWindow confirm = new("删除场景", "确定删除场景“" + item.Name + "”吗？此操作只修改自动化配置，不会停止正在运行的应用。", "删除");
            if (await confirm.ShowDialog<bool>(owner)) await viewModel.DeleteSceneAsync(item.Id);
        }
        catch (Exception ex)
        {
            AppLog.Error("删除场景失败", ex);
        }
    }
}
