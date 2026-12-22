using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Probing;

namespace LauncherHub.Core.Processes;

/// <summary>The outcome of starting, stopping or restarting one application.</summary>
public sealed record RunResult(bool Ok, string Message, int ExitCode = 0, string Output = "", string Error = "")
{
    public static RunResult Fail(string message, int exitCode = -1, string output = "", string error = "") =>
        new(false, message, exitCode, output, error);
}

/// <summary>Executes manifest commands; injected so view models and the automation engine stay testable.</summary>
public interface IAppCommandRunner
{
    Task<RunResult> StartAsync(AppManifest app, int? timeoutSeconds = null, CancellationToken cancellationToken = default);

    Task<RunResult> StopAsync(AppManifest app, int? timeoutSeconds = null, int verifySeconds = 20, CancellationToken cancellationToken = default);

    Task<RunResult> RestartAsync(AppManifest app, int? timeoutSeconds = null, int verifySeconds = 20, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs manifests' start/stop/restart commands in a separate shell and verifies the result with
/// the quick status probe. The runner never keeps a reference to a started process: it is
/// intentionally a fire-and-forget launcher, matching the "user's app owns its lifetime" model.
/// </summary>
public sealed class ProcessRunner : IAppCommandRunner
{
    private const int MaxCapturedChars = 1_000_000;
    private readonly IAppStatusProbe _probe;

    public ProcessRunner(IAppStatusProbe probe)
    {
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
    }

    public async Task<RunResult> StartAsync(
        AppManifest app,
        int? timeoutSeconds = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        string? command = app.Run.Start;
        if (string.IsNullOrWhiteSpace(command))
            return RunResult.Fail("清单未配置 run.start");

        int timeout = ResolveTimeout(app, timeoutSeconds);
        if (app.EffectiveProfile == AppProfile.Service && app.Singleton)
        {
            AppStatus current = await _probe.ProbeAsync(app, cancellationToken).ConfigureAwait(false);
            if (current.State is AppRunState.Running or AppRunState.Degraded)
                return new RunResult(true, "已在运行: " + current.Detail);
        }

        if (app.EffectiveProfile == AppProfile.Action)
            return await RunCommandAsync(app, command, timeout, timeoutSeconds, cancellationToken).ConfigureAwait(false);

        if (!TryStartDetached(app, command, out string? error))
            return RunResult.Fail("启动命令执行失败: " + error);

        if (app.EffectiveProfile != AppProfile.Service)
            return new RunResult(true, "启动命令已执行");

        int waitSeconds = Math.Min(timeout, 30);
        AppStatus last = new(AppRunState.Unknown, "尚未探测");
        DateTime deadline = DateTime.UtcNow.AddSeconds(waitSeconds);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            last = await _probe.ProbeAsync(app, cancellationToken).ConfigureAwait(false);
            if (last.State is AppRunState.Running or AppRunState.Degraded)
                return new RunResult(true, "已启动: " + last.Detail);
        }

        return RunResult.Fail("启动命令已执行，但服务在 " + waitSeconds.ToString(CultureInfo.InvariantCulture) +
                              " 秒内未就绪: " + last.Detail);
    }

    public async Task<RunResult> StopAsync(
        AppManifest app,
        int? timeoutSeconds = null,
        int verifySeconds = 20,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        int timeout = ResolveTimeout(app, timeoutSeconds);
        string? command = app.Run.Stop;
        if (app.EffectiveProfile == AppProfile.Action)
        {
            if (string.IsNullOrWhiteSpace(command))
                return RunResult.Fail("清单未配置 run.stop");
            RunResult result = await RunCommandAsync(app, command, timeout, timeoutSeconds, cancellationToken).ConfigureAwait(false);
            return result;
        }

        if (!string.IsNullOrWhiteSpace(command))
        {
            RunResult result = await RunCommandAsync(app, command, timeout, timeoutSeconds, cancellationToken).ConfigureAwait(false);
            if (!result.Ok) return result;
        }
        else
        {
            if (app.ExpectProcess.Count == 0)
                return RunResult.Fail("清单未配置 run.stop，也没有可终止的 expectProcess");
            int killed = KillMatchingProcesses(app);
            if (killed == 0)
            {
                AppStatus before = await _probe.ProbeAsync(app, cancellationToken).ConfigureAwait(false);
                if (before.State is not (AppRunState.Running or AppRunState.Degraded))
                    return new RunResult(true, "已停止: " + before.Detail);
                return RunResult.Fail("未找到可终止的匹配进程");
            }
        }

        return await VerifyStoppedAsync(app, verifySeconds, cancellationToken).ConfigureAwait(false);
    }

    public async Task<RunResult> RestartAsync(
        AppManifest app,
        int? timeoutSeconds = null,
        int verifySeconds = 20,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!string.IsNullOrWhiteSpace(app.Run.Restart))
        {
            int timeout = ResolveTimeout(app, timeoutSeconds);
            RunResult result = await RunCommandAsync(app, app.Run.Restart!, timeout, timeoutSeconds, cancellationToken).ConfigureAwait(false);
            if (!result.Ok || app.EffectiveProfile != AppProfile.Service) return result;

            int waitSeconds = Math.Min(timeout, 30);
            AppStatus last = new(AppRunState.Unknown, "尚未探测");
            DateTime deadline = DateTime.UtcNow.AddSeconds(waitSeconds);
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                last = await _probe.ProbeAsync(app, cancellationToken).ConfigureAwait(false);
                if (last.State is AppRunState.Running or AppRunState.Degraded)
                    return new RunResult(true, "已重启: " + last.Detail);
            }

            return RunResult.Fail("重启命令已执行，但服务在 " + waitSeconds.ToString(CultureInfo.InvariantCulture) +
                                  " 秒内未就绪: " + last.Detail);
        }

