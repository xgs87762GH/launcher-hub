using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LauncherHub.Core
{
    public class ShortcutInfo
    {
        public string LinkPath;
        public string Name;
        public string TargetPath;
        public string WorkingDirectory;
        public string IconLocation;
        public string Description;
    }

    public class ScanCandidate
    {
        public string Kind; // launcher-dir | script-dir | app-shortcut | broken
        public ShortcutInfo Shortcut;
        public AppManifest Draft;
        public List<string> Notes = new List<string>();
    }

    /// <summary>
    /// Turns desktop .lnk files into manifest drafts. Heuristics are deliberately narrow:
    /// when unsure it emits a note instead of guessing, so a wrong guess costs one edit.
    /// </summary>
    public static class ShortcutScanner
    {
        private static object _shell;

        private static object Shell()
        {
            if (_shell == null)
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) throw new InvalidOperationException("WScript.Shell 不可用（COM 被禁用？）");
                _shell = Activator.CreateInstance(t);
            }
            return _shell;
        }

        public static List<ShortcutInfo> Scan(bool includePublic)
        {
            var dirs = new List<string>();
            var user = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!string.IsNullOrEmpty(user)) dirs.Add(user);
            if (includePublic)
            {
                var pub = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
                if (!string.IsNullOrEmpty(pub)) dirs.Add(pub);
            }

            var result = new List<ShortcutInfo>();
            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                IEnumerable<string> links;
                try { links = Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories); }
                catch { continue; }

                foreach (var link in links)
                {
                    var info = ReadLink(link);
                    if (info != null) result.Add(info);
                }
            }
            return result.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static ShortcutInfo ReadLink(string linkPath)
        {
            try
            {
                dynamic shell = Shell();
                dynamic link = shell.CreateShortcut(linkPath);
                string target = Convert.ToString(link.TargetPath);
                if (string.IsNullOrEmpty(target)) return null;

                return new ShortcutInfo
                {
                    LinkPath = linkPath,
                    Name = Path.GetFileNameWithoutExtension(linkPath),
                    TargetPath = target,
                    WorkingDirectory = Convert.ToString(link.WorkingDirectory),
                    IconLocation = Convert.ToString(link.IconLocation),
                    Description = Convert.ToString(link.Description)
                };
            }
            catch
            {
                return null;
            }
        }

        public static ScanCandidate Draft(ShortcutInfo s)
        {
            var c = new ScanCandidate { Shortcut = s };
            if (s == null || string.IsNullOrEmpty(s.TargetPath))
            {
                c.Kind = "broken";
                c.Notes.Add("无法解析 TargetPath（可能是 MSI 广告快捷方式）");
                return c;
            }

            var target = s.TargetPath;
            var ext = Path.GetExtension(target).ToLowerInvariant();
            var workDir = Directory.Exists(s.WorkingDirectory) ? s.WorkingDirectory : Path.GetDirectoryName(target);
            if (string.IsNullOrEmpty(workDir) || !Directory.Exists(workDir)) workDir = Path.GetDirectoryName(target);

            string launcherDir = FindLauncherDir(workDir);
            if (launcherDir == null && (ext == ".cmd" || ext == ".bat" || ext == ".ps1"))
                workDir = AppEditPaths.InferProjectRoot(target) ?? workDir;
            var draftId = IdRules.SlugWithFallback(s.Name, Path.GetFileNameWithoutExtension(target));
            if (draftId == "app" || draftId.StartsWith("app-"))
                c.Notes.Add("id 由中文名退化生成，建议改成有意义的英文 id");

            var m = new AppManifest
            {
                Id = draftId,
                Name = s.Name,
                WorkingDirectory = launcherDir ?? workDir,
                Source = new SourceInfo { Kind = "shortcut", Path = s.LinkPath }
            };
            c.Draft = m;

            var lj = launcherDir != null ? TryReadLauncherJson(launcherDir) : null;
            if (lj != null)
            {
                var displayName = Json.Str(lj, "displayName");
                if (!string.IsNullOrEmpty(displayName)) m.Name = displayName;

                var icon = Json.Str(lj, "icon");
                if (!string.IsNullOrEmpty(icon))
                {
                    var full = PathUtil.Resolve(icon, Path.Combine(launcherDir, "launcher.json"));
                    m.Icon = full;
                    if (!File.Exists(full)) c.Notes.Add("launcher.json 里的 icon 不存在: " + full);
                }

                int port = Json.Int(lj, "port", 0);
                if (port > 0)
                {
                    m.Ports.Add(port);
                    m.Health.Kind = ProbeSpec.KindPort;
                    m.Health.Ports.Add(port);
                }

                var host = Json.Str(lj, "host");
                if (port > 0 && !string.IsNullOrEmpty(host))
                    m.HomeUrl = "http://" + host + ":" + port + "/";
            }

            if (string.IsNullOrEmpty(m.Icon) && !string.IsNullOrEmpty(s.IconLocation))
            {
                var iconFile = s.IconLocation.Split(',')[0];
                if (File.Exists(iconFile)) m.Icon = iconFile;
            }

            // ---- commands ----
            var scriptsDir = launcherDir != null ? Path.Combine(launcherDir, "scripts") : null;
            string startScript = scriptsDir != null ? FindScript(scriptsDir, "start") : null;
            string stopScript = scriptsDir != null ? FindScript(scriptsDir, "stop") : null;
            string statusScript = scriptsDir != null ? FindScript(scriptsDir, "status") : null;

            var startCmd = launcherDir != null ? Path.Combine(launcherDir, "start.cmd") : null;
            var stopCmd = launcherDir != null ? Path.Combine(launcherDir, "stop.cmd") : null;
            var statusCmd = launcherDir != null ? Path.Combine(launcherDir, "status.cmd") : null;

            if (startCmd != null && File.Exists(startCmd))
            {
                // Best case: the project already ships one-shot cmd wrappers.
                c.Kind = "launcher-dir";
                m.Run.Shell = ShellKind.Cmd;
                m.Run.Start = "start.cmd";
                if (stopCmd != null && File.Exists(stopCmd)) m.Run.Stop = "stop.cmd";
                if (statusCmd != null && File.Exists(statusCmd)) m.Run.Status = "status.cmd";
                c.Notes.Add("使用 launcher 目录的 start.cmd / stop.cmd / status.cmd（与菜单同一套入口）");
            }
            else if (startScript != null)
            {
                c.Kind = lj != null ? "launcher-dir" : "script-dir";
                m.Run.Shell = ShellKind.PowerShell;
                m.Run.Start = Rel(launcherDir, startScript);
                if (stopScript != null) m.Run.Stop = Rel(launcherDir, stopScript);
                if (statusScript != null) m.Run.Status = Rel(launcherDir, statusScript);
                c.Notes.Add("按文件名匹配到 scripts\\" + Path.GetFileName(startScript) + "，如与菜单实际命令不同请改正");
                c.Notes.Add("stop/status 若未匹配到，请手工补 run.stop / run.status");
            }
            else
            {
                // no script matched: point at the shortcut target itself
                if (ext == ".cmd" || ext == ".bat")
                {
                    c.Kind = lj != null ? "launcher-dir" : "script-dir";
                    m.Run.Shell = ShellKind.Cmd;
                    m.Run.Start = "\"" + target + "\"";
                    c.Notes.Add("没找到 *start*.ps1，start 直接指向 .cmd（通常会打开菜单而不是启动服务）");
                }
                else if (ext == ".ps1")
                {
                    c.Kind = "script-dir";
                    m.Run.Shell = ShellKind.PowerShell;
                    m.Run.Start = "& '" + target + "'";
                }
                else
                {
                    c.Kind = "app-shortcut";
                    m.Run.Shell = ShellKind.Direct;
                    m.Run.Start = "\"" + target + "\"";
                    c.Notes.Add("普通程序：只能快速打开，没有启动/停止/日志语义");
                }
            }

            if (launcherDir != null && Directory.Exists(Path.Combine(launcherDir, "logs")))
                m.Run.Log = "logs";
            else if (launcherDir == null && Directory.Exists(Path.Combine(workDir ?? ".", "logs")))
                m.Run.Log = "logs";

            if (m.Ports.Count == 0 && c.Kind != "app-shortcut")
                c.Notes.Add("未发现端口，状态会显示为「未知」；填 ports 或 health 后即可自动判活");

            return c;
        }

        private static string FindLauncherDir(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
            if (LooksLikeLauncher(dir)) return dir;

            var sub = Path.Combine(dir, "launcher");
            if (LooksLikeLauncher(sub)) return sub;

            var parent = Path.GetDirectoryName(dir);
            if (!string.IsNullOrEmpty(parent) && LooksLikeLauncher(parent)) return parent;

            if (Directory.Exists(Path.Combine(dir, "scripts"))) return dir;
            return null;
        }

        private static bool LooksLikeLauncher(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            return File.Exists(Path.Combine(dir, "launcher.json")) ||
                   Directory.Exists(Path.Combine(dir, "scripts"));
        }

        private static Dictionary<string, object> TryReadLauncherJson(string dir)
        {
            try
            {
                var path = Path.Combine(dir, "launcher.json");
                if (!File.Exists(path)) return null;
                return Json.ParseObject(File.ReadAllText(path, Encoding.UTF8));
            }
            catch
            {
                return null;
            }
        }

        private static string FindScript(string scriptsDir, string keyword)
        {
            if (!Directory.Exists(scriptsDir)) return null;
            string[] files;
            try { files = Directory.GetFiles(scriptsDir, "*.ps1"); }
            catch { return null; }

            // prefer exact "xxx-<keyword>.ps1"
            foreach (var f in files)
            {
                var n = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                if (n.EndsWith("-" + keyword) || n.EndsWith("_" + keyword) || n == keyword) return f;
            }
            foreach (var f in files)
            {
                var n = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                if (n.Contains(keyword)) return f;
            }
            return null;
        }

        private static string Rel(string baseDir, string fullPath)
        {
            var rel = fullPath;
            if (!string.IsNullOrEmpty(baseDir) && fullPath.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
            {
                rel = fullPath.Substring(baseDir.Length).TrimStart('\\', '/');
            }
            return "& '.\\" + rel + "'";
        }
    }
}

