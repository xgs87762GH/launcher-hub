using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Processes;
using LauncherHub.Core.Probing;

namespace LauncherHub.Core;

internal interface IAutomationClock
{
    DateTime Now { get; }
}

internal sealed class SystemClock : IAutomationClock
{
    public DateTime Now => DateTime.Now;
}

internal sealed class FakeClock : IAutomationClock
{
    public DateTime Value = new(2026, 1, 5, 7, 0, 0); // Monday
    public DateTime Now => Value;
}

internal interface IIdleSource
{
    TimeSpan IdleFor { get; }
}

internal sealed class SystemIdleSource : IIdleSource
{
    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("kernel32.dll")]
    private static extern ulong GetTickCount64();

    public TimeSpan IdleFor
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return TimeSpan.Zero;
            try
            {
                var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
                if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
                long idle = (long)GetTickCount64() - info.Time;
                return idle < 0 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(idle);
            }
            catch (Exception)
            {
                return TimeSpan.Zero;
            }
        }
    }
}

internal sealed class FakeIdleSource : IIdleSource
{
    public TimeSpan Value = TimeSpan.Zero;
    public TimeSpan IdleFor => Value;
}

internal interface IProcessSource
{
    /// <summary>Lower-case image names, also including names without the extension where applicable.</summary>
    HashSet<string> Images();
}

internal sealed class SystemProcessSource : IProcessSource
{
    public HashSet<string> Images()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (Process process in Process.GetProcesses())
            {
                try
                {
                    string? name = process.ProcessName;
                    if (string.IsNullOrEmpty(name)) continue;
                    set.Add(name.ToLowerInvariant() + ".exe");
                    set.Add(name.ToLowerInvariant());
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception)
        {
            // A process can exit between enumeration and inspection; a partial snapshot is fine.
        }
        return set;
    }
}

internal sealed class FakeProcessSource : IProcessSource
{
    public HashSet<string> Set = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Images() => new(Set, StringComparer.OrdinalIgnoreCase);
}

internal sealed class AutomationOutcome
{
    public bool Ok;
    public string Detail = "";
    public string Command = "";

    public static AutomationOutcome Fail(string detail) => new() { Ok = false, Detail = detail };
}

internal interface IAutomationActions
{
    bool IsRunning(AppManifest app);
    AutomationOutcome Start(AppManifest app);
    AutomationOutcome Stop(AppManifest app);
    AutomationOutcome Restart(AppManifest app);
    AutomationOutcome RunCommand(AppManifest app);
}

/// <summary>
/// Bridges the engine to the same ProcessRunner/StatusProbe the UI uses. The engine runs on its
/// own background loop, so the synchronous facade cannot block a UI thread.
/// </summary>
internal sealed class ProcessAutomationActions : IAutomationActions
{
    private readonly ProcessRunner _runner;
    private readonly StatusProbe _probe;

    public ProcessAutomationActions(IAppStatusProbe? probe = null)
    {
        _probe = probe as StatusProbe ?? new StatusProbe();
        _runner = new ProcessRunner(_probe);
    }

    public bool IsRunning(AppManifest app)
    {
        if (app is null) return false;
#pragma warning disable CA1849 // background automation loop has no UI thread
        AppStatus status = _probe.ProbeAsync(app).GetAwaiter().GetResult();
#pragma warning restore CA1849
        return status.State is AppRunState.Running or AppRunState.Degraded;
    }

    public AutomationOutcome Start(AppManifest app) => RunKey(app, "start");
    public AutomationOutcome RunCommand(AppManifest app) => RunKey(app, "start");

    public AutomationOutcome Stop(AppManifest app) => RunKey(app, "stop");
    public AutomationOutcome Restart(AppManifest app) => RunKey(app, "restart");

    private AutomationOutcome RunKey(AppManifest app, string key)
    {
        if (app is null) return AutomationOutcome.Fail("未知应用");
        try
        {
            RunResult result;
#pragma warning disable CA1849 // background automation loop has no UI thread
            result = key switch
            {
                "stop" => _runner.StopAsync(app).GetAwaiter().GetResult(),
                "restart" => _runner.RestartAsync(app).GetAwaiter().GetResult(),
                _ => _runner.StartAsync(app).GetAwaiter().GetResult(),
            };
#pragma warning restore CA1849
            return new AutomationOutcome
            {
                Ok = result.Ok,
                Detail = result.Ok ? result.Message : result.Error.Length > 0 ? result.Error : result.Message,
                Command = key
            };
        }
        catch (Exception ex)
        {
            return AutomationOutcome.Fail(ex.Message);
        }
    }
}

internal interface IAutomationLog
{
    void Info(string message);
    void Warn(string message);
    void Error(string message);
}

internal sealed class HubAutomationLog : IAutomationLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();
    private readonly string _path;

    public HubAutomationLog(string stateDirectory)
    {
        _path = Path.Combine(stateDirectory, "automation.log");
    }

    public string FilePath => _path;

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERROR", message);

    private void Write(string level, string message)
    {
        string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " [" + level + "] " + message;
        try
        {
            lock (Gate)
            {
                string? dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(_path) && new FileInfo(_path).Length > MaxBytes)
                {
                    string old = _path + ".1";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(_path, old);
                }
                File.AppendAllText(_path, line + Environment.NewLine, new UTF8Encoding(false));
            }
        }
        catch (Exception)
        {
            // Logging must never take the engine down.
        }
    }
}

internal sealed class MemoryAutomationLog : IAutomationLog
{
    private readonly object _gate = new();
    public readonly List<string> Lines = new();

    public void Info(string message) => Add("INFO " + message);
    public void Warn(string message) => Add("WARN " + message);
    public void Error(string message) => Add("ERROR " + message);

    private void Add(string line)
    {
        lock (_gate) Lines.Add(line);
    }
}

/// <summary>A stable identity for "this boot", used to run hub-start rules once per system start.</summary>
internal static class AutomationBoot
{
    private static string? _cached;
    private static DateTime _cachedAt;

    public static string Id
    {
        get
        {
            DateTime now = DateTime.UtcNow;
            if (_cached is not null && (now - _cachedAt).TotalSeconds < 30) return _cached;
            try
            {
                long uptime = Environment.TickCount64;
                DateTime boot = now.AddMilliseconds(-uptime);
                DateTime bucket = new(boot.Year, boot.Month, boot.Day, boot.Hour, boot.Minute / 10 * 10, 0, DateTimeKind.Utc);
                _cached = bucket.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                _cached = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            }
            _cachedAt = now;
            return _cached;
        }
    }
}