        RunResult stop = await StopAsync(app, timeoutSeconds, verifySeconds, cancellationToken).ConfigureAwait(false);
        if (!stop.Ok) return stop;
        RunResult start = await StartAsync(app, timeoutSeconds, cancellationToken).ConfigureAwait(false);
        return start;
    }

    public static async Task<RunResult> DeepStatusAsync(AppManifest app, int timeoutSeconds = 60, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (string.IsNullOrWhiteSpace(app.Run.Status))
            return RunResult.Fail("清单未配置 run.status");
        return await RunCommandAsync(app, app.Run.Status!, timeoutSeconds, timeoutSeconds, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RunResult> VerifyStoppedAsync(AppManifest app, int verifySeconds, CancellationToken cancellationToken)
    {
        int limit = Math.Max(0, verifySeconds);
        DateTime deadline = DateTime.UtcNow.AddSeconds(limit);
        AppStatus last = new(AppRunState.Unknown, "尚未探测");
        do
        {
            last = await _probe.ProbeAsync(app, cancellationToken).ConfigureAwait(false);
            if (last.State is not (AppRunState.Running or AppRunState.Degraded))
                return new RunResult(true, "已停止: " + last.Detail);
            if (DateTime.UtcNow >= deadline) break;
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
        while (true);

        return RunResult.Fail("停止命令已返回，但服务仍在运行: " + last.Detail);
    }

    private static int ResolveTimeout(AppManifest app, int? timeoutSeconds)
    {
        int timeout = timeoutSeconds ?? app.Run.TimeoutSeconds;
        return Math.Clamp(timeout, 1, 3600);
    }

    private static bool TryStartDetached(AppManifest app, string command, out string? error)
    {
        try
        {
            ProcessStartInfo info = BuildStartInfo(app, command, redirect: false);
            using Process? process = Process.Start(info);
            if (process is null)
            {
                error = "未能创建进程";
                return false;
            }
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or
                                       UnauthorizedAccessException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static async Task<RunResult> RunCommandAsync(
        AppManifest app,
        string command,
        int timeoutSeconds,
        int? originalTimeout,
        CancellationToken cancellationToken)
    {
        Process? process = null;
        try
        {
            ProcessStartInfo info = BuildStartInfo(app, command, redirect: true);
            process = Process.Start(info);
            if (process is null)
                return RunResult.Fail("命令执行失败: 未能创建进程");

            Task<string> outTask = ReadCappedAsync(process.StandardOutput);
            Task<string> errTask = ReadCappedAsync(process.StandardError);
            Task waitTask = process.WaitForExitAsync(cancellationToken);
            Task timeoutTask = Task.Delay(TimeSpan.FromSeconds(timeoutSeconds), cancellationToken);
            Task completed = await Task.WhenAny(waitTask, timeoutTask).ConfigureAwait(false);
            if (completed != waitTask)
            {
                TryKill(process);
                return RunResult.Fail("命令执行超时（" + timeoutSeconds.ToString(CultureInfo.InvariantCulture) + " 秒）", -1,
                    await SafeReadAsync(outTask).ConfigureAwait(false), await SafeReadAsync(errTask).ConfigureAwait(false));
            }

            await waitTask.ConfigureAwait(false);
            string output = await outTask.ConfigureAwait(false);
            string error = await errTask.ConfigureAwait(false);
            int exitCode = process.ExitCode;
            string message = exitCode == 0
                ? (originalTimeout.HasValue ? "完成" : "exit 0")
                : "exit " + exitCode.ToString(CultureInfo.InvariantCulture);
            return new RunResult(exitCode == 0, message, exitCode, output, error);
        }
        catch (OperationCanceledException)
        {
            if (process is not null) TryKill(process);
            throw;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or
                                       UnauthorizedAccessException or NotSupportedException)
        {
            return RunResult.Fail("命令执行失败: " + ex.Message);
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static async Task<string> SafeReadAsync(Task<string> task)
    {
        try
        {
            return await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
        {
            return string.Empty;
        }
    }

    private static async Task<string> ReadCappedAsync(StreamReader reader)
    {
        char[] buffer = new char[4096];
        StringBuilder text = new();
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false)) > 0)
        {
            int remaining = MaxCapturedChars - text.Length;
            if (remaining <= 0) continue;
            text.Append(buffer, 0, Math.Min(read, remaining));
        }
        return text.ToString();
    }

    private static ProcessStartInfo BuildStartInfo(AppManifest app, string command, bool redirect)
    {
        ProcessStartInfo info = new()
        {
            WorkingDirectory = app.EffectiveDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
        };
        info.Environment["LAUNCHERHUB_NONINTERACTIVE"] = "1";
        foreach (KeyValuePair<string, string> pair in app.Run.Env)
            info.Environment[pair.Key] = pair.Value;

        if (OperatingSystem.IsWindows())
        {
            switch (app.Run.Shell)
            {
                case ShellKind.Cmd:
                    info.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                    info.Arguments = "/d /s /c \"" + command + "\"";
                    return info;
                case ShellKind.PowerShell:
                    info.FileName = "powershell.exe";
                    info.ArgumentList.Add("-NoProfile");
                    info.ArgumentList.Add("-ExecutionPolicy");
                    info.ArgumentList.Add("Bypass");
                    info.ArgumentList.Add("-Command");
                    info.ArgumentList.Add(command);
                    return info;
                default:
                    ApplyDirect(info, command);
                    return info;
            }
        }

        switch (app.Run.Shell)
        {
            case ShellKind.PowerShell:
                info.FileName = "pwsh";
                info.ArgumentList.Add("-NoProfile");
                info.ArgumentList.Add("-Command");
                info.ArgumentList.Add(command);
                return info;
            case ShellKind.Cmd:
                info.FileName = "/bin/sh";
                info.ArgumentList.Add("-c");
                info.ArgumentList.Add(command);
                return info;
            default:
                ApplyDirect(info, command);
                return info;
        }
    }

    private static void ApplyDirect(ProcessStartInfo info, string command)
    {
        List<string> parts = SplitCommandLine(command);
        if (parts.Count == 0)
        {
            info.FileName = command;
            return;
        }
        info.FileName = parts[0];
        for (int i = 1; i < parts.Count; i++) info.ArgumentList.Add(parts[i]);
    }

    private static List<string> SplitCommandLine(string command)
    {
        List<string> parts = new();
        StringBuilder current = new();
        bool quoted = false;
        foreach (char c in command)
        {
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (!quoted && char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts;
    }

    private static int KillMatchingProcesses(AppManifest app)
    {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string root = app.EffectiveDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                      Path.DirectorySeparatorChar;
        int killed = 0;
        foreach (string expected in app.ExpectProcess)
        {
            string name = expected.Trim();
            if (name.Length == 0) continue;
            if (OperatingSystem.IsWindows() && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name = name[..^4];

            Process[] candidates;
            try
            {
                candidates = Process.GetProcessesByName(name);
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            foreach (Process process in candidates)
            {
                using (process)
                {
                    if (!MatchesProcess(process, app, root, comparison)) continue;
                    try
                    {
                        process.Kill(entireProcessTree: true);
                        killed++;
                    }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                    {
                        // A process that exited between enumeration and Kill is already stopped.
                    }
                }
            }
        }
        return killed;
    }

    private static bool MatchesProcess(Process process, AppManifest app, string root, StringComparison comparison)
    {
        string? path = ProcessInspector.TryGetExecutablePath(process);
        if (app.ExpectPath.Count > 0)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (!app.ExpectPath.Any(token => SameFile(path, ManifestPaths.Resolve(token, app.ManifestPath), comparison)))
                return false;
        }
        else if (!string.IsNullOrEmpty(path) && !path.StartsWith(root, comparison))
        {
            return false;
        }

        if (app.ExpectCommandLine.Count > 0)
        {
            string? commandLine = ProcessInspector.TryGetCommandLine(process.Id);
            if (string.IsNullOrEmpty(commandLine)) return false;
            if (app.ExpectCommandLine.Any(token => commandLine.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0))
                return false;
        }
        return true;
    }

    private static bool SameFile(string actual, string? expected, StringComparison comparison)
    {
        if (string.IsNullOrEmpty(expected)) return false;
        try
        {
            return string.Equals(Path.GetFullPath(actual), Path.GetFullPath(expected), comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            // The process may have exited on its own while the timeout was firing.
        }
    }
}
