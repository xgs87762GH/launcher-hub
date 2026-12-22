using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace LauncherHub.Core
{
    public enum LintLevel { Error, Warn, Info }

    public class LintFinding
    {
        public string Rule;
        public LintLevel Level;
        public string App;
        public string File;
        public int Line;
        public string Message;
        public string Hint;
        public bool Fixable;

        public string LevelText
        {
            get
            {
                if (Level == LintLevel.Error) return "error";
                if (Level == LintLevel.Warn) return "warn";
                return "info";
            }
        }

        public static string LevelOf(LintLevel l)
        {
            return l == LintLevel.Error ? "error" : l == LintLevel.Warn ? "warn" : "info";
        }
    }

    public class LintOptions
    {
        /// <summary>Execute each `status -Json` and check the runtime contract (slower).</summary>
        public bool Run;
        /// <summary>Apply mechanical fixes: UTF-8 BOM on .ps1, CRLF + no BOM on .cmd.</summary>
        public bool Fix;
        /// <summary>Only this app id (null = every manifest).</summary>
        public string Only;
        public int RuntimeSeconds = 25;
    }

    public class LintReport
    {
        public List<LintFinding> Findings = new List<LintFinding>();
        public List<string> Fixed = new List<string>();
        public int AppsChecked;
        public int FilesChecked;

        public int Errors { get { return Findings.Count(f => f.Level == LintLevel.Error); } }
        public int Warns { get { return Findings.Count(f => f.Level == LintLevel.Warn); } }
        public int Infos { get { return Findings.Count(f => f.Level == LintLevel.Info); } }

        /// <summary>0 = no error (warnings are allowed and printed).</summary>
        public int ExitCode { get { return Errors > 0 ? 1 : 0; } }

        public void Add(LintFinding f)
        {
            Findings.Add(f);
        }

        public void Add(string rule, LintLevel level, string app, string file, int line, string message, string hint = null, bool fixable = false)
        {
            Findings.Add(new LintFinding
            {
                Rule = rule,
                Level = level,
                App = app,
                File = file,
                Line = line,
                Message = message,
                Hint = hint,
                Fixable = fixable
            });
        }
    }

    /// <summary>
    /// Enforces docs/SCRIPT-SPEC.md (LSC = Launcher Script Contract).
    ///
    /// Static pass: manifest fields and the text of every script a manifest references
    /// (one level of .cmd -> .ps1 indirection included). Runtime pass (--run): executes
    /// `status -Json` and checks the machine contract for real, which is the only way to
    /// prove that a script does not hang waiting for input.
    /// </summary>
    public class ScriptLint
    {
        // Rule catalogue: id -> one-line title. The docs table and the CLI hints share it.
        public static readonly string[][] Catalogue =
        {
            new[] { "LSC-001", "manifest 必须通过 validate" },
            new[] { "LSC-002", "引用的脚本必须存在" },
            new[] { "LSC-012", "status 退出码必须与 state 一致（running=0，其余非 0）" },
            new[] { "LSC-013", "status -Json 只能输出一个 JSON 对象" },
            new[] { "LSC-014", "status JSON 应含 schema/id/state，id 应与 manifest 一致" },
            new[] { "LSC-015", "status 应在 10 秒内返回（超过 5 秒告警）" },
            new[] { "LSC-016", "status 正常路径不应向 stderr 写内容" },
            new[] { "LSC-017", "脚本引用同目录文件时应用自身目录定位（启发式）" },
            new[] { "LSC-020", "被调用的脚本不得等待输入或做固定等待" },
            new[] { "LSC-021", "脚本不得自行提权（用 manifest 的 elevated）" },
            new[] { "LSC-030", ".ps1 必须是 UTF-8 with BOM" },
            new[] { "LSC-031", ".cmd/.bat 必须是纯 ASCII" },
            new[] { "LSC-032", ".cmd/.bat 必须是 CRLF 且无 BOM" },
            new[] { "LSC-040", "启动脚本每次清空日志（.ps1 启发式告警）" },
            new[] { "LSC-050", "命令里不要硬编码用户绝对路径" },
            new[] { "LSC-051", "命令里不要用 shell 条件连接符（&& / ||）" },
            new[] { "LSC-060", "timeoutSeconds 建议在 10..900 秒之间" },
            new[] { "LSC-061", "声明了 ports 就必须声明 health" },
            new[] { "LSC-062", "端口不能被多个项目同时声明" },
            new[] { "LSC-063", "statusJson 必须对应脚本里的 -Json 开关" },
            new[] { "LSC-064", "缺少 restart 时 restart 会退化为 stop+start" },
            new[] { "LSC-065", "run.log 目前读不到日志（目录存在为提示，路径不存在为告警）" },
            new[] { "LSC-070", "service 项目必须有 run.status" },
            new[] { "LSC-071", "非 service 项目声明了 run.stop / run.status（告警）" },
            new[] { "LSC-072", "process 项目必须有 expectProcess" }
        };

        private static readonly Dictionary<string, string> Hints = new Dictionary<string, string>
        {
            { "LSC-012", "status 里用 exit 0 表示 running，exit 5 表示 stopped，exit 2 表示 degraded，exit 8 表示 error。" },
            { "LSC-013", "用 if ($Json) { ...ConvertTo-Json -Compress; exit $code } 把人读输出放在 else 分支。" },
            { "LSC-014", "最小对象：{schema:'launcher-status/v1',id:'<app>',state:'running|degraded|stopped|unknown|error'}；id 用 manifest 的 id。" },
            { "LSC-015", "status 只做探测：端口 connect + HTTP 一次请求，不要 ssh 登录、不要 docker 查询。" },
            { "LSC-017", ".cmd 开头加 cd /d \"%~dp0\"；.ps1 用 $PSScriptRoot 定位同目录文件。该检查是启发式，锚定后自然通过。" },
            { "LSC-020", "把交互留在菜单脚本里；被 manifest 引用的 start/stop/status 必须一次跑完。\n" +
                         "cmd 的 timeout /t 等固定等待在 status 中按错误、在其它脚本中按告警；可用 if not defined LAUNCHERHUB_NONINTERACTIVE 包住。" },
            { "LSC-021", "需要管理员的项目在 manifest 里写 elevated: true，由 hub 用 runas 调用。" },
            { "LSC-030", "PowerShell 5.1 读无 BOM 的 UTF-8 会按 GBK 解释，中文注释直接变语法错误。加 BOM 即可修复。" },
            { "LSC-031", "cmd.exe 按 OEM 代码页解释文件，中文会乱码或报错。提示文字改成英文或放到 .ps1 里。" },
            { "LSC-032", "cmd.exe 对 LF-only 的 .cmd 会吃掉行尾字符；BOM 会让第一行变成非法命令。" },
            { "LSC-040", "启动时先用 Move-Item 把旧日志改名（如 .1/.prev），再写新日志；直接 Set-Content 会丢退出码。仅检查 .ps1 的 Set-Content 写法。" },
            { "LSC-051", "hub 直接 spawn 子进程，不经过交互 shell；&& / || 不会按预期工作，拆成单个命令或写进脚本。" },
            { "LSC-060", "建议 60..300 秒；低于 10 秒或超过 900 秒会告警。" },
            { "LSC-061", "health 决定状态灯：kind=http/port/tcp 三选一，否则只能靠进程名猜。" },
            { "LSC-065", "日志目录存在即可（提示）；目录和路径都不存在时告警，首次运行后会生成 .log。" },
            { "LSC-071", "process 自定义 stop 通常没问题；不需要的命令可删除，长期服务的项目可改成 profile: service。" }
        };

        public static string Title(string rule)
        {
            foreach (var row in Catalogue) if (row[0] == rule) return row[1];
            return rule;
        }

        // ---------------------------------------------------------------- patterns

        private static readonly Regex[] InteractiveCmd =
        {
            new Regex(@"(?im)^\s*pause\b", RegexOptions.Compiled),
            new Regex(@"(?im)^\s*set\s+/p\b", RegexOptions.Compiled),
            new Regex(@"(?i)\bcmd(\.exe)?\s*/k\b", RegexOptions.Compiled),
            new Regex(@"(?i)\bchoice(\.exe)?\s+/c\b", RegexOptions.Compiled)
        };

        // A fixed wait is not an input wait, but it still blocks and it fails outright when
        // stdin is redirected (which is how the hub spawns). Status must never do it.
        private static readonly Regex FixedWait = new Regex(@"(?im)^\s*timeout\s+/t\b", RegexOptions.Compiled);

        /// <summary>Guard that makes an interactive construct safe for a headless caller.</summary>
        private const string InteractiveGuard = "LAUNCHERHUB_NONINTERACTIVE";

        private static readonly Regex[] InteractivePs =
        {
            new Regex(@"(?i)\bRead-Host\b", RegexOptions.Compiled),
            new Regex(@"(?i)\[Console\]::ReadKey\b", RegexOptions.Compiled),
            new Regex(@"(?i)\bcmd(\.exe)?\s*/k\b", RegexOptions.Compiled),
            new Regex(@"(?i)\bchoice(\.exe)?\s+/c\b", RegexOptions.Compiled)
        };

        private static readonly Regex SelfElevate = new Regex(@"(?i)(Start-Process[^\r\n]*-Verb\s+RunAs|Verb\s*=\s*'RunAs'|\brunas\b)", RegexOptions.Compiled);
        private static readonly Regex LogTruncate = new Regex(@"(?i)(Set-Content[^\r\n]*\$(\w*[Ll]og\w*)|Clear-Content[^\r\n]*\$(\w*[Ll]og\w*)|Out-File[^\r\n]*-FilePath\s+\$(\w*[Ll]og\w*))", RegexOptions.Compiled);
        private static readonly Regex LogRotate = new Regex(@"(?i)(Move-Item|Copy-Item|\.prev|\.1\b|Rotate|Rename-Item)", RegexOptions.Compiled);
        private static readonly Regex UserPath = new Regex(@"[A-Za-z]:\\Users\\[A-Za-z0-9._-]+", RegexOptions.Compiled);
        private static readonly Regex ShellChain = new Regex(@"(?<!\|)\|\|(?!\|)|&&", RegexOptions.Compiled);
        private static readonly Regex JsonSwitch = new Regex(@"(?i)(\[switch\]\s*\$Json|\$Json\b)", RegexOptions.Compiled);
        private static readonly Regex Ps1RefInCmd = new Regex(@"(?i)-File\s+""?([^""\r\n]+?\.ps1)", RegexOptions.Compiled);
        private static readonly Regex CmdRefInCmd = new Regex(@"(?i)(?:^|[\s""])([^""\s]+?\.(?:cmd|bat))", RegexOptions.Compiled);
        // cmd.exe `set` statements: a .cmd file may legitimately build a path in a
        // local variable (set "REPO=%~dp0") and pass "%REPO%\scripts\x.ps1" to
        // powershell. Those names are not process environment variables, so plain
        // Environment.ExpandEnvironmentVariables cannot resolve them.
        private static readonly Regex CmdSetVar = new Regex(@"(?im)^\s*set\s+""?([A-Za-z_][A-Za-z0-9_]*)=(.*)$", RegexOptions.Compiled);
        private static readonly Regex PercentVar = new Regex(@"%([A-Za-z_][A-Za-z0-9_]*)%", RegexOptions.Compiled);
        private static readonly Regex UnresolvedVar = new Regex(@"%[^%\r\n]+%", RegexOptions.Compiled);

        private sealed class FileFacts
        {
            public string Path;
            public bool Exists;
            public bool HasBom;
            public bool IsUtf8;
            public bool IsAscii;
            public string Text = string.Empty;
            public int Crlf;
            public int Lf;
            public int NonAscii;
        }

        // -------------------------------------------------------------------- run

        public LintReport Run(ManifestStore store, LintOptions options)
        {
            if (options == null) options = new LintOptions();
            var report = new LintReport();
            var results = store.LoadAll();
            var apps = new List<AppManifest>();
            var portOwners = new Dictionary<int, List<string>>();

            foreach (var r in results)
            {
                if (r.App == null) continue;
                if (!string.IsNullOrEmpty(options.Only) && !string.Equals(r.App.Id, options.Only, StringComparison.OrdinalIgnoreCase)) continue;

                report.AppsChecked++;
                apps.Add(r.App);

                foreach (var issue in r.Issues)
                {
                    // Manifest validation already ran; surface it under one stable rule id.
                    report.Add("LSC-001", issue.Fatal ? LintLevel.Error : LintLevel.Warn, r.App.Id,
                        r.Path, 0, issue.Message,
                        "manifest 由 hub-cli validate 负责；修正后再 lint。");
                }

                LintManifest(r.App, report, options);

                foreach (var p in r.App.AllPorts())
                {
                    List<string> owners;
                    if (!portOwners.TryGetValue(p, out owners)) { owners = new List<string>(); portOwners[p] = owners; }
                    if (!owners.Contains(r.App.Id)) owners.Add(r.App.Id);
                }
            }

            foreach (var kv in portOwners)
            {
                if (kv.Value.Count < 2) continue;
                foreach (var id in kv.Value)
                {
                    report.Add("LSC-062", LintLevel.Warn, id, null, 0,
                        "端口 " + kv.Key + " 同时被 " + string.Join(" / ", kv.Value.ToArray()) + " 声明",
                        "同一端口只能属于一个项目，否则状态灯会互相误判。");
                }
            }

            // Scripts are linted once per file, but findings keep the app they belong to.
            // The role set (start/stop/status) matters: a fixed wait is tolerated in start,
            // never in status.
            var roles = new Dictionary<string, ScriptRole>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in apps)
            {
                foreach (var key in new[] { "start", "stop", "restart", "status" })
                {
                    foreach (var file in ScriptRefs(app, key))
                    {
                        ScriptRole role;
                        if (!roles.TryGetValue(file, out role))
                        {
                            role = new ScriptRole { App = app.Id };
                            roles[file] = role;
                        }
                        role.Keys.Add(key);
                    }
                }
            }

            foreach (var kv in roles.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                LintScriptWithFix(kv.Value.App, kv.Key, kv.Value.Keys, report, options);

            if (options.Run)
                foreach (var app in apps)
                    LintRuntime(app, report, options);

            return report;
        }

        // -------------------------------------------------------------- manifest

        private void LintManifest(AppManifest app, LintReport report, LintOptions options)
        {
            var run = app.Run;
            if (run.TimeoutSeconds < 10 || run.TimeoutSeconds > 900)
                report.Add("LSC-060", LintLevel.Warn, app.Id, app.JsonPath, 0,
                    "timeoutSeconds=" + run.TimeoutSeconds, "建议 60..300；超过 900 秒说明启动命令在等某个不会来的东西。");

            // profile decides which half of the contract applies.
            var profile = app.EffectiveProfile;
            if (profile == AppManifest.ProfileService && string.IsNullOrWhiteSpace(run.Status))
                report.Add("LSC-070", LintLevel.Error, app.Id, app.JsonPath, 0,
                    "profile=service 但没有 run.status",
                    "服务必须有状态命令；或者把 profile 改成 process/action。");
            if (profile == AppManifest.ProfileProcess && app.ExpectProcess.Count == 0)
                report.Add("LSC-072", LintLevel.Error, app.Id, app.JsonPath, 0,
                    "profile=process 但没有 expectProcess",
                    "进程型项目靠进程名判活，补上 expectProcess（可写多个）。");
            if (profile != AppManifest.ProfileService &&
                (!string.IsNullOrWhiteSpace(run.Status) || !string.IsNullOrWhiteSpace(run.Stop)))
                report.Add("LSC-071", LintLevel.Warn, app.Id, app.JsonPath, 0,
                    "profile=" + profile + " 却声明了 run.stop / run.status",
                    "要么把 profile 改成 service，要么删掉多余的命令。");

            bool hasProbe = app.Health.IsHttp || app.Health.IsTcp
                            || (app.Health.Kind == "port" && (app.Health.Port > 0 || app.Health.Ports.Count > 0));
            if (app.AllPorts().Any() && !hasProbe)
                report.Add("LSC-061", LintLevel.Warn, app.Id, app.JsonPath, 0,
                    "声明了端口但没有 health", "补 health.kind=http|port|tcp，状态灯才不是猜的。");

            if (string.IsNullOrWhiteSpace(run.Restart))
                report.Add("LSC-064", LintLevel.Info, app.Id, app.JsonPath, 0,
                    "未配置 run.restart", "hub 会退化成 stop + start，可接受。");

            if (!string.IsNullOrEmpty(run.Log))
            {
                string error;
                var dir = LogTailer.Resolve(run.Log, app.EffectiveDirectory, out error);
                if (dir == null)
                {
                    // A brand-new project has an empty logs directory: that is normal, not a defect.
                    var raw = PathUtil.ResolveDir(run.Log, System.IO.Path.Combine(app.EffectiveDirectory, "_"));
                    var level = raw != null && Directory.Exists(raw) ? LintLevel.Info : LintLevel.Warn;
                    report.Add("LSC-065", level, app.Id, app.JsonPath, 0,
                        "run.log 还读不到日志: " + (error ?? run.Log),
                        "日志目录存在即可；首次运行后会生成 .log。");
                }
            }

            foreach (var key in new[] { "start", "stop", "restart", "status" })
            {
                var cmd = run.For(key);
                if (string.IsNullOrWhiteSpace(cmd)) continue;
                var line = LineOf(app.JsonPath, cmd);

                if (UserPath.IsMatch(cmd))
                    report.Add("LSC-050", LintLevel.Warn, app.Id, app.JsonPath, line,
                        key + " 命令里硬编码了用户目录: " + UserPath.Match(cmd).Value,
                        "换机就失效；路径尽量相对 workingDirectory。");

                if (ShellChain.IsMatch(cmd))
                    report.Add("LSC-051", LintLevel.Warn, app.Id, app.JsonPath, line,
                        key + " 命令里含 && 或 ||", "hub 直接 spawn，不经过交互 shell；拆成单个命令更可靠。");
            }

            // LSC-063 lives here because it needs the status script text.
            if (run.StatusJson)
            {
                var statusCmd = run.Status;
                if (string.IsNullOrWhiteSpace(statusCmd) || statusCmd.IndexOf("-Json", StringComparison.OrdinalIgnoreCase) >= 0)
                    return; // explicit -Json in the command is enough

                var statusScripts = ScriptRefs(app, "status").ToList();
                if (statusScripts.Count == 0) return;
                bool declares = statusScripts.Any(p => File.Exists(p) && JsonSwitch.IsMatch(SafeText(p)));
                if (!declares)
                    report.Add("LSC-063", LintLevel.Error, app.Id, statusScripts[0], 0,
                        "manifest 声明 statusJson: true，但 status 脚本没有 -Json 开关",
                        "在 param() 里加 [switch]$Json，或用 statusJson: false 明确表示不支持。");
            }
        }

        // ---------------------------------------------------------------- scripts

        private sealed class ScriptRole
        {
            public string App;
            public HashSet<string> Keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private void LintScriptWithFix(string appId, string path, HashSet<string> keys, LintReport report, LintOptions options)
        {
            var single = new LintReport();
            LintScript(appId, path, keys, single, options);
            report.FilesChecked++;

            if (options.Fix && File.Exists(path) && single.Findings.Any(f => f.Fixable))
            {
                var applied = FixEncoding(path, report);
                if (applied != null)
                {
                    report.Fixed.Add(applied);
                    single = new LintReport();               // re-lint: the report must reflect the file on disk
                    LintScript(appId, path, keys, single, options);
                    single.Findings.Add(new LintFinding
                    {
                        Rule = "FIX",
                        Level = LintLevel.Info,
                        App = appId,
                        File = path,
                        Message = applied,
                        Hint = "已自动修复，原文件备份为 .lh-bak"
                    });
                }
            }

            report.Findings.AddRange(single.Findings);
        }

        private void LintScript(string appId, string path, HashSet<string> keys, LintReport report, LintOptions options)
        {
            var facts = ReadFacts(path);
            if (!facts.Exists)
            {
                report.Add("LSC-002", LintLevel.Error, appId, path, 0,
                    "脚本不存在", "manifest 里的相对路径以 workingDirectory 为基准。");
                return;
            }

            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            var text = facts.Text;

            if (ext == ".ps1")
            {
                if (!facts.IsUtf8)
                    report.Add("LSC-030", LintLevel.Error, appId, path, 0, "文件不是合法 UTF-8（按 GBK 解码）", Hints["LSC-030"]);
                else if (!facts.HasBom)
                    report.Add("LSC-030", LintLevel.Error, appId, path, 1, "缺少 UTF-8 BOM", Hints["LSC-030"], true);
            }
            else if (ext == ".cmd" || ext == ".bat")
            {
                if (facts.HasBom)
                    report.Add("LSC-032", LintLevel.Error, appId, path, 1, "带 BOM", Hints["LSC-032"], true);
                if (!facts.IsAscii)
                    report.Add("LSC-031", LintLevel.Error, appId, path, 0,
                        "含 " + facts.NonAscii + " 个非 ASCII 字节", Hints["LSC-031"]);
                if (facts.Lf > 0 && facts.Crlf == 0)
                    report.Add("LSC-032", LintLevel.Error, appId, path, 0, "全是 LF 换行", Hints["LSC-032"], true);
                else if (facts.Crlf < facts.Lf)
                    report.Add("LSC-032", LintLevel.Warn, appId, path, 0,
                        "混合换行（CRLF " + facts.Crlf + " / LF " + facts.Lf + "）", Hints["LSC-032"], true);
            }

            var patterns = ext == ".cmd" || ext == ".bat" ? InteractiveCmd : InteractivePs;
            foreach (var rx in patterns)
            {
                foreach (Match m in rx.Matches(text))
                {
                    if (IsGuarded(text, m.Index)) continue;
                    report.Add("LSC-020", LintLevel.Error, appId, path, LineAt(text, m.Index),
                        "会阻塞等待输入: " + Shorten(m.Value), Hints["LSC-020"]);
                }
            }

            foreach (Match m in FixedWait.Matches(text))
            {
                if (IsGuarded(text, m.Index)) continue;
                bool inStatus = keys.Contains("status");
                report.Add("LSC-020", inStatus ? LintLevel.Error : LintLevel.Warn, appId, path, LineAt(text, m.Index),
                    (inStatus ? "status 里做了固定等待: " : "固定等待: ") + Shorten(m.Value),
                    "改成 PowerShell Start-Sleep，或用 if not defined " + InteractiveGuard + " 包住；status 里一律不要等。");
            }

            var elevate = SelfElevate.Match(text);
            if (elevate.Success)
                report.Add("LSC-021", LintLevel.Error, appId, path, LineAt(text, elevate.Index),
                    "脚本内部提权: " + Shorten(elevate.Value), Hints["LSC-021"]);

            // LSC-017: a status/stop script that dot-sources a sibling must anchor to its own folder.
            bool referencesSibling = Regex.IsMatch(text, @"(?i)(\.\s+\(Join-Path|Join-Path\s+\$PSScriptRoot|\.\\|\bscripts\\)");
            bool anchored = text.IndexOf("$PSScriptRoot", StringComparison.Ordinal) >= 0
                            || text.IndexOf("%~dp0", StringComparison.Ordinal) >= 0
                            || text.IndexOf("cd /d", StringComparison.OrdinalIgnoreCase) >= 0;
            if (referencesSibling && !anchored)
                report.Add("LSC-017", LintLevel.Warn, appId, path, 0,
                    "引用了同目录文件但没有用 $PSScriptRoot / %~dp0 定位", Hints["LSC-017"]);

            if (ext == ".ps1" && LogTruncate.IsMatch(text) && !LogRotate.IsMatch(text))
            {
                var m = LogTruncate.Match(text);
                report.Add("LSC-040", LintLevel.Warn, appId, path, LineAt(text, m.Index),
                    "看起来每次启动都会清空日志: " + Shorten(m.Value), Hints["LSC-040"]);
            }
        }

        // ---------------------------------------------------------------- runtime

        private void LintRuntime(AppManifest app, LintReport report, LintOptions options)
        {
            if (string.IsNullOrWhiteSpace(app.Run.Status)) return;

            var runner = new ProcessRunner();
            var r = runner.Run(app, "status", options.RuntimeSeconds);

            if (!r.Started)
            {
                report.Add("LSC-015", LintLevel.Error, app.Id, null, 0,
                    "status 无法启动: " + (r.Error ?? "?"));
                return;
            }
            if (r.TimedOut)
            {
                report.Add("LSC-015", LintLevel.Error, app.Id, null, 0,
                    "status 超过 " + options.RuntimeSeconds + " 秒没有返回（很可能在等输入或卡在网络）",
                    Hints["LSC-015"]);
                return;
            }
            if (r.DurationMs > 10000)
                report.Add("LSC-015", LintLevel.Error, app.Id, null, 0,
                    "status 耗时 " + (int)r.DurationMs + " ms，超过 10 秒", Hints["LSC-015"]);
            else if (r.DurationMs > 5000)
                report.Add("LSC-015", LintLevel.Warn, app.Id, null, 0,
                    "status 耗时 " + (int)r.DurationMs + " ms（建议 < 5 秒）", Hints["LSC-015"]);

            if (!string.IsNullOrWhiteSpace(r.StdErr))
                report.Add("LSC-016", LintLevel.Info, app.Id, null, 0,
                    "status 往 stderr 写了 " + r.StdErr.Trim().Length + " 个字符",
                    "错误信息走 stderr 是对的，但正常探测不该产生 stderr。");

            if (r.Body == null)
            {
                var why = r.BodyError ?? "没有输出 JSON";
                if (!app.Run.StatusJson)
                    why = "manifest 未声明 statusJson，且没有可解析的 JSON 输出";
                report.Add("LSC-013", LintLevel.Error, app.Id, null, 0, "status -Json 不合规: " + why, Hints["LSC-013"]);
                return;
            }

            string mismatch;
            if (!r.Body.AgreesWithExitCode(r.ExitCode, out mismatch))
                report.Add("LSC-012", LintLevel.Error, app.Id, null, 0, mismatch, Hints["LSC-012"]);

            if (!string.IsNullOrEmpty(r.Body.Id) && !string.Equals(r.Body.Id, app.Id, StringComparison.OrdinalIgnoreCase))
                report.Add("LSC-014", LintLevel.Warn, app.Id, null, 0,
                    "JSON 里的 id=" + r.Body.Id + " 与 manifest id=" + app.Id + " 不一致", Hints["LSC-014"]);

            if (string.IsNullOrEmpty(r.Body.Schema))
                report.Add("LSC-014", LintLevel.Info, app.Id, null, 0,
                    "JSON 缺少 schema 字段", Hints["LSC-014"]);

            if (app.AllPorts().Any() && r.Body.Ports.Count == 0)
                report.Add("LSC-014", LintLevel.Info, app.Id, null, 0,
                    "JSON 没有回报 ports，hub 只能靠 manifest 的端口", Hints["LSC-014"]);
        }

        // -------------------------------------------------------------- encoding

        private static FileFacts ReadFacts(string path)
        {
            var f = new FileFacts { Path = path };
            if (!File.Exists(path)) { f.Exists = false; return f; }
            f.Exists = true;

            var bytes = File.ReadAllBytes(path);
            f.HasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            int offset = f.HasBom ? 3 : 0;

            for (int i = offset; i < bytes.Length; i++)
            {
                if (bytes[i] > 127) f.NonAscii++;
                if (bytes[i] == 10)
                {
                    f.Lf++;
                    if (i > 0 && bytes[i - 1] == 13) f.Crlf++;
                }
            }
            f.IsAscii = f.NonAscii == 0;

            try
            {
                f.Text = new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
                f.IsUtf8 = true;
            }
            catch
            {
                f.Text = Encoding.GetEncoding(936).GetString(bytes, offset, bytes.Length - offset);
                f.IsUtf8 = false;
            }
            return f;
        }

        /// <summary>Mechanical, reversible fixes only. Returns a description or null.</summary>
        private static string FixEncoding(string path, LintReport report)
        {
            var facts = ReadFacts(path);
            if (!facts.Exists || !facts.IsUtf8) return null;

            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            byte[] original = File.ReadAllBytes(path);
            var body = original;
            if (facts.HasBom) body = original.Skip(3).ToArray();

            string action = null;
            byte[] output;

            if (ext == ".ps1")
            {
                if (facts.HasBom) return null;
                output = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(body).ToArray();
                action = "已为 .ps1 补上 UTF-8 BOM";
            }
            else if (ext == ".cmd" || ext == ".bat")
            {
                var text = Encoding.UTF8.GetString(body);
                var crlf = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
                output = new UTF8Encoding(false).GetBytes(crlf);
                if (facts.HasBom) action = "已去掉 .cmd 的 BOM 并统一为 CRLF";
                else if (facts.Lf > 0 && facts.Crlf == 0) action = "已把 .cmd 统一为 CRLF";
                else if (facts.Crlf < facts.Lf) action = "已把 .cmd 的混合换行统一为 CRLF";
                if (action == null) return null;
            }
            else
            {
                return null;
            }

            var backup = path + ".lh-bak";
            if (!File.Exists(backup)) File.Copy(path, backup, false);
            File.WriteAllBytes(path, output);
            return action + "（" + path + "，备份 " + System.IO.Path.GetFileName(backup) + "）";
        }

        // ----------------------------------------------------------------- refs

        public static List<string> ScriptRefs(AppManifest app)
        {
            var all = new List<string>();
            foreach (var key in new[] { "start", "stop", "restart", "status" })
                foreach (var f in ScriptRefs(app, key))
                    if (!all.Contains(f, StringComparer.OrdinalIgnoreCase)) all.Add(f);
            return all;
        }

        public static List<string> ScriptRefs(AppManifest app, string key)
        {
            var result = new List<string>();
            var cmd = app.Run.For(key);
            if (string.IsNullOrWhiteSpace(cmd)) return result;

            var dir = app.EffectiveDirectory;
            foreach (var rel in CommandPaths(cmd))
            {
                var full = ResolveRef(rel, dir);
                if (full == null) continue;
                if (!result.Contains(full, StringComparer.OrdinalIgnoreCase)) result.Add(full);

                // One level of indirection: a .cmd that calls scripts\*.ps1 is part of the contract.
                var ext = System.IO.Path.GetExtension(full).ToLowerInvariant();
                if ((ext == ".cmd" || ext == ".bat") && File.Exists(full))
                {
                    var text = SafeText(full);
                    var scriptDir = System.IO.Path.GetDirectoryName(full);
                    // A .cmd often computes its own root (set "REPO=%~dp0") and passes
                    // "%REPO%\scripts\x.ps1" to -File. Resolve those local variables
                    // instead of treating the literal %REPO% as a directory name.
                    var locals = CmdVariables(text, scriptDir);
                    foreach (Match m in Ps1RefInCmd.Matches(text))
                    {
                        var child = ResolveRef(m.Groups[1].Value, scriptDir, locals);
                        if (child != null && !result.Contains(child, StringComparer.OrdinalIgnoreCase)) result.Add(child);
                    }
                }
            }
            return result;
        }

        /// <summary>Every token in a command that looks like a script/executable path.</summary>
        private static IEnumerable<string> CommandPaths(string command)
        {
            var tokens = Tokenize(command);
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (string.Equals(t, "-File", StringComparison.OrdinalIgnoreCase) && i + 1 < tokens.Count)
                {
                    yield return tokens[i + 1];
                    i++;
                    continue;
                }
                var ext = System.IO.Path.GetExtension(t).ToLowerInvariant();
                if (ext == ".ps1" || ext == ".cmd" || ext == ".bat") yield return t;
            }
        }

        private static List<string> Tokenize(string command)
        {
            var list = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false;
            foreach (char c in command ?? string.Empty)
            {
                if (c == '"') { quoted = !quoted; continue; }
                if (!quoted && (c == ' ' || c == '\t'))
                {
                    if (sb.Length > 0) { list.Add(sb.ToString()); sb.Length = 0; }
                    continue;
                }
                sb.Append(c);
            }
            if (sb.Length > 0) list.Add(sb.ToString());
            return list;
        }

        private static bool IsGuarded(string text, int index)
        {
            int start = Math.Max(0, index - 240);
            int count = Math.Min(text.Length - start, (index - start) + 80);
            if (count <= 0) return false;
            return text.IndexOf(InteractiveGuard, start, count, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Collect the plain `set "NAME=VALUE"` assignments a .cmd performs before invoking
        /// another script. Values are expanded with the same %~dp0 and %VAR% rules cmd uses,
        /// limited to variables already seen in the file. Anything still dynamic is left out
        /// so the reference is skipped rather than reported as a missing script.
        /// </summary>
        private static Dictionary<string, string> CmdVariables(string text, string baseDir)
        {
            var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(text)) return vars;

            var root = (baseDir ?? string.Empty).TrimEnd('\\', '/');
            foreach (var raw in text.Split('\n'))
            {
                var m = CmdSetVar.Match(raw.TrimEnd('\r'));
                if (!m.Success) continue;

                var name = m.Groups[1].Value;
                var value = m.Groups[2].Value.Trim();
                // `set "NAME=VALUE"` leaves the closing quote in the capture.
                if (value.EndsWith("\"", StringComparison.Ordinal))
                    value = value.Substring(0, value.Length - 1).Trim();
                if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                    value = value.Substring(1, value.Length - 2);

                value = Regex.Replace(value, @"%~dp0", root + "\\", RegexOptions.IgnoreCase);
                value = PercentVar.Replace(value, vm =>
                {
                    string known;
                    return vars.TryGetValue(vm.Groups[1].Value, out known) ? known : vm.Value;
                });
                value = Environment.ExpandEnvironmentVariables(value);
                if (UnresolvedVar.IsMatch(value)) continue;

                vars[name] = value;
            }
            return vars;
        }

        /// <summary>
        /// Resolve a path token from a command line, including the cmd.exe macros that
        /// scripts legitimately use (%~dp0), cmd-local set variables and environment variables.
        /// </summary>
        private static string ResolveRef(string token, string baseDir, IDictionary<string, string> localVars = null)
        {
            var s = (token ?? string.Empty).Trim().Trim('"');
            if (s.Length == 0) return null;

            if (s.StartsWith("%~dpnx0", StringComparison.OrdinalIgnoreCase)) s = s.Substring(7);
            else if (s.StartsWith("%~dp0", StringComparison.OrdinalIgnoreCase)) s = s.Substring(5);
            s = s.TrimStart('\\', '/');
            if (localVars != null && localVars.Count > 0)
            {
                s = PercentVar.Replace(s, vm =>
                {
                    string known;
                    return localVars.TryGetValue(vm.Groups[1].Value, out known) ? known : vm.Value;
                });
            }
            s = Environment.ExpandEnvironmentVariables(s);
            // A reference that still contains a runtime-only variable cannot be checked
            // statically; claiming the file is missing would be a false error.
            if (UnresolvedVar.IsMatch(s)) return null;

            try
            {
                return Path.IsPathRooted(s) ? Path.GetFullPath(s) : Path.GetFullPath(Path.Combine(baseDir, s));
            }
            catch
            {
                return null;
            }
        }

        // ---------------------------------------------------------------- helpers

        private static string SafeText(string path)
        {
            try { return ReadFacts(path).Text; }
            catch { return string.Empty; }
        }

        private static int LineAt(string text, int index)
        {
            int line = 1;
            for (int i = 0; i < index && i < text.Length; i++) if (text[i] == '\n') line++;
            return line;
        }

        private static int LineOf(string jsonPath, string needle)
        {
            if (string.IsNullOrEmpty(jsonPath) || !File.Exists(jsonPath)) return 0;
            try
            {
                var lines = File.ReadAllLines(jsonPath);
                for (int i = 0; i < lines.Length; i++)
                    if (lines[i].IndexOf(needle, StringComparison.Ordinal) >= 0) return i + 1;
            }
            catch { }
            return 0;
        }

        private static string Shorten(string s)
        {
            s = (s ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length <= 60 ? s : s.Substring(0, 57) + "...";
        }
    }
}
