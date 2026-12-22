using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;

namespace LauncherHub.Core
{
    public class ProcessEntry
    {
        public int Pid;
        public string Name;
        public string Path;
        public string Title;
        public string CommandLine;

        // 1 = title was read, 2 = image path was read. Details are lazy: reading
        // MainModule/MainWindowTitle for every process on the machine is the single
        // most expensive part of a status refresh, and only a name match needs them.
        internal int Details;
    }

    /// <summary>
    /// Process lookups for apps that have no port and no URL (an IDE, a chat client,
    /// a tray tool). Cached for a couple of seconds because a refresh probes many apps.
    ///
    /// A name alone is a weak identity: "ffmpeg" also matches the recorder of another
    /// product, "python" matches every venv on the machine. When a manifest declares
    /// expectCommandLine, a candidate must also carry every one of those substrings in
    /// its command line, so a foreign process with the same image name is never
    /// reported as "running" (which would make the app impossible to stop).
    /// </summary>
    public static class ProcessTable
    {
        private static readonly object Gate = new object();
        private static readonly object DetailsGate = new object();
        private static DateTime _stamp = DateTime.MinValue;
        private static List<ProcessEntry> _cache = new List<ProcessEntry>();

        private static readonly object CmdGate = new object();
        private static DateTime _cmdStamp = DateTime.MinValue;
        private static readonly Dictionary<int, string> _cmdCache = new Dictionary<int, string>();

        public static List<ProcessEntry> All()
        {
            lock (Gate)
            {
                if ((DateTime.UtcNow - _stamp).TotalSeconds < 2) return new List<ProcessEntry>(_cache);
            }
            var list = Snapshot();
            lock (Gate)
            {
                _cache = list;
                _stamp = DateTime.UtcNow;
                return new List<ProcessEntry>(list);
            }
        }

        private static List<ProcessEntry> Snapshot()
        {
            var list = new List<ProcessEntry>();
            Process[] all;
            try { all = Process.GetProcesses(); }
            catch { return list; }

            foreach (var p in all)
            {
                try
                {
                    var entry = new ProcessEntry
                    {
                        Pid = p.Id,
                        Name = p.ProcessName
                    };
                    // Title and image path are resolved lazily for name matches; doing it
                    // here costs ~130 ms for a normal desktop (266 processes).
                    list.Add(entry);
                }
                catch
                {
                    // process exited or access denied: skip it
                }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }
            return list;
        }

        /// <summary>First running process whose name matches any expected token (contains, case-insensitive).</summary>
        public static ProcessEntry FindFirst(IEnumerable<string> expected)
        {
            return FindFirst(expected, null);
        }

