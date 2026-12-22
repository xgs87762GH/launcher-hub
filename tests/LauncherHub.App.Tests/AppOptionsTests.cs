using System;
using System.IO;
using LauncherHub.App;
using LauncherHub.App.Services;
using LauncherHub.Platform;
using LauncherHub.Platform.Desktop;
using Xunit;

namespace LauncherHub.App.Tests;

public sealed class AppOptionsTests
{
    [Fact]
    public static void LaunchOptionsParseAutostartDelayAndNoUpdate()
    {
        AppLaunchOptions options = AppLaunchOptions.Parse(new[]
        {
            "LauncherHub.exe", "--autostart", "--delay", "5", "--no-update", "--page", "apps",
        });
        Assert.True(options.AutoStart);
        Assert.Equal(5, options.DelaySeconds);
        Assert.True(options.NoUpdate);

        AppLaunchOptions clamped = AppLaunchOptions.Parse(new[] { "--delay", "999" });
        Assert.False(clamped.AutoStart);
        Assert.Equal(120, clamped.DelaySeconds);
        Assert.False(clamped.NoUpdate);

        AppLaunchOptions ignored = AppLaunchOptions.Parse(new[] { "--delay", "bad" });
        Assert.Equal(0, ignored.DelaySeconds);
    }

    [Fact]
    public static void UserSettingsStoreRoundTripsPreferences()
    {
        using TempHome home = new();
        UserSettingsStore store = new(Path.Combine(home.StateDirectory, "desktop.json"));
        DesktopUserSettings settings = new()
        {
            Theme = "Dark",
            MinimizeToTrayOnClose = false,
            CheckUpdateOnStartup = false,
            NotifyOnUpdate = false,
            UpdateFeed = "  https://example.test/feed  ",
        };
        store.Save(settings);

        DesktopUserSettings loaded = store.Load();
        Assert.Equal("Dark", loaded.Theme);
        Assert.False(loaded.MinimizeToTrayOnClose);
        Assert.False(loaded.CheckUpdateOnStartup);
        Assert.False(loaded.NotifyOnUpdate);
        Assert.Equal("https://example.test/feed", loaded.UpdateFeed);
    }

    [Fact]
    public static void LinuxAutoStartWritesAndRemovesXdgEntry()
    {
        using TempHome home = new();
        string? previous = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        try
        {
            string xdg = Path.Combine(home.DataDirectory, "xdg");
            Directory.CreateDirectory(xdg);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", xdg);
            DesktopAutoStartService service = new(new LinuxPlatform());
            Assert.True(service.IsSupported);
            Assert.False(service.IsEnabled);

            service.SetEnabled(true);
            string entry = Path.Combine(xdg, "autostart", "launcher-hub.desktop");
            Assert.True(File.Exists(entry));
            Assert.True(service.IsEnabled);
            string text = File.ReadAllText(entry);
            Assert.Contains("[Desktop Entry]", text, StringComparison.Ordinal);
            Assert.Contains("Exec=", text, StringComparison.Ordinal);
            Assert.Contains("--autostart", text, StringComparison.Ordinal);

            service.SetEnabled(false);
            Assert.False(File.Exists(entry));
            Assert.False(service.IsEnabled);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", previous);
        }
    }

    private sealed class LinuxPlatform : IPlatformInfo
    {
        public string OperatingSystem => "Linux";

        public bool IsWindows => false;

        public bool IsMacOS => false;

        public bool IsLinux => true;

        public bool SupportsNativeAutoStart => true;
    }
}
