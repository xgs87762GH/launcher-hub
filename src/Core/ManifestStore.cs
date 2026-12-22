using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LauncherHub.Core
{
    public class LoadIssue
    {
        public bool Fatal;
        public string Message;

        public LoadIssue(bool fatal, string message)
        {
            Fatal = fatal;
            Message = message;
        }

        public override string ToString()
        {
            return (Fatal ? "ERROR " : "WARN  ") + Message;
        }
    }

    public class LoadResult
    {
        public AppManifest App;
        public string Path;
        public List<LoadIssue> Issues = new List<LoadIssue>();

        public bool Fatal { get { return Issues.Any(i => i.Fatal); } }

        public IEnumerable<LoadIssue> Errors { get { return Issues.Where(i => i.Fatal); } }
        public IEnumerable<LoadIssue> Warnings { get { return Issues.Where(i => !i.Fatal); } }

        public string Id { get { return App != null ? App.Id : System.IO.Path.GetFileNameWithoutExtension(Path); } }
    }

    /// <summary>Loads apps/*.json, validating each independently: one bad file never breaks the rest.</summary>
    public class ManifestStore
    {
        public string AppsDirectory { get; private set; }

        public ManifestStore(string appsDirectory)
        {
            AppsDirectory = appsDirectory;
        }

        public const string EnvVar = "LAUNCHERHUB_APPS";

        /// <summary>Discovery order: explicit -> env -> walk up from exe -> cwd -> LocalAppData.</summary>
        public static string Locate(string explicitDir)
        {
            if (!string.IsNullOrWhiteSpace(explicitDir)) return Absolute(explicitDir);

            var env = Environment.GetEnvironmentVariable(EnvVar);
            if (!string.IsNullOrWhiteSpace(env)) return Absolute(env);

            var start = AppDomain.CurrentDomain.BaseDirectory;
            foreach (var candidate in WalkUp(start))
            {
                var apps = System.IO.Path.Combine(candidate, "apps");
                if (LooksLikeAppsDir(apps)) return apps;
            }

            foreach (var candidate in WalkUp(Environment.CurrentDirectory))
            {
                var apps = System.IO.Path.Combine(candidate, "apps");
                if (LooksLikeAppsDir(apps)) return apps;
            }

            var local = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LauncherHub", "apps");
            return local;
        }

        private static IEnumerable<string> WalkUp(string start)
        {
            var dir = start;
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
            {
                yield return dir;
                dir = System.IO.Path.GetDirectoryName(dir.TrimEnd(
                    System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
            }
        }

        private static bool LooksLikeAppsDir(string dir)
        {
            try
            {
                return System.IO.Directory.Exists(dir) &&
                       System.IO.Directory.GetFiles(dir, "*.json").Any(f => !System.IO.Path.GetFileName(f).StartsWith("_"));
            }
            catch { return false; }
        }

        private static string Absolute(string dir)
        {
            return System.IO.Path.GetFullPath(Environment.ExpandEnvironmentVariables(dir.Trim()));
        }

        public List<LoadResult> LoadAll()
        {
            var results = new List<LoadResult>();
            if (string.IsNullOrEmpty(AppsDirectory) || !System.IO.Directory.Exists(AppsDirectory))
                return results;

            string[] files;
            try
            {
                files = System.IO.Directory.GetFiles(AppsDirectory, "*.json");
            }
            catch (Exception ex)
            {
                results.Add(new LoadResult
                {
                    Path = AppsDirectory,
                    Issues = { new LoadIssue(true, "无法枚举 apps 目录: " + ex.Message) }
                });
                return results;
            }

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                var name = System.IO.Path.GetFileName(file);
                if (name.StartsWith("_")) continue; // _template.json 等

                var r = new LoadResult { Path = file };
                try
                {
                    var text = System.IO.File.ReadAllText(file, Encoding.UTF8);
                    var map = Json.ParseObject(text);
                    var app = AppManifest.FromJson(map);
                    app.JsonPath = file;
                    r.App = app;

                    Validate(app, file, r.Issues);

                    if (app != null && !string.IsNullOrEmpty(app.Id))
                    {
                        if (!seenIds.Add(app.Id))
                            r.Issues.Add(new LoadIssue(true, "id 重复: " + app.Id));
                    }
                }
                catch (Exception ex)
                {
                    r.Issues.Add(new LoadIssue(true, "解析失败: " + ex.Message));
                }
                results.Add(r);
            }

            CrossValidate(results);
            return results;
        }

        /// <summary>
        /// Checks that can only be made once the whole directory is known: a dependency on a
        /// project that does not exist, and dependency cycles. Both are warnings — the list
        /// still loads and a batch still runs in a stable order.
        /// </summary>
        public static void CrossValidate(List<LoadResult> results)
        {
            if (results == null || results.Count == 0) return;
            var apps = results.Where(r => r.App != null).Select(r => r.App).ToList();
            var byId = new Dictionary<string, LoadResult>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in results)
                if (r.App != null && !string.IsNullOrEmpty(r.App.Id)) byId[r.App.Id] = r;

            var plan = DependencyPlanner.Build(apps);
            foreach (var issue in plan.Issues)
            {
                if (issue.Kind == DependencyIssueKind.Self) continue; // Validate() already said so
                LoadResult target;
                if (issue.AppId == null || !byId.TryGetValue(issue.AppId, out target)) continue;
                var text = issue.Kind == DependencyIssueKind.Cycle
                    ? issue.Detail
                    : "dependsOn: " + issue.Detail;
                if (target.Issues.Any(i => i.Message == text)) continue;
                target.Issues.Add(new LoadIssue(false, text));
            }
        }

        public static void Validate(AppManifest m, string path, List<LoadIssue> issues)
        {
            if (m == null)
            {
                issues.Add(new LoadIssue(true, "manifest 为空"));
                return;
            }

            if (!string.Equals(m.Schema, AppManifest.CurrentSchema, StringComparison.OrdinalIgnoreCase))
                issues.Add(new LoadIssue(true, "未知 schema: " + (m.Schema ?? "(空)") + "（期望 " + AppManifest.CurrentSchema + "）"));

            if (!IdRules.IsValid(m.Id))
                issues.Add(new LoadIssue(true, "id 非法: '" + (m.Id ?? "") + "'（需匹配 ^[a-z0-9][a-z0-9._-]{1,48}$）"));

            if (string.IsNullOrWhiteSpace(m.Name))
                issues.Add(new LoadIssue(true, "name 为空"));

            if (string.IsNullOrWhiteSpace(m.Run.Start))
                issues.Add(new LoadIssue(true, "run.start 为空（没有启动命令就没有意义）"));

            // id 与文件名
            var fileId = System.IO.Path.GetFileNameWithoutExtension(path);
            if (m.Id != null && !string.Equals(fileId, m.Id, StringComparison.OrdinalIgnoreCase) && !fileId.StartsWith("_"))
                issues.Add(new LoadIssue(false, "文件名 '" + fileId + ".json' 与 id '" + m.Id + "' 不一致"));

            // 工作目录
            if (string.IsNullOrWhiteSpace(m.WorkingDirectory))
            {
                issues.Add(new LoadIssue(false, "未指定 workingDirectory，将使用 manifest 所在目录"));
            }
            else
            {
                var dir = PathUtil.ResolveDir(m.WorkingDirectory, path);
                if (!System.IO.Directory.Exists(dir))
                    issues.Add(new LoadIssue(true, "workingDirectory 不存在: " + dir));
            }

            // 图标（允许 "shell32.dll,41" 这种带索引的写法）
            if (!string.IsNullOrWhiteSpace(m.Icon))
            {
                var iconFile = m.Icon;
                var comma = iconFile.LastIndexOf(',');
                if (comma > 0)
                {
                    int iconIndex;
                    if (int.TryParse(iconFile.Substring(comma + 1).Trim(), out iconIndex))
                        iconFile = iconFile.Substring(0, comma).Trim();
                }
                var icon = PathUtil.Resolve(iconFile, path);
                if (!System.IO.File.Exists(icon))
                    issues.Add(new LoadIssue(false, "icon 不存在: " + icon));
            }

            // 端口
            foreach (var p in m.Ports.Concat(m.Health.Ports))
            {
                if (p < 1 || p > 65535)
                {
                    issues.Add(new LoadIssue(true, "端口越界: " + p));
                    break;
                }
            }

            // health
            var kind = (m.Health.Kind ?? "none").ToLowerInvariant();
            if (kind != ProbeSpec.KindNone && kind != ProbeSpec.KindHttp && kind != ProbeSpec.KindPort && kind != ProbeSpec.KindTcp)
                issues.Add(new LoadIssue(false, "health.kind 未知: '" + m.Health.Kind + "'，按 none 处理"));
            else if (kind == ProbeSpec.KindHttp && string.IsNullOrWhiteSpace(m.Health.Url))
                issues.Add(new LoadIssue(true, "health.kind=http 但 url 为空"));
            else if (kind == ProbeSpec.KindTcp && !m.Health.IsTcp)
                issues.Add(new LoadIssue(true, "health.kind=tcp 需要 host 和 port"));

            // profile: unknown values are ignored (inferred), but say so.
            if (!string.IsNullOrWhiteSpace(m.Profile))
            {
                var p = m.Profile.Trim().ToLowerInvariant();
                if (p != AppManifest.ProfileService && p != AppManifest.ProfileProcess && p != AppManifest.ProfileAction)
                    issues.Add(new LoadIssue(false, "profile 未知: '" + m.Profile + "'（service|process|action），已按结构推断"));
                else if (p == AppManifest.ProfileProcess && m.ExpectProcess.Count == 0)
                    issues.Add(new LoadIssue(false, "profile=process 但没有 expectProcess，状态会一直是「未知」"));
            }

            // expectCommandLine / expectPath narrow a name match; they are meaningless
            // without a name.
            if (m.ExpectCommandLine.Count > 0)
            {
                if (m.ExpectProcess.Count == 0)
                    issues.Add(new LoadIssue(false, "expectCommandLine 需要配合 expectProcess，否则不会生效"));
                foreach (var token in m.ExpectCommandLine)
                    if (string.IsNullOrWhiteSpace(token))
                    {
                        issues.Add(new LoadIssue(false, "expectCommandLine 含空字符串，该条会被忽略"));
                        break;
                    }
            }

            if (m.ExpectPath.Count > 0)
            {
                if (m.ExpectProcess.Count == 0)
                    issues.Add(new LoadIssue(false, "expectPath 需要配合 expectProcess，否则不会生效"));
                foreach (var token in m.ExpectPath)
                    if (string.IsNullOrWhiteSpace(token))
                    {
                        issues.Add(new LoadIssue(false, "expectPath 含空字符串，该条会被忽略"));
                        break;
                    }
            }

            // dependsOn: shape only. Whether the target exists and whether the graph has a
            // cycle needs the whole directory, so it is checked in CrossValidate.
            foreach (var dep in m.DependsOn)
            {
                if (!IdRules.IsValid(dep))
                    issues.Add(new LoadIssue(false, "dependsOn 的 id 非法: '" + dep + "'"));
                else if (string.Equals(dep, m.Id, StringComparison.OrdinalIgnoreCase))
                    issues.Add(new LoadIssue(false, "dependsOn 依赖了自己，已忽略"));
            }

            // elevated / singleton 无约束
        }

        public static Dictionary<string, object> ToMap(AppManifest m)
        {
            var o = new Dictionary<string, object>();
            o["schema"] = m.Schema ?? AppManifest.CurrentSchema;
            o["id"] = m.Id;
            o["name"] = m.Name;
            if (!string.IsNullOrEmpty(m.Description)) o["description"] = m.Description;
            if (!string.IsNullOrEmpty(m.Group)) o["group"] = m.Group;
            o["order"] = m.Order;
            if (!string.IsNullOrEmpty(m.Icon)) o["icon"] = m.Icon;
            if (!string.IsNullOrEmpty(m.WorkingDirectory)) o["workingDirectory"] = m.WorkingDirectory;
            if (!string.IsNullOrEmpty(m.HomeUrl)) o["homeUrl"] = m.HomeUrl;
            if (m.Ports.Count > 0) o["ports"] = m.Ports;
            if (m.ExpectProcess.Count > 0) o["expectProcess"] = m.ExpectProcess;
            if (m.ExpectCommandLine.Count > 0) o["expectCommandLine"] = m.ExpectCommandLine;
            if (m.ExpectPath.Count > 0) o["expectPath"] = m.ExpectPath;
            if (m.DependsOn.Count > 0) o["dependsOn"] = m.DependsOn;
            if (!string.IsNullOrWhiteSpace(m.Profile)) o["profile"] = m.Profile.Trim().ToLowerInvariant();
            if (m.Elevated) o["elevated"] = true;
            if (!m.Singleton) o["singleton"] = false;

            var run = new Dictionary<string, object>();
            run["shell"] = AppManifest.ShellName(m.Run.Shell);
            if (!string.IsNullOrEmpty(m.Run.Start)) run["start"] = m.Run.Start;
            if (!string.IsNullOrEmpty(m.Run.Stop)) run["stop"] = m.Run.Stop;
            if (!string.IsNullOrEmpty(m.Run.Restart)) run["restart"] = m.Run.Restart;
            if (!string.IsNullOrEmpty(m.Run.Status)) run["status"] = m.Run.Status;
            if (!string.IsNullOrEmpty(m.Run.Log)) run["log"] = m.Run.Log;
            if (m.Run.StatusJson) run["statusJson"] = true;
            if (m.Run.TimeoutSeconds != 120) run["timeoutSeconds"] = m.Run.TimeoutSeconds;
            if (m.Run.Env.Count > 0)
            {
                var env = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in m.Run.Env) env[kv.Key] = kv.Value;
                run["env"] = env;
            }
            o["run"] = run;

            if (!string.IsNullOrEmpty(m.Health.Kind) && m.Health.Kind != ProbeSpec.KindNone)
            {
                var h = new Dictionary<string, object>();
                h["kind"] = m.Health.Kind;
                if (!string.IsNullOrEmpty(m.Health.Url)) h["url"] = m.Health.Url;
                if (!string.IsNullOrEmpty(m.Health.Host)) h["host"] = m.Health.Host;
                if (m.Health.Port > 0) h["port"] = m.Health.Port;
                if (m.Health.Ports.Count > 0) h["ports"] = m.Health.Ports;
                if (m.Health.TimeoutMs != 3000) h["timeoutMs"] = m.Health.TimeoutMs;
                if (m.Health.ExpectStatus != 0) h["expectStatus"] = m.Health.ExpectStatus;
                o["health"] = h;
            }

            if (m.Source != null && !string.IsNullOrEmpty(m.Source.Path))
            {
                var s = new Dictionary<string, object>();
                if (!string.IsNullOrEmpty(m.Source.Kind)) s["kind"] = m.Source.Kind;
                s["path"] = m.Source.Path;
                o["source"] = s;
            }

            if (m.Automation != null && (m.Automation.AllowAutoStop || !m.Automation.AllowAutoStart ||
                m.Automation.GraceSeconds != 30 || m.Automation.ConfirmSeconds != 60))
            {
                o["automation"] = m.Automation.ToMap();
            }
            return o;
        }

        public static string ToJsonText(AppManifest m)
        {
            return JsonWriter.Pretty(ToMap(m)) + Environment.NewLine;
        }

        public string Save(AppManifest m)
        {
            if (string.IsNullOrEmpty(AppsDirectory))
                throw new InvalidOperationException("apps 目录未设置");
            if (!System.IO.Directory.Exists(AppsDirectory))
                System.IO.Directory.CreateDirectory(AppsDirectory);
            var path = System.IO.Path.Combine(AppsDirectory, m.Id + ".json");
            AtomicFile.WriteAllText(path, ToJsonText(m), new UTF8Encoding(false));
            return path;
        }

        /// <summary>
        /// Save an edited manifest while keeping unknown fields (including nested ones) from
        /// the existing file. Refuses to overwrite a file that is no longer valid JSON.
        /// </summary>
        public string SavePreservingUnknown(AppManifest m, string path = null)
        {
            if (string.IsNullOrEmpty(AppsDirectory))
                throw new InvalidOperationException("apps 目录未设置");
            if (!System.IO.Directory.Exists(AppsDirectory))
                System.IO.Directory.CreateDirectory(AppsDirectory);
            string target = string.IsNullOrEmpty(path)
                ? (string.IsNullOrEmpty(m.JsonPath) ? System.IO.Path.Combine(AppsDirectory, m.Id + ".json") : m.JsonPath)
                : path;
            target = System.IO.Path.GetFullPath(target);
            string existing = System.IO.File.Exists(target) ? System.IO.File.ReadAllText(target, Encoding.UTF8) : null;
            string text = ManifestPatcher.PatchJson(existing, m);
            AtomicFile.WriteAllText(target, text, new UTF8Encoding(false));
            m.JsonPath = target;
            return target;
        }
    }
}


