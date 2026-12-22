using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LauncherHub.Core;

namespace LauncherHub.Cli
{
    internal static class Program
    {
        private sealed class Options
        {
            public string Apps;
            public bool Json;
            public bool Deep;
            public bool Write;
            public bool Overwrite;
            public bool DryRun;
            public string Desktop = "";
        public bool Clean;
        public bool Repair;
            public int Lines = 80;
            public string Group;
            public int Order;
            public bool LintRun;
            public bool Fix;
            public bool Markdown;
            public string Dir;
            public string Name;
            public int Port;
            public string Url;
            public string StartCommand;
            public string ProcessName;
            public bool NoRegister;
            public bool Force;
            public string Only;
            public bool Quarantine;
            public bool All;
            public string Feed;
        }

        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

            if (args.Length == 1 && (args[0] == "--version" || args[0] == "-v"))
            {
                Console.WriteLine(HubInfo.Product + " CLI " + HubInfo.Version);
                return 0;
            }

            // Automation commands own their own option surface (e.g. --trigger); dispatch them first.
            var automationStart = -1;
            var automationApps = (string)null;
            if (args.Length > 0 && AutomationCli.IsAutomationCommand(args[0])) automationStart = 0;
            else if (args.Length > 2 && args[0] == "--apps" && AutomationCli.IsAutomationCommand(args[2]))
            {
                automationApps = args[1];
                automationStart = 2;
            }
            if (automationStart >= 0)
            {
                var automationStore = new ManifestStore(ManifestStore.Locate(automationApps));
                return AutomationCli.Run(automationStore, args, automationStart);
            }

            Options opt;
            List<string> rest;
            if (!Parse(args, out opt, out rest)) return 2;
            if (rest.Count == 0) { Help(); return 2; }

            var command = rest[0].ToLowerInvariant();
            var tail = rest.Skip(1).ToList();

            var appsDir = ManifestStore.Locate(opt.Apps);
            var store = new ManifestStore(appsDir);

            try
            {
            switch (command)
            {
                case "scan": return Scan(store, opt);
                case "register": return Register(store, opt, tail);
                case "unregister": return Unregister(store, opt, tail);
                case "validate": return Validate(store);
                case "lint": return Lint(store, opt, tail);
                case "new": return New(store, opt, tail);
                case "list": return List(store, opt);
                case "status": return Status(store, opt, tail);
                case "plan": return Plan(store, opt);
                case "start": return StartStop(store, opt, tail, "start");
                case "stop": return StartStop(store, opt, tail, "stop");
                case "restart": return StartStop(store, opt, tail, "restart");
                case "tail": return Tail(store, opt, tail);
                case "run": return RunRaw(store, opt, tail);
                case "config": return Config(store, opt, tail);
                case "update": return UpdateCommand(store, opt, tail);
                case "autostart": return AutoStartCommand(store, opt, tail);
                case "open": return OpenTarget(store, tail);
                case "doctor": return Doctor(store, opt);
                default:
                    Console.Error.WriteLine("未知命令: " + command);
                    Help();
                    return 2;
            }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FATAL: " + ex.GetType().FullName);
                Console.Error.WriteLine(ex.Message);
                Console.Error.WriteLine(ex.StackTrace);
                return 1;
            }
        }

