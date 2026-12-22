using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LauncherHub.Core
{
    internal interface IAutomationClock
    {
        DateTime Now { get; }
    }

    internal sealed class SystemClock : IAutomationClock
    {
        public DateTime Now { get { return DateTime.Now; } }
    }

    /// <summary>Deterministic clock for the self test; time never moves on its own.</summary>
    internal sealed class FakeClock : IAutomationClock
    {
        public DateTime Value = new DateTime(2026, 1, 5, 7, 0, 0); // Monday
        public DateTime Now { get { return Value; } }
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
                try
                {
                    var info = new LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
                    if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
                    var idle = (long)GetTickCount64() - info.Time;
                    if (idle < 0) return TimeSpan.Zero;
                    return TimeSpan.FromMilliseconds(idle);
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
        public TimeSpan IdleFor { get { return Value; } }
    }

    internal interface IProcessSource
    {
        /// <summary>Lower-case image names, including the ".exe" suffix.</summary>
        HashSet<string> Images();
    }

    internal sealed class SystemProcessSource : IProcessSource
    {
        public HashSet<string> Images()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        var name = p.ProcessName;
                        if (!string.IsNullOrEmpty(name)) set.Add(name.ToLowerInvariant() + ".exe");
                    }
                    finally
                    {
                        p.Dispose();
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
        public HashSet<string> Set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Images() { return new HashSet<string>(Set, StringComparer.OrdinalIgnoreCase); }
    }

    internal sealed class AutomationOutcome
    {
        public bool Ok;
        public string Detail = "";
        public string Command = "";
        public RunResult Result;

        public static AutomationOutcome Fail(string detail)
        {
            return new AutomationOutcome { Ok = false, Detail = detail };
        }
    }

    internal interface IAutomationActions
    {
        bool IsRunning(AppManifest app);
        AutomationOutcome Start(AppManifest app);
        AutomationOutcome Stop(AppManifest app);
        AutomationOutcome Restart(AppManifest app);
        AutomationOutcome RunCommand(AppManifest app);
    }

    /// <summary>Bridges the engine to the same ProcessRunner/StatusProbe the UI uses.</summary>
    internal sealed class ProcessAutomationActions : IAutomationActions
    {
        private readonly ProcessRunner _runner = new ProcessRunner();
        private readonly StatusProbe _probe = new StatusProbe();

        public bool IsRunning(AppManifest app)
        {
            if (app == null) return false;
            var probe = _probe.Fast(app);
            return probe.State == AppState.Running || probe.State == AppState.Degraded;
        }

        public AutomationOutcome Start(AppManifest app) { return RunKey(app, "start"); }

        /// <summary>"run" means: execute the app's command once (a one-shot action).</summary>
        public AutomationOutcome RunCommand(AppManifest app) { return RunKey(app, "start"); }

        public AutomationOutcome Stop(AppManifest app)
        {
            if (app == null) return AutomationOutcome.Fail("未知应用");
            var result = _runner.Stop(app, null, 20, null);
            return FromRun(result, app);
        }

        public AutomationOutcome Restart(AppManifest app)
        {
            if (app == null) return AutomationOutcome.Fail("未知应用");
            if (app.Run.HasRestart) return RunKey(app, "restart");
            var stop = Stop(app);
            if (!stop.Ok) return stop;
            return Start(app);
        }

        private AutomationOutcome RunKey(AppManifest app, string key)
        {
            if (app == null) return AutomationOutcome.Fail("未知应用");
            if (!app.Run.HasCommand(key)) return AutomationOutcome.Fail("没有 " + key + " 命令");
            var result = _runner.Run(app, key, null, null);
            return FromRun(result, app);
        }

        private static AutomationOutcome FromRun(RunResult result, AppManifest app)
        {
            var outcome = new AutomationOutcome();
            outcome.Result = result;
            outcome.Command = result.CommandText;
            outcome.Ok = result != null && result.Ok;
            if (result == null) outcome.Detail = "没有返回结果";
            else if (!outcome.Ok) outcome.Detail = FirstLine(result.Error ?? result.StdErr ?? result.Status ?? "失败");
            else outcome.Detail = result.Status ?? "成功";
            return outcome;
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx < 0 ? text : text.Substring(0, idx);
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
        private readonly string _path;
        private const long MaxBytes = 1024 * 1024;
        private static readonly object Gate = new object();

        public HubAutomationLog(string stateDirectory)
        {
            _path = Path.Combine(stateDirectory, "automation.log");
        }

        public string FilePath { get { return _path; } }

        public void Info(string message) { Write("INFO", message); }
        public void Warn(string message) { Write("WARN", message); }
        public void Error(string message) { Write("ERROR", message); }

        private void Write(string level, string message)
        {
            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + level + "] " + message;
            try
            {
                lock (Gate)
                {
                    var dir = Path.GetDirectoryName(_path);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    if (File.Exists(_path) && new FileInfo(_path).Length > MaxBytes)
                    {
                        var old = _path + ".1";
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
            if (level == "ERROR") HubLog.Error("automation: " + message);
            else if (level == "WARN") HubLog.Warn("automation: " + message);
            else HubLog.Info("automation: " + message);
        }
    }

    internal sealed class MemoryAutomationLog : IAutomationLog
    {
        public readonly List<string> Lines = new List<string>();
        public void Info(string message) { Lines.Add("INFO " + message); }
        public void Warn(string message) { Lines.Add("WARN " + message); }
        public void Error(string message) { Lines.Add("ERROR " + message); }
    }

    /// <summary>A stable identity for "this boot", used to run hub-start rules only once per login.</summary>
    internal static class AutomationBoot
    {
        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        private static string _cached;
        private static DateTime _cachedAt;

        public static string Id
        {
            get
            {
                var now = DateTime.UtcNow;
                if (_cached != null && (now - _cachedAt).TotalSeconds < 30) return _cached;
                try
                {
                    var boot = now.AddMilliseconds(-(long)GetTickCount64());
                    // Ten-minute bucket: immune to small clock corrections, stable within a login.
                    var bucket = new DateTime(boot.Year, boot.Month, boot.Day, boot.Hour, boot.Minute / 10 * 10, 0, DateTimeKind.Utc);
                    _cached = bucket.ToString("yyyyMMddHHmm");
                }
                catch (Exception)
                {
                    _cached = now.ToString("yyyyMMdd");
                }
                _cachedAt = now;
                return _cached;
            }
        }
    }
}
