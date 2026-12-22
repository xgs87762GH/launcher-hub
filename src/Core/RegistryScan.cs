using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace LauncherHub.Core
{
    public enum TargetState
    {
        /// <summary>The command resolves to a file and that file exists.</summary>
        Ok,
        /// <summary>The declared working directory is gone (offline drive) — never auto-cleaned.</summary>
        MissingDirectory,
        /// <summary>The directory exists but the script/exe is gone — this is the auto-clean case.</summary>
        MissingFile,
        /// <summary>The command is inline (powershell -Command ...) and no file could be found.</summary>
        NoFileTarget
    }

    public class EntryCheck
    {
        public AppManifest App;
        public TargetState State;
        public string Target;
        public string Detail;

        public bool Dead { get { return State == TargetState.MissingFile; } }

        /// <summary>A dead entry can be quarantined only when its manifest is a real file on disk.</summary>
        public bool Cleanable
        {
            get
            {
                return Dead && App != null && !string.IsNullOrEmpty(App.JsonPath) && File.Exists(App.JsonPath);
            }
        }
    }

    public class RegistryScanResult
    {
        public List<EntryCheck> Entries = new List<EntryCheck>();
        public List<ScanCandidate> Discovered = new List<ScanCandidate>();
        public List<string> Pruned = new List<string>();
        public List<string> PruneFailed = new List<string>();
        public List<string> Notes = new List<string>();

        public int Checked { get { return Entries.Count; } }
        public int OkCount { get { return Entries.Count(e => e.State == TargetState.Ok); } }
        public int DeadCount { get { return Entries.Count(e => e.Dead); } }
        public int OfflineCount { get { return Entries.Count(e => e.State == TargetState.MissingDirectory); } }
        public int InlineCount { get { return Entries.Count(e => e.State == TargetState.NoFileTarget); } }
        public bool HasDead { get { return DeadCount > 0; } }
    }

    /// <summary>
    /// Script-first registry check. The hub stores a *script path* per project (run.start and
    /// friends); this class resolves that path against the project directory, reports entries
    /// whose script disappeared, and quarantines them. Desktop shortcuts are never the source
    /// of truth — they are at most a discovery hint (docs/DESIGN.md §16).
    /// </summary>
    public static class RegistryScan
    {
        private static readonly Regex FileToken = new Regex(
            @"[A-Za-z0-9_.\-\\/:]+\.(?:cmd|bat|ps1|exe|vbs|com)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Resolve a run.* command to the file it launches, or null for an inline command.</summary>
        public static string ResolveCommandFile(AppManifest app, string command)
        {
            if (app == null || string.IsNullOrWhiteSpace(command)) return null;
            var text = command.Trim();

            var token = FirstToken(text);
            var lower = token.ToLowerInvariant();

            // A body written for the interpreter named by run.shell (e.g. `& '.\start.ps1'`
            // with shell=powershell) has no program name in front of it. The plain token scan
            // would then treat "&" as the program and invent a path out of the rest of the
            // line — which made a healthy manifest look dead and let the startup sweep
            // quarantine it. Look inside the body first whenever the shell will run it.
            bool interpreted = app.Run.Shell == ShellKind.PowerShell || app.Run.Shell == ShellKind.Cmd;
            if (interpreted || lower == "&" || lower == "." || lower == "&.")
            {
                var body = FindInlineScript(app, text);
                if (body != null) return body;
            }

            if (lower == "powershell" || lower == "pwsh" ||
                lower.EndsWith("\\powershell.exe") || lower.EndsWith("\\pwsh.exe") ||
                lower.EndsWith("/powershell.exe") || lower.EndsWith("/pwsh.exe"))
            {
                var afterFile = AfterFlag(text, "-File");
                if (afterFile != null) return Normalize(app, afterFile);
                // powershell -Command "... .\start.cmd" — pick the first script-looking token
                return FindInlineScript(app, text);
            }

            if (lower == "cmd" || lower == "cmd.exe" || lower.EndsWith("\\cmd.exe"))
                return FindInlineScript(app, text);

            // Direct spawn may use an unquoted path with spaces: "C:\Tools\My App\app.exe".
            // Prefer the whole string when it names an existing file, then fall back to the first token.
            if (!text.StartsWith("\""))
            {
                var whole = Normalize(app, text);
                if (whole != null && File.Exists(whole)) return whole;
            }

            return Normalize(app, token);
        }

        /// <summary>
        /// The file this entry is really about: its start script, or the status/stop script when
        /// start is an inline wrapper (e.g. ComfyUI's "Start-Process ... start-comfyui.cmd").
        /// </summary>
        public static string ResolvePrimaryTarget(AppManifest app)
        {
            if (app == null) return null;
            var start = ResolveCommandFile(app, app.Run.Start);
            if (start != null) return start;
            foreach (var cmd in new[] { app.Run.Status, app.Run.Stop, app.Run.Restart })
            {
                var hit = ResolveCommandFile(app, cmd);
                if (hit != null) return hit;
            }
            return null;
        }

        public static EntryCheck Check(AppManifest app)
        {
            var e = new EntryCheck { App = app };
            if (app == null)
            {
                e.State = TargetState.NoFileTarget;
                e.Detail = "manifest 为空";
                return e;
            }

            var target = ResolvePrimaryTarget(app);
            e.Target = target;
            if (target == null)
            {
                e.State = TargetState.NoFileTarget;
                e.Detail = "启动命令是内联脚本，没有可巡检的脚本路径";
                return e;
            }

            var declared = PathUtil.ResolveDir(app.WorkingDirectory, app.JsonPath);
            if (!string.IsNullOrEmpty(declared) && !Directory.Exists(declared))
            {
                e.State = TargetState.MissingDirectory;
                e.Detail = "工作目录不存在：" + declared + "（盘符未挂载时不自动清理）";
                return e;
            }

            if (!File.Exists(target))
            {
                e.State = TargetState.MissingFile;
                e.Detail = "脚本不存在：" + target;
                return e;
            }

            e.State = TargetState.Ok;
            e.Detail = "ok";
            return e;
        }

        public static RegistryScanResult Run(ManifestStore store, bool discoverShortcuts)
        {
            var result = new RegistryScanResult();
            foreach (var r in store.LoadAll())
            {
                if (r.App == null) continue;
                result.Entries.Add(Check(r.App));
            }

            if (discoverShortcuts)
            {
                var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in result.Entries)
                {
                    var dir = PathUtil.ResolveDir(e.App.WorkingDirectory, e.App.JsonPath);
                    if (!string.IsNullOrEmpty(dir)) known.Add(NormalizePath(dir));
                }

                try
                {
                    foreach (var link in ShortcutScanner.Scan(true))
                    {
                        if (!File.Exists(link.TargetPath) && !Directory.Exists(link.TargetPath)) continue;
                        ScanCandidate draft;
                        try { draft = ShortcutScanner.Draft(link); }
                        catch { continue; }
                        if (draft == null || draft.Draft == null) continue;
                        if (draft.Kind != "launcher-dir" && draft.Kind != "script-dir") continue;

                        var dir = draft.Draft.WorkingDirectory;
                        if (!string.IsNullOrEmpty(dir) && !known.Add(NormalizePath(dir))) continue;
                        result.Discovered.Add(draft);
                    }
                }
                catch (Exception ex)
                {
                    result.Notes.Add("扫描桌面快捷方式失败：" + ex.Message);
                }
            }

            return result;
        }

        /// <summary>Rewrite source.path to the resolved script/exe path (legacy shortcuts -> scripts).</summary>
        public static List<string> RepairSources(ManifestStore store, RegistryScanResult result)
        {
            var changed = new List<string>();
            foreach (var e in result.Entries)
            {
                var app = e.App;
                if (app == null || e.Target == null) continue;
                var kind = app.EffectiveProfile == AppManifest.ProfileProcess ? "exe" : "script";
                if (app.Source != null && string.Equals(app.Source.Kind, kind, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(app.Source.Path, e.Target, StringComparison.OrdinalIgnoreCase))
                    continue;
                app.Source = new SourceInfo { Kind = kind, Path = e.Target };
                try
                {
                    store.Save(app);
                    changed.Add(app.Id);
                }
                catch (Exception ex)
                {
                    result.PruneFailed.Add(app.Id + ": 改写 source 失败 " + ex.Message);
                }
            }
            return changed;
        }

        public static string QuarantineRoot(ManifestStore store)
        {
            var parent = Directory.GetParent(store.AppsDirectory);
            var root = parent != null ? parent.FullName : store.AppsDirectory;
            return Path.Combine(root, "state", "quarantine", "apps");
        }

        /// <summary>Move every cleanable manifest out of apps\ into state\quarantine\apps\.</summary>
        public static RegistryScanResult Clean(ManifestStore store, RegistryScanResult result)
        {
            if (result == null) return null;

            var appsRoot = Path.GetFullPath(store.AppsDirectory).TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var dest = QuarantineRoot(store);
            Directory.CreateDirectory(dest);

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var restorePath = Path.Combine(dest, "restore.txt");
            var lines = new List<string>();

            foreach (var e in result.Entries.Where(x => x.Cleanable))
            {
                string json;
                try { json = Path.GetFullPath(e.App.JsonPath); }
                catch { result.PruneFailed.Add(e.App.Id + ": 路径非法"); continue; }

                if (!json.StartsWith(appsRoot, StringComparison.OrdinalIgnoreCase))
                {
                    result.PruneFailed.Add(e.App.Id + ": manifest 不在 apps 目录内，拒绝移动");
                    continue;
                }

                var target = Path.Combine(dest, e.App.Id + "-" + stamp + ".json");
                try
                {
                    File.Move(json, target);
                    result.Pruned.Add(e.App.Id);
                    lines.Add(e.App.Id + "|" + json + "|" + e.Detail + "|" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                    HubLog.Info("scan: 已隔离失效条目 " + e.App.Id + " -> " + target);
                }
                catch (Exception ex)
                {
                    result.PruneFailed.Add(e.App.Id + ": " + ex.Message);
                    HubLog.Warn("scan: 隔离失败 " + e.App.Id + ": " + ex.Message);
                }
            }

            if (lines.Count > 0)
            {
                try
                {
                    var header = File.Exists(restorePath)
                        ? new string[0]
                        : new[] { "# 失效项目隔离记录（把文件移回 apps\\ 即恢复）", "" };
                    File.AppendAllLines(restorePath, header.Concat(lines), new UTF8Encoding(false));
                }
                catch { }
            }

            return result;
        }

        // ---------------------------------------------------------------- helpers

        private static string FirstToken(string text)
        {
            string exe, args;
            CommandLineUtil.SplitFirst(text, out exe, out args);
            return (exe ?? string.Empty).Trim().Trim('"');
        }

        private static string AfterFlag(string text, string flag)
        {
            // Token boundary matters: "-FilePath" must not be read as "-File Path".
            var m = Regex.Match(text, @"(?i)(?:^|\s)" + Regex.Escape(flag) + @"\s+(?:""([^""]+)""|'([^']+)'|(\S+))");
            if (!m.Success) return null;
            for (int i = 1; i <= 3; i++) if (m.Groups[i].Success) return m.Groups[i].Value;
            return null;
        }

        private static string FindInlineScript(AppManifest app, string text)
        {
            foreach (Match m in FileToken.Matches(text))
            {
                var p = Normalize(app, m.Value);
                if (p != null && File.Exists(p)) return p;
            }
            return null;
        }

        private static string Normalize(AppManifest app, string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var p = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
            if (p.Length == 0) return null;
            if (!Path.IsPathRooted(p))
            {
                var wd = app.EffectiveDirectory;
                if (!string.IsNullOrEmpty(wd)) p = Path.Combine(wd, p);
            }
            try { return Path.GetFullPath(p); }
            catch { return p; }
        }

        private static string NormalizePath(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return string.Empty;
            try { return Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant(); }
            catch { return dir.TrimEnd(Path.DirectorySeparatorChar).ToLowerInvariant(); }
        }
    }
}
