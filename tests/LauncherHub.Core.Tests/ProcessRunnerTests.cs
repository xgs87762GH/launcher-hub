using System;
using System.IO;
using System.Threading.Tasks;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Processes;
using LauncherHub.Core.Probing;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class ProcessRunnerTests
{
    private static AppManifest Action(string start, string? stop = null, string? restart = null, int timeoutSeconds = 20)
    {
        AppManifest app = new()
        {
            Id = "test-action",
            Name = "test-action",
            Profile = AppManifest.ProfileAction,
            WorkingDirectory = Path.GetTempPath(),
        };
        app.Run.Shell = ShellKind.Cmd;
        app.Run.Start = start;
        app.Run.Stop = stop;
        app.Run.Restart = restart;
        app.Run.TimeoutSeconds = timeoutSeconds;
        return app;
    }

    private static ProcessRunner NewRunner() => new(new StatusProbe());

    [Fact]
    public async Task RunActionCapturesOutputAndExitCode()
    {
        ProcessRunner runner = NewRunner();
        RunResult result = await runner.StartAsync(Action("echo hello-runner"));
        Assert.True(result.Ok, result.Message + " " + result.Error);
        Assert.Contains("hello-runner", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task NonZeroExitIsReported()
    {
        ProcessRunner runner = NewRunner();
        RunResult result = await runner.StartAsync(Action(OperatingSystem.IsWindows() ? "exit /b 7" : "exit 7"));
        Assert.False(result.Ok);
        Assert.Equal(7, result.ExitCode);
    }

    [Fact]
    public async Task TimeoutKillsTheCommandAndFails()
    {
        ProcessRunner runner = NewRunner();
        string command = OperatingSystem.IsWindows() ? "ping -n 6 127.0.0.1 >nul" : "sleep 5";
        RunResult result = await runner.StartAsync(Action(command, timeoutSeconds: 1));
        Assert.False(result.Ok);
        Assert.Contains("超时", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RestartFallsBackToStopAndStartWhenNoRestartCommandExists()
    {
        string directory = Path.Combine(Path.GetTempPath(), "lh-runner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string stopFile = Path.Combine(directory, "stop.txt");
            string startFile = Path.Combine(directory, "start.txt");
            string stop = OperatingSystem.IsWindows()
                ? "echo stopped> \"" + stopFile + "\""
                : "echo stopped > \"" + stopFile + "\"";
            string start = OperatingSystem.IsWindows()
                ? "echo started> \"" + startFile + "\""
                : "echo started > \"" + startFile + "\"";
            AppManifest app = Action(start, stop);
            app.WorkingDirectory = directory;

            ProcessRunner runner = NewRunner();
            RunResult result = await runner.RestartAsync(app);
            Assert.True(result.Ok, result.Message + " " + result.Error);
            Assert.True(File.Exists(stopFile));
            Assert.True(File.Exists(startFile));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task CommandsReceiveNonInteractiveEnvironment()
    {
        ProcessRunner runner = NewRunner();
        string command = OperatingSystem.IsWindows()
            ? "echo %LAUNCHERHUB_NONINTERACTIVE%"
            : "echo $LAUNCHERHUB_NONINTERACTIVE";
        RunResult result = await runner.StartAsync(Action(command));
        Assert.True(result.Ok, result.Message + " " + result.Error);
        Assert.Equal("1", result.Output.Trim());
    }

    [Fact]
    public async Task DeepStatusUsesStatusCommand()
    {
        ProcessRunner runner = NewRunner();
        RunResult result = await ProcessRunner.DeepStatusAsync(Action("echo deep-ok"));
        Assert.False(result.Ok);
        Assert.Contains("run.status", result.Message, StringComparison.Ordinal);

        AppManifest withStatus = Action("echo start");
        withStatus.Run.Status = "echo status-ok";
        RunResult status = await ProcessRunner.DeepStatusAsync(withStatus);
        Assert.True(status.Ok, status.Message + " " + status.Error);
        Assert.Contains("status-ok", status.Output, StringComparison.OrdinalIgnoreCase);
    }
}
