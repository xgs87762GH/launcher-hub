using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LauncherHub.Core.Manifests;

namespace LauncherHub.Core.Probing;

/// <summary>The result of a quick status probe. It never runs application scripts.</summary>
public sealed record AppStatus(AppRunState State, string Detail);

/// <summary>Probes application liveness without running user scripts.</summary>
public interface IAppStatusProbe
{
    Task<AppStatus> ProbeAsync(AppManifest app, CancellationToken cancellationToken = default);
}

/// <summary>
/// Quick, side-effect-free liveness probe shared by the UI and automation. Order mirrors the
/// legacy launcher: HTTP health, TCP health, declared ports, then process identity.
/// </summary>
public sealed class StatusProbe : IAppStatusProbe, IDisposable
{
    private readonly HttpClient _http;
    private readonly TimeSpan _timeout;

    public StatusProbe(int timeoutMs = ProbeSpec.DefaultTimeoutMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
        _timeout = TimeSpan.FromMilliseconds(timeoutMs);
        SocketsHttpHandler handler = new()
        {
            UseProxy = false,
            ConnectTimeout = _timeout,
        };
        _http = new HttpClient(handler)
        {
            Timeout = _timeout,
        };
    }

    public async Task<AppStatus> ProbeAsync(AppManifest app, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (app.Health.IsHttp)
        {
            AppStatus http = await ProbeHttpAsync(app, cancellationToken).ConfigureAwait(false);
            if (http.State != AppRunState.Stopped || !HasAnyPort(app))
                return http;

            string? listeningPort = await Task.Run(() => FirstListeningPort(app), cancellationToken).ConfigureAwait(false);
            return listeningPort is null
                ? http
                : new AppStatus(AppRunState.Degraded, http.Detail + "，但端口 " + listeningPort + " 正在监听");
        }

        if (app.Health.IsTcp)
        {
            bool ok = await CanConnectAsync(app.Health.Host!, app.Health.Port, cancellationToken).ConfigureAwait(false);
            string detail = "tcp " + app.Health.Host + ":" + app.Health.Port;
            return new AppStatus(ok ? AppRunState.Running : AppRunState.Stopped, ok ? detail + " 已连接" : detail + " 不可达");
        }

        if (HasAnyPort(app))
        {
            string? listeningPort = await Task.Run(() => FirstListeningPort(app), cancellationToken).ConfigureAwait(false);
            if (listeningPort is not null)
                return new AppStatus(AppRunState.Running, "端口 " + listeningPort + " 正在监听");

            return new AppStatus(AppRunState.Stopped, "端口 " + string.Join("/", AllPorts(app)) + " 未监听");
        }

        if (app.ExpectProcess.Count > 0)
        {
            return await Task.Run(() => ProbeProcess(app, cancellationToken), cancellationToken).ConfigureAwait(false);
        }

        return new AppStatus(AppRunState.Unknown, "未声明探针");
    }

    private async Task<AppStatus> ProbeHttpAsync(AppManifest app, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await _http
                .GetAsync(app.Health.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            int code = (int)response.StatusCode;
            bool ok = app.Health.ExpectStatus > 0
                ? code == app.Health.ExpectStatus
                : (code is >= 200 and < 400) || code is 401 or 403;
            return new AppStatus(ok ? AppRunState.Running : AppRunState.Stopped, "http " + code);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AppStatus(AppRunState.Stopped, "http 超时");
        }
        catch (HttpRequestException ex)
        {
            return new AppStatus(AppRunState.Stopped, "http 失败: " + ex.Message);
        }
    }

