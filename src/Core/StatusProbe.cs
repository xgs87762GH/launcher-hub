using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace LauncherHub.Core
{
    public class ProbeResult
    {
        public AppState State = AppState.Unknown;
        public string Detail = string.Empty;
        public int? Pid;
        public string ProcessName;
        public bool PortOk;
        public bool HttpOk;
        public int? HttpStatus;
        public List<int> ListeningPorts = new List<int>();
        public double ElapsedMs;
        public string Error;
    }

    /// <summary>
    /// State comes from probes only, never from "I clicked start".
    /// Fast path: listening ports + HTTP health (milliseconds).
    /// Deep path: the project's own status command, judged by exit code only.
    /// </summary>
    public class StatusProbe
    {
        // Localhost/LAN targets must bypass any system or env proxy: a transparent proxy
        // answers 200 for a dead port and makes a stopped service look alive.
        private static readonly HttpClient Http = new HttpClient(new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = true
        });

        public ProbeResult Fast(AppManifest app)
        {
            var sw = Stopwatch.StartNew();
            var r = new ProbeResult();

            var ports = new List<int>();
            foreach (var p in app.AllPorts()) ports.Add(p);

            bool httpDeclared = app.Health != null && app.Health.IsHttp;
            bool tcpDeclared = app.Health != null && app.Health.IsTcp;

            if (ports.Count > 0)
            {
                var listening = TcpTable.ListeningPorts();
                foreach (var p in ports)
                    if (listening.Contains(p)) r.ListeningPorts.Add(p);
                r.PortOk = r.ListeningPorts.Count > 0;
            }

            // A loopback URL whose port is not in the listener table cannot answer.
            // Skipping the request avoids a two-second connect wait for every stopped web
            // app on every refresh; the decision below still resolves to "stopped".
            bool httpSkipped = httpDeclared && LoopbackPortMissing(app.Health.Url);

            if (httpDeclared && !httpSkipped)
            {
                int timeout = app.Health.TimeoutMs > 0 ? app.Health.TimeoutMs : 3000;
                try
                {
                    using (var cts = new System.Threading.CancellationTokenSource(timeout))
                    {
                        var task = Http.GetAsync(app.Health.Url, cts.Token);
                        if (task.Wait(timeout + 500))
                        {
                            using (var resp = task.Result)
                            {
                                r.HttpStatus = (int)resp.StatusCode;
                                r.HttpOk = IsOk(r.HttpStatus.Value, app.Health.ExpectStatus);
                            }
                        }
                        else
                        {
                            r.HttpOk = false;
                        }
                    }
                }
                catch (Exception ex)
                {
                    r.HttpOk = false;
                    var inner = ex is AggregateException && ex.InnerException != null ? ex.InnerException : ex;
                    r.Error = inner.GetType().Name + ": " + inner.Message;
                }
            }

            if (tcpDeclared)
            {
                r.PortOk = TcpConnect(app.Health.Host, app.Health.Port, app.Health.TimeoutMs);
                r.Detail = "tcp " + app.Health.Host + ":" + app.Health.Port + (r.PortOk ? " ok" : " 不通");
            }

            // Apps without a port or URL (IDE, chat client, tray tool) are judged by
            // process name alone: that is the only signal they expose.
            bool processOnly = !httpDeclared && !tcpDeclared && ports.Count == 0 && app.ExpectProcess.Count > 0;
            ProcessEntry procHit = null;
            if (processOnly) procHit = ProcessTable.FindFirst(app.ExpectProcess, app.ExpectCommandLine, app.ExpectPath);

            // ----- decision -----
            if (httpDeclared)
            {
                if (r.HttpOk) r.State = AppState.Running;
                else if (r.PortOk) r.State = AppState.Degraded;
                else r.State = AppState.Stopped;
            }
            else if (tcpDeclared)
            {
                r.State = r.PortOk ? AppState.Running : AppState.Stopped;
            }
            else if (ports.Count > 0)
            {
                r.State = r.PortOk ? AppState.Running : AppState.Stopped;
            }
            else if (processOnly)
            {
                r.State = procHit != null ? AppState.Running : AppState.Stopped;
                r.Pid = procHit != null ? procHit.Pid : (int?)null;
                r.ProcessName = procHit != null ? procHit.Name : null;
                r.Detail = procHit != null
                    ? "进程 " + procHit.Name + "(" + procHit.Pid + ")"
                    : "未发现进程 " + string.Join(" / ", app.ExpectProcess.ToArray()) + IdentityHint(app);
            }
            else
            {
                r.State = AppState.Unknown;
            }

            // ----- pid / process identity -----
            if (r.PortOk && r.ListeningPorts.Count > 0)
            {
                int? pid = TcpTable.ListenerPid(r.ListeningPorts[0]);
                if (pid.HasValue)
                {
                    r.Pid = pid;
                    r.ProcessName = SafeProcessName(pid.Value);
                    if (app.ExpectProcess.Count > 0 && !string.IsNullOrEmpty(r.ProcessName) && !Matches(app.ExpectProcess, r.ProcessName))
                    {
                        r.State = AppState.Degraded;
                        r.Detail = "端口 " + r.ListeningPorts[0] + " 被 " + r.ProcessName + "(" + pid.Value + ") 占用";
                    }
                }
            }

            if (string.IsNullOrEmpty(r.Detail)) r.Detail = Describe(r, app);
            else if (tcpDeclared && r.Detail.StartsWith("tcp ", StringComparison.Ordinal) == false) r.Detail = Describe(r, app);

            sw.Stop();
            r.ElapsedMs = sw.Elapsed.TotalMilliseconds;
            return r;
        }

        public RunResult Deep(AppManifest app, ProcessRunner runner)
        {
            if (string.IsNullOrWhiteSpace(app.Run.Status)) return null;
            return runner.Run(app, "status", 60);
        }

        private static string IdentityHint(AppManifest app)
        {
            var parts = new List<string>();
            if (app.ExpectCommandLine.Count > 0)
                parts.Add("命令行需含 " + string.Join(" + ", app.ExpectCommandLine.ToArray()));
            if (app.ExpectPath.Count > 0)
                parts.Add("读不到命令行时按路径含 " + string.Join(" + ", app.ExpectPath.ToArray()) + " 判定");
            return parts.Count == 0 ? string.Empty : "（" + string.Join("；", parts.ToArray()) + "）";
        }

        private static string Describe(ProbeResult r, AppManifest app)
        {
            var parts = new List<string>();
            if (r.ListeningPorts.Count > 0) parts.Add("port " + string.Join("/", r.ListeningPorts.ConvertAll(x => x.ToString()).ToArray()));
            else if (app.AllPorts() != null)
            {
                var declared = new List<string>();
                foreach (var p in app.AllPorts()) declared.Add(p.ToString());
                if (declared.Count > 0) parts.Add("port " + string.Join("/", declared.ToArray()) + " 未监听");
            }
            if (r.HttpStatus.HasValue) parts.Add("http " + r.HttpStatus.Value);
            else if (app.Health != null && app.Health.IsHttp) parts.Add("http 不通");
            if (r.Pid.HasValue) parts.Add((r.ProcessName ?? "?") + "(" + r.Pid.Value + ")");
            return string.Join(" · ", parts.ToArray());
        }

        /// <summary>
        /// True when the URL is an IPv4 loopback literal whose port nothing listens on.
        /// Restricting this shortcut to 127.0.0.1 keeps "localhost" or a remote health URL
        /// on the normal probe path (an IPv6-only listener is not in the IPv4 table).
        /// </summary>
        private static bool LoopbackPortMissing(string url)
        {
            Uri uri;
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
            if (!string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal)) return false;
            return !TcpTable.ListeningPorts().Contains(uri.Port);
        }

        /// <summary>TCP reachability for services that live behind NAT (a VM guest, another host).</summary>
        private static bool TcpConnect(string host, int port, int timeoutMs)
        {
            try
            {
                using (var client = new System.Net.Sockets.TcpClient())
                {
                    var ar = client.BeginConnect(host, port, null, null);
                    bool signalled = ar.AsyncWaitHandle.WaitOne(Math.Max(300, timeoutMs), false);
                    if (!signalled) return false;
                    client.EndConnect(ar);
                    return client.Connected;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool IsOk(int status, int expect)
        {
            if (expect > 0) return status == expect;
            if (status >= 200 && status < 400) return true;
            // 401/403 means the port is serving and answering, it just wants credentials.
            return status == 401 || status == 403;
        }

        private static bool Matches(List<string> expected, string actual)
        {
            foreach (var e in expected)
            {
                if (string.IsNullOrEmpty(e)) continue;
                if (string.Equals(e, actual, StringComparison.OrdinalIgnoreCase)) return true;
                if (actual.IndexOf(e, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static string SafeProcessName(int pid)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                    return p.ProcessName;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Listening ports and their owning PIDs. The owner table comes from iphlpapi
    /// (GetExtendedTcpTable, no child process); the old netstat parse stays as a fallback
    /// for hosts where the call fails.
    /// </summary>
    public static class TcpTable
    {
        private static readonly Regex SpaceSplit = new Regex("\\s+", RegexOptions.Compiled);
        private static readonly object Gate = new object();
        private static DateTime _stamp = DateTime.MinValue;
        private static HashSet<int> _ports = new HashSet<int>();
        private static Dictionary<int, int> _owners = new Dictionary<int, int>();

        private const int AfInet = 2;
        private const int TcpTableOwnerPidListener = 3;
        private const uint ErrorInsufficientBuffer = 122;
        private const uint MibTcpStateListen = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct MibTcpRowOwnerPid
        {
            public uint State;
            public uint LocalAddress;
            public uint LocalPort;
            public uint RemoteAddress;
            public uint RemotePort;
            public uint OwningPid;
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort,
            int ipVersion, int tableClass, uint reserved);

        public static HashSet<int> ListeningPorts()
        {
            RefreshIfStale();
            lock (Gate) return new HashSet<int>(_ports);
        }

        public static int? ListenerPid(int port)
        {
            RefreshIfStale();
            lock (Gate)
            {
                int pid;
                return _owners.TryGetValue(port, out pid) ? pid : (int?)null;
            }
        }

        private static void RefreshIfStale()
        {
            lock (Gate)
            {
                if ((DateTime.UtcNow - _stamp).TotalSeconds < 2) return;
            }
            Refresh();
        }

        private static void Refresh()
        {
            var ports = new HashSet<int>();
            var owners = new Dictionary<int, int>();
            if (!ReadOwnerTable(ports, owners))
            {
                try { ReadNetstat(ports, owners); }
                catch
                {
                    // keep the previous snapshot on failure
                }
            }

            lock (Gate)
            {
                _ports = ports;
                _owners = owners;
                _stamp = DateTime.UtcNow;
            }
        }

        /// <summary>One iphlpapi call: a few hundred microseconds instead of a netstat spawn.</summary>
        private static bool ReadOwnerTable(HashSet<int> ports, Dictionary<int, int> owners)
        {
            IntPtr buffer = IntPtr.Zero;
            try
            {
                int size = 0;
                uint rc = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet,
                    TcpTableOwnerPidListener, 0);
                if (rc != ErrorInsufficientBuffer || size <= 0) return false;

                buffer = Marshal.AllocHGlobal(size);
                rc = GetExtendedTcpTable(buffer, ref size, false, AfInet,
                    TcpTableOwnerPidListener, 0);
                if (rc != 0) return false;

                int count = Marshal.ReadInt32(buffer);
                int rowSize = Marshal.SizeOf(typeof(MibTcpRowOwnerPid));
                IntPtr row = IntPtr.Add(buffer, 4);
                for (int i = 0; i < count; i++)
                {
                    var info = (MibTcpRowOwnerPid)Marshal.PtrToStructure(row, typeof(MibTcpRowOwnerPid));
                    row = IntPtr.Add(row, rowSize);
                    if (info.State != MibTcpStateListen) continue;

                    // The port is stored network-byte-order in the low 16 bits.
                    int port = (ushort)IPAddress.NetworkToHostOrder((short)(info.LocalPort & 0xFFFF));
                    if (port <= 0) continue;
                    ports.Add(port);
                    owners[port] = (int)info.OwningPid;
                }
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            }
        }

        private static void ReadNetstat(HashSet<int> ports, Dictionary<int, int> owners)
        {
            var psi = new ProcessStartInfo("netstat.exe", "-ano -p TCP")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.ASCII
            };
            using (var p = Process.Start(psi))
            {
                if (p == null) return;
                string text = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);
                foreach (var raw in text.Split('\n'))
                {
                    var line = raw.Trim();
                    if (line.Length == 0) continue;
                    if (!line.StartsWith("TCP", StringComparison.OrdinalIgnoreCase)) continue;
                    var parts = SpaceSplit.Split(line);
                    if (parts.Length < 5) continue;
                    if (!parts[3].StartsWith("LISTEN", StringComparison.OrdinalIgnoreCase)) continue;

                    int port;
                    if (!TryParsePort(parts[1], out port)) continue;
                    int pid;
                    if (!int.TryParse(parts[4], out pid)) continue;
                    ports.Add(port);
                    owners[port] = pid;
                }
            }
        }

        private static bool TryParsePort(string endpoint, out int port)
        {
            port = 0;
            if (string.IsNullOrEmpty(endpoint)) return false;
            int idx = endpoint.LastIndexOf(':');
            if (idx < 0 || idx == endpoint.Length - 1) return false;
            return int.TryParse(endpoint.Substring(idx + 1), out port);
        }
    }
}


