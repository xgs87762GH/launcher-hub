using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LauncherHub.App.Services;
using LauncherHub.App.ViewModels;
using LauncherHub.App.Views;
using LauncherHub.Core;
using LauncherHub.Core.Automation;
using LauncherHub.Core.Probing;
using LauncherHub.Core.Updates;
using Xunit;

namespace LauncherHub.App.Tests;

public sealed class AuroraLayoutTests
{
    private static MainWindowViewModel Build(TempHome home, FakeShell shell, FakeAutoStart autoStart, out AutomationRuntime runtime)
    {
        FakeCatalog catalog = new(TestApps.Demo());
        FakePlatform platform = new();
        StatusProbe probe = TestApps.Probe();
        runtime = TestApps.Runtime(home, TestApps.Demo());
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        DashboardViewModel dashboard = new(catalog, home, shell, autoStart, platform, probe);
        AppsViewModel apps = new(catalog, home, shell, probe, TestApps.Runner(probe));
        AutomationViewModel automation = new(home, shell, runtime, catalog);
        SettingsViewModel settings = new(home, platform, autoStart, shell, store, _ => { });
        return new MainWindowViewModel(dashboard, apps, automation, settings, runtime);
    }

    private static void Flush(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task MainWindowAdaptsRailAcrossBreakpoints()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeAutoStart autoStart = new();
        MainWindowViewModel vm = Build(home, shell, autoStart, out AutomationRuntime runtime);
        try
        {
            MainWindow window = new() { DataContext = vm, Width = 1280, Height = 800 };
            window.Show();
            await vm.StartAsync();
            Flush(window);
            Border rail = window.FindControl<Border>("Rail")!;
            Border bottom = window.FindControl<Border>("BottomNav")!;
            ListBox nav = window.FindControl<ListBox>("NavList")!;
            StackPanel brandText = window.FindControl<StackPanel>("BrandText")!;

            Assert.True(rail.IsVisible);
            Assert.False(bottom.IsVisible);
            Assert.DoesNotContain("compact", nav.Classes);
            Assert.True(brandText.IsVisible);

            window.Width = 1080;
            Flush(window);
            Assert.True(rail.IsVisible);
            Assert.False(bottom.IsVisible);
            Assert.Contains("compact", nav.Classes);
            Assert.False(brandText.IsVisible);

            window.Width = 760;
            Flush(window);
            Assert.False(rail.IsVisible);
            Assert.True(bottom.IsVisible);

            window.Width = 1280;
            Flush(window);
            Assert.True(rail.IsVisible);
            Assert.False(bottom.IsVisible);
            Assert.DoesNotContain("compact", nav.Classes);
            Assert.True(brandText.IsVisible);

            window.Close();
        }
        finally
        {
            runtime.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task AppsViewModelNarrowModeSwitchesBetweenListAndDetail()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeCatalog catalog = new(TestApps.Demo());
        StatusProbe probe = TestApps.Probe();
        AppsViewModel apps = new(catalog, home, shell, probe, TestApps.Runner(probe));
        await apps.ActivateAsync();

        Assert.True(apps.HasSelection);
        Assert.True(apps.IsListPaneVisible);
        Assert.True(apps.IsDetailPaneVisible);
        Assert.False(apps.IsBackButtonVisible);

        apps.IsNarrow = true;
        Assert.True(apps.IsListPaneVisible);
        Assert.False(apps.IsDetailPaneVisible);
        Assert.False(apps.ShowEmptySelection);
        Assert.False(apps.IsBackButtonVisible);

        apps.OpenDetailCommand.Execute(null);
        Assert.False(apps.IsListPaneVisible);
        Assert.True(apps.IsDetailPaneVisible);
        Assert.True(apps.IsBackButtonVisible);
        Assert.False(apps.ShowEmptySelection);

        apps.CloseDetailCommand.Execute(null);
        Assert.True(apps.IsListPaneVisible);
        Assert.False(apps.IsDetailPaneVisible);
        Assert.False(apps.IsBackButtonVisible);

        apps.IsNarrow = false;
        Assert.True(apps.IsListPaneVisible);
        Assert.True(apps.IsDetailPaneVisible);
        Assert.False(apps.ShowEmptySelection);
    }

    [AvaloniaFact]
    public void SettingsViewExposesBoundMirrorEditor()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeAutoStart autoStart = new();
        FakePlatform platform = new();
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        SettingsViewModel vm = new(home, platform, autoStart, shell, store, _ => { });
        SettingsView view = new() { DataContext = vm };
        Window window = new() { Content = view, Width = 1000, Height = 760 };
        window.Show();
        try
        {
            Flush(window);
            TextBox? editor = view.FindControl<TextBox>("MirrorListEditor");
            ToggleSwitch? toggle = view.FindControl<ToggleSwitch>("MirrorToggle");
            Assert.NotNull(editor);
            Assert.NotNull(toggle);
            Assert.True(toggle!.IsChecked);
            Assert.Equal(DownloadMirrorPolicy.DefaultConfigText, editor!.Text);
            Assert.Contains("gh-proxy.com", vm.MirrorChainText, StringComparison.Ordinal);

            vm.UpdateMirrors = "https://mirror.example/\nbackup=https://backup.example/";
            Flush(window);
            Assert.Equal("https://mirror.example/\nbackup=https://backup.example/", editor.Text);
            Assert.Equal("下载顺序：mirror.example → backup → 直连", vm.MirrorChainText);

            vm.UseUpdateMirrors = false;
            Flush(window);
            Assert.False(editor.IsEffectivelyVisible);
            Assert.False(store.Load().UseUpdateMirrors);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void DashboardViewReflowsMetricsAndStacksSidePanel()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeAutoStart autoStart = new();
        FakePlatform platform = new();
        FakeCatalog catalog = new(TestApps.Demo());
        StatusProbe probe = TestApps.Probe();
        DashboardViewModel vm = new(catalog, home, shell, autoStart, platform, probe);
        DashboardView view = new() { DataContext = vm };
        Window window = new() { Content = view, Width = 1000, Height = 760 };
        window.Show();
        try
        {
            Flush(window);
            UniformGrid grid = view.GetVisualDescendants().OfType<UniformGrid>().First();
            StackPanel side = view.FindControl<StackPanel>("SidePanel")!;
            Assert.Equal(4, grid.Columns);
            Assert.Equal(1, Grid.GetColumn(side));
            Assert.Equal(0, Grid.GetRow(side));

            window.Width = 760;
            Flush(window);
            Assert.Equal(2, grid.Columns);
            Assert.Equal(0, Grid.GetColumn(side));
            Assert.Equal(1, Grid.GetRow(side));

            window.Width = 520;
            Flush(window);
            Assert.Equal(1, grid.Columns);
        }
        finally
        {
            window.Close();
        }
    }
}
