using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using LauncherHub.App.Services;
using LauncherHub.App.ViewModels;
using LauncherHub.App.Views;
using LauncherHub.Core;
using LauncherHub.Core.Automation;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Probing;
using Xunit;

namespace LauncherHub.App.Tests;

public sealed class AppSmokeTests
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

    [AvaloniaFact]
    public static async Task MainWindowBindsAndNavigatesAllPages()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeAutoStart autoStart = new();
        MainWindowViewModel vm = Build(home, shell, autoStart, out AutomationRuntime runtime);
        try
        {
            Assert.Equal(4, vm.NavItems.Count);
            MainWindow window = new() { DataContext = vm };
            window.Show();
            await vm.StartAsync();
            Assert.True(runtime.IsStarted);

            vm.SelectedNavItem = vm.NavItems[1];
            Assert.IsType<AppsViewModel>(vm.CurrentPage);
            vm.SelectedNavItem = vm.NavItems[2];
            Assert.IsType<AutomationViewModel>(vm.CurrentPage);
            Assert.Contains("已启用", ((AutomationViewModel)vm.CurrentPage).StateText, StringComparison.Ordinal);
            vm.SelectedNavItem = vm.NavItems[3];
            Assert.IsType<SettingsViewModel>(vm.CurrentPage);
            Assert.Equal("v" + HubInfo.Version, ((SettingsViewModel)vm.CurrentPage).VersionText);

            window.Close();
        }
        finally
        {
            runtime.Dispose();
        }
    }

    [AvaloniaFact]
    public static async Task AppsViewModelLoadsAndFilters()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeAutoStart autoStart = new();
        FakeCatalog catalog = new(TestApps.Demo());
        StatusProbe probe = TestApps.Probe();
        AppsViewModel apps = new(catalog, home, shell, probe, TestApps.Runner(probe));
        await apps.ActivateAsync();
        Assert.Single(apps.Apps);
        apps.SearchText = "不存在";
        Assert.Empty(apps.Apps);
        apps.SearchText = "示例";
        Assert.Single(apps.Apps);
    }

    [AvaloniaFact]
    public static async Task AppsViewModelExposesLiveLogForCopy()
    {
        using TempHome home = new();
        string appDirectory = Path.Combine(home.DataDirectory, "logged-app");
        Directory.CreateDirectory(appDirectory);
        string logPath = Path.Combine(appDirectory, "service.log");
        File.WriteAllText(logPath, "ready" + Environment.NewLine + "ERROR boom" + Environment.NewLine);
        AppManifest manifest = new()
        {
            Id = "logged",
            Name = "日志示例",
            WorkingDirectory = appDirectory,
            Run = new RunSpec { Log = "service.log" },
        };
        StatusProbe probe = TestApps.Probe();
        AppsViewModel apps = new(new FakeCatalog(manifest), home, new FakeShell(), probe, TestApps.Runner(probe));

        await apps.ActivateAsync();
        Assert.False(apps.HasLogLines);
        Assert.Equal(string.Empty, apps.SelectedLogText);

        for (int i = 0; i < 100 && !apps.HasLogLines; i++)
        {
            await apps.TickLogAsync();
            if (!apps.HasLogLines) await Task.Delay(20);
        }
        Assert.True(apps.HasLogLines);
        Assert.Equal(2, apps.SelectedLogLines.Count);
        Assert.Equal("ready" + Environment.NewLine + "ERROR boom", apps.SelectedLogText);

        File.AppendAllText(logPath, "WARN later" + Environment.NewLine);
        for (int i = 0; i < 100 && apps.SelectedLogLines.Count < 3; i++)
        {
            await apps.TickLogAsync();
            if (apps.SelectedLogLines.Count < 3) await Task.Delay(20);
        }
        Assert.Equal(3, apps.SelectedLogLines.Count);
        Assert.EndsWith("WARN later", apps.SelectedLogText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public static async Task AutomationViewModelToggleWritesConfig()
    {
        using TempHome home = new();
        FakeShell shell = new();
        AutomationRuntime runtime = TestApps.Runtime(home, TestApps.Demo());
        try
        {
            AutomationViewModel vm = new(home, shell, runtime, new FakeCatalog(TestApps.Demo()));
            Assert.Contains("已启用", vm.StateText, StringComparison.Ordinal);
            await vm.ToggleEnabledCommand.ExecuteAsync(null);
            Assert.Contains("已停用", vm.StateText, StringComparison.Ordinal);
            Assert.False(runtime.Enabled);
            await vm.ToggleEnabledCommand.ExecuteAsync(null);
            Assert.True(runtime.Enabled);
            await vm.PauseCommand.ExecuteAsync(null);
            Assert.Contains("已暂停", vm.StateText, StringComparison.Ordinal);
            await vm.ResumeCommand.ExecuteAsync(null);
            Assert.Contains("已启用", vm.StateText, StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
        }
    }

    [AvaloniaFact]
    public static async Task SettingsViewModelTogglesAutoStartAndChecksUpdate()
    {
        using TempHome home = new();
        FakeShell shell = new();
        FakeAutoStart autoStart = new();
        FakePlatform platform = new();
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        string applied = string.Empty;
        SettingsViewModel vm = new(home, platform, autoStart, shell, store, theme => applied = theme);
        // The default theme is already Dark, so switch away first to observe the callback.
        vm.SelectedTheme = vm.ThemeOptions.First(option => option.Value == "Light");
        Assert.Equal("Light", applied);
        vm.SelectedTheme = vm.ThemeOptions.First(option => option.Value == "Dark");
        Assert.Equal("Dark", applied);
        vm.AutoStartEnabled = true;
        Assert.True(autoStart.IsEnabled);
        await vm.CheckUpdateCommand.ExecuteAsync(null);
        Assert.False(string.IsNullOrWhiteSpace(vm.UpdateStatus));
    }
}
