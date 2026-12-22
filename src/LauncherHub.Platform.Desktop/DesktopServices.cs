using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace LauncherHub.Platform.Desktop;

/// <summary>
/// Registers Launcher Hub for the current user: the Run key on Windows, an XDG autostart entry on
/// Linux and a LaunchAgent plist on macOS. No elevation is required on any platform.
/// </summary>
public sealed class DesktopAutoStartService : IAutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "LauncherHub";
    private const string DesktopFileName = "launcher-hub.desktop";
    private const string LaunchAgentLabel = "com.launcherhub.app";

    private readonly IPlatformInfo _info;

    public DesktopAutoStartService(IPlatformInfo info)
    {
        _info = info ?? throw new System.ArgumentNullException(nameof(info));
    }

    public bool IsSupported => _info.SupportsNativeAutoStart;

    public bool IsEnabled
    {
        get
        {
            if (!IsSupported) return false;
            if (_info.IsWindows) return WindowsRead() is not null;
            return File.Exists(EntryPath());
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (!IsSupported) throw new System.NotSupportedException("Native auto-start is not supported on this platform.");
        if (_info.IsWindows)
        {
            WindowsWrite(enabled);
            return;
        }
        if (_info.IsLinux)
        {
            LinuxWrite(enabled);
            return;
        }
        if (_info.IsMacOS)
        {
            MacWrite(enabled);
            return;
        }
        throw new System.NotSupportedException("Native auto-start is not supported on this platform.");
    }

    private static object? WindowsRead()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue(ValueName);
    }

    private static void WindowsWrite(bool enabled)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The Windows Run registry key is unavailable on this host.");
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new System.InvalidOperationException("Could not open the Windows startup registry key.");

        if (!enabled)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        key.SetValue(ValueName, string.Join(" ", System.Array.ConvertAll(LaunchArguments(), QuoteWindows)));
    }

    private void LinuxWrite(bool enabled)
    {
        string path = EntryPath();
        if (!enabled)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string exec = string.Join(" ", System.Array.ConvertAll(LaunchArguments(), QuoteDesktop));
        StringBuilder text = new();
        text.AppendLine("[Desktop Entry]");
        text.AppendLine("Type=Application");
        text.AppendLine("Name=Launcher Hub");
        text.AppendLine("Comment=Launcher Hub startup manager");
        text.AppendLine("Exec=" + exec);
        text.AppendLine("Terminal=false");
        text.AppendLine("X-GNOME-Autostart-enabled=true");
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
    }

    private void MacWrite(bool enabled)
    {
        string path = EntryPath();
        if (!enabled)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        StringBuilder text = new();
        text.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        text.AppendLine("<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">");
        text.AppendLine("<plist version=\"1.0\">");
        text.AppendLine("<dict>");
        text.AppendLine("  <key>Label</key>");
        text.AppendLine("  <string>" + LaunchAgentLabel + "</string>");
        text.AppendLine("  <key>ProgramArguments</key>");
        text.AppendLine("  <array>");
        foreach (string argument in LaunchArguments())
            text.AppendLine("    <string>" + XmlEscape(argument) + "</string>");
        text.AppendLine("  </array>");
        text.AppendLine("  <key>RunAtLoad</key>");
        text.AppendLine("  <true/>");
        text.AppendLine("</dict>");
        text.AppendLine("</plist>");
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
    }

    private string EntryPath()
    {
        if (_info.IsMacOS)
        {
            return Path.Combine(HomeDirectory(), "Library", "LaunchAgents", LaunchAgentLabel + ".plist");
        }
        string? xdg = System.Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        string config = !string.IsNullOrWhiteSpace(xdg)
            ? xdg!
            : Path.Combine(HomeDirectory(), ".config");
        return Path.Combine(config, "autostart", DesktopFileName);
    }

    private static string HomeDirectory()
    {
        string home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home)) return home;
        return System.Environment.GetEnvironmentVariable("HOME") ?? ".";
    }

    /// <summary>
    /// Builds the launch command for the current executable. When the app is started through the
    /// dotnet host (for example `dotnet LauncherHub.dll`), the assembly path must be part of the
    /// registered command or the autostart entry would launch the host without an entry point.
    /// </summary>
    internal static string[] LaunchArguments()
    {
        string executable = System.Environment.ProcessPath
            ?? throw new System.InvalidOperationException("Could not determine the executable path.");
        System.Reflection.Assembly? entry = System.Reflection.Assembly.GetEntryAssembly();
        string? location = entry?.Location;
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(location) && File.Exists(location))
        {
            return new[] { executable, location!, "--autostart" };
        }
        return new[] { executable, "--autostart" };
    }

    private static string QuoteWindows(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    private static string QuoteDesktop(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string XmlEscape(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
}

public sealed class NullNotificationService : INotificationService
{
    public bool IsSupported => false;

    public void Show(string title, string message)
    {
        // Notifications are wired to the native tray surface once it exists.
    }
}
