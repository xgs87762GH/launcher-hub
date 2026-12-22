using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using LauncherHub.App.ViewModels;
using LauncherHub.Core;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Probing;
using Xunit;

namespace LauncherHub.App.Tests;

/// <summary>
/// Regression tests for the UI-thread responsiveness fixes: probe results are cached and
/// refreshed with cancellation, and live logs are tailed asynchronously without duplicating lines.
/// </summary>
public sealed class PerformanceTests
{
    private sealed class CountingProbe : IAppStatusProbe
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public int DelayMs { get; set; }

        public async Task<AppStatus> ProbeAsync(AppManifest app, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            if (DelayMs > 0) await Task.Delay(DelayMs, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return new AppStatus(AppRunState.Running, "running");
        }
    }

    [AvaloniaFact]
    public static async Task StatusProbesAreCachedUntilAWarmReload()
    {
        using TempHome home = new();
        CountingProbe probe = new();
        AppManifest app = TestApps.Demo();
        StatusProbe concrete = TestApps.Probe();
        AppsViewModel vm = new(new FakeCatalog(app), home, new FakeShell(), probe, TestApps.Runner(concrete));

        await vm.ActivateAsync();
        Assert.Equal(1, probe.Calls);

        // Navigating back to the page inside the cache window must not re-run OS probes.
        await vm.ActivateAsync();
        Assert.Equal(1, probe.Calls);

        // An explicit refresh always re-probes.
        await vm.ReloadCommand.ExecuteAsync(null);
        Assert.Equal(2, probe.Calls);

        // ReloadAndSelectAsync is also a forced refresh.
        await vm.ReloadAndSelectAsync(app.Id);
        Assert.Equal(3, probe.Calls);
    }

    [AvaloniaFact]
    public static async Task ReloadCancelsAStaleProbe()
    {
        using TempHome home = new();
        CountingProbe probe = new() { DelayMs = 150 };
        AppManifest app = TestApps.Demo();
        StatusProbe concrete = TestApps.Probe();
        AppsViewModel vm = new(new FakeCatalog(app), home, new FakeShell(), probe, TestApps.Runner(concrete));

        Task first = vm.ActivateAsync();
        await Task.Delay(20);
        await vm.ReloadCommand.ExecuteAsync(null);
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, probe.Calls);
    }

    [AvaloniaFact]
    public static async Task LiveLogReadsNewLinesAsynchronouslyWithoutDuplicates()
    {
        using TempHome home = new();
        string logPath = Path.Combine(home.DataDirectory, "demo.log");
        await File.WriteAllTextAsync(logPath, "line-1\nline-2\n");

        AppManifest app = TestApps.Demo();
        app.WorkingDirectory = home.DataDirectory;
        app.Run.Log = "demo.log";
        CountingProbe probe = new();
        StatusProbe concrete = TestApps.Probe();
        AppsViewModel vm = new(new FakeCatalog(app), home, new FakeShell(), probe, TestApps.Runner(concrete));

        await WaitUntilAsync(() => vm.SelectedLogLines.Count >= 2);
        Assert.Equal(new[] { "line-1", "line-2" }, vm.SelectedLogLines.Select(line => line.Text).ToArray());

        await File.AppendAllTextAsync(logPath, "line-3\n");
        await vm.TickLogAsync();
        await WaitUntilAsync(() => vm.SelectedLogLines.Count >= 3);
        Assert.Equal(new[] { "line-1", "line-2", "line-3" }, vm.SelectedLogLines.Select(line => line.Text).ToArray());
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!condition() && watch.ElapsedMilliseconds < timeoutMs)
            await Task.Delay(25);
        Assert.True(condition(), "Timed out waiting for the asynchronous update.");
    }
}
