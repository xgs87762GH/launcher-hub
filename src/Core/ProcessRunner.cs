using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LauncherHub.Core
{
    public class RunResult
    {
        public string AppId;
        public string CommandKey;
        public string CommandText;      // the fragment the user would type (copy-paste reproducible)
        public string Spawn;            // what was actually launched (base64 payload elided)
        public string WorkingDirectory;
        public int ExitCode = -1;
        public bool Started;
        public bool TimedOut;
        public double DurationMs;
        public string StdOut = string.Empty;
        public string StdErr = string.Empty;
        public string Error;

        /// <summary>Parsed `status -Json` body (null when the command printed no object).</summary>
        public StatusReport Body;
        /// <summary>Why the body could not be parsed, or why it contradicts the exit code.</summary>
        public string BodyError;

        /// <summary>
        /// Set by ProcessRunner.Stop: did the probe agree that the app actually stopped?
        /// null means "not checked" (a plain run, not a verified stop).
        /// </summary>
        public bool? PostStopped;
        public string PostDetail;

        public bool Ok
        {
            get
            {
                if (!Started || TimedOut || ExitCode != 0) return false;
                // exit 0 from a stop script is only half the answer: the service must
                // also be gone. Otherwise the UI would say "stopped" while it still runs.
                return PostStopped != false;
            }
        }

        public string Status
        {
            get
            {
                if (!Started) return "not-started";
                if (TimedOut) return "timeout";
                return ExitCode == 0 ? "ok" : "exit " + ExitCode;
            }
        }

        public string TailOut(int lines)
        {
            return Tail(StdOut, lines);
        }

        public string TailErr(int lines)
        {
            return Tail(StdErr, lines);
        }

        private static string Tail(string text, int lines)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var arr = text.Replace("\r\n", "\n").Split('\n');
            int start = Math.Max(0, arr.Length - lines);
            var sb = new StringBuilder();
            for (int i = start; i < arr.Length; i++)
            {
                if (arr[i].Length == 0 && i == arr.Length - 1) continue;
                sb.AppendLine(arr[i]);
            }
            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>
    /// Runs one manifest command and captures its output.
    /// The hub executes the *same* command the project's own menu executes; it never
    /// owns the long-running service process (see docs/DESIGN.md §2).
    /// </summary>
    public class ProcessRunner
    {
        public RunResult Run(AppManifest app, string key, int? timeoutSeconds = null, Action<string> onStdOut = null)
        {
            var result = new RunResult
            {
                AppId = app == null ? "?" : app.Id,
                CommandKey = key,
                WorkingDirectory = app == null ? Environment.CurrentDirectory : app.EffectiveDirectory
            };

            if (app == null)
            {
                result.Error = "app 为空";
                return result;
            }

            var command = app.Run.For(key);
            if (string.IsNullOrWhiteSpace(command))
            {
                // A process-profile app (IDE, tray tool) usually has no stop script.
                // Stopping then means: kill the matching process, but only when its image
                // lives under workingDirectory, so a same-named app elsewhere survives.
                if (key == "stop" && app.ExpectProcess.Count > 0)
                    return StopByProcess(app, result);

                result.Error = "manifest 未配置 run." + key;
                return result;
            }
            result.CommandText = command.Trim();

            // Projects that ship a -Json switch get it automatically for deep status,
            // so the hub receives a machine-readable snapshot instead of a text table.
            if (key == "status" && app.Run.StatusJson &&
                result.CommandText.IndexOf("-Json", StringComparison.OrdinalIgnoreCase) < 0)
            {
                result.CommandText += " -Json";
            }

            if (app.Elevated) return RunElevated(app, result, result.CommandText, timeoutSeconds);

            // A service start script *is* the host of the service (it runs in the
            // foreground until the service exits). Waiting for it would burn the whole
            // timeout and then kill the very process we just started — the hub must
            // launch it detached and let the probes decide readiness.
            if (key == "start" && app.EffectiveProfile == AppManifest.ProfileService)
                return StartService(app, result, result.CommandText, timeoutSeconds);

            ProcessStartInfo psi;
            try
            {
                psi = BuildStartInfo(app, result.CommandText);
            }
            catch (Exception ex)
            {
                result.Error = "构造命令失败: " + ex.Message;
                return result;
            }

            result.Spawn = DescribeSpawn(psi, app.Run.Shell);

            var sw = Stopwatch.StartNew();
            Process process = null;
            try
            {
                process = Process.Start(psi);
                if (process == null)
                {
                    result.Error = "Process.Start 返回 null";
                    return result;
                }
                result.Started = true;

                // GUI apps never exit on their own: waiting for exit would burn the whole
                // timeout and then kill the very window we just opened. Launch and return.
                if (key == "start" && (app.EffectiveProfile == AppManifest.ProfileProcess ||
                                       app.EffectiveProfile == AppManifest.ProfileAction))
                {
                    result.ExitCode = 0;
                    result.DurationMs = sw.Elapsed.TotalMilliseconds;
                    result.StdOut = "launched pid " + process.Id;
                    try { process.Dispose(); } catch { }
                    return result;
                }

                // Collect asynchronously: a detached grandchild (the service we just started)
                // can inherit the pipe and keep it open forever, so never block on ReadToEnd.
                var outBuf = new StringBuilder();
                var errBuf = new StringBuilder();
                var outDone = new ManualResetEventSlim(false);
                var errDone = new ManualResetEventSlim(false);
                process.OutputDataReceived += (s, e) =>
                {
                    if (e.Data == null) outDone.Set();
                    else
                    {
                        lock (outBuf) AppendBounded(outBuf, e.Data);
                        // A long stop (a VM guest shutting down) prints progress; the GUI
                        // forwards these lines to the log pane so it is not a silent wait.
                        if (onStdOut != null) { try { onStdOut(e.Data); } catch { } }
                    }
                };
                process.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data == null) errDone.Set();
                    else lock (errBuf) AppendBounded(errBuf, e.Data);
                };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                int timeout = timeoutSeconds ?? app.Run.TimeoutSeconds;
                if (timeout <= 0) timeout = 120;

                bool exited = process.WaitForExit(timeout * 1000);
                if (!exited)
                {
                    result.TimedOut = true;
                    KillTree(process.Id);
                    process.WaitForExit(5000);
                }

                // bounded drain: whatever arrived by now is what we report
                outDone.Wait(1500);
                errDone.Wait(1500);
                result.StdOut = TakeBounded(outBuf);
                result.StdErr = TakeBounded(errBuf);

                result.ExitCode = result.TimedOut ? -2 : SafeExitCode(process);
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            finally
            {
                if (process != null)
                {
                    try { if (!process.HasExited) KillTree(process.Id); } catch { }
                    try { process.Dispose(); } catch { }
                }
                sw.Stop();
                result.DurationMs = sw.Elapsed.TotalMilliseconds;
            }

            // The status body is parsed only for `status` runs: it is the machine contract
            // the hub prefers over a raw exit code (docs/SCRIPT-SPEC.md LSC-012..014).
            if (key == "status" && result.Started && !result.TimedOut)
            {
                string parseError;
                result.Body = StatusReport.TryParse(result.StdOut, out parseError);
                result.BodyError = parseError;
            }

            return result;
        }

        /// <summary>
        /// Runs the stop command, then asks the probe whether the app is really gone.
        /// A script can exit 0 while the service is still alive (wrong PID, foreign process
        /// holding the port, guest ignoring shutdown); reporting that as success is what
        /// makes an app look impossible to stop.
        /// </summary>
        public RunResult Stop(AppManifest app, int? timeoutSeconds = null, int verifySeconds = 20, Action<string> onStdOut = null)
        {
            var result = Run(app, "stop", timeoutSeconds, onStdOut);
            if (app == null || !result.Started) return result;

            if (app.EffectiveProfile == AppManifest.ProfileAction)
            {
                result.PostStopped = result.ExitCode == 0;
                return result;
            }

            var probe = new StatusProbe();
            var last = probe.Fast(app);
            var deadline = DateTime.UtcNow.AddSeconds(Math.Max(1, verifySeconds));
            while (DateTime.UtcNow < deadline)
            {
                if (last.State != AppState.Running && last.State != AppState.Degraded) break;
                Thread.Sleep(400);
                last = probe.Fast(app);
            }

            bool gone = last.State != AppState.Running && last.State != AppState.Degraded;
            result.PostStopped = gone;
            result.PostDetail = last.Detail;
            if (result.ExitCode == 0 && !gone)
                result.Error = "停止脚本已返回（exit 0），但服务仍在运行: " + last.Detail;
            return result;
        }

        private static int SafeExitCode(Process p)
        {
            try { return p.ExitCode; }
            catch { return -1; }
        }

        /// <summary>
        /// Starts a service-profile app without owning it.
        /// 1) never start what already runs (the project's start script usually stops the
        ///    old instance first, so a redundant start would restart a live service);
        /// 2) launch detached, so no timeout, hub exit or crash can kill the service;
        /// 3) report readiness from the probes, never from "I clicked start";
        /// 4) watch the launcher while waiting: a script that dies with a non-zero code
        ///    before the probe is ready is a failure, not "triggered" - otherwise a typo
        ///    in a script looks exactly like a slow start for the whole timeout.
        /// </summary>
        private RunResult StartService(AppManifest app, RunResult result, string command, int? timeoutSeconds)
        {
            var sw = Stopwatch.StartNew();

            if (app.Singleton)
            {
                try
                {
                    var before = new StatusProbe().Fast(app);
                    if (before.State == AppState.Running || before.State == AppState.Degraded)
                    {
                        result.Started = true;
                        result.ExitCode = 0;
                        result.StdOut = "已在运行（" + before.Detail + "），跳过启动";
                        result.DurationMs = sw.Elapsed.TotalMilliseconds;
                        return result;
                    }
                }
                catch
                {
                    // A failed probe must not block a legitimate start.
                }
            }

            ProcessStartInfo psi;
            try
            {
                psi = BuildStartInfo(app, command, true);
            }
            catch (Exception ex)
            {
                result.Error = "构造命令失败: " + ex.Message;
                return result;
            }
            result.Spawn = DescribeSpawn(psi, app.Run.Shell);

            Process proc;
            try
            {
                proc = Process.Start(psi);
                if (proc == null)
                {
                    result.Error = "Process.Start 返回 null";
                    return result;
                }
                result.Started = true;
                result.StdOut = "已触发启动（pid " + proc.Id + "，已脱离 hub）";
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                return result;
            }

            int timeout = timeoutSeconds ?? app.Run.TimeoutSeconds;
            if (timeout <= 0) timeout = 120;
            int wait = Math.Min(timeout, 30);
            var deadline = DateTime.UtcNow.AddSeconds(wait);

            ProbeResult last = null;
            bool exited = false;
            int childExit = 0;
            DateTime exitAt = DateTime.MinValue;

            try
            {
                while (DateTime.UtcNow < deadline)
                {
                    try
                    {
                        last = new StatusProbe().Fast(app);
                        if (last.State == AppState.Running || last.State == AppState.Degraded) break;
                    }
                    catch
                    {
                        // probing is advisory here; the caller re-probes anyway
                    }

                    bool done;
                    try { done = proc.HasExited; }
                    catch { done = true; }

                    if (done)
                    {
                        exited = true;
                        if (exitAt == DateTime.MinValue) exitAt = DateTime.UtcNow;
                        try { childExit = proc.ExitCode; }
                        catch { childExit = -1; }

                        // non-zero exit before readiness: fail now, do not burn the window
                        if (childExit != 0) break;

                        // exited cleanly: a launcher that spawned the real service gives it
                        // a short grace period, then we stop waiting and say so honestly
                        if ((DateTime.UtcNow - exitAt).TotalSeconds > 10) break;
                    }

                    Thread.Sleep(700);
                }
            }
            finally
            {
                try { proc.Dispose(); } catch { }
            }

            bool ready = last != null && (last.State == AppState.Running || last.State == AppState.Degraded);
            if (ready)
            {
                result.StdOut = "已启动（" + last.Detail + "）";
                result.ExitCode = 0;
            }
            else if (exited && childExit != 0)
            {
                result.ExitCode = childExit;
                result.Error = "启动脚本退出码 " + childExit + "，服务未就绪";
                result.StdOut = "启动失败：脚本在就绪前退出（exit " + childExit + "）";
            }
            else if (exited)
            {
                result.ExitCode = 0;
                result.StdOut = "启动脚本已结束（exit 0），" + wait + " 秒内尚未就绪；稍后刷新状态，或查看第 4 节日志";
            }
            else
            {
                result.ExitCode = 0;
                result.StdOut = "已触发启动，" + wait + " 秒内尚未就绪；稍后刷新状态，或查看第 4 节日志";
            }

            result.DurationMs = sw.Elapsed.TotalMilliseconds;
            return result;
        }

        /// <summary>
        /// UAC elevation cannot redirect stdout (ShellExecute), so the result carries the
        /// exit code and an explicit note instead of captured output.
        /// </summary>
        private RunResult RunElevated(AppManifest app, RunResult result, string command, int? timeoutSeconds)
        {
            var sw = Stopwatch.StartNew();
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/d /s /c \"chcp 65001>nul & set LAUNCHERHUB_NONINTERACTIVE=1 & " + command + "\"",
                WorkingDirectory = app.EffectiveDirectory,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            result.Spawn = "runas: " + command;

            try
            {
                using (var p = Process.Start(psi))
                {
                    if (p == null)
                    {
                        result.Error = "Process.Start 返回 null";
                        return result;
                    }
                    result.Started = true;
                    int timeout = timeoutSeconds ?? app.Run.TimeoutSeconds;
                    if (timeout <= 0) timeout = 120;

                    bool exited = p.WaitForExit(timeout * 1000);
                    if (!exited)
                    {
                        result.TimedOut = true;
                        try { p.Kill(); } catch { }
                    }
                    else
                    {
                        result.ExitCode = SafeExitCode(p);
                    }
                    result.StdOut = "(已提权: 输出不重定向，退出码 " + result.ExitCode + ")"
                                    + Environment.NewLine;
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                result.Error = ex.NativeErrorCode == 1223 ? "已取消 UAC 提权" : "提权失败: " + ex.Message;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            finally
            {
                sw.Stop();
                result.DurationMs = sw.Elapsed.TotalMilliseconds;
            }
            return result;
        }

        /// <param name="detached">
        /// Shell-execute launch with no redirected handles: the child survives the hub and
        /// nothing in this process can hold on to its pipes. Used for service starts.
        /// </param>
        private static ProcessStartInfo BuildStartInfo(AppManifest app, string command, bool detached = false)
        {
            var psi = new ProcessStartInfo
            {
                UseShellExecute = detached,
                CreateNoWindow = true,
                WindowStyle = detached ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal,
                RedirectStandardOutput = !detached,
                RedirectStandardError = !detached,
                RedirectStandardInput = false,
                WorkingDirectory = app.EffectiveDirectory
            };
            if (string.IsNullOrEmpty(psi.WorkingDirectory) || !System.IO.Directory.Exists(psi.WorkingDirectory))
                psi.WorkingDirectory = Environment.CurrentDirectory;

            // Standard*Encoding may only be set together with redirecting that stream, so a
            // detached (shell-execute) launch must leave both unset.
            if (!detached)
            {
                psi.StandardOutputEncoding = new UTF8Encoding(false);
                psi.StandardErrorEncoding = new UTF8Encoding(false);
            }

            // Contract flag: compliant scripts skip their double-click "pause" when this is set
            // (docs/SCRIPT-SPEC.md LSC-020). Set before manifest env so a project may override it.
            // ShellExecute ignores EnvironmentVariables, so a detached launch sets it in the shell.
            if (!detached) psi.EnvironmentVariables["LAUNCHERHUB_NONINTERACTIVE"] = "1";
            string envPrefix = detached ? "set \"LAUNCHERHUB_NONINTERACTIVE=1\" & " : string.Empty;

            foreach (var kv in app.Run.Env)
                if (!detached) psi.EnvironmentVariables[kv.Key] = kv.Value;

            switch (app.Run.Shell)
            {
                case ShellKind.Cmd:
                {
                    psi.FileName = "cmd.exe";
                    // chcp first: UTF-8 everywhere, so stdout decodes correctly on the hub side.
                    psi.Arguments = "/d /s /c \"chcp 65001>nul & " + envPrefix + command + "\"";
                    break;
                }
                case ShellKind.Direct:
                {
                    // An unquoted path with spaces ("C:\Tools\My App\app.exe") cannot be split
                    // reliably; when the whole command names a file, use it verbatim.
                    var whole = Environment.ExpandEnvironmentVariables(command.Trim());
                    if (!whole.StartsWith("\"") && System.IO.File.Exists(whole))
                    {
                        psi.FileName = whole;
                        psi.Arguments = string.Empty;
                        break;
                    }

                    string exe, args;
                    CommandLineUtil.SplitFirst(command, out exe, out args);
                    // direct spawn has no shell to expand %VARS%; do it here so manifests stay portable
                    var exePath = Environment.ExpandEnvironmentVariables(exe);
                    if (!Path.IsPathRooted(exePath))
                    {
                        // relative names resolve against the manifest's workingDirectory, not the hub's cwd
                        var candidate = Path.Combine(app.EffectiveDirectory, exePath);
                        if (File.Exists(candidate)) exePath = candidate;
                    }
                    psi.FileName = exePath;
                    psi.Arguments = Environment.ExpandEnvironmentVariables(args);
                    break;
                }
                default:
                {
                    // EncodedCommand avoids every quoting trap with -Command.
                    string script =
                        "$ProgressPreference='SilentlyContinue';" +
                        "[Console]::OutputEncoding=[Text.Encoding]::UTF8;" +
                        "$OutputEncoding=[Text.Encoding]::UTF8;" +
                        (detached ? "$env:LAUNCHERHUB_NONINTERACTIVE='1';" : string.Empty) +
                        "& {" + command + "}";
                    var payload = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                    psi.FileName = "powershell.exe";
                    psi.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + payload;
                    break;
                }
            }
            return psi;
        }

        private static string DescribeSpawn(ProcessStartInfo psi, ShellKind shell)
        {
            if (shell == ShellKind.PowerShell)
                return "powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand <base64>";
            return psi.FileName + " " + psi.Arguments;
        }

        /// <summary>
        /// Stop a process-profile app (no stop script). Name alone is not enough: the image
        /// must also live under workingDirectory, otherwise Cursor.exe installed elsewhere
        /// would be killed by a manifest that only shares its name.
        /// </summary>
        private RunResult StopByProcess(AppManifest app, RunResult result)
        {
            var sw = Stopwatch.StartNew();
            result.Started = true;
            result.CommandText = "(stop by process: " + string.Join(", ", app.ExpectProcess.ToArray()) + ")";

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in app.ExpectProcess)
            {
                var n = (raw ?? "").Trim();
                if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
                if (n.Length > 0) names.Add(n);
            }

            var dir = (app.EffectiveDirectory ?? "").TrimEnd('\\', '/');
            if (dir.Length > 0) dir += "\\";
            int me = Process.GetCurrentProcess().Id;
            int killed = 0;

            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == me) continue;
                    if (!names.Contains(p.ProcessName)) continue;

                    string path = null;
                    try { path = p.MainModule != null ? p.MainModule.FileName : null; }
                    catch { }
                    if (string.IsNullOrEmpty(path)) continue;      // no access: do not guess
                    if (dir.Length > 0 && !path.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) continue;

                    // Command-line identity, when declared, is an extra requirement: a
                    // same-named process from another product must survive this stop.
                    // When WMI cannot supply it, the image path (expectPath) is the fallback.
                    if (app.ExpectCommandLine.Count > 0)
                    {
                        var cl = ProcessTable.CommandLineOf(p.Id);
                        if (cl == null)
                        {
                            if (app.ExpectPath.Count == 0) continue;
                            if (string.IsNullOrEmpty(path) || !ProcessTable.ContainsAll(path, app.ExpectPath)) continue;
                        }
                        else if (!ProcessTable.ContainsAll(cl, app.ExpectCommandLine))
                        {
                            continue;
                        }
                    }
                    else if (app.ExpectPath.Count > 0)
                    {
                        if (string.IsNullOrEmpty(path) || !ProcessTable.ContainsAll(path, app.ExpectPath)) continue;
                    }

                    KillTree(p.Id);
                    killed++;
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }

            result.DurationMs = sw.Elapsed.TotalMilliseconds;
            result.ExitCode = 0;
            result.StdOut = killed == 0 ? "no matching process (already stopped)" : "stopped " + killed + " process(es)";
            return result;
        }

        // A launcher's script can print without limit; keeping all of it in memory is a leak
        // with a friendly name. Status JSON is tiny and stays complete; diagnostic output is
        // capped to the newest megabyte, which is what a UI or error summary can use anyway.
        private const int MaxCaptureChars = 1024 * 1024;
        private const int CaptureTrimThreshold = MaxCaptureChars + 256 * 1024;

        private static void AppendBounded(StringBuilder buffer, string line)
        {
            buffer.AppendLine(line);
            if (buffer.Length <= CaptureTrimThreshold) return;
            buffer.Remove(0, buffer.Length - MaxCaptureChars);
        }

        private static string TakeBounded(StringBuilder buffer)
        {
            lock (buffer)
            {
                if (buffer.Length > MaxCaptureChars) buffer.Remove(0, buffer.Length - MaxCaptureChars);
                return buffer.ToString();
            }
        }

        private static void KillTree(int pid)
        {
            try
            {
                var psi = new ProcessStartInfo("taskkill.exe", "/PID " + pid + " /T /F")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null)
                    {
                        p.StandardOutput.ReadToEnd();
                        p.StandardError.ReadToEnd();
                        p.WaitForExit(5000);
                    }
                }
            }
            catch
            {
                // best effort: the process may already be gone
            }
        }
    }

    public static class CommandLineUtil
    {
        /// <summary>Split off the first token (respecting quotes) and keep the rest verbatim.</summary>
        public static void SplitFirst(string command, out string exe, out string args)
        {
            command = (command ?? string.Empty).Trim();
            exe = command;
            args = string.Empty;
            if (command.Length == 0) return;

            if (command[0] == '"')
            {
                int end = command.IndexOf('"', 1);
                if (end < 0) { exe = command.Trim('"'); return; }
                exe = command.Substring(1, end - 1);
                args = command.Substring(end + 1).Trim();
                return;
            }

            int space = command.IndexOf(' ');
            if (space < 0) return;
            exe = command.Substring(0, space);
            args = command.Substring(space + 1).Trim();
        }
    }
}


