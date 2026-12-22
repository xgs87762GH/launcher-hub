using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace LauncherHub.Core
{
    /// <summary>Command line surface for the automation runtime: `hub-cli automation|rules|scenes`.</summary>
    internal static class AutomationCli
    {
        public static bool IsAutomationCommand(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            var kind = text.ToLowerInvariant();
            return kind == "automation" || kind == "rules" || kind == "rule" || kind == "scenes" || kind == "scene";
        }

        public static int Run(ManifestStore store, string[] args, int start)
        {
            var ctx = AutomationContext.Load(store);
            var command = args[start].ToLowerInvariant();
            var json = false;
            var rest = new List<string>();
            for (var i = start + 1; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--json", StringComparison.OrdinalIgnoreCase)) { json = true; continue; }
                rest.Add(args[i]);
            }

            if (rest.Contains("--help") || rest.Contains("-h")) { PrintHelp(command); return 0; }

            try
            {
                if (command == "automation") return RunAutomation(ctx, rest, json);
                if (command == "rule" || command == "rules") return RunRules(ctx, rest, json);
                return RunScenes(ctx, rest, json);
            }
            catch (UsageException ex)
            {
                Console.Error.WriteLine(ex.Message);
                Console.Error.WriteLine("提示: hub-cli automation status | rules list | scenes list");
                return 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("错误: " + ex.Message);
                return 1;
            }
        }

        // ---------------------------------------------------------------- automation

        private static int RunAutomation(AutomationContext ctx, List<string> args, bool json)
        {
            var sub = args.Count == 0 ? "status" : args[0].ToLowerInvariant();
            var rest = args.Skip(1).ToList();

            switch (sub)
            {
                case "help":
                    PrintHelp("automation");
                    return 0;
                case "status":
                    PrintStatus(ctx, json);
                    return 0;
                case "on":
                case "enable":
                    ctx.Config.Enabled = true;
                    Save(ctx);
                    AutomationDaemon.EnsureRunning(ctx.Store, 4000, ctx.SettingsPath);
                    Console.WriteLine("自动化已开启。");
                    return 0;
                case "off":
                case "disable":
                    ctx.Config.Enabled = false;
                    Save(ctx);
                    Console.WriteLine("自动化已关闭。");
                    return 0;
                case "pause":
                    if (rest.Count == 0) throw new UsageException("用法: hub-cli automation pause <30m|90|HH:mm>");
                    var until = ParseWhen(rest[0]);
                    ctx.Config.PausedUntil = until;
                    Save(ctx);
                    Console.WriteLine("自动化暂停至 " + until.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "。");
                    return 0;
                case "resume":
                    ctx.Config.PausedUntil = null;
                    Save(ctx);
                    Console.WriteLine("自动化已恢复。");
                    return 0;
                case "ensure":
                    var ok = AutomationDaemon.EnsureRunning(ctx.Store, 5000, ctx.SettingsPath);
                    Console.WriteLine(ok ? "自动化守卫已就绪。" : "无法启动自动化守卫。");
                    return ok ? 0 : 1;
                case "daemon":
                    return AutomationDaemon.Run(ctx.Store, true);
                case "stop":
                    return StopDaemon(ctx);
                case "run":
                    if (rest.Count < 2) throw new UsageException("用法: hub-cli automation run <rule|scene> <id>");
                    return RunNow(ctx, rest[0].ToLowerInvariant(), rest[1]);
                case "log":
                    PrintLog(ctx, OptionValue(rest, "-n", 20));
                    return 0;
                case "next":
                    PrintNext(ctx, json);
                    return 0;
                case "events":
                    PrintEvents(ctx, json, OptionValue(rest, "-n", 20));
                    return 0;
                case "test":
                case "selftest":
                    return RunSelfTest();
                default:
                    throw new UsageException("未知命令: automation " + sub);
            }
        }

        private static int StopDaemon(AutomationContext ctx)
        {
            AutomationDaemon.SignalStop(ctx.Store);
            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline && AutomationStatus.Read(ctx.Store, 15).Fresh) Thread.Sleep(120);
            var running = AutomationStatus.Read(ctx.Store, 15).Fresh;
            Console.WriteLine(running ? "守卫未在预期时间内停止。" : "自动化守卫已停止。");
            return running ? 1 : 0;
        }

        private static int RunNow(AutomationContext ctx, string kind, string id)
        {
            if (kind != "rule" && kind != "scene") throw new UsageException("类型必须是 rule 或 scene。");

            if (AutomationStore.HasErrors(ctx.Issues))
            {
                Console.Error.WriteLine("config has errors, refusing to run: " + AutomationStore.DescribeIssues(ctx.Issues, 3));
                return 1;
            }

            if (AutomationDaemon.EnsureRunning(ctx.Store, 4000, ctx.SettingsPath))
            {
                AutomationControl.RequestRun(ctx.Store, kind, id);
                return WaitForRun(ctx, kind, id);
            }

            var engine = ctx.CreateEngine("cli", true);
            if (kind == "rule")
            {
                var result = engine.ExecuteRule(id);
                AutomationDaemon.PrintResults(new List<AutomationExecution> { result });
                return result.Ok ? 0 : 1;
            }
            var results = engine.ExecuteScene(id);
            AutomationDaemon.PrintResults(results);
            return results.Any(r => !r.Ok && !r.Skipped) ? 1 : 0;
        }

        private static int WaitForRun(AutomationContext ctx, string kind, string id)
        {
            var before = AutomationStatus.Read(ctx.Store, 30);
            var previous = before.Rules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
            var start = DateTime.UtcNow;
            while ((DateTime.UtcNow - start).TotalSeconds < 180)
            {
                Thread.Sleep(300);
                var status = AutomationStatus.Read(ctx.Store, 30);
                if (!status.Fresh) continue;
                if (status.Pending.Count > 0) continue;
                if (kind == "scene")
                {
                    if (status.Scenes.Count > 0) return 0;
                    continue;
                }
                var row = status.Rules.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
                if (row != null && !string.IsNullOrEmpty(row.LastResult) && (previous == null || previous.LastResult != row.LastResult)) return 0;
            }
            Console.WriteLine("等待执行结果超时。");
            return 1;
        }

        private static void PrintLog(AutomationContext ctx, int count)
        {
            var path = Path.Combine(ctx.StateDirectory, "automation.log");
            if (!File.Exists(path)) { Console.WriteLine("（暂无日志）"); return; }
            var lines = new List<string>();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    lines.Add(line);
                    if (lines.Count > count * 2) lines.RemoveRange(0, lines.Count - count);
                }
            }
            foreach (var line in lines.Skip(Math.Max(0, lines.Count - count))) Console.WriteLine(line);
        }

        private static void PrintStatus(AutomationContext ctx, bool json)
        {
            if (json) { PrintStatusJson(ctx); return; }

            var status = AutomationStatus.Read(ctx.Store, 30);
            var now = DateTime.Now;
            var guard = status.Fresh
                ? string.Format("守卫运行中 · {0} · {1} 秒前", status.Owner, Math.Max(0, (int)(now - status.UpdatedAt).TotalSeconds))
                : (status.HasSnapshot ? "守卫未运行（快照 " + status.UpdatedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "）" : "守卫未运行");

            Console.WriteLine("自动化: " + (ctx.Config.Enabled ? "已开启" : "已关闭") + " · " + guard);
            var paused = PausedText(ctx.Config.PausedUntil, now);
            if (paused.Length > 0) Console.WriteLine(paused + "。");
            Console.WriteLine("配置文件: " + ctx.ConfigPath);
            Console.WriteLine();

            var rules = status.Fresh ? status.Rules : LocalRows(ctx);
            if (rules.Count == 0) Console.WriteLine("（没有规则）");
            else
            {
                Console.WriteLine("规则（{0} 条）", rules.Count);
                Console.WriteLine("  {0,-22} {1,-12} {2,-12} {3}", "名称", "结果", "下次", "目标");
                foreach (var row in rules)
                {
                    var flags = new List<string>();
                    if (!row.Enabled) flags.Add("停用");
                    if (row.Suspended) flags.Add("暂停");
                    var name = row.Name + (flags.Count > 0 ? " [" + string.Join(",", flags.ToArray()) + "]" : "");
                    Console.WriteLine("  {0,-22} {1,-12} {2,-12} {3}", Trim(name, 22), Trim(row.LastResult, 12), Trim(row.NextText, 12), Trim(row.Targets, 40));
                }
            }

            var scenes = status.Fresh ? status.Scenes : ctx.Config.Scenes;
            if (scenes.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine("场景（{0} 个）", scenes.Count);
                foreach (var scene in scenes.OrderBy(s => s.Order).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
                    Console.WriteLine("  {0,-22} {1} 应用 · {2}", Trim(scene.Name, 22), scene.Targets.Count, scene.Enabled ? "启用" : "停用");
            }

            if (status.Pending.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine("待生效（倒计时中）: " + string.Join(", ", status.Pending.ToArray()));
            }

            if (ctx.Issues.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine("配置问题: " + AutomationStore.DescribeIssues(ctx.Issues, 3));
            }
        }

        private static void PrintStatusJson(AutomationContext ctx)
        {
            var status = AutomationStatus.Read(ctx.Store, 30);
            var now = DateTime.Now;
            var daemon = new Dictionary<string, object>();
            daemon["running"] = status.Fresh;
            daemon["owner"] = status.Owner;
            daemon["pid"] = status.Pid;
            daemon["secondsAgo"] = status.HasSnapshot ? Math.Max(0, (int)(now - status.UpdatedAt).TotalSeconds) : -1;
            daemon["engineRunning"] = status.EngineRunning;
            daemon["lastTick"] = status.LastTick == DateTime.MinValue ? null : AutomationStamp(status.LastTick);

            var rules = new List<object>();
            var rows = status.Fresh ? status.Rules : LocalRows(ctx);
            foreach (var row in rows)
            {
                var item = new Dictionary<string, object>();
                item["id"] = row.Id;
                item["name"] = row.Name;
                item["enabled"] = row.Enabled;
                item["suspended"] = row.Suspended;
                item["kind"] = row.Kind;
                item["summary"] = row.Summary;
                item["targets"] = SplitTargets(row.Targets);
                item["next"] = row.NextText;
                item["lastResult"] = row.LastResult;
                rules.Add(item);
            }

            var scenes = new List<object>();
            foreach (var scene in status.Fresh ? status.Scenes : ctx.Config.Scenes)
            {
                var item = new Dictionary<string, object>();
                item["id"] = scene.Id;
                item["name"] = scene.Name;
                item["enabled"] = scene.Enabled;
                item["order"] = scene.Order;
                var targets = new List<object>();
                if (scene.Targets != null)
                    foreach (var target in scene.Targets)
                    {
                        var entry = new Dictionary<string, object>();
                        entry["target"] = target.Target;
                        entry["desired"] = RuleThen.DesiredStateText(target.Desired);
                        targets.Add(entry);
                    }
                item["targets"] = targets;
                scenes.Add(item);
            }

            var issues = new List<object>();
            foreach (var issue in ctx.Issues)
            {
                var item = new Dictionary<string, object>();
                item["severity"] = issue.Severity == IssueSeverity.Error ? "error" : "warning";
                item["path"] = issue.Path;
                item["message"] = issue.Message;
                issues.Add(item);
            }

            var map = new Dictionary<string, object>();
            map["enabled"] = ctx.Config.Enabled;
            map["paused"] = PausedText(ctx.Config.PausedUntil, now);
            map["pausedUntil"] = ctx.Config.PausedUntil.HasValue ? AutomationStamp(ctx.Config.PausedUntil.Value) : null;
            map["configPath"] = ctx.ConfigPath;
            map["configCreated"] = ctx.ConfigCreated;
            map["bootRulesRan"] = ctx.Config.BootRulesRan;
            map["daemon"] = daemon;
            map["ruleRows"] = rules.Count;
            map["ruleCount"] = ctx.Config.Rules.Count;
            map["rules"] = rules;
            map["scenes"] = scenes;
            map["pending"] = new List<object>(status.Pending.ToArray());
            map["issues"] = issues;
            map["hasErrors"] = AutomationStore.HasErrors(ctx.Issues);
            Console.WriteLine(JsonWriter.Pretty(map));
        }

        private static void PrintScenesJson(AutomationContext ctx)
        {
            var list = new List<object>();
            foreach (var scene in ctx.Config.Scenes.OrderBy(s => s.Order).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            {
                var item = new Dictionary<string, object>();
                item["id"] = scene.Id;
                item["name"] = scene.Name;
                item["enabled"] = scene.Enabled;
                item["order"] = scene.Order;
                var targets = new List<object>();
                if (scene.Targets != null)
                    foreach (var target in scene.Targets)
                    {
                        var entry = new Dictionary<string, object>();
                        entry["target"] = target.Target;
                        entry["desired"] = RuleThen.DesiredStateText(target.Desired);
                        targets.Add(entry);
                    }
                item["targets"] = targets;
                list.Add(item);
            }
            Console.WriteLine(JsonWriter.Pretty(list));
        }

        private static void PrintNext(AutomationContext ctx, bool json)
        {
            var now = DateTime.Now;
            var rows = new List<object>();
            foreach (var rule in ctx.Config.Rules.OrderByDescending(r => r.Priority).ThenBy(r => r.Id, StringComparer.Ordinal))
            {
                if (!rule.Enabled) continue;
                foreach (var at in RuleSchedule.NextOccurrences(rule, now, 5))
                {
                    var item = new Dictionary<string, object>();
                    item["ruleId"] = rule.Id;
                    item["name"] = rule.Name;
                    item["at"] = AutomationStamp(at);
                    item["inSeconds"] = Math.Max(0, (int)(at - now).TotalSeconds);
                    rows.Add(item);
                }
            }

            if (json)
            {
                Console.WriteLine(JsonWriter.Pretty(rows));
                return;
            }
            if (rows.Count == 0) { Console.WriteLine("（没有可预览的触发）"); return; }
            foreach (var row in rows)
            {
                var item = (Dictionary<string, object>)row;
                Console.WriteLine("{0,-24} {1}", item["name"], item["at"]);
            }
        }

        private static void PrintEvents(AutomationContext ctx, bool json, int count)
        {
            var path = Path.Combine(ctx.StateDirectory, "automation.log");
            var lines = new List<string>();
            if (File.Exists(path))
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Length == 0) continue;
                        lines.Add(line);
                        if (lines.Count > count * 2) lines.RemoveRange(0, lines.Count - count);
                    }
                }
            }
            var tail = lines.Skip(Math.Max(0, lines.Count - count)).ToList();

            if (json)
            {
                var rows = new List<object>();
                foreach (var line in tail) rows.Add(ParseEventLine(line));
                Console.WriteLine(JsonWriter.Pretty(rows));
                return;
            }
            if (tail.Count == 0) { Console.WriteLine("（暂无事件）"); return; }
            foreach (var line in tail) Console.WriteLine(line);
        }

        private static Dictionary<string, object> ParseEventLine(string line)
        {
            var item = new Dictionary<string, object>();
            var match = System.Text.RegularExpressions.Regex.Match(line,
                "^(\\d{4}-\\d{2}-\\d{2} \\d{2}:\\d{2}:\\d{2}) \\[(\\w+)\\] (.*)$");
            if (match.Success)
            {
                item["time"] = match.Groups[1].Value;
                item["level"] = match.Groups[2].Value;
                item["text"] = match.Groups[3].Value;
            }
            else
            {
                item["time"] = null;
                item["level"] = null;
                item["text"] = line;
            }
            return item;
        }

        private static string AutomationStamp(DateTime time)
        {
            return time.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private static List<object> SplitTargets(string text)
        {
            var list = new List<object>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (var part in text.Split(','))
                if (!string.IsNullOrWhiteSpace(part)) list.Add(part.Trim());
            return list;
        }

        private static List<AutomationRuleStatus> LocalRows(AutomationContext ctx)
        {
            var rows = new List<AutomationRuleStatus>();
            var now = DateTime.Now;
            foreach (var rule in ctx.Config.Rules)
            {
                var next = RuleSchedule.NextOccurrences(rule, now, 1).FirstOrDefault();
                rows.Add(new AutomationRuleStatus
                {
                    Id = rule.Id,
                    Name = rule.Name,
                    Enabled = rule.Enabled,
                    Kind = RuleSchedule.TriggerText(rule.When.Kind),
                    Summary = RuleSchedule.DescribeWhen(rule),
                    Targets = string.Join(", ", rule.Then.Targets.ToArray()),
                    NextText = next == default(DateTime) ? "—" : RuleSchedule.FormatMoment(next, now)
                });
            }
            return rows;
        }

        // ---------------------------------------------------------------- rules

        private static int RunRules(AutomationContext ctx, List<string> args, bool json)
        {
            var sub = args.Count == 0 ? "list" : args[0].ToLowerInvariant();
            var rest = args.Skip(1).ToList();

            switch (sub)
            {
                case "help":
                    PrintHelp("rules");
                    return 0;
                case "list":
                    PrintStatus(ctx, json);
                    return 0;
                case "show":
                    if (rest.Count == 0) throw new UsageException("用法: hub-cli rules show <id>");
                    PrintRule(ctx, FindRule(ctx, rest[0]));
                    return 0;
                case "add":
                    return AddRule(ctx, rest);
                case "set":
                    return SetRule(ctx, rest);
                case "remove":
                case "rm":
                    {
                        if (rest.Count == 0) throw new UsageException("用法: hub-cli rules remove <id>");
                        var rule = FindRule(ctx, rest[0]);
                        ctx.Config.Rules.Remove(rule);
                        Save(ctx);
                        Console.WriteLine("已删除规则 " + rule.Id + "。");
                        return 0;
                    }
                case "enable":
                case "disable":
                    {
                        if (rest.Count == 0) throw new UsageException("用法: hub-cli rules " + sub + " <id>");
                        var rule = FindRule(ctx, rest[0]);
                        rule.Enabled = sub == "enable";
                        Save(ctx);
                        Console.WriteLine("规则 " + rule.Id + " 已" + (rule.Enabled ? "启用" : "停用") + "。");
                        return 0;
                    }
                case "move":
                    {
                        if (rest.Count < 2) throw new UsageException("用法: hub-cli rules move <id> up|down");
                        var rule = FindRule(ctx, rest[0]);
                        var index = ctx.Config.Rules.IndexOf(rule);
                        var target = index + (rest[1].ToLowerInvariant() == "up" ? -1 : 1);
                        if (target >= 0 && target < ctx.Config.Rules.Count)
                        {
                            ctx.Config.Rules.RemoveAt(index);
                            ctx.Config.Rules.Insert(target, rule);
                            Save(ctx);
                        }
                        Console.WriteLine("已调整规则顺序。");
                        return 0;
                    }
                case "test":
                case "selftest":
                    return RunSelfTest();
                default:
                    throw new UsageException("未知命令: rules " + sub);
            }
        }

        private static int AddRule(AutomationContext ctx, List<string> rest)
        {
            if (rest.Count == 0) throw new UsageException("用法: hub-cli rules add <名称> [--trigger ...] [--target id]");
            var name = rest[0];
            var options = ParseOptions(rest.Skip(1).ToList());
            var rule = new AutomationRule
            {
                Id = AutomationRules.NewId(name, ctx.Config.Rules),
                Name = name,
                Then = { Desired = DesiredState.Running }
            };
            ApplyOptions(rule, options, true);

            var issues = new List<AutomationIssue>();
            AutomationStore.ValidateRule(rule, "rules", ctx.AppsMap, issues);
            var errors = issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
            if (errors.Count > 0)
            {
                Console.Error.WriteLine("规则无效: " + string.Join("; ", errors.Select(e => e.Message).ToArray()));
                return 1;
            }
            ctx.Config.Rules.Add(rule);
            Save(ctx);
            Console.WriteLine("已添加规则 " + rule.Id + "。");
            return 0;
        }

        private static int SetRule(AutomationContext ctx, List<string> rest)
        {
            if (rest.Count == 0) throw new UsageException("用法: hub-cli rules set <id> [选项]");
            var rule = FindRule(ctx, rest[0]);
            ApplyOptions(rule, ParseOptions(rest.Skip(1).ToList()), false);

            var issues = new List<AutomationIssue>();
            AutomationStore.ValidateRule(rule, "rules", ctx.AppsMap, issues);
            var errors = issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
            if (errors.Count > 0)
            {
                Console.Error.WriteLine("规则无效: " + string.Join("; ", errors.Select(e => e.Message).ToArray()));
                return 1;
            }

            Save(ctx);
            Console.WriteLine("已更新规则 " + rule.Id + "。");
            return 0;
        }

        private static void PrintRule(AutomationContext ctx, AutomationRule rule)
        {
            var now = DateTime.Now;
            Console.WriteLine("规则: {0}  ({1})", rule.Name, rule.Id);
            Console.WriteLine("  状态: " + (rule.Enabled ? "启用" : "停用"));
            Console.WriteLine("  触发: " + RuleSchedule.DescribeWhen(rule));
            Console.WriteLine("  目标: " + string.Join(", ", rule.Then.Targets.ToArray()));
            Console.WriteLine("  动作: " + RuleThen.ActionText(rule.Then.Action) + " · 期望 " + RuleThen.DesiredStateText(rule.Then.Desired));
            Console.WriteLine("  退出时: " + AutomationStore.DescribeOnExit(rule.OnExit));
            Console.WriteLine("  确认: " + AutomationStore.DescribeConfirm(rule.Guards.ConfirmSeconds) +
                " · 宽限 " + rule.Guards.GraceSeconds + " 秒 · 仅限自动化拉起: " +
                (rule.Guards.OnlyIfStartedBy == "automation" ? "是" : "否"));
            Console.WriteLine("  优先级: " + AutomationStore.DescribePriority(rule.Priority) + " · 失败上限 " + rule.Limits.MaxFailures + " 次 / 退避 " + rule.Limits.BackoffSeconds + " 秒");
            var occurrences = RuleSchedule.NextOccurrences(rule, now, 3);
            if (occurrences.Count > 0)
                Console.WriteLine("  下次: " + string.Join(" · ", occurrences.Select(x => RuleSchedule.FormatMoment(x, now)).ToArray()));
        }

        private static AutomationRule FindRule(AutomationContext ctx, string id)
        {
            var rule = ctx.Config.FindRule(id);
            if (rule == null) rule = ctx.Config.Rules.FirstOrDefault(r => string.Equals(r.Name, id, StringComparison.OrdinalIgnoreCase));
            if (rule == null) throw new UsageException("找不到规则: " + id);
            return rule;
        }

        private static void ApplyOptions(AutomationRule rule, Dictionary<string, List<string>> options, bool create)
        {
            foreach (var pair in options)
            {
                var key = pair.Key;
                var value = pair.Value.Count > 0 ? pair.Value[pair.Value.Count - 1] : "";
                switch (key)
                {
                    case "trigger": rule.When.Kind = RuleWhen.ParseTriggerKind(value); break;
                    case "days": rule.When.Days = value; break;
                    case "start": rule.When.Start = RuleSchedule.FormatTime(ParseTime(value)); break;
                    case "end": rule.When.End = RuleSchedule.FormatTime(ParseTime(value)); break;
                    case "at": rule.When.At = RuleSchedule.FormatTime(ParseTime(value)); break;
                    case "after": rule.When.AfterMinutes = ParseInt(value, 10); break;
                    case "image": rule.When.Image = value; break;
                    case "appear": rule.When.Appear = true; break;
                    case "vanish": rule.When.Appear = false; break;
                    case "target":
                        rule.Then.Targets.Clear();
                        foreach (var item in pair.Value)
                            foreach (var id in item.Split(','))
                                if (!string.IsNullOrWhiteSpace(id)) rule.Then.Targets.Add(id.Trim());
                        break;
                    case "desired": rule.Then.Desired = RuleThen.ParseDesired(value); break;
                    case "action": rule.Then.Action = RuleThen.ParseAction(value); break;
                    case "exit": rule.OnExit = value.ToLowerInvariant() == "stop" ? ExitPolicy.Stop : ExitPolicy.Leave; break;
                    case "grace": rule.Guards.GraceSeconds = ParseInt(value, 0); break;
                    case "confirm": rule.Guards.ConfirmSeconds = ParseInt(value, 60); break;
                    case "only": rule.Guards.OnlyIfStartedBy = value.ToLowerInvariant() == "any" ? "any" : "automation"; break;
                    case "idle": rule.Guards.OnlyIfIdleMinutes = ParseInt(value, 0); break;
                    case "failures": rule.Limits.MaxFailures = ParseInt(value, 3); break;
                    case "backoff": rule.Limits.BackoffSeconds = ParseInt(value, 30); break;
                    case "priority": rule.Priority = ParseInt(value, 50); break;
                    case "name": if (value.Length > 0) rule.Name = value; break;
                    case "scene": rule.When.Scene = value; break;
                    case "disabled": rule.Enabled = false; break;
                    case "enabled": rule.Enabled = true; break;
                    default:
                        if (create) throw new UsageException("未知选项: --" + key);
                        break;
                }
            }
        }

        // ---------------------------------------------------------------- scenes

        private static int RunScenes(AutomationContext ctx, List<string> args, bool json)
        {
            var sub = args.Count == 0 ? "list" : args[0].ToLowerInvariant();
            var rest = args.Skip(1).ToList();

            switch (sub)
            {
                case "help":
                    PrintHelp("scenes");
                    return 0;
                case "list":
                    if (json) { PrintScenesJson(ctx); return 0; }
                    if (ctx.Config.Scenes.Count == 0) { Console.WriteLine("（没有场景）"); return 0; }
                    foreach (var scene in ctx.Config.Scenes.OrderBy(s => s.Order).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
                        Console.WriteLine("{0,-26} {1,-4} {2} 应用 · {3}", Trim(scene.Name, 26), scene.Order, scene.Targets.Count, scene.Enabled ? "启用" : "停用");
                    return 0;
                case "show":
                    {
                        if (rest.Count == 0) throw new UsageException("用法: hub-cli scenes show <id>");
                        var scene = FindScene(ctx, rest[0]);
                        Console.WriteLine("场景: {0}  ({1})", scene.Name, scene.Id);
                        Console.WriteLine("  状态: " + (scene.Enabled ? "启用" : "停用") + " · 顺序 " + scene.Order);
                        foreach (var target in scene.Targets) Console.WriteLine("  - " + target.Target + " → " + RuleThen.DesiredStateText(target.Desired));
                        return 0;
                    }
                case "run":
                    if (rest.Count == 0) throw new UsageException("用法: hub-cli scenes run <id>");
                    return RunNow(ctx, "scene", rest[0]);
                case "enable":
                case "disable":
                    {
                        if (rest.Count == 0) throw new UsageException("用法: hub-cli scenes " + sub + " <id>");
                        var scene = FindScene(ctx, rest[0]);
                        scene.Enabled = sub == "enable";
                        Save(ctx);
                        Console.WriteLine("场景 " + scene.Id + " 已" + (scene.Enabled ? "启用" : "停用") + "。");
                        return 0;
                    }
                case "rm":
                case "remove":
                    {
                        if (rest.Count == 0) throw new UsageException("用法: hub-cli scenes rm <id>");
                        var scene = FindScene(ctx, rest[0]);
                        ctx.Config.Scenes.Remove(scene);
                        Save(ctx);
                        Console.WriteLine("已删除场景 " + scene.Id + "。");
                        return 0;
                    }
                case "add":
                    {
                        if (rest.Count == 0)
                            throw new UsageException("用法: hub-cli scenes add <名称> [--target id[=running|stopped]] [--order N] [--disabled]");
                        var scene = new AutomationScene
                        {
                            Id = AutomationRules.NewSceneId(rest[0], ctx.Config.Scenes),
                            Name = rest[0],
                            Order = ctx.Config.Scenes.Count == 0 ? 100 : ctx.Config.Scenes.Max(s => s.Order) + 10
                        };

                        var optionArgs = rest.Skip(1).ToList();
                        var positional = new List<string>();
                        if (optionArgs.Count > 0 && !optionArgs[0].StartsWith("--", StringComparison.Ordinal))
                        {
                            positional.Add(optionArgs[0]);
                            optionArgs = optionArgs.Skip(1).ToList();
                        }
                        var options = ParseOptions(optionArgs);
                        if (positional.Count > 0) options["target"] = positional;
                        ApplySceneOptions(scene, options, true);
                        if (!ValidateSceneOrReport(ctx, scene)) return 1;

                        ctx.Config.Scenes.Add(scene);
                        Save(ctx);
                        Console.WriteLine("已添加场景 " + scene.Id + "。");
                        return 0;
                    }
                case "set":
                    {
                        if (rest.Count == 0) throw new UsageException("用法: hub-cli scenes set <id> [选项]");
                        var scene = FindScene(ctx, rest[0]);
                        ApplySceneOptions(scene, ParseOptions(rest.Skip(1).ToList()), false);
                        if (!ValidateSceneOrReport(ctx, scene)) return 1;
                        Save(ctx);
                        Console.WriteLine("已更新场景 " + scene.Id + "。");
                        return 0;
                    }
                default:
                    throw new UsageException("未知命令: scenes " + sub);
            }
        }

        private static AutomationScene FindScene(AutomationContext ctx, string id)
        {
            var scene = ctx.Config.FindScene(id);
            if (scene == null) scene = ctx.Config.Scenes.FirstOrDefault(s => string.Equals(s.Name, id, StringComparison.OrdinalIgnoreCase));
            if (scene == null) throw new UsageException("找不到场景: " + id);
            return scene;
        }

        private static void ApplySceneOptions(AutomationScene scene, Dictionary<string, List<string>> options, bool create)
        {
            foreach (var pair in options)
            {
                var key = pair.Key;
                var value = pair.Value.Count > 0 ? pair.Value[pair.Value.Count - 1] : "";
                switch (key)
                {
                    case "target":
                        scene.Targets.Clear();
                        foreach (var item in pair.Value)
                            foreach (var raw in item.Split(','))
                            {
                                if (string.IsNullOrWhiteSpace(raw)) continue;
                                var text = raw.Trim();
                                var desired = DesiredState.Running;
                                var cut = text.IndexOf('=');
                                if (cut >= 0)
                                {
                                    desired = RuleThen.ParseDesired(text.Substring(cut + 1));
                                    text = text.Substring(0, cut).Trim();
                                }
                                scene.Targets.Add(new SceneTarget { Target = text, Desired = desired });
                            }
                        break;
                    case "name": if (value.Length > 0) scene.Name = value; break;
                    case "order": scene.Order = ParseInt(value, scene.Order); break;
                    case "disabled": scene.Enabled = false; break;
                    case "enabled": scene.Enabled = true; break;
                    default:
                        if (create) throw new UsageException("未知选项: --" + key);
                        break;
                }
            }
        }

        private static bool ValidateSceneOrReport(AutomationContext ctx, AutomationScene scene)
        {
            var issues = new List<AutomationIssue>();
            AutomationStore.ValidateScene(scene, "scenes", ctx.AppsMap, issues);
            var errors = issues.Where(i => i.Severity == IssueSeverity.Error).ToList();
            if (errors.Count == 0) return true;
            Console.Error.WriteLine("场景无效: " + string.Join("; ", errors.Select(e => e.Message).ToArray()));
            return false;
        }

        // ---------------------------------------------------------------- helpers

        private static void Save(AutomationContext ctx)
        {
            ctx.SaveConfig();
            if (AutomationStatus.Read(ctx.Store, 30).Fresh) AutomationControl.RequestRun(ctx.Store, "reload", "");
        }

        private static string PausedText(DateTime? until, DateTime now)
        {
            return until.HasValue && until.Value > now
                ? "暂停至 " + until.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : string.Empty;
        }

        private static void PrintHelp(string command)
        {
            switch (command)
            {
                case "rules":
                    Console.WriteLine("hub-cli rules — 查看和编辑自动化规则");
                    Console.WriteLine();
                    Console.WriteLine("用法:");
                    Console.WriteLine("  hub-cli rules list                       列出规则与运行状态");
                    Console.WriteLine("  hub-cli rules show <id>                  查看一条规则");
                    Console.WriteLine("  hub-cli rules add <名称> [选项]           新建规则（默认启用）");
                    Console.WriteLine("  hub-cli rules set <id> [选项]             修改规则");
                    Console.WriteLine("  hub-cli rules rm <id>                    删除规则");
                    Console.WriteLine("  hub-cli rules enable|disable <id>        启用或停用");
                    Console.WriteLine("  hub-cli rules move <id> up|down          调整规则顺序");
                    Console.WriteLine("  hub-cli rules test|selftest              运行自动化自检");
                    Console.WriteLine();
                    Console.WriteLine("选项:");
                    Console.WriteLine("  --trigger clock|window|process|idle|boot|manual");
                    Console.WriteLine("  --days mon,tue,...        触发日（clock/window，默认 * 每天）");
                    Console.WriteLine("  --start HH:mm --end HH:mm 时间窗口（window）");
                    Console.WriteLine("  --at HH:mm                时刻（clock）");
                    Console.WriteLine("  --after 分钟              空闲时长（idle，默认 10）");
                    Console.WriteLine("  --image <进程名>          进程名（process；可再配 --appear/--vanish）");
                    Console.WriteLine("  --appear | --vanish       进程出现时或消失时触发（process，默认出现）");
                    Console.WriteLine("  --target id[,id]          目标应用，可重复（用 list 查 id）");
                    Console.WriteLine("  --desired running|stopped 期望状态（window/process/idle/boot）");
                    Console.WriteLine("  --action start|stop|restart|run  自定义动作（优先于 --desired）");
                    Console.WriteLine("  --exit leave|stop         触发条件结束时保持或停止（默认 leave）");
                    Console.WriteLine("  --grace 秒                动作前的宽限等待（默认 0）");
                    Console.WriteLine("  --confirm 秒              确认等待（0 关闭；后台守护进程暂不执行倒计时）");
                    Console.WriteLine("  --only automation|any     停止时：仅自动化启动的实例，或不限来源（默认 automation）");
                    Console.WriteLine("  --idle 分钟               用户空闲多少分钟后才执行（0 关闭）");
                    Console.WriteLine("  --failures N --backoff 秒 连续失败上限与退避（默认 3 / 30）");
                    Console.WriteLine("  --priority N              冲突时的优先级（默认 50）");
                    Console.WriteLine("  --scene <id|名称>         触发场景（manual）");
                    Console.WriteLine("  --name <名称>             改名（set）");
                    Console.WriteLine("  --enabled | --disabled    启用或停用");
                    return;

                case "scenes":
                    Console.WriteLine("hub-cli scenes — 一次执行一组目标状态（手动场景）");
                    Console.WriteLine();
                    Console.WriteLine("用法:");
                    Console.WriteLine("  hub-cli scenes list                      列出场景");
                    Console.WriteLine("  hub-cli scenes show <id>                 查看一个场景");
                    Console.WriteLine("  hub-cli scenes add <名称> [选项]          新建场景（默认启用）");
                    Console.WriteLine("  hub-cli scenes set <id> [选项]            修改场景");
                    Console.WriteLine("  hub-cli scenes rm <id>                   删除场景");
                    Console.WriteLine("  hub-cli scenes run <id>                  立即执行场景");
                    Console.WriteLine("  hub-cli scenes enable|disable <id>       启用或停用");
                    Console.WriteLine();
                    Console.WriteLine("选项:");
                    Console.WriteLine("  --target id[=running|stopped]  目标应用，可重复；=stopped 表示关闭");
                    Console.WriteLine("  --order N                      显示顺序（默认自动 +10）");
                    Console.WriteLine("  --name <名称>                  改名（set）");
                    Console.WriteLine("  --enabled | --disabled         启用或停用");
                    return;

                default:
                    Console.WriteLine("hub-cli automation — 自动化规则、场景与守护进程");
                    Console.WriteLine();
                    Console.WriteLine("自动化由独立守护进程执行（hub.exe --automation-daemon）；");
                    Console.WriteLine("状态与信令位于 state\\automation\\，日志位于 state\\automation.log。");
                    Console.WriteLine();
                    Console.WriteLine("用法:");
                    Console.WriteLine("  hub-cli automation status                 查看状态（--json）");
                    Console.WriteLine("  hub-cli automation ensure                 确保后台守护进程在运行");
                    Console.WriteLine("  hub-cli automation daemon                 前台运行守护进程（调试用，Ctrl+C 结束）");
                    Console.WriteLine("  hub-cli automation stop                   停止守护进程");
                    Console.WriteLine("  hub-cli automation enable|on              开启自动化（同时确保守护进程）");
                    Console.WriteLine("  hub-cli automation disable|off            关闭自动化");
                    Console.WriteLine("  hub-cli automation pause <30m|90|HH:mm>   暂停一段时间（必填）");
                    Console.WriteLine("  hub-cli automation resume                 取消暂停");
                    Console.WriteLine("  hub-cli automation run <rule|scene> <id>  立即执行一条规则或一个场景");
                    Console.WriteLine("  hub-cli automation next                   预览接下来的触发");
                    Console.WriteLine("  hub-cli automation events [-n N]          最近的触发记录");
                    Console.WriteLine("  hub-cli automation log [-n N]             守护进程日志");
                    Console.WriteLine("  hub-cli automation selftest               运行自动化自检");
                    Console.WriteLine();
                    Console.WriteLine("规则: hub-cli rules --help      场景: hub-cli scenes --help");
                    return;
            }
        }


        private static int RunSelfTest()
        {
            var report = AutomationSelfTest.Run();
            Console.WriteLine(report.Text());
            return report.Ok ? 0 : 1;
        }

        private static Dictionary<string, List<string>> ParseOptions(List<string> args)
        {
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            string current = null;
            foreach (var raw in args)
            {
                if (raw.StartsWith("--", StringComparison.Ordinal))
                {
                    current = raw.Substring(2).ToLowerInvariant();
                    if (!map.ContainsKey(current)) map[current] = new List<string>();
                }
                else if (current != null) map[current].Add(raw);
                else throw new UsageException("多余参数: " + raw);
            }
            return map;
        }

        private static int OptionValue(List<string> args, string name, int fallback)
        {
            for (var i = 0; i < args.Count - 1; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return ParseInt(args[i + 1], fallback);
            return fallback;
        }

        private static TimeSpan ParseTime(string text)
        {
            TimeSpan time;
            if (!RuleSchedule.TryParseTime(text, out time)) throw new UsageException("时间格式应为 HH:mm: " + text);
            return time;
        }

        private static DateTime ParseWhen(string text)
        {
            var lower = text.ToLowerInvariant();
            if (lower.EndsWith("m") || lower.EndsWith("h"))
            {
                var minutes = ParseInt(lower.Substring(0, lower.Length - 1), 30);
                return DateTime.Now.AddMinutes(lower.EndsWith("h") ? minutes * 60 : minutes);
            }
            if (lower.Contains(":"))
            {
                TimeSpan time;
                if (RuleSchedule.TryParseTime(text, out time))
                {
                    var today = DateTime.Today.Add(time);
                    return today <= DateTime.Now ? today.AddDays(1) : today;
                }
            }
            return DateTime.Now.AddMinutes(ParseInt(text, 30));
        }

        private static int ParseInt(string text, int fallback)
        {
            int value;
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }

        private static string Trim(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "—";
            return text.Length <= max ? text : text.Substring(0, Math.Max(0, max - 1)) + "…";
        }

        private sealed class UsageException : Exception
        {
            public UsageException(string message) : base(message) { }
        }
    }
}
