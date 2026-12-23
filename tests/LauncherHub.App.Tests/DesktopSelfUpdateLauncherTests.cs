using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LauncherHub.Platform;
using LauncherHub.Platform.Desktop;
using Xunit;

namespace LauncherHub.App.Tests;

public sealed class DesktopSelfUpdateLauncherTests
{
    [Fact]
    public async Task DesktopLauncherSwapsInstallDirectoriesAndRestartsApp()
    {
        if (!OperatingSystem.IsWindows()) return;

        string root = Path.Combine(Path.GetTempPath(), "lh-update-launcher-" + Guid.NewGuid().ToString("N"));
        string app = Path.Combine(root, "app");
        string cli = Path.Combine(root, "cli");
        string staging = Path.Combine(root, ".launcher-hub-update", "staging", "0.19.0-test");
        string stagedApp = Path.Combine(staging, "app");
        string stagedCli = Path.Combine(staging, "cli");
        string log = Path.Combine(root, "logs", "update.log");
        try
        {
            Directory.CreateDirectory(app);
            Directory.CreateDirectory(cli);
            Directory.CreateDirectory(stagedApp);
            Directory.CreateDirectory(stagedCli);
            string systemExe = Path.Combine(Environment.SystemDirectory, "hostname.exe");
            Assert.True(File.Exists(systemExe), "hostname.exe is required for the restart smoke test");
            File.Copy(systemExe, Path.Combine(app, "LauncherHub.exe"));
            File.Copy(systemExe, Path.Combine(cli, "launcher-hub.exe"));
            File.Copy(systemExe, Path.Combine(stagedApp, "LauncherHub.exe"));
            File.Copy(systemExe, Path.Combine(stagedCli, "launcher-hub.exe"));
            File.WriteAllText(Path.Combine(app, "old.txt"), "old");
            File.WriteAllText(Path.Combine(stagedApp, "new.txt"), "new");

            // int.MaxValue cannot be a live Windows PID, so the helper passes its wait immediately.
            DesktopSelfUpdateLauncher launcher = new(int.MaxValue);
            launcher.Start(new SelfUpdateLaunchRequest(
                "0.19.0",
                root,
                staging,
                "app/LauncherHub.exe",
                "cli/launcher-hub.exe",
                log));

            string logText = string.Empty;
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(20))
            {
                if (File.Exists(log))
                {
                    logText = File.ReadAllText(log);
                    if (logText.Contains("helper finished", StringComparison.Ordinal) ||
                        logText.Contains("update failed", StringComparison.Ordinal))
                    {
                        break;
                    }
                }
                await Task.Delay(150, cancellationToken);
            }

            Assert.False(string.IsNullOrEmpty(logText), "update helper did not write a log");
            Assert.Contains("update applied", logText, StringComparison.Ordinal);
            Assert.Contains("helper finished", logText, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(app, "LauncherHub.exe")));
            Assert.True(File.Exists(Path.Combine(app, "new.txt")));
            Assert.False(File.Exists(Path.Combine(app, "old.txt")));
            Assert.True(File.Exists(Path.Combine(cli, "launcher-hub.exe")));
            Assert.False(Directory.Exists(staging));
            Assert.Empty(Directory.GetDirectories(root, ".launcher-hub-update-backup-*"));
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
