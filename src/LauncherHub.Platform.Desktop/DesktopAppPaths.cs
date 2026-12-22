using System;
using System.IO;

namespace LauncherHub.Platform.Desktop;

/// <summary>
/// Default per-user locations, matching the legacy Windows layout where possible:
/// Windows keeps state and apps under %LOCALAPPDATA%\LauncherHub. Other systems follow
/// their usual data directory conventions. LAUNCHERHUB_HOME, LAUNCHERHUB_APPS and
/// LAUNCHERHUB_STATE remain supported for portable installations and tests.
/// </summary>
public sealed class DesktopAppPaths : IAppPaths
{
    public const string HomeEnv = "LAUNCHERHUB_HOME";
    public const string AppsEnv = "LAUNCHERHUB_APPS";
    public const string StateEnv = "LAUNCHERHUB_STATE";

    public DesktopAppPaths()
    {
        DataDirectory = ResolveDataDirectory();
        AppsDirectory = ResolveOverride(AppsEnv) ?? Path.Combine(DataDirectory, "apps");
        StateDirectory = ResolveOverride(StateEnv) ?? Path.Combine(DataDirectory, "state");
        LogsDirectory = Path.Combine(DataDirectory, "logs");
    }

    public DesktopAppPaths(string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
            throw new ArgumentException("A data directory is required.", nameof(dataDirectory));

        DataDirectory = Path.GetFullPath(dataDirectory);
        AppsDirectory = Path.Combine(DataDirectory, "apps");
        StateDirectory = Path.Combine(DataDirectory, "state");
        LogsDirectory = Path.Combine(DataDirectory, "logs");
    }

    public string DataDirectory { get; }

    public string AppsDirectory { get; }

    public string StateDirectory { get; }

    public string LogsDirectory { get; }

    public string EnsureDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A directory path is required.", nameof(path));

        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(full);
        return full;
    }

    private static string ResolveDataDirectory()
    {
        string? overridden = ResolveOverride(HomeEnv);
        if (overridden is not null) return overridden;

        if (OperatingSystem.IsWindows())
        {
            // A side-by-side preview must share data with an installed classic Launcher Hub
            // instead of starting with an empty %LOCALAPPDATA%\LauncherHub directory.
            string? discovered = DiscoverInstallDirectory();
            if (discovered is not null) return discovered;

            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "LauncherHub");
        }

        if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", "LauncherHub");
        }

        string? xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdg) && Path.IsPathRooted(xdg))
            return Path.Combine(xdg, "launcher-hub");

        string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(userHome, ".local", "share", "launcher-hub");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? DiscoverInstallDirectory()
    {
        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LauncherHub");
            if (key?.GetValue("InstallLocation") is string registered &&
                !string.IsNullOrWhiteSpace(registered) &&
                Directory.Exists(Path.Combine(registered, "apps")))
                return Path.GetFullPath(registered);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or System.IO.IOException or
                                       System.UnauthorizedAccessException or ArgumentException)
        {
        }

        // Portable layouts keep apps beside the executable or one level below it (bin\hub.exe).
        string? executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable)) return null;
        string? directory = Path.GetDirectoryName(executable);
        for (int level = 0; level < 3 && !string.IsNullOrWhiteSpace(directory); level++)
        {
            if (Directory.Exists(Path.Combine(directory, "apps"))) return Path.GetFullPath(directory);
            directory = Path.GetDirectoryName(directory);
        }
        return null;
    }

    private static string? ResolveOverride(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(value.Trim());
    }
}
