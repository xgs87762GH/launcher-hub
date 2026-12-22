using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace LauncherHub.Core
{
    /// <summary>Pure helpers behind the app editor: path inference, port sync and safe manifest patching.</summary>
    public static class AppEditPaths
    {
        /// <summary>
        /// Infer the project root from a picked file or folder. A script inside scripts\ belongs
        /// to the parent project; launcher.json belongs to its own directory.
        /// </summary>
        public static string InferProjectRoot(string selected)
        {
            if (string.IsNullOrWhiteSpace(selected)) return null;
            string full;
            try { full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(selected.Trim())); }
            catch { return null; }
            string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (Directory.Exists(trimmed))
            {
                if (File.Exists(Path.Combine(trimmed, "launcher.json"))) return ProjectFromLauncherDir(trimmed);
                return trimmed;
            }

            string dir = Path.GetDirectoryName(trimmed);
            if (string.IsNullOrEmpty(dir)) return trimmed;
            if (string.Equals(Path.GetFileName(trimmed), "launcher.json", StringComparison.OrdinalIgnoreCase))
                return ProjectFromLauncherDir(dir);

            string leaf = Path.GetFileName(dir);
            if (string.Equals(leaf, "scripts", StringComparison.OrdinalIgnoreCase))
            {
                string parent = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(parent)) return ProjectFromLauncherDir(parent);
            }
            return dir;
        }

        private static string ProjectFromLauncherDir(string dir)
        {
            // A launcher subfolder (e.g. project\launcher) still represents the project.
            if (File.Exists(Path.Combine(dir, "launcher.json")))
            {
                string name = Path.GetFileName(dir);
                if (string.Equals(name, "launcher", StringComparison.OrdinalIgnoreCase))
                {
                    string parent = Path.GetDirectoryName(dir);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) return parent;
                }
            }
            return dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>Make a path relative when it lives inside the project root; otherwise keep it absolute.</summary>
        public static string NormalizeScriptPath(string selected, string projectRoot)
        {
            if (string.IsNullOrWhiteSpace(selected)) return null;
            string full;
            try { full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(selected.Trim())); }
            catch { return selected.Trim(); }
            if (string.IsNullOrWhiteSpace(projectRoot)) return full;
            string root = Path.GetFullPath(projectRoot.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string prefix = root + Path.DirectorySeparatorChar;
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return full.Substring(prefix.Length);
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return ".";
            return full;
        }

        public static ShellKind? DetectShell(string selected)
        {
            string ext = Path.GetExtension(selected ?? "").ToLowerInvariant();
            if (ext == ".cmd" || ext == ".bat") return ShellKind.Cmd;
            if (ext == ".ps1") return ShellKind.PowerShell;
            if (ext == ".exe" || ext == ".com") return ShellKind.Direct;
            return null;
        }

        /// <summary>Command text for a chosen script; relative references stay relative to workingDirectory.</summary>
        public static string CommandForScript(string scriptPath, ShellKind shell)
        {
            if (string.IsNullOrWhiteSpace(scriptPath)) return null;
            string p = scriptPath.Trim();
            if (shell == ShellKind.Direct) return "\"" + p + "\"";
            if (shell == ShellKind.Cmd)
                return p.IndexOf(' ') >= 0 || p.IndexOf('\t') >= 0 ? "\"" + p + "\"" : p;
            return "& \"" + p.Replace("\"", "\\\"") + "\"";
        }

        /// <summary>Suggest commands by scanning the project root and its scripts\ folder.</summary>
        public static Dictionary<string, string> FindSiblingCommands(string projectRoot, ShellKind? forceShell = null)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(projectRoot) || !Directory.Exists(projectRoot)) return result;
            var files = new List<string>();
            try
            {
                files.AddRange(Directory.GetFiles(projectRoot, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(x => IsScript(x) || (forceShell == ShellKind.Direct && IsExecutable(x)))
                    .OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                string scripts = Path.Combine(projectRoot, "scripts");
                if (Directory.Exists(scripts))
                    files.AddRange(Directory.GetFiles(scripts, "*.*", SearchOption.TopDirectoryOnly)
                        .Where(x => IsScript(x) || (forceShell == ShellKind.Direct && IsExecutable(x)))
                        .OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            }
            catch { }

            string[] keywords = { "start", "stop", "restart", "status", "tail", "log" };
            foreach (var key in keywords)
            {
                foreach (var file in files)
                {
                    if (forceShell == ShellKind.Direct && !IsExecutable(file)) continue;
                    string name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                    if (name.Contains(key))
                    {
                        string rel = NormalizeScriptPath(file, projectRoot);
                        var shell = forceShell ?? (DetectShell(file) ?? ShellKind.PowerShell);
                        result[key] = CommandForScript(rel, shell);
                        break;
                    }
                }
            }
            return result;
        }

        private static bool IsExecutable(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".exe" || ext == ".com";
        }

        private static bool IsScript(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".cmd" || ext == ".bat" || ext == ".ps1";
        }
    }

    /// <summary>Port synchronization for the editor. Does not touch scripts or external app config.</summary>
    public static class AppEditPorts
    {
        public static List<string> Sync(AppManifest app, int oldPort, int newPort, bool syncEntry)
        {
            var changed = new List<string>();
            if (app == null) return changed;
            if (newPort < 1 || newPort > 65535) throw new ArgumentOutOfRangeException("newPort");
            if (oldPort == newPort) return changed;
            if (oldPort < 0 || oldPort > 65535) oldPort = 0;

            // ports
            bool found = false;
            for (int i = 0; i < app.Ports.Count; i++)
                if (app.Ports[i] == oldPort) { app.Ports[i] = newPort; found = true; }
            if (oldPort == 0 && !app.Ports.Contains(newPort)) { app.Ports.Add(newPort); found = true; }
            if (found)
            {
                app.Ports = app.Ports.Distinct().ToList();
                changed.Add("ports");
            }

            // health ports
            for (int i = 0; i < app.Health.Ports.Count; i++)
                if (app.Health.Ports[i] == oldPort) { app.Health.Ports[i] = newPort; changed.Add("health.ports"); }
            app.Health.Ports = app.Health.Ports.Distinct().ToList();

            if (app.Health.Port == oldPort && oldPort > 0)
            {
                app.Health.Port = newPort;
                changed.Add("health.port");
            }

            if (syncEntry)
            {
                string uri = ChangeUrlPort(app.Health.Url, oldPort, newPort);
                if (!string.Equals(uri, app.Health.Url, StringComparison.Ordinal)) { app.Health.Url = uri; changed.Add("health.url"); }
                if (IsLocalUrl(app.HomeUrl))
                {
                    string home = ChangeUrlPort(app.HomeUrl, oldPort, newPort);
                    if (!string.Equals(home, app.HomeUrl, StringComparison.Ordinal)) { app.HomeUrl = home; changed.Add("homeUrl"); }
                }
            }

            foreach (var key in app.Run.Env.Keys.ToList())
            {
                if (!string.Equals(key, "PORT", StringComparison.OrdinalIgnoreCase)) continue;
                int value;
                if (int.TryParse(app.Run.Env[key], out value) && (value == oldPort || oldPort == 0))
                {
                    app.Run.Env[key] = newPort.ToString();
                    changed.Add("run.env.PORT");
                }
            }
            return changed.Distinct().ToList();
        }

        public static string ChangeUrlPort(string url, int oldPort, int newPort)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) || oldPort <= 0 || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)) return url;
            if (uri.Port != oldPort) return url;
            var b = new UriBuilder(uri) { Port = newPort };
            string result = b.Uri.ToString();
            if (url.EndsWith("/", StringComparison.Ordinal) && !result.EndsWith("/", StringComparison.Ordinal)) result += "/";
            return result;
        }

        public static bool IsLocalUrl(string url)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)) return false;
            return uri.IsLoopback;
        }

        /// <summary>True for an empty host (meaning localhost), localhost, 127.0.0.1 and IPv6 loopback forms.</summary>
        public static bool IsLocalHost(string host)
        {
            string value = (host ?? "").Trim();
            if (value.Length == 0) return true;
            if (string.Equals(value, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
            System.Net.IPAddress address;
            return System.Net.IPAddress.TryParse(value.Trim('[', ']'), out address) && System.Net.IPAddress.IsLoopback(address);
        }
    }

    /// <summary>Writes an edited manifest while preserving fields this version does not know about.</summary>
    public static class ManifestPatcher
    {
        private static readonly string[] TopKeys =
        {
            "schema", "id", "name", "description", "group", "order", "icon", "workingDirectory",
            "homeUrl", "ports", "expectProcess", "expectCommandLine", "expectPath", "dependsOn",
            "profile", "elevated", "singleton", "run", "health", "source", "automation"
        };

        private static readonly Dictionary<string, string[]> NestedKeys =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                { "run", new[] { "shell", "start", "stop", "restart", "status", "log", "statusJson", "timeoutSeconds", "env" } },
                { "health", new[] { "kind", "url", "host", "port", "ports", "timeoutMs", "expectStatus" } },
                { "source", new[] { "kind", "path" } },
                { "automation", new[] { "allowAutoStart", "allowAutoStop", "graceSeconds", "confirmSeconds" } }
            };

        public static Dictionary<string, object> Merge(Dictionary<string, object> raw, Dictionary<string, object> next)
        {
            var result = new Dictionary<string, object>();
            if (raw != null)
                foreach (var kv in raw) result[kv.Key] = kv.Value;

            foreach (var key in TopKeys) result.Remove(key);
            foreach (var kv in next) result[kv.Key] = kv.Value;

            foreach (var pair in NestedKeys)
            {
                object rawValue, nextValue;
                if (!next.TryGetValue(pair.Key, out nextValue) || !(nextValue is Dictionary<string, object>)) continue;
                if (raw == null || !raw.TryGetValue(pair.Key, out rawValue) || !(rawValue is Dictionary<string, object>)) continue;
                var rawChild = (Dictionary<string, object>)rawValue;
                var nextChild = (Dictionary<string, object>)nextValue;
                var merged = new Dictionary<string, object>();
                foreach (var kv in rawChild) merged[kv.Key] = kv.Value;
                foreach (var owned in pair.Value) merged.Remove(owned);
                foreach (var kv in nextChild) merged[kv.Key] = kv.Value;
                result[pair.Key] = merged;
            }
            return result;
        }

        public static string PatchJson(string existingText, AppManifest app)
        {
            var next = ManifestStore.ToMap(app);
            if (string.IsNullOrWhiteSpace(existingText)) return JsonWriter.Pretty(next) + Environment.NewLine;
            Dictionary<string, object> raw;
            try { raw = Json.ParseObject(existingText); }
            catch (Exception ex) { throw new InvalidOperationException("现有 manifest 不是合法 JSON，已拒绝覆盖: " + ex.Message); }
            return JsonWriter.Pretty(Merge(raw, next)) + Environment.NewLine;
        }
    }
}
