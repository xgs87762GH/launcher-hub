using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace LauncherHub.Core
{
    public enum ShellKind { PowerShell, Cmd, Direct }

    public enum AppState { Unknown, Stopped, Starting, Running, Degraded, Stopping, Error }

    public static class PathUtil
    {
        /// <summary>Resolve a possibly-relative path against the directory of a file (or cwd).</summary>
        public static string Resolve(string path, string relativeToFile)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            path = Environment.ExpandEnvironmentVariables(path.Trim());
            if (Path.IsPathRooted(path)) return Path.GetFullPath(path);
            string baseDir = string.IsNullOrEmpty(relativeToFile)
                ? Environment.CurrentDirectory
                : Path.GetDirectoryName(Path.GetFullPath(relativeToFile));
            if (string.IsNullOrEmpty(baseDir)) baseDir = Environment.CurrentDirectory;
            return Path.GetFullPath(Path.Combine(baseDir, path));
        }

        public static string ResolveDir(string path, string relativeToFile)
        {
            var full = Resolve(path, relativeToFile);
            return full == null ? null : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    public class RunSpec
    {
        public ShellKind Shell = ShellKind.PowerShell;
        public string Start;
        public string Stop;
        public string Restart;
        public string Status;
        public string Log;
        public bool StatusJson;         // status command accepts -Json
        public int TimeoutSeconds = 120;
        public Dictionary<string, string> Env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string For(string key)
        {
            switch (key)
            {
                case "start": return Start;
                case "stop": return Stop;
                case "restart": return Restart;
                case "status": return Status;
                default: return null;
            }
        }

        public bool HasCommand(string key) { return !string.IsNullOrWhiteSpace(For(key)); }
        public bool HasStart { get { return HasCommand("start"); } }
        public bool HasStop { get { return HasCommand("stop"); } }
        public bool HasRestart { get { return HasCommand("restart"); } }
    }

    /// <summary>
    /// Per-app automation consent. Automatic stop is opt-in: a rule can only stop an app whose
    /// manifest says allowAutoStop, so a mistyped rule cannot take down unrelated software.
    /// </summary>
    public class AutomationSpec
    {
        public bool AllowAutoStart = true;
        public bool AllowAutoStop = false;
        public int GraceSeconds = 30;
        public int ConfirmSeconds = 60;

        public static AutomationSpec FromMap(Dictionary<string, object> d)
        {
            var s = new AutomationSpec();
            if (d == null) return s;
            s.AllowAutoStart = Json.Bool(d, "allowAutoStart", true);
            s.AllowAutoStop = Json.Bool(d, "allowAutoStop", false);
            s.GraceSeconds = Json.Int(d, "graceSeconds", 30);
            s.ConfirmSeconds = Json.Int(d, "confirmSeconds", 60);
            return s;
        }

        public Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object>
            {
                { "allowAutoStart", AllowAutoStart },
                { "allowAutoStop", AllowAutoStop },
                { "graceSeconds", GraceSeconds },
                { "confirmSeconds", ConfirmSeconds }
            };
        }
    }

    public class ProbeSpec
    {
        public const string KindNone = "none";
        public const string KindHttp = "http";
        public const string KindPort = "port";
        public const string KindTcp = "tcp";

        public string Kind = KindNone;
        public string Url;
        public string Host;
        public int Port;
        public List<int> Ports = new List<int>();
        public int TimeoutMs = 3000;
        public int ExpectStatus; // 0 = any 2xx/3xx

        public bool IsHttp { get { return Kind == KindHttp && !string.IsNullOrEmpty(Url); } }

        /// <summary>Remote TCP reachability: for services inside a VM or another host.</summary>
        public bool IsTcp { get { return Kind == KindTcp && !string.IsNullOrEmpty(Host) && Port > 0; } }
    }

    public class SourceInfo
    {
        public string Kind;
        public string Path;
    }

    public class AppManifest
    {
        public const string CurrentSchema = "launcher-hub/v1";

        /// <summary>A long-running service with start/stop/status scripts (LSC applies).</summary>
        public const string ProfileService = "service";
        /// <summary>A GUI / tray program: liveness comes from the process table, no scripts.</summary>
        public const string ProfileProcess = "process";
        /// <summary>A one-shot action (open a window, run a batch): only exit code matters.</summary>
        public const string ProfileAction = "action";

        public string Schema = CurrentSchema;
        public string Id;
        public string Name;
        public string Description;
        public string Group = "未分组";
        public int Order = 100;
        public string Icon;
        public string WorkingDirectory;
        public string HomeUrl;
        public List<int> Ports = new List<int>();
        public List<string> ExpectProcess = new List<string>();
        /// <summary>
        /// Optional extra identity for process lookups: every substring must appear in the
        /// candidate's command line. Without it a same-named foreign process (another
        /// product's ffmpeg, any python) would be reported as this app and stop would
        /// look broken.
        /// </summary>
        public List<string> ExpectCommandLine = new List<string>();
        /// <summary>
        /// Identity fallback used only when the command line cannot be read (WMI disabled,
        /// access denied, process already gone): every substring must appear in the
        /// executable path. Reading the image path uses the process handle, not WMI, so a
        /// machine with WMI turned off can still tell two same-named binaries apart.
        /// </summary>
        public List<string> ExpectPath = new List<string>();
        /// <summary>
        /// Ids that must be running before this app starts, and still running while it runs.
        /// Only affects batch operations (all/group/startup): starting one app by hand stays
        /// immediate. A missing or cyclic dependency degrades to the plain order instead of
        /// blocking the batch.
        /// </summary>
        public List<string> DependsOn = new List<string>();
        /// <summary>Optional profile override; null means infer from the manifest shape.</summary>
        public string Profile;
        public bool Elevated;
        public bool Singleton = true;
        public RunSpec Run = new RunSpec();
        public ProbeSpec Health = new ProbeSpec();
        public AutomationSpec Automation = new AutomationSpec();
        public SourceInfo Source;
        public string JsonPath;

        public string DisplayName { get { return string.IsNullOrEmpty(Name) ? (Id ?? "?") : Name; } }

        /// <summary>
        /// Declared profile when valid, otherwise inferred: a status script means service,
        /// a process name without ports means process, ports/health mean service, else action.
        /// </summary>
        public string EffectiveProfile
        {
            get
            {
                if (!string.IsNullOrEmpty(Profile))
                {
                    var declared = Profile.Trim().ToLowerInvariant();
                    if (declared == ProfileService || declared == ProfileProcess || declared == ProfileAction)
                        return declared;
                }

                bool hasPorts = Ports.Count > 0 || Health.Ports.Count > 0 || Health.Port > 0;
                if (!string.IsNullOrWhiteSpace(Run.Status)) return ProfileService;
                if (hasPorts || Health.IsHttp || Health.IsTcp) return ProfileService;
                if (ExpectProcess.Count > 0) return ProfileProcess;
                return ProfileAction;
            }
        }

        public bool IsService { get { return EffectiveProfile == ProfileService; } }

        /// <summary>Working directory actually used when spawning (never null).</summary>
        public string EffectiveDirectory
        {
            get
            {
                var dir = PathUtil.ResolveDir(WorkingDirectory, JsonPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
                if (!string.IsNullOrEmpty(JsonPath)) return Path.GetDirectoryName(Path.GetFullPath(JsonPath));
                return Environment.CurrentDirectory;
            }
        }

        public IEnumerable<int> AllPorts()
        {
            var seen = new HashSet<int>();
            foreach (var p in Ports) if (seen.Add(p)) yield return p;
            foreach (var p in Health.Ports) if (seen.Add(p)) yield return p;
        }

        /// <summary>Dependencies rendered for a table cell or a chip; empty when there are none.</summary>
        public string DependsOnText
        {
            get { return DependsOn == null || DependsOn.Count == 0 ? "" : string.Join(", ", DependsOn.ToArray()); }
        }

        public static AppManifest FromJson(System.Collections.Generic.Dictionary<string, object> d)
        {
            var m = new AppManifest();
            m.Schema = Json.Str(d, "schema", CurrentSchema);
            m.Id = Json.Str(d, "id");
            m.Name = Json.Str(d, "name");
            m.Description = Json.Str(d, "description");
            m.Group = Json.Str(d, "group", "未分组");
            m.Order = Json.Int(d, "order", 100);
            m.Icon = Json.Str(d, "icon");
            m.WorkingDirectory = Json.Str(d, "workingDirectory");
            m.HomeUrl = Json.Str(d, "homeUrl");
            m.Ports = Json.IntList(d, "ports");
            m.ExpectProcess = Json.StrList(d, "expectProcess");
            m.ExpectCommandLine = Json.StrList(d, "expectCommandLine");
            m.ExpectPath = Json.StrList(d, "expectPath");
            m.DependsOn = Json.StrList(d, "dependsOn");
            DependencyPlanner.Normalize(m);
            m.Profile = Json.Str(d, "profile");
            m.Elevated = Json.Bool(d, "elevated", false);
            m.Singleton = Json.Bool(d, "singleton", true);

            var run = Json.Obj(d, "run");
            if (run != null)
            {
                m.Run.Shell = ParseShell(Json.Str(run, "shell", "powershell"));
                m.Run.Start = Json.Str(run, "start");
                m.Run.Stop = Json.Str(run, "stop");
                m.Run.Restart = Json.Str(run, "restart");
                m.Run.Status = Json.Str(run, "status");
                m.Run.Log = Json.Str(run, "log");
                m.Run.StatusJson = Json.Bool(run, "statusJson", false);
                m.Run.TimeoutSeconds = Json.Int(run, "timeoutSeconds", 120);
                m.Run.Env = Json.StrMap(run, "env");
            }

            var health = Json.Obj(d, "health");
            if (health != null)
            {
                m.Health.Kind = Json.Str(health, "kind", ProbeSpec.KindNone).ToLowerInvariant();
                m.Health.Url = Json.Str(health, "url");
                m.Health.Host = Json.Str(health, "host");
                m.Health.Port = Json.Int(health, "port", 0);
                m.Health.Ports = Json.IntList(health, "ports");
                m.Health.TimeoutMs = Json.Int(health, "timeoutMs", 3000);
                m.Health.ExpectStatus = Json.Int(health, "expectStatus", 0);
            }

            var src = Json.Obj(d, "source");
            if (src != null)
            {
                m.Source = new SourceInfo { Kind = Json.Str(src, "kind"), Path = Json.Str(src, "path") };
            }

            m.Automation = AutomationSpec.FromMap(Json.Obj(d, "automation"));

            return m;
        }

        public static ShellKind ParseShell(string s)
        {
            if (string.IsNullOrEmpty(s)) return ShellKind.PowerShell;
            switch (s.Trim().ToLowerInvariant())
            {
                case "cmd": return ShellKind.Cmd;
                case "direct": return ShellKind.Direct;
                default: return ShellKind.PowerShell;
            }
        }

        public static string ShellName(ShellKind k)
        {
            switch (k)
            {
                case ShellKind.Cmd: return "cmd";
                case ShellKind.Direct: return "direct";
                default: return "powershell";
            }
        }
    }

    public static class IdRules
    {
        private static readonly Regex Valid = new Regex("^[a-z0-9][a-z0-9._-]{1,48}$", RegexOptions.Compiled);

        public static bool IsValid(string id)
        {
            return !string.IsNullOrEmpty(id) && Valid.IsMatch(id);
        }

        public static string Slug(string text)
        {
            if (string.IsNullOrEmpty(text)) return "app";
            var sb = new System.Text.StringBuilder();
            foreach (char c in text.Trim().ToLowerInvariant())
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
                else if (c == ' ' || c == '_' || c == '.' || c == '-') sb.Append('-');
            }
            var s = sb.ToString().Trim('-');
            while (s.Contains("--")) s = s.Replace("--", "-");
            if (s.Length == 0) s = "app";
            if (s.Length > 40) s = s.Substring(0, 40).Trim('-');
            if (!char.IsLetterOrDigit(s[0])) s = "app-" + s;
            return s;
        }

        /// <summary>Latin-only slug; falls back to the target file name, then to a stable hash.</summary>
        public static string SlugWithFallback(string primary, string secondary)
        {
            var s = Slug(primary);
            if (s != "app") return s;
            var t = Slug(secondary);
            if (t != "app") return t;
            return "app-" + StableHash(primary ?? secondary ?? "?").ToString("x4");
        }

        private static uint StableHash(string s)
        {
            uint h = 2166136261;
            foreach (char c in s) { h ^= c; h *= 16777619; }
            return h;
        }
    }
}

