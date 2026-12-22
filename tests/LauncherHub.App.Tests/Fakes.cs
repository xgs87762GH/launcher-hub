using System;
using System.Collections.Generic;
using System.IO;
using LauncherHub.Core;
using LauncherHub.Core.Automation;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Probing;
using LauncherHub.Core.Processes;
using LauncherHub.Platform;

namespace LauncherHub.App.Tests;

internal sealed class TempHome : IAppPaths, IDisposable
{
    public TempHome()
    {
        DataDirectory = Path.Combine(Path.GetTempPath(), "lh-apptest-" + Guid.NewGuid().ToString("N"));
        AppsDirectory = Path.Combine(DataDirectory, "apps");
        StateDirectory = Path.Combine(DataDirectory, "state");
        LogsDirectory = DataDirectory;
        Directory.CreateDirectory(AppsDirectory);
        Directory.CreateDirectory(StateDirectory);
    }

    public string DataDirectory { get; }

    public string AppsDirectory { get; }

    public string StateDirectory { get; }

    public string LogsDirectory { get; }

    public string EnsureDirectory(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }

    public void Dispose()
    {
        try { if (Directory.Exists(DataDirectory)) Directory.Delete(DataDirectory, recursive: true); }
        catch (IOException) { }
    }
}

internal sealed class FakeCatalog : IAppCatalog
{
    public FakeCatalog(params AppManifest[] apps)
    {
        Apps = apps;
    }

    public IReadOnlyList<AppManifest> Apps { get; }

    public AppCatalogSnapshot Load() => new("fake", Apps, Array.Empty<ManifestIssue>());
}

internal sealed class FakeShell : IShellService
{
    public List<string> OpenedUrls { get; } = new();

    public List<string> OpenedDirectories { get; } = new();

    public void OpenUrl(string url) => OpenedUrls.Add(url);

    public void OpenDirectory(string path) => OpenedDirectories.Add(path);
}

internal sealed class FakeAutoStart : IAutoStartService
{
    public bool IsSupported { get; set; } = true;

    public bool IsEnabled { get; set; }

    public void SetEnabled(bool enabled) => IsEnabled = enabled;
}

internal sealed class FakePlatform : IPlatformInfo
{
    public string OperatingSystem => "TestOS";

    public bool IsWindows { get; set; }

    public bool IsMacOS => false;

    public bool IsLinux => false;

    public bool SupportsNativeAutoStart => IsWindows;
}

internal static class TestApps
{
    public static AppManifest Demo()
    {
        AppManifest app = new()
        {
            Id = "demo",
            Name = "示例应用",
            Description = "测试用清单",
            Group = "演示",
            WorkingDirectory = Path.GetTempPath(),
        };
        app.Run.Start = "echo start";
        return app;
    }

    public static StatusProbe Probe() => new();

    public static ProcessRunner Runner(StatusProbe probe) => new(probe);

    public static AutomationRuntime Runtime(TempHome home, params AppManifest[] apps)
    {
        Dictionary<string, AppManifest> map = new(StringComparer.OrdinalIgnoreCase);
        foreach (AppManifest app in apps) map[app.Id] = app;
        return new AutomationRuntime(home.StateDirectory, () => map);
    }
}
