using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Styling;
using LauncherHub.App.Services;
using LauncherHub.Core;
using LauncherHub.Core.IO;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Probing;
using LauncherHub.Core.Processes;
using LauncherHub.Platform;
using LauncherHub.Platform.Desktop;

namespace LauncherHub.App.ViewModels;

/// <summary>Composition root: the only place where platform implementations are chosen.</summary>
public static class AppComposition
{
    public static MainWindowViewModel CreateMainViewModel()
    {
        DesktopAppPaths paths = new();
        IPlatformInfo platform = new DesktopPlatformInfo();
        IShellService shell = new DesktopShellService();
        IAutoStartService autoStart = new DesktopAutoStartService(platform);
        ManifestRepository catalog = new(paths.AppsDirectory);
        UserSettingsStore store = new(Path.Combine(paths.StateDirectory, "desktop.json"));

        DesktopUserSettings preferences = store.Load();
        ApplyTheme(preferences.Theme);

        StatusProbe probe = new();
        ProcessRunner runner = new(probe);
        AutomationRuntime automationRuntime = new(paths.StateDirectory, () =>
            catalog.Load().Apps.ToDictionary(app => app.Id, StringComparer.OrdinalIgnoreCase), probe);
        DashboardViewModel dashboard = new(catalog, paths, shell, autoStart, platform, probe);
        AppsViewModel apps = new(catalog, paths, shell, probe, runner);
        AutomationViewModel automation = new(paths, shell, automationRuntime, catalog);
        SelfUpdateService selfUpdate = new(new DesktopSelfUpdateLauncher(), paths.LogsDirectory);
        try
        {
            selfUpdate.CleanupStale(DateTime.UtcNow.AddMinutes(-5));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("清理旧更新临时文件失败: " + ex.Message);
        }
        SettingsViewModel settings = new(paths, platform, autoStart, shell, store, ApplyTheme, selfUpdate);
        RegistrationCoordinator registration = new(paths, catalog, new DesktopShortcutReader());
        MainWindowViewModel model = new(dashboard, apps, automation, settings, automationRuntime, registration);
        string? page = ParsePage(Environment.GetCommandLineArgs());
        if (page is not null)
        {
            int index = page switch
            {
                "dashboard" => 0,
                "apps" => 1,
                "automation" => 2,
                "settings" => 3,
                _ => -1,
            };
            if (index >= 0) model.SelectedNavItem = model.NavItems[index];
        }
        return model;
    }

    private static string? ParsePage(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--page", StringComparison.OrdinalIgnoreCase))
                return args[i + 1].ToLowerInvariant();
        }
        return null;
    }

    public static void ApplyTheme(string theme)
    {
        Application? app = Application.Current;
        if (app is null) return;
        app.RequestedThemeVariant = theme switch
        {
            "Light" => ThemeVariant.Light,
            "Dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }
}
