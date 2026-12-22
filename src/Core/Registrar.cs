using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LauncherHub.Core
{
    public enum RegisterKind
    {
        LauncherDir,   // 有 launcher.json / scripts\ 的启动器目录
        ScriptDir,     // 只有脚本、没有 launcher.json
        AppShortcut,   // 普通程序（.exe / .lnk -> .exe）
        Manifest,      // 直接拖进来的 apps/*.json
        Rejected
    }

    public class RegisterOptions
    {
        public bool Overwrite;   // 已注册（source 或目录相同）时重建
        public bool DryRun;      // 只推断，不写文件
        public string Group;     // 强制分组，null = 自动猜
        public int Order;        // 0 = 自动排在最后
    }

    public class RegisterResult
    {
        public string Input;
        public string Id;
        public string Name;
        public RegisterKind Kind;
        public bool Registered;
        public bool Skipped;
        public string Reason;
        public string SavedPath;
        public AppManifest Manifest;
        public List<string> Notes = new List<string>();

        public bool Fatal { get { return !Registered && !Skipped; } }

        public string StatusText
        {
            get
            {
                if (Registered) return "已注册";
                if (Skipped) return "已存在";
                return "失败";
            }
        }

        public string KindLabel
        {
            get
            {
                switch (Kind)
                {
                    case RegisterKind.LauncherDir: return "启动器目录";
                    case RegisterKind.ScriptDir: return "脚本目录";
                    case RegisterKind.AppShortcut: return "程序";
                    case RegisterKind.Manifest: return "manifest";
                    default: return "无法识别";
                }
            }
        }
    }

    /// <summary>Snapshot of what is already registered, so a batch of drops never collides with itself.</summary>
    public class RegistryIndex
    {
        private readonly Dictionary<string, AppManifest> _bySource =
            new Dictionary<string, AppManifest>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AppManifest> _byDir =
            new Dictionary<string, AppManifest>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public int MaxOrder { get; private set; }

        public static RegistryIndex Build(ManifestStore store)
        {
            var index = new RegistryIndex();
            foreach (var r in store.LoadAll())
            {
                var m = r.App;
                if (m == null) continue;
                index._ids.Add(m.Id);
                if (m.Order > index.MaxOrder) index.MaxOrder = m.Order;
                if (m.Source != null && !string.IsNullOrEmpty(m.Source.Path))
                    index._bySource[Norm(m.Source.Path)] = m;

                var dir = m.EffectiveDirectory;
                if (!string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(m.Run.Start))
                    index._byDir[Norm(dir)] = m;
            }
            return index;
        }

        public bool HasId(string id) { return !string.IsNullOrEmpty(id) && _ids.Contains(id); }

        public AppManifest BySource(string path)
        {
            AppManifest m;
            return path != null && _bySource.TryGetValue(Norm(path), out m) ? m : null;
        }

        public AppManifest ByDirectory(string dir)
        {
            AppManifest m;
            return dir != null && _byDir.TryGetValue(Norm(dir), out m) ? m : null;
        }

        public void Add(AppManifest m, string sourcePath)
        {
            if (m == null) return;
            _ids.Add(m.Id);
            if (m.Order > MaxOrder) MaxOrder = m.Order;
            if (!string.IsNullOrEmpty(sourcePath)) _bySource[Norm(sourcePath)] = m;
            var dir = m.EffectiveDirectory;
            if (!string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(m.Run.Start)) _byDir[Norm(dir)] = m;
        }

        public static string Norm(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim()));
                return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch { return path.Trim(); }
        }
    }

    /// <summary>
    /// Turns a dropped file, folder or shortcut into a manifest. It reuses
    /// <see cref="ShortcutScanner"/> for the command inference, then adds what the scanner
    /// deliberately leaves alone: unique id, port sniffing, process name, log folder, group.
    /// Nothing is guessed silently — every inference lands in <see cref="RegisterResult.Notes"/>.
    /// </summary>
    public static class Registrar
    {
        public static List<RegisterResult> RegisterMany(IEnumerable<string> paths, ManifestStore store, RegisterOptions options)
        {
            var opt = options ?? new RegisterOptions();
            var index = RegistryIndex.Build(store);
            var results = new List<RegisterResult>();

            foreach (var raw in paths ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                try
                {
                    RegisterOne(raw.Trim(), store, opt, index, results);
                }
                catch (Exception ex)
                {
                    results.Add(new RegisterResult
                    {
                        Input = raw,
                        Kind = RegisterKind.Rejected,
                        Reason = ex.GetType().Name + ": " + ex.Message
                    });
                }
            }
            return results;
        }

        // ------------------------------------------------------------- dispatch

        private static void RegisterOne(string path, ManifestStore store, RegisterOptions opt,
            RegistryIndex index, List<RegisterResult> results)
        {
            string full;
            try { full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path)); }
            catch (Exception ex)
            {
                results.Add(Reject(path, "路径无效: " + ex.Message));
                return;
            }

            if (Directory.Exists(full)) { RegisterDirectory(full, store, opt, index, results); return; }
            if (!File.Exists(full)) { results.Add(Reject(full, "路径不存在（或没有权限）")); return; }

            var ext = Path.GetExtension(full).ToLowerInvariant();
            switch (ext)
            {
                case ".lnk":
                    RegisterShortcut(full, store, opt, index, results);
                    return;
                case ".json":
                    ImportManifest(full, store, opt, index, results);
                    return;
                case ".url":
                    results.Add(Reject(full, "Internet 快捷方式（.url）没有可执行目标，注册后也启动不了"));
                    return;
                default:
                    RegisterFile(full, store, opt, index, results);
                    return;
            }
        }

        private static void RegisterDirectory(string dir, ManifestStore store, RegisterOptions opt,
            RegistryIndex index, List<RegisterResult> results)
        {
            var leaf = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            // 1) the folder itself is a launcher (launcher.json / scripts\ / start*.cmd)
            if (LooksLikeLauncher(dir))
            {
                var start = PickStartFile(dir);
                if (start != null)
                {
                    RegisterViaPath(start, dir, leaf, RegisterKindOf(dir), store, opt, index, results);
                    return;
                }
                results.Add(Reject(dir, "目录像启动器，但找不到 start.cmd / start*.cmd"));
                return;
            }

            // 2) a folder full of shortcuts (a desktop folder dumped onto the window)
            var links = SafeFiles(dir, "*.lnk");
            if (links.Length > 0)
            {
                foreach (var link in links) RegisterShortcut(link, store, opt, index, results);
                return;
            }

            // 3) a folder that contains launchers one or two levels down
            var nested = FindNestedLaunchers(dir, 2);
            if (nested.Count > 0)
            {
                foreach (var sub in nested)
                {
                    var start = PickStartFile(sub);
                    if (start == null) continue;
                    RegisterViaPath(start, sub, Path.GetFileName(sub), RegisterKindOf(sub), store, opt, index, results);
                }
                return;
            }

            results.Add(Reject(dir, "这个目录里没有 launcher.json、start*.cmd 或 .lnk，看不出怎么启动"));
        }

        private static void RegisterShortcut(string link, ManifestStore store, RegisterOptions opt,
            RegistryIndex index, List<RegisterResult> results)
        {
            var info = ShortcutScanner.ReadLink(link);
            if (info == null)
            {
                results.Add(Reject(link, "无法解析快捷方式目标（MSI 广告快捷方式？）"));
                return;
            }
            RegisterFromShortcut(info, store, opt, index, results);
        }

        private static void RegisterFile(string file, ManifestStore store, RegisterOptions opt,
            RegistryIndex index, List<RegisterResult> results)
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            var allowed = new[] { ".cmd", ".bat", ".ps1", ".exe", ".com" };
            if (!allowed.Contains(ext))
            {
                results.Add(Reject(file, "只支持 .lnk / .cmd / .bat / .ps1 / .exe / .json（拖文件夹也可以）"));
                return;
            }

            var info = new ShortcutInfo
            {
                LinkPath = file,
                Name = Path.GetFileNameWithoutExtension(file),
                TargetPath = file,
                WorkingDirectory = AppEditPaths.InferProjectRoot(file)
            };
            RegisterFromShortcut(info, store, opt, index, results, "file");
        }

        private static void RegisterViaPath(string startFile, string launcherDir, string name,
            RegisterKind kind, ManifestStore store, RegisterOptions opt, RegistryIndex index, List<RegisterResult> results)
        {
            var info = new ShortcutInfo
            {
                LinkPath = launcherDir,
                Name = name,
                TargetPath = startFile,
                WorkingDirectory = launcherDir
            };
            RegisterFromShortcut(info, store, opt, index, results, "folder");
        }

        private static void RegisterFromShortcut(ShortcutInfo info, ManifestStore store, RegisterOptions opt,
            RegistryIndex index, List<RegisterResult> results, string sourceKind = "shortcut")
        {
            ScanCandidate candidate;
            try { candidate = ShortcutScanner.Draft(info); }
            catch (Exception ex)
            {
                results.Add(Reject(info.LinkPath, "推断失败: " + ex.Message));
                return;
            }
            if (candidate == null || candidate.Draft == null)
            {
                results.Add(Reject(info.LinkPath, "无法推断启动命令"));
                return;
            }

            var sourcePath = sourceKind == "shortcut" ? info.LinkPath : info.LinkPath;
            Finish(candidate, sourcePath, sourceKind, store, opt, index, results);
        }

        // --------------------------------------------------------------- import

        private static void ImportManifest(string file, ManifestStore store, RegisterOptions opt,
            RegistryIndex index, List<RegisterResult> results)
        {
            AppManifest m;
            var issues = new List<LoadIssue>();
            try
            {
                m = AppManifest.FromJson(Json.ParseObject(File.ReadAllText(file, Encoding.UTF8)));
                m.JsonPath = file;
                ManifestStore.Validate(m, Path.Combine(store.AppsDirectory, m.Id + ".json"), issues);
            }
            catch (Exception ex)
            {
                results.Add(Reject(file, "不是合法的 manifest: " + ex.Message));
                return;
            }

            var fatal = issues.Where(i => i.Fatal).ToList();
            if (fatal.Count > 0)
            {
                results.Add(Reject(file, "manifest 校验失败: " + string.Join("；", fatal.Select(i => i.Message).ToArray())));
                return;
            }

            var res = new RegisterResult
            {
                Input = file,
                Kind = RegisterKind.Manifest,
                Manifest = m,
                Name = m.DisplayName
            };
            foreach (var i in issues) res.Notes.Add(i.Message);

            if (!IdRules.IsValid(m.Id))
            {
                res.Id = UniqueId(IdRules.SlugWithFallback(m.Name, m.Id), index, results);
                res.Notes.Add("id 不合法，改为 " + res.Id);
                m.Id = res.Id;
            }
            else if (index.HasId(m.Id))
            {
                if (!opt.Overwrite)
                {
                    res.Id = m.Id;
                    res.Skipped = true;
                    res.Reason = "id 已存在（勾选覆盖才会替换）";
                    results.Add(res);
                    return;
                }
            }

            if (m.Source == null) m.Source = new SourceInfo { Kind = "manifest", Path = file };
            res.Id = m.Id;
            res.Name = m.DisplayName;

            if (opt.DryRun)
            {
                res.Registered = true;
                res.Notes.Add("预览：未写入");
                results.Add(res);
                return;
            }

            m.JsonPath = Path.Combine(store.AppsDirectory, m.Id + ".json");
            res.SavedPath = store.Save(m);
            res.Registered = true;
            index.Add(m, file);
            results.Add(res);
        }

        // --------------------------------------------------------------- finish

        private static void Finish(ScanCandidate candidate, string sourcePath, string sourceKind,
            ManifestStore store, RegisterOptions opt, RegistryIndex index, List<RegisterResult> results)
        {
            var m = candidate.Draft;
            var res = new RegisterResult
            {
                Input = sourcePath,
                Manifest = m,
                Kind = KindOf(candidate.Kind),
                Name = m.DisplayName
            };
            res.Notes.AddRange(candidate.Notes);

            UpgradeCommands(m);
            FillIcon(m, sourcePath);
            FillPorts(m, res.Notes);
            FillProcesses(m, res.Notes);
            FillLog(m);
            ImproveName(m, sourcePath, res.Notes);
            PruneNotes(m, res.Notes);

            // --- already registered? same source, or same working directory ---
            var existing = index.BySource(sourcePath);
            if (existing == null && (res.Kind == RegisterKind.LauncherDir || res.Kind == RegisterKind.ScriptDir))
                existing = index.ByDirectory(m.EffectiveDirectory);

            if (existing != null && !opt.Overwrite)
            {
                res.Id = existing.Id;
                res.Name = existing.DisplayName;
                res.Skipped = true;
                res.Reason = "已注册为「" + existing.DisplayName + "」（勾选覆盖才会重建）";
                results.Add(res);
                return;
            }

            // --- id ---
            string id = existing != null ? existing.Id : UniqueId(BaseId(m, sourcePath), index, results);
            if (existing != null) res.Notes.Add("覆盖已有 manifest，沿用 id " + id);
            m.Id = id;
            res.Id = id;

            // --- name ---
            if (string.IsNullOrWhiteSpace(m.Name))
            {
                m.Name = Path.GetFileNameWithoutExtension(sourcePath);
                res.Notes.Add("没有可用的显示名，用文件名代替");
            }
            res.Name = m.Name;

            // --- group / order / source ---
            m.Group = !string.IsNullOrWhiteSpace(opt.Group)
                ? opt.Group
                : (!string.IsNullOrWhiteSpace(m.Group) && m.Group != "未分组"
                    ? m.Group
                    : ScriptHints.GuessGroup(m.Name, sourcePath));

            m.Order = opt.Order > 0 ? opt.Order : (existing != null ? existing.Order : index.MaxOrder + 10);
            m.Source = new SourceInfo { Kind = sourceKind, Path = sourcePath };

            // --- validate before writing ---
            var planned = Path.Combine(store.AppsDirectory, m.Id + ".json");
            m.JsonPath = planned;
            var issues = new List<LoadIssue>();
            ManifestStore.Validate(m, planned, issues);
            foreach (var i in issues.Where(i => !i.Fatal)) res.Notes.Add(i.Message);

            var fatal = issues.Where(i => i.Fatal).ToList();
            if (fatal.Count > 0)
            {
                res.Reason = "校验失败: " + string.Join("；", fatal.Select(i => i.Message).ToArray());
                results.Add(res);
                return;
            }

            if (opt.DryRun)
            {
                res.Registered = true;
                res.Notes.Add("预览：未写入 " + Path.GetFileName(planned));
                results.Add(res);
                return;
            }

            try
            {
                res.SavedPath = store.Save(m);
                res.Registered = true;
                index.Add(m, sourcePath);
            }
            catch (Exception ex)
            {
                res.Reason = "写入失败: " + ex.Message;
            }
            results.Add(res);
        }

        // ---------------------------------------------------------- inferences

        /// <summary>
        /// The scanner only knows "start.cmd" and "scripts\*-start.ps1". Projects in the wild
        /// also ship start-web.cmd / stop-web.cmd, so fill the gaps by name.
        /// </summary>
        private static void UpgradeCommands(AppManifest m)
        {
            var dir = m.EffectiveDirectory;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

            var startCmd = FindAtRoot(dir, "start");

            if (string.IsNullOrWhiteSpace(m.Run.Start) && startCmd != null)
            {
                m.Run.Shell = ShellKind.Cmd;
                m.Run.Start = Path.GetFileName(startCmd);
            }
            else if (!string.IsNullOrWhiteSpace(m.Run.Start) && startCmd != null)
            {
                // Prefer the project's own one-shot wrapper over a bare quoted absolute path.
                var literal = m.Run.Start.Trim().Trim('"');
                if (Path.IsPathRooted(literal) && File.Exists(literal) && IsAtRoot(dir, literal))
                {
                    m.Run.Shell = ShellKind.Cmd;
                    m.Run.Start = Path.GetFileName(literal);
                }
            }

            if (string.IsNullOrWhiteSpace(m.Run.Stop)) m.Run.Stop = FindScriptCommand(dir, "stop");
            if (string.IsNullOrWhiteSpace(m.Run.Status)) m.Run.Status = FindScriptCommand(dir, "status");

            // Any *.cmd at the launcher root only works through cmd.exe; a bare file name under
            // the powershell shell would be parsed as a path and fail.
            if (LooksLikeBareCmd(m.Run.Start) || LooksLikeBareCmd(m.Run.Stop) || LooksLikeBareCmd(m.Run.Status))
                m.Run.Shell = ShellKind.Cmd;
        }

        private static bool LooksLikeBareCmd(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return false;
            var c = command.Trim();
            if (c.IndexOf(' ') >= 0 || c.IndexOf('\\') >= 0 || c.IndexOf('/') >= 0) return false;
            return c.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                   c.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>scripts\s01-status.ps1 → the powershell invocation the menu itself uses.</summary>
        private static string FindScriptCommand(string dir, string keyword)
        {
            var root = FindAtRoot(dir, keyword);
            if (root != null) return Path.GetFileName(root);

            var scripts = Path.Combine(dir, "scripts");
            if (!Directory.Exists(scripts)) return null;

            var hits = SafeFiles(scripts, "*.ps1")
                .Where(f =>
                {
                    var n = Path.GetFileNameWithoutExtension(f);
                    return n.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0
                           && n.IndexOf("restart", StringComparison.OrdinalIgnoreCase) < 0;
                })
                .ToList();

            if (hits.Count != 1) return null;
            return "powershell -NoProfile -ExecutionPolicy Bypass -File scripts\\" + Path.GetFileName(hits[0]);
        }

        private static bool IsAtRoot(string dir, string file)
        {
            var parent = Path.GetDirectoryName(file);
            return parent != null && string.Equals(RegistryIndex.Norm(parent), RegistryIndex.Norm(dir), StringComparison.OrdinalIgnoreCase);
        }

        private static string FindAtRoot(string dir, string keyword)
        {
            var exact = Path.Combine(dir, keyword + ".cmd");
            if (File.Exists(exact)) return exact;

            var matches = SafeFiles(dir, keyword + "-*.cmd")
                .Concat(SafeFiles(dir, "*.bat").Where(f => Path.GetFileNameWithoutExtension(f)
                    .IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return matches.Count == 1 ? matches[0] : null;
        }

        private static void FillIcon(AppManifest m, string sourcePath)
        {
            if (!string.IsNullOrWhiteSpace(m.Icon)) return;

            var dir = m.EffectiveDirectory;
            if (!string.IsNullOrEmpty(dir))
            {
                var assets = Path.Combine(dir, "assets");
                var icons = SafeFiles(Directory.Exists(assets) ? assets : dir, "*.ico");
                if (icons.Length == 1) { m.Icon = icons[0]; return; }
            }

            // .exe targets carry their own icon; pointing at the exe is enough.
            if (sourcePath != null && sourcePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                m.Icon = sourcePath;
        }

        /// <summary>
        /// "start-web.cmd" says nothing about what it starts, so a generic file name is replaced
        /// by the project folder. Names with digits ("Server-01") are never considered generic.
        /// </summary>
        private static void ImproveName(AppManifest m, string sourcePath, List<string> notes)
        {
            if (!IsGenericName(m.Name)) return;
            var project = ScriptHints.ProjectName(sourcePath);
            if (string.IsNullOrWhiteSpace(project) ||
                string.Equals(project, m.Name, StringComparison.OrdinalIgnoreCase)) return;

            notes.Add("「" + m.Name + "」太通用，显示名改用项目文件夹: " + project);
            m.Name = project;
        }

        private static readonly string[] GenericNames =
        {
            "start", "stop", "run", "launch", "manage", "manager", "open", "boot",
            "main", "index", "app", "install", "setup", "serve", "begin"
        };

        public static bool IsGenericName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            if (name.Any(char.IsDigit)) return false;

            var first = name.Trim().Split('-', '_', ' ', '.')[0];
            return GenericNames.Contains(first, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Notes are guidance, so drop the ones the later steps made false.</summary>
        private static void PruneNotes(AppManifest m, List<string> notes)
        {
            if (m.AllPorts().Any())
                notes.RemoveAll(n => n.Contains("未发现端口"));

            var start = m.Run.Start ?? "";
            var isProjectWrapper = !start.Contains("\\") && !start.Contains(" ")
                                   && start.StartsWith("start", StringComparison.OrdinalIgnoreCase)
                                   && start.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
            if (isProjectWrapper)
                notes.RemoveAll(n => n.Contains("没找到 *start*.ps1"));
        }

        private static void FillPorts(AppManifest m, List<string> notes)
        {
            if (m.AllPorts().Any()) return;

            var dir = m.EffectiveDirectory;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

            string evidence;
            List<PortGuess> all;
            int port = ScriptHints.BestPort(dir, out evidence, out all);
            if (port <= 0) return;

            m.Ports.Add(port);
            if (m.Health == null) m.Health = new ProbeSpec();
            if (string.IsNullOrEmpty(m.Health.Kind) || m.Health.Kind == ProbeSpec.KindNone)
            {
                m.Health.Kind = ProbeSpec.KindPort;
                m.Health.Ports.Add(port);
            }
            if (string.IsNullOrEmpty(m.HomeUrl))
                m.HomeUrl = "http://127.0.0.1:" + port + "/";

            notes.Add("端口 " + port + " 由脚本推断（" + evidence + "）");
            var others = all.Skip(1).Where(g => g.Score > 0).Take(3).ToList();
            if (others.Count > 0)
                notes.Add("其它候选: " + string.Join(", ", others.Select(g => g.Port.ToString()).ToArray()) +
                          "（推断可能有误，确认后改 manifest 的 ports）");
        }

        private static void FillProcesses(AppManifest m, List<string> notes)
        {
            if (m.ExpectProcess.Count > 0) return;

            var dir = m.EffectiveDirectory;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

            var startFile = FindFirstFile(m.Run.Start, dir);
            var text = startFile != null ? SafeText(startFile) : "";
            var hay = (text ?? "").ToLowerInvariant() + " " + (m.Run.Start ?? "").ToLowerInvariant();

            var guessed = new List<string>();
            if (hay.Contains("pythonw")) guessed.Add("pythonw");
            if (hay.Contains("python")) guessed.Add("python");
            if (hay.Contains("node")) guessed.Add("node");
            if (hay.Contains("java")) guessed.Add("java");

            if (guessed.Count == 0 && m.Run.Shell == ShellKind.Direct &&
                !string.IsNullOrEmpty(m.Run.Start))
            {
                var exe = m.Run.Start.Trim().Trim('"');
                if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    guessed.Add(Path.GetFileNameWithoutExtension(exe));
            }

            if (guessed.Count > 0)
            {
                m.ExpectProcess.AddRange(guessed.Distinct(StringComparer.OrdinalIgnoreCase));
                notes.Add("进程名由启动命令推断: " + string.Join(", ", m.ExpectProcess.ToArray()));
            }
        }

        private static void FillLog(AppManifest m)
        {
            if (!string.IsNullOrWhiteSpace(m.Run.Log)) return;

            var dir = m.EffectiveDirectory;
            if (string.IsNullOrEmpty(dir)) return;

            if (Directory.Exists(Path.Combine(dir, "logs"))) { m.Run.Log = "logs"; return; }

            var parent = Path.GetDirectoryName(dir);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(Path.Combine(parent, "logs")))
            {
                m.Run.Log = "..\\logs";
                return;
            }
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(Path.Combine(parent, "launcher", "logs")))
                m.Run.Log = "..\\launcher\\logs";
        }

        private static string FindFirstFile(string command, string dir)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            var token = command.Trim();
            var quote = token.IndexOf('"', 1);
            if (token[0] == '"' && quote > 0) token = token.Substring(1, quote - 1);
            else token = token.Split(' ')[0];

            token = token.TrimStart('&', ' ').Trim('\'', '"');
            if (token.Length == 0) return null;
            try
            {
                var full = Path.IsPathRooted(token) ? token : Path.Combine(dir, token);
                return File.Exists(full) ? Path.GetFullPath(full) : null;
            }
            catch { return null; }
        }

        private static string SafeText(string path)
        {
            try { return ScriptHints.ReadText(path, 200 * 1024); }
            catch { return ""; }
        }

        // ------------------------------------------------------------- naming

        private static string BaseId(AppManifest m, string sourcePath)
        {
            var candidates = new List<string>
            {
                m.Name,
                ScriptHints.ProjectName(sourcePath),
                Path.GetFileNameWithoutExtension(sourcePath)
            };

            foreach (var c in candidates)
            {
                var s = IdRules.Slug(c);
                if (s != "app" && s.Length >= 2) return s;
            }
            return IdRules.SlugWithFallback(null, sourcePath);
        }

        private static string UniqueId(string baseId, RegistryIndex index, List<RegisterResult> batch)
        {
            var taken = new Func<string, bool>(id => index.HasId(id) || batch.Any(r =>
                !string.IsNullOrEmpty(r.Id) && string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)));

            if (!taken(baseId)) return baseId;
            for (int i = 2; i <= 40; i++)
            {
                var candidate = baseId + "-" + i;
                if (!taken(candidate)) return candidate;
            }
            return baseId + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
        }

        private static RegisterKind KindOf(string scannerKind)
        {
            switch (scannerKind)
            {
                case "launcher-dir": return RegisterKind.LauncherDir;
                case "script-dir": return RegisterKind.ScriptDir;
                case "app-shortcut": return RegisterKind.AppShortcut;
                default: return RegisterKind.Rejected;
            }
        }

        private static RegisterKind RegisterKindOf(string dir)
        {
            return LooksLikeLauncherJson(dir) ? RegisterKind.LauncherDir : RegisterKind.ScriptDir;
        }

        private static bool LooksLikeLauncherJson(string dir)
        {
            return File.Exists(Path.Combine(dir, "launcher.json"));
        }

        // -------------------------------------------------------------- folders

        public static bool LooksLikeLauncher(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            if (File.Exists(Path.Combine(dir, "launcher.json"))) return true;
            if (Directory.Exists(Path.Combine(dir, "scripts"))) return true;
            return PickStartFile(dir) != null;
        }

        private static string PickStartFile(string dir)
        {
            var exact = Path.Combine(dir, "start.cmd");
            if (File.Exists(exact)) return exact;

            var starts = SafeFiles(dir, "start-*.cmd")
                .Concat(SafeFiles(dir, "start*.cmd"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (starts.Count == 1) return starts[0];

            var bat = SafeFiles(dir, "start*.bat").ToList();
            if (bat.Count == 1) return bat[0];

            var scripts = Path.Combine(dir, "scripts");
            if (Directory.Exists(scripts))
            {
                var ps = SafeFiles(scripts, "*-start.ps1")
                    .Concat(SafeFiles(scripts, "start*.ps1"))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (ps.Count == 1) return ps[0];
            }
            return null;
        }

        private static List<string> FindNestedLaunchers(string dir, int depth)
        {
            var found = new List<string>();
            if (depth <= 0) return found;
            string[] subs;
            try { subs = Directory.GetDirectories(dir); }
            catch { return found; }

            foreach (var sub in subs)
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith(".") || name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) continue;
                if (LooksLikeLauncher(sub)) { found.Add(sub); continue; }
                found.AddRange(FindNestedLaunchers(sub, depth - 1));
            }
            return found;
        }

        private static string[] SafeFiles(string dir, string pattern)
        {
            try { return Directory.GetFiles(dir, pattern); }
            catch { return new string[0]; }
        }

        private static RegisterResult Reject(string path, string reason)
        {
            return new RegisterResult
            {
                Input = path,
                Kind = RegisterKind.Rejected,
                Reason = reason
            };
        }

        // ----------------------------------------------------------- unregister

        public static bool Unregister(ManifestStore store, string id, out string error)
        {
            error = null;
            if (!IdRules.IsValid(id)) { error = "id 不合法: " + id; return false; }
            var path = Path.Combine(store.AppsDirectory, id + ".json");
            if (!File.Exists(path)) { error = "找不到 manifest: " + path; return false; }
            try
            {
                File.Delete(path);
                return true;
            }
            catch (Exception ex)
            {
                error = "删除失败: " + ex.Message;
                return false;
            }
        }
    }
}