        private static bool Parse(string[] args, out Options opt, out List<string> rest)
        {
            opt = new Options();
            rest = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                switch (a)
                {
                    case "--apps": if (i + 1 >= args.Length) return false; opt.Apps = args[++i]; break;
                    case "--json": opt.Json = true; break;
                    case "--deep": opt.Deep = true; break;
                    case "--write": opt.Write = true; break;
                    case "--overwrite": opt.Overwrite = true; break;
                    case "--dry-run": opt.DryRun = true; break;
                    case "--group": if (i + 1 >= args.Length) return false; opt.Group = args[++i]; break;
                    case "--order": if (i + 1 >= args.Length) return false; int.TryParse(args[++i], out opt.Order); break;
                    case "--desktop": if (i + 1 >= args.Length) return false; opt.Desktop = args[++i].ToLowerInvariant(); break;
                    case "-n": if (i + 1 >= args.Length) return false; int.TryParse(args[++i], out opt.Lines); break;
                    case "--run": opt.LintRun = true; break;
                    case "--fix": opt.Fix = true; break;
                    case "--md": opt.Markdown = true; break;
                    case "--dir": if (i + 1 >= args.Length) return false; opt.Dir = args[++i]; break;
                    case "--name": if (i + 1 >= args.Length) return false; opt.Name = args[++i]; break;
                    case "--port": if (i + 1 >= args.Length) return false; int.TryParse(args[++i], out opt.Port); break;
                    case "--url": if (i + 1 >= args.Length) return false; opt.Url = args[++i]; break;
                    case "--start": if (i + 1 >= args.Length) return false; opt.StartCommand = args[++i]; break;
                    case "--process": if (i + 1 >= args.Length) return false; opt.ProcessName = args[++i]; break;
                    case "--no-register": opt.NoRegister = true; break;
                    case "--force": opt.Force = true; break;
                case "--quarantine": opt.Quarantine = true; break;
                    case "--clean": opt.Clean = true; break;
                    case "--repair": opt.Repair = true; break;
                    case "--only": if (i + 1 >= args.Length) return false; opt.Only = args[++i]; break;
                    case "--feed": if (i + 1 >= args.Length) return false; opt.Feed = args[++i]; break;
                    case "--all": opt.All = true; break;
                    case "-h":
                    case "--help": Help(); return false;
                    default:
                        if (a.StartsWith("--")) { Console.Error.WriteLine("未知选项: " + a); return false; }
                        rest.Add(a);
                        break;
                }
            }
            if (opt.Lines <= 0) opt.Lines = 80;
            return true;
        }

        private static void Help()
        {
            Console.WriteLine(HubInfo.Product + " CLI  v" + HubInfo.Version);
            Console.WriteLine(@"用法: hub-cli [--apps <dir>] <命令> [参数]

  scan [--clean] [--repair] [--dry-run] [--json]             巡检已注册项目的脚本路径（默认不碰桌面）
      [--desktop user|public|all] [--write]                  顺带扫描桌面 .lnk，发现未注册的启动器
  register <路径...> [--group G] [--overwrite] [--dry-run]    注册：.lnk / .cmd / .ps1 / .exe / .json / 文件夹
  unregister <id>                                            注销（删除 apps/<id>.json）
  validate                                                  校验 apps/*.json
  lint [<id>] [--run] [--fix] [--json] [--md]                按 SCRIPT-SPEC 检查脚本与 manifest
  new <id> --dir <路径> [--name N] [--port P] [--url U]      生成合规的启动器项目（start/stop/status）
      [--start ""命令""] [--process exe] [--no-register] [--force]
  list [--json]                                             列出全部项目及状态
  status [id] [--json] [--deep]                              探测状态（不给 id 则全部）
  plan [--json]                                              依赖计划：启动顺序 / 停止顺序 / 依赖问题
  start [<id>|--all] [--group G] [--dry-run] [--json]         启动；不给 id 或加 --all 按依赖顺序批量
  stop [<id>|--all] [--group G] [--dry-run] [--json]          停止；批量时逆序（先停依赖方）
  restart <id>                                               重启
  open <id>                                                  打开入口（homeUrl 或目录）
  tail <id> [-n 80]                                          查看日志尾部
  run <id> <start|stop|restart|status>                        原样执行某条命令
  config [list|get <k>|set <k> <v>|reset] [--json]           读写 state/settings.json
  update [status|check|token <令牌>|token clear] [--force]  检查新版本（12 小时节流；令牌用于私有仓库）
  autostart [status|on|off] [--json]                         开机自启（HKCU Run 键）
  doctor [--json] [--quarantine]                             自检：环境 + 规范 + 桌面入口（失效/重复/未注册）
  automation <子命令>                                        自动化调度：daemon/status/test/run/next/enable/disable/
                                                             pause/resume/stop/rules/scenes/events（automation help）

选项:
  --apps <dir>   apps 目录（默认自动向上查找）
  --json         机器可读输出
  --all          批量模式（start/stop 不给 id 时也是批量）
  --group <G>   只处理某个分组；start/stop 时按依赖顺序
  --dry-run      只打印将要做什么，不执行
  --deep         同时执行项目自己的 status 命令（较慢）
  --run          lint 时实际执行 status -Json，验证运行期契约
  --fix          lint 时自动修复可机械修复的问题（给 .ps1 补 BOM、把 .cmd 统一成 CRLF）
  --md           lint 以 Markdown 输出（用于生成 docs/COMPLIANCE.md）
  --quarantine   doctor 把「目标已不存在」的快捷方式移到 state\quarantine\shortcuts\（可逆，附 restore.txt）
  --clean        scan 把脚本已消失的条目移到 state\quarantine\apps\（可逆，附 restore.txt）
  --repair       scan 把 source.path 改写为解析后的脚本路径（桌面快捷方式 -> 脚本）
");
        }

        // ---------------------------------------------------------------- scan

        private static int Scan(ManifestStore store, Options opt)
        {
            bool discover = opt.Desktop == "user" || opt.Desktop == "public" || opt.Desktop == "all";

            RegistryScanResult result;
            try
            {
                result = RegistryScan.Run(store, discover);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("巡检失败: " + ex.Message);
                return 1;
            }

            if (opt.Repair && !opt.DryRun)
            {
                var changed = RegistryScan.RepairSources(store, result);
                if (changed.Count > 0)
                {
                    Console.WriteLine("已把 " + changed.Count + " 个项目的 source 改写为脚本路径：" + string.Join(", ", changed.ToArray()));
                    result = RegistryScan.Run(store, discover);
                }
            }

            if (opt.Clean)
            {
                if (opt.DryRun) Console.WriteLine("干跑：将隔离 " + result.DeadCount + " 个失效条目（未移动）");
                else RegistryScan.Clean(store, result);
            }

            int written = 0, skipped = 0;
            if (opt.Write && result.Discovered.Count > 0)
            {
                foreach (var c in result.Discovered)
                {
                    var path = Path.Combine(store.AppsDirectory, c.Draft.Id + ".json");
                    if (File.Exists(path) && !opt.Overwrite) { skipped++; continue; }
                    store.Save(c.Draft);
                    written++;
                }
            }

            if (opt.Json)
            {
                var o = new Dictionary<string, object>();
                o["apps"] = store.AppsDirectory;
                o["checked"] = result.Checked;
                o["ok"] = result.OkCount;
                o["dead"] = result.DeadCount;
                o["offline"] = result.OfflineCount;
                o["inline"] = result.InlineCount;
                o["entries"] = result.Entries.Select(e => new Dictionary<string, object>
                {
                    { "id", e.App != null ? e.App.Id : "?" },
                    { "state", StateName(e.State) },
                    { "target", e.Target },
                    { "detail", e.Detail }
                }).ToList();
                o["pruned"] = result.Pruned;
                o["pruneFailed"] = result.PruneFailed;
                o["discovered"] = result.Discovered.Select(d => new Dictionary<string, object>
                {
                    { "id", d.Draft != null ? d.Draft.Id : null },
                    { "name", d.Draft != null ? d.Draft.Name : null },
                    { "target", d.Shortcut != null ? d.Shortcut.TargetPath : null }
                }).ToList();
                o["notes"] = result.Notes;
                if (opt.Write) o["written"] = written;
                o["remaining"] = Math.Max(0, result.DeadCount - result.Pruned.Count);
                Console.WriteLine(JsonWriter.Pretty(o));
                return Math.Max(0, result.DeadCount - result.Pruned.Count) > 0 ? 1 : 0;
            }

            Console.WriteLine("脚本巡检  " + result.Checked + " 个项目 · " + result.OkCount + " 正常 · " +
                              result.DeadCount + " 失效 · " + result.OfflineCount + " 目录缺失 · " +
                              result.InlineCount + " 内联");
            Console.WriteLine(new string('-', 100));
            Console.WriteLine(Display.Pad("id", 18) + Display.Pad("状态", 12) + "脚本 / 说明");
            foreach (var e in result.Entries)
            {
                var id = e.App != null ? e.App.Id : "?";
                var text = e.State == TargetState.Ok ? (e.Target ?? "") : e.Detail;
                Console.WriteLine(Display.Pad(id, 18) + Display.Pad(StateName(e.State), 12) + Display.Truncate(text, 66));
            }

            if (result.Pruned.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine("已隔离 " + result.Pruned.Count + " 个失效条目 -> " + RegistryScan.QuarantineRoot(store));
                foreach (var id in result.Pruned) Console.WriteLine("  - " + id);
                Console.WriteLine("  恢复：把 json 移回 " + store.AppsDirectory + "（restore.txt 有原路径）");
            }
            foreach (var f in result.PruneFailed) Console.WriteLine("  ! 隔离失败 " + f);

            if (result.Discovered.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine("发现未注册的启动器目录 " + result.Discovered.Count + " 个" +
                                  (opt.Write ? (skipped > 0 ? "（写入 " + written + "，跳过 " + skipped + "）" : "") : "（加 --write 注册）"));
                foreach (var d in result.Discovered)
                    Console.WriteLine("  + " + d.Draft.Id + "  " + (d.Shortcut != null ? d.Shortcut.TargetPath : ""));
            }

            if (result.HasDead && result.Pruned.Count == 0)
                Console.WriteLine(Environment.NewLine + "有 " + result.DeadCount +
                                  " 个条目的脚本不存在；加 --clean 隔离它们（可逆）。");

            return Math.Max(0, result.DeadCount - result.Pruned.Count) > 0 ? 1 : 0;
        }

        private static string StateName(TargetState state)
        {
            switch (state)
            {
                case TargetState.Ok: return "ok";
                case TargetState.MissingFile: return "missing";
                case TargetState.MissingDirectory: return "offline";
                default: return "inline";
            }
        }

        // ------------------------------------------------------------ register

        private static int Register(ManifestStore store, Options opt, List<string> args)
        {
            if (args.Count == 0)
            {
                Console.Error.WriteLine("用法: register <路径...> [--group 分组] [--overwrite] [--dry-run] [--json]");
                return 2;
            }

            var options = new RegisterOptions
            {
                Overwrite = opt.Overwrite,
                DryRun = opt.DryRun,
                Group = opt.Group,
                Order = opt.Order
            };

            List<RegisterResult> results;
            try
            {
                results = Registrar.RegisterMany(args, store, options);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("注册失败: " + ex.Message);
                return 1;
            }

            if (opt.Json)
            {
                var rows = results.Select(r => (object)new Dictionary<string, object>
                {
                    { "input", r.Input },
                    { "id", r.Id },
                    { "name", r.Name },
                    { "kind", r.KindLabel },
                    { "registered", r.Registered },
                    { "skipped", r.Skipped },
                    { "reason", r.Reason },
                    { "savedPath", r.SavedPath },
                    { "notes", r.Notes }
                }).ToList();
                Console.WriteLine(Json.Stringify(rows));
                return results.Any(r => r.Fatal) ? 1 : 0;
            }

            Console.WriteLine("apps: " + store.AppsDirectory + (opt.DryRun ? "   （预览，未写入）" : ""));
            Console.WriteLine();
            Console.WriteLine(Display.Pad("状态", 8) + Display.Pad("类型", 12) + Display.Pad("id", 20) + "名称 / 原因");
            Console.WriteLine(new string('-', 104));

            foreach (var r in results)
            {
                Console.ForegroundColor = r.Registered ? ConsoleColor.Green : (r.Skipped ? ConsoleColor.Yellow : ConsoleColor.Red);
                Console.Write(Display.Pad(r.StatusText, 8));
                Console.ResetColor();
                Console.WriteLine(
                    Display.Pad(r.KindLabel, 12) +
                    Display.Pad(string.IsNullOrEmpty(r.Id) ? "-" : r.Id, 20) +
                    Display.Truncate(string.IsNullOrEmpty(r.Reason) ? r.Name : r.Reason, 60));
            }

            foreach (var r in results.Where(x => x.Notes.Count > 0))
            {
                Console.WriteLine();
                Console.WriteLine("  " + (string.IsNullOrEmpty(r.Id) ? r.Input : r.Id) + ":");
                foreach (var n in r.Notes) Console.WriteLine("      - " + n);
            }

            Console.WriteLine();
            Console.WriteLine("已注册 " + results.Count(r => r.Registered) +
                              "，已存在 " + results.Count(r => r.Skipped) +
                              "，失败 " + results.Count(r => r.Fatal));
            return results.Any(r => r.Fatal) ? 1 : 0;
        }

        private static int Unregister(ManifestStore store, Options opt, List<string> args)
        {
            if (args.Count == 0) { Console.Error.WriteLine("用法: unregister <id>"); return 2; }
            var id = args[0];
            var path = Path.Combine(store.AppsDirectory, id + ".json");

            string error;
            if (!Registrar.Unregister(store, id, out error))
            {
                Console.Error.WriteLine(error);
                return 3;
            }

            if (opt.Json) Console.WriteLine(Json.Stringify(new Dictionary<string, object> { { "removed", path } }));
            else Console.WriteLine("已注销 " + id + "（删除 " + path + "）");
            return 0;
        }

        // ------------------------------------------------------------ validate

        private static int Validate(ManifestStore store)
        {
            if (!Directory.Exists(store.AppsDirectory))
            {
                Console.Error.WriteLine("apps 目录不存在: " + store.AppsDirectory);
                return 1;
            }

            var results = store.LoadAll();
            Console.WriteLine("目录: " + store.AppsDirectory);
            Console.WriteLine("加载 " + results.Count + " 份 manifest");
            Console.WriteLine();

            int fatal = 0, warn = 0;
            foreach (var r in results)
            {
                var state = r.Fatal ? "ERROR" : (r.Issues.Count > 0 ? "WARN " : "OK   ");
                Console.WriteLine(state + "  " + Path.GetFileName(r.Path) + "  [" + (r.App != null ? r.App.Id : "?") + "]");
                foreach (var issue in r.Issues)
                {
                    Console.WriteLine("         " + issue);
                    if (issue.Fatal) fatal++; else warn++;
                }
            }
            Console.WriteLine();
            Console.WriteLine("结论: " + fatal + " 个错误, " + warn + " 个警告");
            return fatal > 0 ? 1 : 0;
        }

        // ---------------------------------------------------------------- list

        private static int List(ManifestStore store, Options opt)
        {
            var apps = LoadUsable(store);
            if (apps.Count == 0)
            {
                Console.Error.WriteLine("没有可用项目（目录: " + store.AppsDirectory + "）");
                return 3;
            }

            var probe = new StatusProbe();
            var tasks = apps.Select(a => Task.Run(() => probe.Fast(a))).ToArray();
            Task.WaitAll(tasks);

            if (opt.Json)
            {
                var rows = new List<object>();
                for (int i = 0; i < apps.Count; i++)
                {
                    var r = tasks[i].Result;
                    rows.Add(new Dictionary<string, object>
                    {
                        { "id", apps[i].Id },
                        { "name", apps[i].DisplayName },
                        { "group", apps[i].Group },
                        { "state", r.State.ToString().ToLowerInvariant() },
                        { "detail", r.Detail },
                        { "pid", r.Pid.HasValue ? (object)r.Pid.Value : null },
                        { "ports", r.ListeningPorts },
                        { "dependsOn", apps[i].DependsOn }
                    });
                }
                Console.WriteLine(Json.Stringify(rows));
                return 0;
            }

            Console.WriteLine(Display.Pad("", 3) + Display.Pad("状态", 8) + Display.Pad("名称", 26) + Display.Pad("分组", 12) + Display.Pad("端口", 12) + "详情");
            Console.WriteLine(new string('-', 110));

            foreach (var g in apps.Select((a, i) => new { App = a, Index = i }).GroupBy(x => x.App.Group))
            {
                foreach (var item in g.OrderBy(x => x.App.Order))
                {
                    var a = item.App;
                    var r = tasks[item.Index].Result;
                    ConsoleColor color;
                    if (TryStateColor(r.State, out color)) Console.ForegroundColor = color;
                    Console.Write(Display.Pad(Display.StateGlyph(r.State), 3));
                    Console.ResetColor();
                    Console.WriteLine(
                        Display.Pad(Display.StateLabel(r.State), 8) +
                        Display.Pad(Display.Truncate(a.DisplayName, 24), 26) +
                        Display.Pad(Display.Truncate(a.Group, 10), 12) +
                        Display.Pad(Ports(a), 12) +
                        Display.Truncate(r.Detail, 50));
                }
            }
            Console.ResetColor();
            Console.WriteLine();
            Console.WriteLine(apps.Count + " 个项目 · " + tasks.Count(t => t.Result.State == AppState.Running) + " 运行中 · " +
                              tasks.Count(t => t.Result.State == AppState.Degraded) + " 异常 · " +
                              tasks.Count(t => t.Result.State == AppState.Stopped) + " 已停止");
            return 0;
        }

        // ----------------------------------------------------------------- lint

        private static int Lint(ManifestStore store, Options opt, List<string> args)
        {
            var options = new LintOptions
            {
                Run = opt.LintRun,
                Fix = opt.Fix,
                Only = opt.Only ?? (args.Count > 0 ? args[0] : null),
                RuntimeSeconds = 25
            };

            var report = new ScriptLint().Run(store, options);

            if (opt.Markdown) { PrintLintMarkdown(report, options); return report.ExitCode; }

            if (opt.Json)
            {
                var rows = new List<object>();
                foreach (var f in report.Findings)
                {
                    rows.Add(new Dictionary<string, object>
                    {
                        { "rule", f.Rule },
                        { "level", LintFinding.LevelOf(f.Level) },
                        { "app", f.App },
                        { "file", f.File },
                        { "line", f.Line },
                        { "message", f.Message },
                        { "hint", f.Hint }
                    });
                }
                Console.WriteLine(Json.Stringify(new Dictionary<string, object>
                {
                    { "apps", report.AppsChecked },
                    { "files", report.FilesChecked },
                    { "errors", report.Errors },
                    { "warns", report.Warns },
                    { "infos", report.Infos },
                    { "fixed", report.Fixed },
                    { "findings", rows }
                }));
                return report.ExitCode;
            }

            Console.WriteLine("LSC 规范检查  ·  docs/SCRIPT-SPEC.md");
            Console.WriteLine("  " + report.AppsChecked + " 个项目 · " + report.FilesChecked + " 个脚本 · 运行期检查 " +
                              (options.Run ? "开" : "关（加 --run 打开）"));
            Console.WriteLine(new string('-', 96));

            if (report.Findings.Count == 0)
            {
                Console.WriteLine("  全部合规。");
            }

            var printedHint = new HashSet<string>();
            foreach (var f in report.Findings.OrderBy(f => f.Level).ThenBy(f => f.Rule, StringComparer.Ordinal).ThenBy(f => f.App))
            {
                ConsoleColor color = f.Level == LintLevel.Error ? ConsoleColor.Red
                    : f.Level == LintLevel.Warn ? ConsoleColor.Yellow : ConsoleColor.DarkGray;
                Console.ForegroundColor = color;
                Console.Write(Display.Pad(f.LevelText, 6) + Display.Pad(f.Rule, 9));
                Console.ResetColor();
                Console.Write(Display.Pad(f.App ?? "-", 18));
                Console.WriteLine(f.Message);
                if (!string.IsNullOrEmpty(f.File))
                {
                    var loc = ShortPath(f.File) + (f.Line > 0 ? ":" + f.Line : "");
                    Console.WriteLine("          " + loc);
                }
                if (!string.IsNullOrEmpty(f.Hint) && printedHint.Add(f.Rule + "|" + f.App))
                    Console.WriteLine("          -> " + f.Hint);
            }

            foreach (var line in report.Fixed)
            {
                Console.ForegroundColor = ConsoleColor.Cyan;
                Console.WriteLine("fixed  " + line);
                Console.ResetColor();
            }

            Console.WriteLine(new string('-', 96));
            Console.ForegroundColor = report.Errors > 0 ? ConsoleColor.Red : ConsoleColor.Green;
            Console.WriteLine("结果: " + report.Errors + " error / " + report.Warns + " warn / " + report.Infos + " info" +
                              (report.Errors == 0 ? "  (0 error = 门禁通过)" : "  (exit 1)"));
            Console.ResetColor();
            return report.ExitCode;
        }

        private static void PrintLintMarkdown(LintReport report, LintOptions options)
        {
            Console.WriteLine("# 脚本合规矩阵");
            Console.WriteLine();
            Console.WriteLine("> 由 `hub-cli lint" + (options.Run ? " --run" : "") + " --md` 生成，规则见 [SCRIPT-SPEC.md](SCRIPT-SPEC.md)。");
            Console.WriteLine("> 生成时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                              " · 运行期检查: " + (options.Run ? "是" : "否"));
            Console.WriteLine();

            var apps = report.Findings.Select(f => f.App).Where(a => !string.IsNullOrEmpty(a))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();

            Console.WriteLine("| 项目 | error | warn | info | 结论 |");
            Console.WriteLine("|---|---:|---:|---:|---|");
            foreach (var app in apps)
            {
                int e = report.Findings.Count(f => f.App == app && f.Level == LintLevel.Error);
                int w = report.Findings.Count(f => f.App == app && f.Level == LintLevel.Warn);
                int i = report.Findings.Count(f => f.App == app && f.Level == LintLevel.Info);
                Console.WriteLine("| " + app + " | " + e + " | " + w + " | " + i + " | " + (e == 0 ? "通过" : "不通过") + " |");
            }
            Console.WriteLine();

            if (report.Findings.Count > 0)
            {
                Console.WriteLine("## 明细");
                Console.WriteLine();
                Console.WriteLine("| 规则 | 级别 | 项目 | 位置 | 问题 |");
                Console.WriteLine("|---|---|---|---|---|");
                foreach (var f in report.Findings.OrderBy(f => f.Level).ThenBy(f => f.Rule, StringComparer.Ordinal))
                {
                    var loc = string.IsNullOrEmpty(f.File) ? "-" : ShortPath(f.File) + (f.Line > 0 ? ":" + f.Line : "");
                    Console.WriteLine("| " + f.Rule + " | " + f.LevelText + " | " + (f.App ?? "-") + " | " +
                                      loc.Replace("|", "\\|") + " | " + f.Message.Replace("|", "\\|") + " |");
                }
                Console.WriteLine();
            }

            Console.WriteLine("## 规则表");
            Console.WriteLine();
            Console.WriteLine("| 规则 | 要求 |");
            Console.WriteLine("|---|---|");
            foreach (var row in ScriptLint.Catalogue)
                Console.WriteLine("| " + row[0] + " | " + row[1] + " |");
        }

        // ------------------------------------------------------------------ new

        private static int New(ManifestStore store, Options opt, List<string> args)
        {
            if (args.Count == 0)
            {
                Console.Error.WriteLine("用法: new <id> --dir <路径> [--name N] [--port P] [--url U] [--start \"命令\"] [--process exe]");
                return 2;
            }

            var id = args[0];
            var dir = opt.Dir;
            if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(Environment.CurrentDirectory, id);

            var options = new ScaffoldOptions
            {
                Id = id,
                Directory = dir,
                Name = opt.Name,
                Group = opt.Group,
                Port = opt.Port,
                Url = opt.Url,
                StartCommand = opt.StartCommand,
                ProcessName = opt.ProcessName,
                Order = opt.Order > 0 ? opt.Order : 100,
                Register = !opt.NoRegister,
                Force = opt.Force,
                Overwrite = opt.Overwrite
            };

            var r = Scaffold.Create(store, options);
            if (!r.Ok)
            {
                Console.Error.WriteLine("生成失败: " + r.Error);
                return 1;
            }

            Console.WriteLine("已生成 " + r.Manifest.WorkingDirectory);
            foreach (var f in r.Files) Console.WriteLine("  " + ShortPath(f));
            if (!string.IsNullOrEmpty(r.ManifestPath)) Console.WriteLine("  manifest: " + ShortPath(r.ManifestPath));
            Console.WriteLine();
            Console.WriteLine("下一步:");
            Console.WriteLine("  1. 编辑 launcher.json 的 startCommand（真正启动服务的命令）");
            Console.WriteLine("  2. hub-cli lint --run " + id);
            Console.WriteLine("  3. hub-cli start " + id);
            return 0;
        }

        private static string ShortPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "-";
            try
            {
                var name = Path.GetFileName(path);
                var dir = Path.GetFileName(Path.GetDirectoryName(path));
                return string.IsNullOrEmpty(dir) ? name : Path.Combine(dir, name);
            }
            catch { return path; }
        }

        // -------------------------------------------------------------- status

        private static int Status(ManifestStore store, Options opt, List<string> args)
        {
            var apps = LoadUsable(store);
            var wanted = args.Count > 0 ? args[0] : null;
            if (wanted != null)
            {
                apps = apps.Where(a => string.Equals(a.Id, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
                if (apps.Count == 0)
                {
                    Console.Error.WriteLine("找不到项目: " + wanted);
                    return 3;
                }
            }

            var probe = new StatusProbe();
            var runner = new ProcessRunner();
            var rows = new List<object>();
            int exit = 0;

            foreach (var app in apps)
            {
                var r = probe.Fast(app);
                if (r.State == AppState.Stopped || r.State == AppState.Degraded) exit = 1;

                RunResult deep = null;
                if (opt.Deep && !string.IsNullOrEmpty(app.Run.Status))
                    deep = probe.Deep(app, runner);

                if (opt.Json)
                {
                    rows.Add(new Dictionary<string, object>
                    {
                        { "id", app.Id },
                        { "state", r.State.ToString().ToLowerInvariant() },
                        { "detail", r.Detail },
                        { "pid", r.Pid.HasValue ? (object)r.Pid.Value : null },
                        { "process", r.ProcessName },
                        { "deepExit", deep != null ? (object)deep.ExitCode : null },
                        { "deepState", deep != null && deep.Body != null ? deep.Body.State : null },
                        { "deepDetail", deep != null && deep.Body != null ? deep.Body.Detail : null }
                    });
                    continue;
                }

                Console.WriteLine(Display.StateGlyph(r.State) + " " + app.Id + "  [" + Display.StateLabel(r.State) + "]  " + r.Detail);
                Console.WriteLine("   " + (int)r.ElapsedMs + " ms  ·  " + app.Run.Start);
                if (deep != null)
                {
                    if (deep.Body != null)
                        Console.WriteLine("   deep " + deep.Body.Summary() + "  exit=" + deep.ExitCode);
                    else
                        Console.WriteLine("   deep exit=" + deep.ExitCode + "  " + (deep.BodyError ?? "") +
                                          (string.IsNullOrEmpty(deep.TailOut(3)) ? "" : "  " + deep.TailOut(3).Replace("\n", " ")));
                }
            }

            if (opt.Json) Console.WriteLine(Json.Stringify(rows));
            return exit;
        }

        // --------------------------------------------------------- start/stop

        // ---------------------------------------------------------------- plan

        /// <summary>
        /// Prints the order a batch would use. Read-only: useful before a first all-start,
        /// and the only place that shows dependency problems without running anything.
        /// </summary>
        private static int Plan(ManifestStore store, Options opt)
        {
            var apps = LoadUsable(store);
            if (apps.Count == 0)
            {
                Console.Error.WriteLine("没有可用项目（目录: " + store.AppsDirectory + "）");
                return 3;
            }

            var plan = DependencyPlanner.Build(apps);
            if (opt.Json)
            {
                var o = new Dictionary<string, object>();
                o["apps"] = store.AppsDirectory;
                o["start"] = plan.ToRows();
                o["stop"] = plan.StopOrder.Select(a => a.Id).ToList();
                o["issues"] = plan.Issues.Select(i => new Dictionary<string, object>
                {
                    { "kind", i.Kind.ToString().ToLowerInvariant() },
                    { "app", i.AppId },
                    { "detail", i.Detail }
                }).ToList();
                Console.WriteLine(JsonWriter.Pretty(o));
                return plan.HasIssues ? 1 : 0;
            }

            Console.WriteLine("依赖计划  ·  " + store.AppsDirectory);
            Console.WriteLine(new string('-', 96));
            Console.WriteLine(Display.Pad("#", 4) + Display.Pad("id", 18) + Display.Pad("名称", 26) +
                              Display.Pad("分组", 12) + "依赖");
            int index = 0;
            foreach (var app in plan.StartOrder)
            {
                index++;
                var deps = app.DependsOn.Count == 0 ? "-" : string.Join(", ", app.DependsOn.ToArray());
                Console.WriteLine(Display.Pad(index.ToString(), 4) +
                                  Display.Pad(app.Id, 18) +
                                  Display.Pad(Display.Truncate(app.DisplayName, 24), 26) +
                                  Display.Pad(Display.Truncate(app.Group, 10), 12) +
                                  Display.Truncate(deps, 44));
            }

            Console.WriteLine();
            Console.WriteLine("停止顺序: " + string.Join(" → ", plan.StopOrder.Select(a => a.Id).ToArray()));
            if (!plan.HasIssues)
            {
                Console.WriteLine("结论: 依赖完整；一键启动先起依赖，一键停止逆序收尾");
                return 0;
            }
            foreach (var issue in plan.Issues)
                Console.WriteLine("  ! " + issue.KindText + " · " + issue);
            Console.WriteLine("结论: " + plan.Issues.Count + " 个依赖问题；批量操作仍会按上面的顺序执行");
            return 1;
        }

        // --------------------------------------------------------------- batch

        /// <summary>
        /// Starts or stops everything, or one group, in dependency order. A failure never
        /// aborts the batch (a broken container must not keep the VM from starting) but it does
        /// fail the exit code, and the end state is verified rather than trusted.
        /// </summary>
        private static int Batch(ManifestStore store, Options opt, string key, string group)
        {
            if (key == "restart")
            {
                var stopCode = Batch(store, opt, "stop", group);
                var startCode = Batch(store, opt, "start", group);
                return stopCode != 0 ? stopCode : startCode;
            }

            bool start = key != "stop";
            var apps = LoadUsable(store);
            if (apps.Count == 0)
            {
                Console.Error.WriteLine("没有可用项目（目录: " + store.AppsDirectory + "）");
                return 3;
            }

            var plan = DependencyPlanner.Build(apps);
            var ordered = start ? plan.StartOrder : plan.StopOrder;
            var selected = ordered.Where(a => string.IsNullOrEmpty(group) ||
                string.Equals(a.Group, group, StringComparison.CurrentCultureIgnoreCase)).ToList();

            if (selected.Count == 0)
            {
                Console.Error.WriteLine("分组内没有项目: " + group);
                var groups = apps.Select(a => a.Group).Where(g => !string.IsNullOrEmpty(g)).Distinct().ToList();
                if (groups.Count > 0) Console.Error.WriteLine("现有分组: " + string.Join(", ", groups.ToArray()));
                return 3;
            }

            var probe = new StatusProbe();
            var tasks = selected.Select(a => Task.Run(() => probe.Fast(a))).ToArray();
            Task.WaitAll(tasks);
            var states = new Dictionary<string, AppState>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < selected.Count; i++) states[selected[i].Id] = tasks[i].Result.State;

            var todo = new List<AppManifest>();
            int skipped = 0;
            foreach (var app in selected)
            {
                var state = states[app.Id];
                bool running = state == AppState.Running || state == AppState.Degraded;
                if (start ? running : !running) { skipped++; continue; }
                todo.Add(app);
            }

            var scope = string.IsNullOrEmpty(group) ? "全部" : "分组 " + group;
            if (opt.DryRun)
            {
                Console.WriteLine("干跑：" + (start ? "将启动 " : "将停止 ") + todo.Count + " 项 · " + scope +
                                  (skipped > 0 ? "（" + skipped + " 项已处于目标状态，跳过）" : ""));
                for (int i = 0; i < todo.Count; i++)
                {
                    var deps = todo[i].DependsOn.Count == 0 ? "" : "  ← " + string.Join(",", todo[i].DependsOn.ToArray());
                    Console.WriteLine("  " + (i + 1) + ". " + todo[i].Id + "  " + todo[i].DisplayName + deps);
                }
                if (plan.HasIssues)
                    foreach (var issue in plan.Issues) Console.WriteLine("  ! " + issue.KindText + " · " + issue);
                return 0;
            }

            if (!opt.Json)
            {
                Console.WriteLine((start ? "批量启动" : "批量停止") + " · " + scope + " · " + todo.Count + " 项" +
                                  (skipped > 0 ? "（跳过 " + skipped + " 项）" : ""));
            }

            var runner = new ProcessRunner();
            var rows = new List<object>();
            int failed = 0;
            for (int i = 0; i < todo.Count; i++)
            {
                var app = todo[i];
                if (!opt.Json)
                {
                    Console.WriteLine();
                    Console.WriteLine("[" + (i + 1) + "/" + todo.Count + "] " + app.Id + " · " + app.DisplayName +
                                      (app.DependsOn.Count > 0 ? "  ← " + string.Join(",", app.DependsOn.ToArray()) : ""));
                }
                var run = start ? runner.Run(app, "start", null) : runner.Stop(app, null);
                HubLog.WriteRun(run);
                if (!opt.Json) PrintRun(run);
                if (!run.Ok) failed++;
                rows.Add(new Dictionary<string, object>
                {
                    { "id", app.Id },
                    { "ok", run.Ok },
                    { "exit", run.ExitCode },
                    { "status", run.Status },
                    { "durationMs", (int)run.DurationMs },
                    { "error", run.Error }
                });
            }

            // Exit code 0 from a script does not prove the service is up (or gone): verify the
            // end state, exactly like a single start/stop does.
            int unconfirmed = 0;
            var pending = todo.Where(HasObservableState).ToList();
            if (pending.Count > 0)
            {
                var deadline = DateTime.UtcNow.AddSeconds(start ? 60 : 45);
                while (pending.Count > 0 && DateTime.UtcNow < deadline)
                {
                    var probes = pending.Select(a => Task.Run(() => probe.Fast(a))).ToArray();
                    Task.WaitAll(probes);
                    for (int i = pending.Count - 1; i >= 0; i--)
                    {
                        var state = probes[i].Result.State;
                        bool ok = start
                            ? state == AppState.Running || state == AppState.Degraded
                            : state == AppState.Stopped || state == AppState.Unknown;
                        if (ok) pending.RemoveAt(i);
                    }
                    if (pending.Count == 0) break;
                    Thread.Sleep(1000);
                }
                unconfirmed = pending.Count;
                failed += unconfirmed;
                if (!opt.Json)
                {
                    foreach (var app in pending)
                        Console.WriteLine("  ! " + app.Id + " 未达到目标状态: " +
                                          Display.StateLabel(probe.Fast(app).State));
                }
            }

            if (opt.Json)
            {
                Console.WriteLine(JsonWriter.Pretty(new Dictionary<string, object>
                {
                    { "action", key },
                    { "group", group ?? "" },
                    { "total", todo.Count },
                    { "skipped", skipped },
                    { "failed", failed },
                    { "unconfirmed", unconfirmed },
                    { "items", rows }
                }));
            }
            else
            {
                Console.WriteLine();
                if (todo.Count == 0) Console.WriteLine("没有需要" + (start ? "启动" : "停止") + "的项目");
                else if (failed == 0) Console.WriteLine("批量" + (start ? "启动" : "停止") + "完成: " + todo.Count + " 项");
                else Console.WriteLine("批量操作: " + todo.Count + " 项，其中 " + failed + " 项失败");
            }
            return failed > 0 ? 1 : 0;
        }

        /// <summary>True when the probe says something meaningful; action apps have no state.</summary>
        private static bool HasObservableState(AppManifest app)
        {
            if (app.EffectiveProfile == AppManifest.ProfileAction) return false;
            return app.AllPorts().Any() || app.Health.IsHttp || app.Health.IsTcp ||
                   app.ExpectProcess.Count > 0 || !string.IsNullOrEmpty(app.Run.Status);
        }

        private static int StartStop(ManifestStore store, Options opt, List<string> args, string key)
        {
            // A batch (all / one group) takes its order from dependsOn. Naming one id stays
            // immediate: asking for a single app must not start its dependencies behind your back.
            if (args.Count == 0 || opt.All || opt.Group != null)
                return Batch(store, opt, key, opt.Group);

            var apps = LoadUsable(store);
            var app = apps.FirstOrDefault(a => string.Equals(a.Id, args[0], StringComparison.OrdinalIgnoreCase));
            if (app == null) { Console.Error.WriteLine("找不到项目: " + args[0]); return 3; }

            var probe = new StatusProbe();
            var runner = new ProcessRunner();

            var before = probe.Fast(app);
            if (key == "start" && app.Singleton && before.State == AppState.Running)
            {
                Console.WriteLine(app.Id + " 已在运行（" + before.Detail + "），跳过");
                return 0;
            }

            if (key == "restart" && string.IsNullOrWhiteSpace(app.Run.Restart))
            {
                Console.WriteLine("→ stop");
                var sr = runner.Stop(app, 300);
                HubLog.WriteRun(sr);
                PrintRun(sr);
                if (!sr.Ok) return 1;
                key = "start";
            }

            Console.WriteLine("→ " + key + ": " + app.Run.For(key));
            // stop is verified: a script that returns 0 but leaves the service alive is a
            // failure, not a success (that is the "cannot stop" symptom).
            var run = key == "stop" ? runner.Stop(app, null) : runner.Run(app, key, null);
            HubLog.WriteRun(run);
            PrintRun(run);

            if (!run.Ok)
            {
                if (run.StdErr.Length > 0) Console.Error.WriteLine(run.TailErr(20));
                return 1;
            }

            // action profile: one-shot, has no state to wait for
            if (app.EffectiveProfile == AppManifest.ProfileAction && key == "start")
            {
                Console.WriteLine("动作已执行（action 不做状态判定）");
                return 0;
            }

            // wait for the probe to agree with the command that just ran
            var target = key == "stop" ? AppState.Stopped : AppState.Running;
            var final = WaitFor(probe, app, target, key == "stop" ? 40 : 60);
            Console.WriteLine("状态: " + Display.StateLabel(final.State) + "  " + final.Detail);
            return final.State == target ? 0 : 1;
        }

        private static ProbeResult WaitFor(StatusProbe probe, AppManifest app, AppState target, int seconds)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            ProbeResult last = probe.Fast(app);
            while (DateTime.UtcNow < deadline)
            {
                if (last.State == target) return last;
                if (target == AppState.Running && last.State == AppState.Degraded) return last;
                Thread.Sleep(1000);
                last = probe.Fast(app);
            }
            return last;
        }

        private static void PrintRun(RunResult r)
        {
            Console.WriteLine("   exit=" + r.ExitCode + "  " + (int)r.DurationMs + "ms  " + r.Status);
            if (!string.IsNullOrEmpty(r.Error)) Console.Error.WriteLine("   error: " + r.Error);
            var outText = r.TailOut(15);
            if (!string.IsNullOrEmpty(outText)) Console.WriteLine("   " + outText.Replace("\n", "\n   "));
        }

        // ---------------------------------------------------------------- tail

        private static int Tail(ManifestStore store, Options opt, List<string> args)
        {
            if (args.Count == 0) { Console.Error.WriteLine("用法: tail <id> [-n 80]"); return 2; }
            var apps = LoadUsable(store);
            var app = apps.FirstOrDefault(a => string.Equals(a.Id, args[0], StringComparison.OrdinalIgnoreCase));
            if (app == null) { Console.Error.WriteLine("找不到项目: " + args[0]); return 3; }

            string error;
            var path = LogTailer.Resolve(app.Run.Log, app.EffectiveDirectory, out error);
            if (path == null)
            {
                Console.Error.WriteLine(error ?? "该项目未配置 run.log");
                return 1;
            }

            var tailer = new LogTailer(path);
            Console.WriteLine(path);
            Console.WriteLine(new string('-', 80));
            foreach (var line in tailer.Tail(opt.Lines)) Console.WriteLine(line);
            return 0;
        }

        // ----------------------------------------------------------------- run

        private static int RunRaw(ManifestStore store, Options opt, List<string> args)
        {
            if (args.Count < 2) { Console.Error.WriteLine("用法: run <id> <start|stop|restart|status>"); return 2; }
            var apps = LoadUsable(store);
            var app = apps.FirstOrDefault(a => string.Equals(a.Id, args[0], StringComparison.OrdinalIgnoreCase));
            if (app == null) { Console.Error.WriteLine("找不到项目: " + args[0]); return 3; }

            var runner = new ProcessRunner();
            var r = runner.Run(app, args[1].ToLowerInvariant(), null);
            HubLog.WriteRun(r);
            PrintRun(r);
            return r.Ok ? 0 : 1;
        }

        // -------------------------------------------------------------- config

        private static string SettingsPathFor(ManifestStore store)
        {
            return SettingsStore.DefaultPath(store.AppsDirectory);
        }

        private static int Config(ManifestStore store, Options opt, List<string> args)
        {
            var path = SettingsPathFor(store);
            string loadError;
            var settings = SettingsStore.Load(path, out loadError);

            var sub = args.Count > 0 ? args[0].ToLowerInvariant() : "list";
            string error;

            switch (sub)
            {
                case "list":
                case "show":
                {
                    if (opt.Json)
                    {
                        Console.WriteLine(Json.Stringify(settings.ToMap()));
                        return 0;
                    }
                    Console.WriteLine("设置文件: " + path);
                    Console.WriteLine(new string('-', 70));
                    foreach (var key in SettingsStore.Keys)
                        Console.WriteLine(Display.Pad(key, 32) + SettingsStore.Get(settings, key));
                    if (!string.IsNullOrEmpty(loadError)) Console.Error.WriteLine(loadError);
                    return 0;
                }

                case "get":
                {
                    if (args.Count < 2) { Console.Error.WriteLine("用法: config get <key>"); return 2; }
                    var value = SettingsStore.Get(settings, args[1]);
                    if (value == null)
                    {
                        Console.Error.WriteLine("未知设置项: " + args[1]);
                        return 2;
                    }
                    Console.WriteLine(value);
                    return 0;
                }

                case "set":
                {
                    if (args.Count < 3) { Console.Error.WriteLine("用法: config set <key> <value>"); return 2; }
                    var key = args[1];
                    var value = string.Join(" ", args.Skip(2).ToArray());
                    if (!SettingsStore.Set(settings, key, value, out error))
                    {
                        Console.Error.WriteLine(error);
                        return 2;
                    }
                    SettingsStore.Save(path, settings);
                    SyncAutoStartFromSettings(settings);
                    Console.WriteLine(key + " = " + SettingsStore.Get(settings, key));
                    return 0;
                }

                case "reset":
                {
                    settings = HubSettings.Default();
                    settings.Normalize();
                    SettingsStore.Save(path, settings);
                    SyncAutoStartFromSettings(settings);
                    Console.WriteLine("已重置为默认设置: " + path);
                    return 0;
                }

                default:
                    Console.Error.WriteLine("用法: config [list|get <k>|set <k> <v>|reset]");
                    return 2;
            }
        }

        private static int UpdateCommand(ManifestStore store, Options opt, List<string> args)
        {
            var sub = args.Count > 0 ? args[0].ToLowerInvariant() : "check";
            if (sub != "check" && sub != "status" && sub != "token")
            {
                Console.Error.WriteLine("用法: update [status|check|token <令牌>|token clear] [--force] [--feed <url>] [--json]");
                return 2;
            }

            var settingsPath = SettingsPathFor(store);
            var cachePath = UpdateStore.PathFor(settingsPath);
            if (sub == "token")
            {
                if (args.Count < 2)
                {
                    var configured = UpdateService.TokenFor(cachePath).Length > 0;
                    Console.WriteLine(configured ? "已配置更新令牌（DPAPI 加密）" : "尚未配置更新令牌；用法: update token <令牌> 或 update token clear");
                    return 0;
                }
                if (args[1] == "clear" || args[1] == "remove") UpdateService.SaveToken(cachePath, "");
                else UpdateService.SaveToken(cachePath, string.Join(" ", args.Skip(1).ToArray()));
                Console.WriteLine(UpdateService.TokenFor(cachePath).Length > 0
                    ? "更新令牌已保存（仅当前 Windows 用户可解密）"
                    : "更新令牌已清除");
                return 0;
            }

            var settings = SettingsStore.Load(settingsPath);
            var feed = string.IsNullOrWhiteSpace(opt.Feed) ? UpdateService.FeedUrl(settings) : opt.Feed.Trim();
            UpdateCheckResult result;
            if (sub == "status")
            {
                result = UpdateService.FromState(UpdateStore.Load(cachePath), true);
            }
            else
            {
                result = UpdateService.CheckAsync(feed, UpdateService.TokenFor(cachePath), cachePath,
                    opt.Force, UpdateService.DefaultInterval, UpdateService.DefaultTimeoutMs)
                    .GetAwaiter().GetResult();
            }

            if (opt.Json)
            {
                Console.WriteLine(JsonWriter.Pretty(new Dictionary<string, object>
                {
                    { "ok", result.Ok },
                    { "update", result.HasUpdate },
                    { "current", result.CurrentVersion },
                    { "latest", result.LatestVersion },
                    { "url", result.Url },
                    { "notes", result.Notes },
                    { "publishedAt", result.PublishedAt },
                    { "checkedAt", result.CheckedAt == DateTime.MinValue ? "" : result.CheckedAt.ToString("o") },
                    { "attemptedAt", result.AttemptedAt == DateTime.MinValue ? "" : result.AttemptedAt.ToString("o") },
                    { "fromCache", result.FromCache },
                    { "feed", feed },
                    { "tokenConfigured", UpdateService.TokenFor(cachePath).Length > 0 },
                    { "error", result.Error }
                }));
                return result.Ok ? 0 : 1;
            }

            if (!result.Ok)
            {
                Console.Error.WriteLine("检查更新失败: " + result.Error);
                return 1;
            }
            if (result.HasUpdate)
            {
                Console.WriteLine("发现新版本 " + result.CurrentVersion + " → " + result.LatestVersion);
                if (!string.IsNullOrEmpty(result.Notes)) Console.WriteLine(result.Notes);
                if (!string.IsNullOrEmpty(result.Url))
                    Console.WriteLine("下载: " + result.Url + "（浏览器复制打开）");
            }
            else if (result.LatestVersion.Length > 0)
            {
                Console.WriteLine("当前 " + result.CurrentVersion + " 已是最新（更新源版本 " + result.LatestVersion + "）");
            }
            else
            {
                Console.WriteLine("当前 " + result.CurrentVersion + "（更新源未提供稳定版本）");
            }
            if (result.CheckedAt != DateTime.MinValue)
                Console.WriteLine("最近检查: " + result.CheckedAt.ToString("yyyy-MM-dd HH:mm"));
            if (result.FromCache) Console.WriteLine("（以上为本地缓存）");
            return 0;
        }

        private static void SyncAutoStartFromSettings(HubSettings settings)
        {
            try
            {
                if (settings.Startup.Autostart)
                    AutoStart.Enable(AutoStart.ExecutablePath, settings.Startup.AutostartDelaySeconds);
                else if (AutoStart.IsEnabled())
                    AutoStart.Disable();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("同步开机自启失败: " + ex.Message);
            }
        }

        private static int AutoStartCommand(ManifestStore store, Options opt, List<string> args)
        {
            var path = SettingsPathFor(store);
            var settings = SettingsStore.Load(path);
            var sub = args.Count > 0 ? args[0].ToLowerInvariant() : "status";

            switch (sub)
            {
                case "status":
                {
                    var command = AutoStart.CurrentCommand();
                    if (opt.Json)
                    {
                        Console.WriteLine(Json.Stringify(new Dictionary<string, object>
                        {
                            { "enabled", AutoStart.IsEnabled() },
                            { "forCurrentExe", AutoStart.IsEnabledForCurrentExe() },
                            { "command", command },
                            { "exe", AutoStart.ExecutablePath }
                        }));
                        return 0;
                    }
                    Console.WriteLine("开机自启: " + (AutoStart.IsEnabled() ? "已开启" : "未开启"));
                    Console.WriteLine("注册表值: " + (command ?? "(空)"));
                    Console.WriteLine("目标程序: " + AutoStart.ExecutablePath);
                    if (AutoStart.IsEnabled() && !AutoStart.IsEnabledForCurrentExe())
                        Console.WriteLine("警告: 注册表指向的不是当前 exe（程序被移动过？）");
                    return 0;
                }

                case "on":
                {
                    AutoStart.Enable(AutoStart.ExecutablePath, settings.Startup.AutostartDelaySeconds);
                    settings.Startup.Autostart = true;
                    SettingsStore.Save(path, settings);
                    Console.WriteLine("已开启开机自启: " + AutoStart.CurrentCommand());
                    return 0;
                }

                case "off":
                {
                    AutoStart.Disable();
                    settings.Startup.Autostart = false;
                    SettingsStore.Save(path, settings);
                    Console.WriteLine("已关闭开机自启");
                    return 0;
                }

                default:
                    Console.Error.WriteLine("用法: autostart [status|on|off]");
                    return 2;
            }
        }

        private static int OpenTarget(ManifestStore store, List<string> args)
        {
            if (args.Count == 0) { Console.Error.WriteLine("用法: open <id>"); return 2; }
            var apps = LoadUsable(store);
            var app = apps.FirstOrDefault(a => string.Equals(a.Id, args[0], StringComparison.OrdinalIgnoreCase));
            if (app == null) { Console.Error.WriteLine("找不到项目: " + args[0]); return 3; }

            var target = !string.IsNullOrEmpty(app.HomeUrl) ? app.HomeUrl : app.EffectiveDirectory;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
                Console.WriteLine("已打开: " + target);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("打开失败: " + ex.Message);
                return 1;
            }
        }

        // -------------------------------------------------------------- doctor

        private static int Doctor(ManifestStore store, Options opt)
        {
            var results = store.LoadAll();
            var apps = results.Where(r => r.App != null).Select(r => r.App).ToList();
            int fatal = results.Count(r => r.Fatal);

            var lint = new ScriptLint().Run(store, new LintOptions());
            int lerr = lint.Findings.Count(f => f.Level == LintLevel.Error);
            int lwarn = lint.Findings.Count(f => f.Level == LintLevel.Warn);
            int linfo = lint.Findings.Count(f => f.Level == LintLevel.Info);

            var scriptScan = RegistryScan.Run(store, false);
            var deadScripts = scriptScan.Entries.Where(e => e.Dead).ToList();
            var offlineDirs = scriptScan.Entries.Where(e => e.State == TargetState.MissingDirectory).ToList();

            var links = ShortcutScanner.Scan(true);
            var broken = links.Where(s => !TargetExists(s.TargetPath)).ToList();
            var duplicateGroups = links
                .GroupBy(s => (s.TargetPath ?? "").ToLowerInvariant())
                .Where(g => g.Select(x => x.Name).Distinct(StringComparer.CurrentCultureIgnoreCase).Count() > 1)
                .ToList();

            var registeredDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var registeredLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in apps)
            {
                if (!string.IsNullOrEmpty(a.EffectiveDirectory)) registeredDirs.Add(NormalizePath(a.EffectiveDirectory));
                if (a.Source != null && !string.IsNullOrEmpty(a.Source.Path)) registeredLinks.Add(a.Source.Path);
            }

            var unregistered = new List<ScanCandidate>();
            foreach (var s in links)
            {
                if (!TargetExists(s.TargetPath)) continue;
                if (registeredLinks.Contains(s.LinkPath)) continue;
                var draft = ShortcutScanner.Draft(s);
                if (draft.Kind != "launcher-dir" && draft.Kind != "script-dir") continue;
                var dir = draft.Draft != null ? draft.Draft.WorkingDirectory : null;
                if (!string.IsNullOrEmpty(dir) && registeredDirs.Contains(NormalizePath(dir))) continue;
                unregistered.Add(draft);
            }

            var missingDirs = apps.Where(a => !Directory.Exists(a.EffectiveDirectory)).ToList();

            var moved = new List<string>();
            var moveFailed = new List<string>();
            if (opt.Quarantine && broken.Count > 0)
            {
                var projectRoot = Directory.GetParent(store.AppsDirectory) != null
                    ? Directory.GetParent(store.AppsDirectory).FullName
                    : store.AppsDirectory;
                var dest = Path.Combine(projectRoot, "state", "quarantine", "shortcuts");
                Directory.CreateDirectory(dest);
                var index = new List<string>();
                index.Add("# 失效快捷方式隔离记录  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                index.Add("# 恢复：把文件移回原路径即可");
                index.Add("");
                foreach (var b in broken)
                {
                    var name = Path.GetFileName(b.LinkPath);
                    var target = Path.Combine(dest, name);
                    int n = 2;
                    while (File.Exists(target))
                        target = Path.Combine(dest, Path.GetFileNameWithoutExtension(name) + " (" + (n++) + ").lnk");
                    try
                    {
                        File.Move(b.LinkPath, target);
                        moved.Add(name + " -> " + target);
                        index.Add(name + "|" + b.LinkPath + "|" + b.TargetPath);
                    }
                    catch (Exception ex)
                    {
                        moveFailed.Add(name + ": " + ex.Message);
                    }
                }
                try { File.WriteAllLines(Path.Combine(dest, "restore.txt"), index.ToArray(), new UTF8Encoding(false)); }
                catch { }
            }

            if (opt.Json)
            {
                var o = new Dictionary<string, object>();
                o["apps"] = apps.Count;
                o["fatal"] = fatal;
                o["lint"] = new Dictionary<string, object> { { "errors", lerr }, { "warns", lwarn }, { "infos", linfo } };
                o["shortcuts"] = links.Count;
                o["broken"] = broken.Select(b => new Dictionary<string, object> {
                    { "name", b.Name }, { "link", b.LinkPath }, { "target", b.TargetPath } }).ToList();
                o["duplicates"] = duplicateGroups.Select(g => new Dictionary<string, object> {
                    { "target", g.Key }, { "names", g.Select(x => x.Name).Distinct().ToList() } }).ToList();
                o["unregistered"] = unregistered.Select(u => new Dictionary<string, object> {
                    { "name", u.Shortcut.Name }, { "target", u.Shortcut.TargetPath }, { "id", u.Draft != null ? u.Draft.Id : null } }).ToList();
                o["missingDirectories"] = missingDirs.Select(a => new Dictionary<string, object> {
                    { "id", a.Id }, { "dir", a.EffectiveDirectory } }).ToList();
                o["deadScripts"] = deadScripts.Select(e => new Dictionary<string, object> {
                    { "id", e.App != null ? e.App.Id : "?" }, { "target", e.Target }, { "detail", e.Detail } }).ToList();
                o["offlineDirectories"] = offlineDirs.Select(e => new Dictionary<string, object> {
                    { "id", e.App != null ? e.App.Id : "?" }, { "detail", e.Detail } }).ToList();
                o["quarantined"] = moved;
                o["quarantineFailed"] = moveFailed;
                Console.WriteLine(JsonWriter.Pretty(o));
                return fatal > 0 ? 1 : 0;
            }

            Console.WriteLine("Launcher Hub 环境自检");
            Console.WriteLine(new string('-', 60));
            Console.WriteLine("apps 目录     : " + store.AppsDirectory + (Directory.Exists(store.AppsDirectory) ? "" : "  (不存在)"));
            Console.WriteLine("执行日志      : " + HubLog.FilePath);
            Console.WriteLine("操作系统      : " + Environment.OSVersion);
            Console.WriteLine(".NET 运行时   : " + Environment.Version);
            Console.WriteLine("64 位进程     : " + Environment.Is64BitProcess);
            Console.WriteLine("netstat       : " + (File.Exists(Path.Combine(Environment.SystemDirectory, "netstat.exe")) ? "ok" : "缺失"));
            Console.WriteLine("监听端口数    : " + TcpTable.ListeningPorts().Count);
            Console.WriteLine("设置文件      : " + SettingsPathFor(store));
            Console.WriteLine("开机自启      : " + (AutoStart.IsEnabled() ? "已开启" : "未开启") +
                              (AutoStart.IsEnabledForCurrentExe() ? "" : " (注册表未指向当前 exe)"));
            Console.WriteLine();

            Console.WriteLine("项目");
            Console.WriteLine("  manifest    : " + results.Count + " 份，可用 " + apps.Count + "，不可用 " + fatal);
            Console.WriteLine("  规范        : " + lerr + " 错误 · " + lwarn + " 警告 · " + linfo + " 提示" +
                              (lerr == 0 ? "（可交付）" : "（lint 未通过）"));
            foreach (var a in missingDirs)
                Console.WriteLine("  ! 目录缺失  : " + a.Id + " -> " + a.EffectiveDirectory);
            Console.WriteLine("  脚本路径    : " + scriptScan.OkCount + " 正常 · " + deadScripts.Count + " 失效 · " +
                              offlineDirs.Count + " 目录缺失");
            foreach (var e in deadScripts)
                Console.WriteLine("      ! 脚本不存在: " + e.App.Id + " -> " + e.Target + "（scan --clean 可隔离）");
            foreach (var e in offlineDirs)
                Console.WriteLine("      ! 目录不在  : " + e.App.Id + "（盘符未挂载时不自动清理）");
            Console.WriteLine();

            Console.WriteLine("桌面入口");
            Console.WriteLine("  快捷方式    : " + links.Count + " 个（用户 + 公共桌面）");
            if (broken.Count == 0)
                Console.WriteLine("  失效        : 无");
            else
            {
                Console.WriteLine("  失效        : " + broken.Count + " 个（目标文件不存在）");
                foreach (var b in broken)
                    Console.WriteLine("      - " + b.Name + "  ->  " + b.TargetPath);
            }
            if (duplicateGroups.Count > 0)
            {
                Console.WriteLine("  重复目标    : " + duplicateGroups.Count + " 组");
                foreach (var g in duplicateGroups)
                    Console.WriteLine("      - " + string.Join(" / ", g.Select(x => x.Name).Distinct().ToArray()) + "  ->  " + g.Key);
            }
            if (unregistered.Count > 0)
            {
                Console.WriteLine("  未注册      : " + unregistered.Count + " 个脚本型启动器");
                foreach (var u in unregistered)
                    Console.WriteLine("      - " + u.Shortcut.Name + "  ->  " + u.Shortcut.TargetPath +
                                      (u.Draft != null ? "   (hub-cli register \"" + u.Shortcut.LinkPath + "\")" : ""));
            }
            else
            {
                Console.WriteLine("  未注册      : 无");
            }

            if (moved.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine("已隔离失效快捷方式");
                foreach (var m in moved) Console.WriteLine("  " + m);
            }
            if (moveFailed.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine("隔离失败");
                foreach (var m in moveFailed) Console.WriteLine("  " + m);
            }

            return fatal > 0 ? 1 : 0;
        }

        private static bool TargetExists(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return File.Exists(path) || Directory.Exists(path);
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try { return Path.GetFullPath(path).TrimEnd('\\', '/').ToLowerInvariant(); }
            catch { return path.ToLowerInvariant(); }
        }

        // ------------------------------------------------------------- helpers

        private static List<AppManifest> LoadUsable(ManifestStore store)
        {
            return store.LoadAll()
                .Where(r => !r.Fatal && r.App != null)
                .Select(r => r.App)
                .OrderBy(a => a.Order)
                .ThenBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private static string Ports(AppManifest a)
        {
            var list = new List<string>();
            foreach (var p in a.AllPorts()) list.Add(p.ToString());
            return list.Count == 0 ? "-" : string.Join(",", list.ToArray());
        }

        private static bool TryStateColor(AppState s, out ConsoleColor color)
        {
            switch (s)
            {
                case AppState.Running: color = ConsoleColor.Green; return true;
                case AppState.Degraded: color = ConsoleColor.Yellow; return true;
                case AppState.Error: color = ConsoleColor.Red; return true;
                case AppState.Starting:
                case AppState.Stopping: color = ConsoleColor.Cyan; return true;
                default: color = ConsoleColor.Gray; return true;
            }
        }
    }
}