    private async Task<bool> CanConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        try
        {
            using TcpClient client = new();
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_timeout);
            await client.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            return false;
        }
    }

    private static IEnumerable<int> AllPorts(AppManifest app)
    {
        HashSet<int> seen = new();
        foreach (int port in app.AllPorts())
        {
            if (seen.Add(port)) yield return port;
        }

        if (app.Health.Port > 0 && seen.Add(app.Health.Port))
            yield return app.Health.Port;
    }

    private static bool HasAnyPort(AppManifest app) => AllPorts(app).Any();

    private static string? FirstListeningPort(AppManifest app)
    {
        IPEndPoint[]? listeners;
        try
        {
            listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
        }
        catch (NetworkInformationException)
        {
            return null;
        }

        foreach (int port in AllPorts(app))
        {
            foreach (IPEndPoint listener in listeners)
            {
                if (listener.Port == port)
                    return port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        return null;
    }

    private static AppStatus ProbeProcess(AppManifest app, CancellationToken cancellationToken)
    {
        foreach (string expected in app.ExpectProcess)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = expected.Trim();
            if (name.Length == 0) continue;
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4);

            Process[] candidates;
            try
            {
                candidates = Process.GetProcessesByName(name);
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            try
            {
                foreach (Process process in candidates)
                {
                    bool matches = MatchesPath(process, app);
                    if (matches && app.ExpectCommandLine.Count > 0)
                        matches = MatchesCommandLine(process, app.ExpectCommandLine);
                    if (matches)
                        return new AppStatus(AppRunState.Running, "进程 " + process.ProcessName + "(" + process.Id + ")");
                }
            }
            finally
            {
                foreach (Process process in candidates) process.Dispose();
            }
        }

        return new AppStatus(AppRunState.Stopped, "未找到进程 " + string.Join("/", app.ExpectProcess));
    }

    private static bool MatchesPath(Process process, AppManifest app)
    {
        if (app.ExpectPath.Count == 0) return true;

        string? actual = TryGetExecutablePath(process);
        if (string.IsNullOrEmpty(actual)) return false;

        foreach (string token in app.ExpectPath)
        {
            string? expected = ManifestPaths.Resolve(token, app.ManifestPath);
            if (string.IsNullOrEmpty(expected)) continue;

            StringComparison comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            if (string.Equals(Path.GetFullPath(actual), Path.GetFullPath(expected), comparison))
                return true;
        }

        return false;
    }

    private static bool MatchesCommandLine(Process process, IReadOnlyList<string> tokens)
    {
        string? commandLine = ProcessInspector.TryGetCommandLine(process.Id);
        if (string.IsNullOrEmpty(commandLine)) return false;

        foreach (string token in tokens)
        {
            if (commandLine.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0)
                return false;
        }

        return true;
    }

    private static string? TryGetExecutablePath(Process process) => ProcessInspector.TryGetExecutablePath(process);

    public void Dispose() => _http.Dispose();
}

/// <summary>Best-effort process inspection that does not depend on Windows Management Instrumentation.</summary>
internal static class ProcessInspector
{
    private const int ProcessCommandLineInformation = 60;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    public static string? TryGetExecutablePath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    public static string? TryGetCommandLine(int pid)
    {
        try
        {
            if (OperatingSystem.IsLinux())
                return ReadLinuxCommandLine(pid);
            if (OperatingSystem.IsWindows())
                return ReadWindowsCommandLine(pid);
            return ReadPsCommandLine(pid);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                                       ArgumentException or System.ComponentModel.Win32Exception or
                                       NotSupportedException)
        {
            return null;
        }
    }

    private static string? ReadLinuxCommandLine(int pid)
    {
        byte[] bytes = File.ReadAllBytes("/proc/" + pid.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/cmdline");
        if (bytes.Length == 0) return string.Empty;
        return System.Text.Encoding.UTF8.GetString(bytes).Replace('\0', ' ').TrimEnd();
    }

    private static string? ReadPsCommandLine(int pid)
    {
        using Process ps = Process.Start(new ProcessStartInfo("ps")
        {
            ArgumentList = { "-p", pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "-o", "command=" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("ps is unavailable.");
        string text = ps.StandardOutput.ReadToEnd();
        ps.WaitForExit(2000);
        return text.Trim();
    }

    private static string? ReadWindowsCommandLine(int pid)
    {
        using Process process = Process.GetProcessById(pid);
        IntPtr handle = process.Handle;
        int status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out int size);
        if (status != StatusInfoLengthMismatch || size <= 0) return null;

        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            status = NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, size, out _);
            if (status != 0) return null;

            UnicodeString value = Marshal.PtrToStructure<UnicodeString>(buffer);
            if (value.Buffer == IntPtr.Zero || value.Length == 0) return string.Empty;
            return Marshal.PtrToStringUni(value.Buffer, value.Length / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int informationClass, IntPtr information, int length, out int returnLength);
}