        /// <summary>
        /// First running process whose name matches and whose command line contains every
        /// required substring. With no required substrings this is the old name-only rule.
        /// requiredPaths is the fallback identity used only when the command line cannot be
        /// read (WMI disabled / access denied): the image path is read through the process
        /// handle, so the same binary name from another install is still told apart.
        /// </summary>
        public static ProcessEntry FindFirst(IEnumerable<string> expected, IEnumerable<string> requiredSubstrings, IEnumerable<string> requiredPaths = null)
        {
            if (expected == null) return null;
            var tokens = new List<string>();
            foreach (var e in expected)
                if (!string.IsNullOrWhiteSpace(e)) tokens.Add(e.Trim());
            if (tokens.Count == 0) return null;

            var required = new List<string>();
            if (requiredSubstrings != null)
                foreach (var r in requiredSubstrings)
                    if (!string.IsNullOrWhiteSpace(r)) required.Add(r.Trim());

            var requiredPath = new List<string>();
            if (requiredPaths != null)
                foreach (var r in requiredPaths)
                    if (!string.IsNullOrWhiteSpace(r)) requiredPath.Add(r.Trim());

            var all = All();
            // Prefer a match that owns a visible window: "Cursor" should not resolve to a helper.
            ProcessEntry fallback = null;
            foreach (var p in all)
            {
                bool nameHit = false;
                foreach (var t in tokens)
                {
                    if (p.Name == null || p.Name.IndexOf(t, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    nameHit = true;
                    break;
                }
                if (!nameHit) continue;

                if (required.Count > 0)
                {
                    var cl = CommandLineOf(p.Pid);
                    if (cl == null)
                    {
                        // Command line unavailable: the image path is the only remaining
                        // identity. Without a path rule this stays unknown, never a match.
                        if (requiredPath.Count == 0) continue;
                        EnsurePath(p);
                        if (string.IsNullOrEmpty(p.Path) || !ContainsAll(p.Path, requiredPath)) continue;
                    }
                    else
                    {
                        if (!ContainsAll(cl, required)) continue;
                        p.CommandLine = cl;
                    }
                }
                else if (requiredPath.Count > 0)
                {
                    // No command-line rule: the path is the primary identity.
                    EnsurePath(p);
                    if (string.IsNullOrEmpty(p.Path) || !ContainsAll(p.Path, requiredPath)) continue;
                }

                EnsureTitle(p);
                if (!string.IsNullOrEmpty(p.Title)) return p;
                if (fallback == null) fallback = p;
            }
            return fallback;
        }

        /// <summary>
        /// Reads the window title once per snapshot. Only a name match asks for it, so a
        /// status refresh opens handles for a handful of candidates instead of every process.
        /// </summary>
        private static void EnsureTitle(ProcessEntry p)
        {
            if (p == null || (p.Details & 1) != 0) return;
            lock (DetailsGate)
            {
                if ((p.Details & 1) != 0) return;
                try
                {
                    using (var proc = Process.GetProcessById(p.Pid))
                        p.Title = proc.MainWindowTitle;
                }
                catch
                {
                    // Exited or access denied: an empty title is a valid answer.
                }
                p.Details |= 1;
            }
        }

        /// <summary>Reads the image path on demand (used only by the expectPath fallback).</summary>
        private static void EnsurePath(ProcessEntry p)
        {
            if (p == null || (p.Details & 2) != 0) return;
            lock (DetailsGate)
            {
                if ((p.Details & 2) != 0) return;
                try
                {
                    using (var proc = Process.GetProcessById(p.Pid))
                        p.Path = proc.MainModule != null ? proc.MainModule.FileName : null;
                }
                catch
                {
                    // Exited or access denied: callers treat a missing path as "unknown".
                }
                p.Details |= 2;
            }
        }

        public static ProcessEntry FindByPid(int pid)
        {
            foreach (var p in All())
                if (p.Pid == pid) return p;
            return null;
        }

        /// <summary>True when every required substring occurs in the command line.</summary>
        public static bool ContainsAll(string commandLine, IEnumerable<string> required)
        {
            if (commandLine == null) return false;
            foreach (var r in required)
            {
                if (string.IsNullOrWhiteSpace(r)) continue;
                if (commandLine.IndexOf(r.Trim(), StringComparison.OrdinalIgnoreCase) < 0) return false;
            }
            return true;
        }

        /// <summary>
        /// Command line of one PID, cached for two seconds (WMI costs tens of milliseconds).
        /// Returns null when it cannot be read: callers must not treat that as a match.
        /// </summary>
        public static string CommandLineOf(int pid)
        {
            lock (CmdGate)
            {
                if ((DateTime.UtcNow - _cmdStamp).TotalSeconds >= 2)
                {
                    _cmdCache.Clear();
                    _cmdStamp = DateTime.UtcNow;
                }
                string cached;
                if (_cmdCache.TryGetValue(pid, out cached)) return cached;
            }

            string cl = ReadCommandLine(pid);
            lock (CmdGate)
            {
                _cmdCache[pid] = cl;
            }
            return cl;
        }

        private static string ReadCommandLine(int pid)
        {
            // Diagnostic/test switch: simulates a machine where WMI is disabled, so the
            // expectPath fallback can be exercised end-to-end. It can only make identity
            // *less* certain, never match something extra.
            if (Environment.GetEnvironmentVariable("LAUNCHERHUB_NO_WMI") == "1") return null;

            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT CommandLine FROM Win32_Process WHERE ProcessId=" + pid))
                using (var results = searcher.Get())
                {
                    foreach (ManagementBaseObject o in results)
                    {
                        using (o)
                        {
                            var value = o["CommandLine"] as string;
                            if (!string.IsNullOrEmpty(value)) return value;
                        }
                    }
                }
            }
            catch
            {
                // WMI disabled, access denied, process gone: unknown, not a match.
            }
            return null;
        }
    }
}
