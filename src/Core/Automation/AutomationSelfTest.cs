using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace LauncherHub.Core
{
    /// <summary>
    /// Deterministic self test for the automation engine (no real processes, no real clock).
    /// It is the executable form of docs/AUTOMATION.md: every scheduling rule and every guard
    /// has one case here, and <c>hub-cli automation selftest</c> runs it on demand.
    /// </summary>
    internal sealed class SelfTestReport
    {
        public string Name = "automation";
        public DateTime StartedAt = DateTime.Now;
        public List<string> Lines = new List<string>();
        public int Checks;
        public int Failed;

        public bool Ok { get { return Failed == 0; } }
        public int DurationMs { get; set; }

        public void Line(string text) { Lines.Add(text ?? ""); }

        public string Text()
        {
            var sb = new StringBuilder();
            foreach (var line in Lines) sb.AppendLine(line);
            sb.AppendLine();
            sb.Append("结果: " + (Checks - Failed) + "/" + Checks + " 通过，耗时 " + DurationMs + "ms");
            return sb.ToString();
        }

        public Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object>
            {
                { "name", Name },
                { "ok", Ok },
                { "checks", Checks },
                { "failed", Failed },
                { "durationMs", DurationMs },
                { "startedAt", StartedAt.ToString("yyyy-MM-dd HH:mm:ss") },
                { "lines", Lines.Cast<object>().ToList() }
            };
        }
    }

    internal static class AutomationSelfTest
    {
        public static SelfTestReport Run()
        {
            var started = DateTime.Now;
            var report = new SelfTestReport();
            var cases = new List<KeyValuePair<string, Action<SelfTestReport>>>
            {
                Case("规则存储与种子", StoreAndSeed),
                Case("规则校验", Validation),
                Case("时间窗口与时刻表", ScheduleMath),
                Case("窗口启动与幂等", WindowStart),
                Case("离开窗口停止", WindowExitStop),
                Case("规则冲突裁决", ConflictPriority),
                Case("自动停止授权守卫", AutoStopGuard),
                Case("手动优先覆盖", ManualOverride),
                Case("闲置触发", IdleTrigger),
                Case("进程出现/消失", ProcessTrigger),
                Case("每日时刻只触发一次", ClockOnce),
                Case("失败退避与暂停", BackoffAndSuspend),
                Case("停止倒计时可取消", StopCountdown),
                Case("场景一次执行", SceneRun),
                Case("启动规则每盘一次", BootRules),
                Case("快照与暂停", SnapshotAndPause),
                Case("配置自愈与错误闸门", ConfigRepair),
                Case("图片名匹配", ImageMatching)
            };

            int index = 0;
            foreach (var item in cases)
            {
                index++;
                var before = report.Failed;
                var title = "[" + index + "/" + cases.Count + "] " + item.Key;
                try
                {
                    item.Value(report);
                }
                catch (Exception ex)
                {
                    report.Failed++;
                    report.Line("  FAIL 用例异常: " + ex.GetType().Name + ": " + ex.Message);
                }
                report.Line("  " + (report.Failed == before ? "ok  " : "FAIL") + " " + title);
            }

            report.DurationMs = (int)(DateTime.Now - started).TotalMilliseconds;
            return report;
        }

        private static KeyValuePair<string, Action<SelfTestReport>> Case(string name, Action<SelfTestReport> body)
        {
            return new KeyValuePair<string, Action<SelfTestReport>>(name, body);
        }

        // ------------------------------------------------------------ helpers

        private static void Check(SelfTestReport r, bool ok, string label, string detail = null)
        {
            r.Checks++;
            if (ok) return;
            r.Failed++;
            r.Line("  FAIL " + label + (string.IsNullOrEmpty(detail) ? "" : " — " + detail));
        }

        // RuleSchedule stores day flags with Monday=0..Sunday=6 (DayNames order), so map .NET's
        // Sunday=0 convention through this helper instead of casting DayOfWeek directly.
        private static int DayIndex(DayOfWeek day) { return ((int)day + 6) % 7; }

        private static void Eq(SelfTestReport r, object actual, object expected, string label)
        {
            var a = actual == null ? "null" : Convert.ToString(actual, CultureInfo.InvariantCulture);
            var e = expected == null ? "null" : Convert.ToString(expected, CultureInfo.InvariantCulture);
            Check(r, a == e, label, "期望 " + e + "，实际 " + a);
        }

        private static AppManifest App(string id, bool allowAutoStop = true, bool allowAutoStart = true)
        {
            return new AppManifest
            {
                Id = id,
                Name = id.ToUpperInvariant(),
                WorkingDirectory = Path.Combine(Path.GetTempPath(), "lh-selftest", id),
                Run = new RunSpec
                {
                    Start = "\"" + Path.Combine("C:\\demo", id + "-start.ps1") + "\"",
                    // A status command makes the fixture a long-running "service" profile, so the
                    // seed/default desired=RUNNING rules are valid without a one-shot warning.
                    Status = "\"" + Path.Combine("C:\\demo", id + "-status.ps1") + "\""
                },
                Automation = new AutomationSpec
                {
                    AllowAutoStart = allowAutoStart,
                    AllowAutoStop = allowAutoStop,
                    GraceSeconds = 0,
                    ConfirmSeconds = 0
                }
            };
        }

        private static Dictionary<string, AppManifest> Apps(params AppManifest[] apps)
        {
            var map = new Dictionary<string, AppManifest>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in apps) map[app.Id] = app;
            return map;
        }

        private static AutomationConfig Config(params AutomationRule[] rules)
        {
            return new AutomationConfig
            {
                Rules = rules.ToList(),
                BootMarker = AutomationBoot.Id
            };
        }

        private static AutomationRule WindowRule(string id, string target, DesiredState desired = DesiredState.Running,
            int priority = 50, ExitPolicy onExit = ExitPolicy.Leave)
        {
            return new AutomationRule
            {
                Id = id,
                Name = id,
                Priority = priority,
                OnExit = onExit,
                When = new RuleWhen { Kind = TriggerKind.Window, Days = "*", Start = "00:00", End = "23:59" },
                Then = new RuleThen { Targets = new List<string> { target }, Desired = desired },
                Guards = new RuleGuards { GraceSeconds = 0, ConfirmSeconds = 0 },
                Limits = new RuleLimits { MaxFailures = 3, BackoffSeconds = 30 }
            };
        }

        private static AutomationRule Narrow(string id, string target, string start, string end,
            DesiredState desired = DesiredState.Running, int priority = 50, ExitPolicy onExit = ExitPolicy.Leave)
        {
            return new AutomationRule
            {
                Id = id,
                Name = id,
                Priority = priority,
                OnExit = onExit,
                When = new RuleWhen { Kind = TriggerKind.Window, Days = "*", Start = start, End = end },
                Then = new RuleThen { Targets = new List<string> { target }, Desired = desired },
                Guards = new RuleGuards { GraceSeconds = 0, ConfirmSeconds = 0 },
                Limits = new RuleLimits { MaxFailures = 3, BackoffSeconds = 30 }
            };
        }

        private sealed class TestActions : IAutomationActions
        {
            public readonly HashSet<string> Running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> Calls = new List<string>();
            public bool FailNext;

            public bool IsRunning(AppManifest app) { return Running.Contains(app.Id); }

            public AutomationOutcome Start(AppManifest app)
            {
                Calls.Add("start:" + app.Id);
                if (FailNext) return AutomationOutcome.Fail("模拟失败");
                Running.Add(app.Id);
                return new AutomationOutcome { Ok = true, Detail = "simulated" };
            }

            public AutomationOutcome Stop(AppManifest app)
            {
                Calls.Add("stop:" + app.Id);
                if (FailNext) return AutomationOutcome.Fail("模拟失败");
                Running.Remove(app.Id);
                return new AutomationOutcome { Ok = true, Detail = "simulated" };
            }

            public AutomationOutcome Restart(AppManifest app)
            {
                Calls.Add("restart:" + app.Id);
                Running.Add(app.Id);
                return new AutomationOutcome { Ok = true, Detail = "simulated" };
            }

            public AutomationOutcome RunCommand(AppManifest app)
            {
                Calls.Add("run:" + app.Id);
                Running.Add(app.Id);
                return new AutomationOutcome { Ok = true, Detail = "simulated" };
            }
        }

        private sealed class Rig : IDisposable
        {
            public FakeClock Clock = new FakeClock();
            public FakeIdleSource Idle = new FakeIdleSource();
            public FakeProcessSource Process = new FakeProcessSource();
            public MemoryAutomationLog Log = new MemoryAutomationLog();
            public TestActions Actions = new TestActions();
            public Dictionary<string, AppManifest> Apps;
            public AutomationEngine Engine;

            public Rig(AutomationConfig config, params AppManifest[] apps)
            {
                Apps = new Dictionary<string, AppManifest>(StringComparer.OrdinalIgnoreCase);
                foreach (var app in apps) Apps[app.Id] = app;
                Engine = new AutomationEngine(() => Apps, Actions, Clock, Idle, Process, Log);
                Engine.SetConfig(config);
            }

            public void At(int hour, int minute, int second = 0)
            {
                var baseDate = Clock.Value;
                Clock.Value = new DateTime(baseDate.Year, baseDate.Month, baseDate.Day, hour, minute, second);
            }

            public void NextDay(int hour, int minute, int second = 0)
            {
                Clock.Value = Clock.Value.Date.AddDays(1).AddHours(hour).AddMinutes(minute).AddSeconds(second);
            }

            public int Count(string prefix)
            {
                return Actions.Calls.Count(c => c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            }

            public void Dispose() { Engine.Dispose(); }
        }

        // -------------------------------------------------------------- cases

        private static void StoreAndSeed(SelfTestReport r)
        {
            var dir = TempDir();
            try
            {
                var apps = Apps(App("demo"));
                var startupApps = new List<string> { "demo" };
                var path = Path.Combine(dir, AutomationStore.FileName);
                List<AutomationIssue> issues;
                bool created;
                var config = AutomationStore.Load(path, apps, startupApps, out issues, out created);
                Check(r, created, "缺少文件时应生成默认配置");
                Check(r, File.Exists(path), "默认配置应写盘");
                Check(r, config.Rules.Count == 1, "默认应有一条启动规则", "实际 " + config.Rules.Count);
                Check(r, config.Rules.Count > 0 && config.Rules[0].When.Kind == TriggerKind.HubStart, "默认规则应为 hub-start");
                Check(r, config.Rules.Count > 0 && config.Rules[0].Then.Targets.Contains("demo"), "默认规则应指向现有启动项");
                Check(r, issues.Count == 0, "默认配置不应有校验问题", AutomationStore.DescribeIssues(issues, 3));

                config.Rules.Add(WindowRule("work-start", "demo", DesiredState.Running, 60, ExitPolicy.Stop));
                config.Scenes.Add(new AutomationScene
                {
                    Id = "morning",
                    Name = "早上",
                    Targets = new List<SceneTarget> { new SceneTarget { Target = "demo", Desired = DesiredState.Running } }
                });
                AutomationStore.Save(path, config);

                var loaded = AutomationStore.Load(path, apps, startupApps, out issues, out created);
                Check(r, !created, "已有文件不应重新生成");
                Eq(r, loaded.Rules.Count, 2, "规则数应回读");
                Eq(r, loaded.FindRule("work-start") == null ? "null" : loaded.FindRule("work-start").OnExit.ToString(), "Stop", "onExit 应回读");
                Eq(r, loaded.Scenes.Count, 1, "场景数应回读");
                Eq(r, loaded.Scenes[0].Targets.Count, 1, "场景目标应回读");
            }
            finally { Cleanup(dir); }
        }

        private static void Validation(SelfTestReport r)
        {
            var apps = Apps(App("demo"));
            var config = Config(WindowRule("ok-rule", "demo"));
            Check(r, AutomationStore.Validate(config, apps).Count == 0, "合法配置不应报错",
                AutomationStore.DescribeIssues(AutomationStore.Validate(config, apps), 3));

            var bad = Config(WindowRule("Bad Id!", "missing"));
            var issues = AutomationStore.Validate(bad, apps);
            Check(r, issues.Any(i => i.Message.Contains("id") || i.Message.Contains("规则")), "非法 id 应报错",
                AutomationStore.DescribeIssues(issues, 3));
            Check(r, issues.Any(i => i.Message.Contains("不存在")), "目标不存在应报错",
                AutomationStore.DescribeIssues(issues, 3));

            var duplicated = Config(WindowRule("same-rule", "demo"), WindowRule("same-rule", "demo"));
            Check(r, AutomationStore.Validate(duplicated, apps).Any(i => i.Message.Contains("重复")), "重复 id 应报错");

            Check(r, AutomationRules.IsValidId("work-start"), "合法 id 通过");
            Check(r, !AutomationRules.IsValidId("Work Start"), "含空格 id 应拒绝");
            Check(r, AutomationRules.NewId("午休 场景", new List<AutomationRule>()) != "午休 场景", "NewId 应生成安全 id");
        }

        private static void ScheduleMath(SelfTestReport r)
        {
            bool[] days; TimeSpan start, end; string error;
            var when = new RuleWhen { Days = "*", Start = "22:00", End = "02:00" };
            Check(r, RuleSchedule.TryWindow(when, out days, out start, out end, out error), "跨午夜窗口应合法", error);
            DateTime ws, we;
            var mondayLate = new DateTime(2026, 1, 5, 23, 30, 0);
            Check(r, RuleSchedule.WindowContains(days, start, end, mondayLate, out ws, out we), "23:30 应在 22:00-02:00 内");
            var tuesdayEarly = new DateTime(2026, 1, 6, 1, 30, 0);
            Check(r, RuleSchedule.WindowContains(days, start, end, tuesdayEarly, out ws, out we), "次日 01:30 应仍属于周一窗口");
            var tuesdayNoon = new DateTime(2026, 1, 6, 12, 0, 0);
            Check(r, !RuleSchedule.WindowContains(days, start, end, tuesdayNoon, out ws, out we), "12:00 不在窗口内");

            Check(r, RuleSchedule.TryParseDays("weekdays", out days, out error), "weekdays 应解析", error);
            Check(r, days[DayIndex(DayOfWeek.Monday)] && days[DayIndex(DayOfWeek.Friday)] && !days[DayIndex(DayOfWeek.Saturday)], "weekdays 覆盖周一至周五");
            Check(r, RuleSchedule.TryParseDays("周一,周三", out days, out error), "中文星期应解析", error);
            Check(r, days[DayIndex(DayOfWeek.Monday)] && days[DayIndex(DayOfWeek.Wednesday)] && !days[DayIndex(DayOfWeek.Tuesday)], "中文星期集合正确");

            Check(r, !RuleSchedule.TryWindow(new RuleWhen { Days = "*", Start = "08:00", End = "08:00" }, out days, out start, out end, out error), "起止相同的窗口应报错");

            TimeSpan at;
            Check(r, RuleSchedule.TryParseTime("08:05", out at) && at == new TimeSpan(8, 5, 0), "HH:mm 解析");
            var fireDays = new bool[7];
            for (int i = 0; i < 7; i++) fireDays[i] = true;
            DateTime fire;
            Check(r, RuleSchedule.ClockFiresBetween(fireDays, new TimeSpan(8, 0, 0),
                new DateTime(2026, 1, 5, 7, 0, 0), new DateTime(2026, 1, 5, 8, 0, 30), out fire), "跨越 08:00 应触发");
            Check(r, !RuleSchedule.ClockFiresBetween(fireDays, new TimeSpan(8, 0, 0),
                new DateTime(2026, 1, 5, 8, 0, 30), new DateTime(2026, 1, 5, 8, 1, 0), out fire), "已过 08:00 不应重复触发");
            Check(r, RuleSchedule.NextClock(fireDays, new TimeSpan(8, 0, 0), new DateTime(2026, 1, 5, 9, 0, 0)) == new DateTime(2026, 1, 6, 8, 0, 0), "NextClock 应跨到次日");
        }

        private static void WindowStart(SelfTestReport r)
        {
            using (var rig = new Rig(Config(WindowRule("auto-start", "demo")), App("demo")))
            {
                rig.At(10, 0);
                var first = rig.Engine.Tick();
                Check(r, rig.Count("start:") == 1, "窗口内应启动一次", "实际 " + rig.Count("start:"));
                Check(r, first.Any(x => x.TargetId == "demo" && x.Ok), "应返回执行成功");
                Check(r, rig.Actions.Running.Contains("demo"), "应用应变为运行中");

                var second = rig.Engine.Tick();
                Check(r, rig.Count("start:") == 1, "已在运行时不应重复启动");
                Check(r, second.Count == 0, "幂等 tick 不应产生执行结果", second.Count.ToString());
            }
        }

        private static void WindowExitStop(SelfTestReport r)
        {
            var app = App("demo");
            using (var rig = new Rig(Config(Narrow("work", "demo", "08:00", "09:00", DesiredState.Running, 50, ExitPolicy.Stop)), app))
            {
                rig.At(8, 30);
                rig.Engine.Tick();
                Check(r, rig.Actions.Running.Contains("demo"), "进入窗口应先启动");

                rig.At(9, 0, 1);
                var results = rig.Engine.Tick();
                Check(r, rig.Count("stop:") == 1, "离开窗口应停止一次", "实际 " + rig.Count("stop:"));
                Check(r, results.Any(x => x.Action == "stop" && x.Ok), "应返回停止成功");
                Check(r, !rig.Actions.Running.Contains("demo"), "应用应变为已停止");
            }
        }

        private static void ConflictPriority(SelfTestReport r)
        {
            var app = App("demo");
            var start = WindowRule("keep-running", "demo", DesiredState.Running, 10);
            var stop = WindowRule("force-stop", "demo", DesiredState.Stopped, 80);
            using (var rig = new Rig(Config(start, stop), app))
            {
                rig.At(10, 0);
                var decisions = rig.Engine.EvaluateOnce(rig.Clock.Value);
                Check(r, decisions.Count == 1, "同一目标只保留一个决策", "实际 " + decisions.Count);
                Check(r, decisions.Count == 1 && decisions[0].RuleId == "force-stop" && !decisions[0].Start,
                    "高优先级停止规则应胜出", decisions.Count == 1 ? decisions[0].Describe() : "");
            }

            var tieStart = WindowRule("aaa-start", "demo", DesiredState.Running, 50);
            var tieStop = WindowRule("zzz-stop", "demo", DesiredState.Stopped, 50);
            using (var rig = new Rig(Config(tieStart, tieStop), App("demo")))
            {
                var decisions = rig.Engine.EvaluateOnce(rig.Clock.Value);
                Check(r, decisions.Count == 1 && decisions[0].RuleId == "zzz-stop" && !decisions[0].Start,
                    "同优先级应停止优先", decisions.Count == 1 ? decisions[0].Describe() : "");
            }
        }

        private static void AutoStopGuard(SelfTestReport r)
        {
            var app = App("demo", allowAutoStop: false);
            using (var rig = new Rig(Config(Narrow("work", "demo", "08:00", "09:00", DesiredState.Running, 50, ExitPolicy.Stop)), app))
            {
                rig.At(8, 10);
                rig.Engine.Tick();
                rig.At(9, 30);
                var results = rig.Engine.Tick();
                Check(r, rig.Count("stop:") == 0, "未允许自动停止时不应执行停止");
                Check(r, results.Any(x => x.Skipped), "应返回跳过结果");
                Check(r, rig.Actions.Running.Contains("demo"), "应用应仍在运行");
            }

            var stopOnly = App("demo");
            stopOnly.Automation.AllowAutoStop = true;
            using (var rig = new Rig(Config(WindowRule("stop-rule", "demo", DesiredState.Stopped)), stopOnly))
            {
                rig.At(10, 0);
                var results = rig.Engine.Tick();
                Check(r, rig.Count("stop:") == 0, "未运行时停止不应执行");
                Check(r, results.Count == 0, "未运行时停止应是静默空操作", results.Count.ToString());
            }
        }

        private static void ManualOverride(SelfTestReport r)
        {
            var app = App("demo");
            using (var rig = new Rig(Config(Narrow("work", "demo", "08:00", "09:00", DesiredState.Running, 50, ExitPolicy.Stop)), app))
            {
                rig.At(8, 10);
                rig.Engine.Tick();
                rig.Engine.NoteManual("demo", true);
                rig.Actions.Running.Remove("demo");

                // Still inside the window, so automation wants to start again; the manual stop wins
                // for the override window and the decision is reported as skipped.
                rig.At(8, 20);
                var blocked = rig.Engine.Tick();
                Check(r, rig.Count("start:") == 1, "冷却期内不应重新启动", "实际 " + rig.Count("start:"));
                Check(r, blocked.Any(x => x.Skipped), "冷却期内应返回跳过");

                rig.At(9, 30);
                rig.Engine.Tick();
                Check(r, rig.Count("stop:") == 0, "手动停止后离开窗口不应再执行停止");

                rig.Engine.ClearOverride("demo");
                rig.At(8, 30);
                rig.Engine.Tick();
                Check(r, rig.Count("start:") == 2, "清除覆盖后应重新启动", "实际 " + rig.Count("start:"));
            }
        }

        private static void IdleTrigger(SelfTestReport r)
        {
            var rule = new AutomationRule
            {
                Id = "idle-start",
                Name = "idle",
                When = new RuleWhen { Kind = TriggerKind.Idle, AfterMinutes = 10 },
                Then = new RuleThen { Targets = new List<string> { "demo" }, Desired = DesiredState.Running },
                Guards = new RuleGuards { GraceSeconds = 0, ConfirmSeconds = 0 }
            };
            using (var rig = new Rig(Config(rule), App("demo")))
            {
                rig.Idle.Value = TimeSpan.FromMinutes(3);
                rig.Engine.Tick();
                Check(r, rig.Count("start:") == 0, "未达到闲置阈值不应启动");

                rig.Idle.Value = TimeSpan.FromMinutes(12);
                rig.Engine.Tick();
                Check(r, rig.Count("start:") == 1, "达到阈值应启动一次", "实际 " + rig.Count("start:"));

                rig.Engine.Tick();
                Check(r, rig.Count("start:") == 1, "持续闲置不应重复启动");
            }
        }

        private static void ProcessTrigger(SelfTestReport r)
        {
            var rule = new AutomationRule
            {
                Id = "obs-start",
                Name = "obs",
                When = new RuleWhen { Kind = TriggerKind.Process, Image = "obs64", Appear = true },
                Then = new RuleThen { Targets = new List<string> { "demo" }, Desired = DesiredState.Running },
                Guards = new RuleGuards { GraceSeconds = 0, ConfirmSeconds = 0 }
            };
            using (var rig = new Rig(Config(rule), App("demo")))
            {
                rig.Engine.Tick();
                Check(r, rig.Count("start:") == 0, "进程未出现不应启动");

                rig.Process.Set.Add("obs64.exe");
                rig.Engine.Tick();
                Check(r, rig.Count("start:") == 1, "进程出现应启动一次", "实际 " + rig.Count("start:"));

                rig.Engine.Tick();
                Check(r, rig.Count("start:") == 1, "进程仍在不应重复启动");
                Check(r, AutomationEngine.ImagesMatch(rig.Process.Set, "obs64"), "部分名应匹配");
                Check(r, !AutomationEngine.ImagesMatch(rig.Process.Set, "chrome"), "不相关进程不应匹配");
            }
        }

        private static void ClockOnce(SelfTestReport r)
        {
            var rule = new AutomationRule
            {
                Id = "daily-report",
                Name = "daily",
                When = new RuleWhen { Kind = TriggerKind.Clock, Days = "*", At = "08:00" },
                Then = new RuleThen { Targets = new List<string> { "demo" }, Desired = DesiredState.Running, Action = RuleActionKind.Run },
                Guards = new RuleGuards { GraceSeconds = 0, ConfirmSeconds = 0 }
            };
            using (var rig = new Rig(Config(rule), App("demo")))
            {
                rig.At(7, 0);
                rig.Engine.Tick();
                Check(r, rig.Count("run:") == 0, "未到时刻不应执行");

                rig.At(8, 0, 5);
                rig.Engine.Tick();
                Check(r, rig.Count("run:") == 1, "到点应执行一次", "实际 " + rig.Count("run:"));

                rig.At(8, 0, 30);
                rig.Engine.Tick();
                Check(r, rig.Count("run:") == 1, "同一时刻不应重复执行");

                rig.Actions.Running.Remove("demo");
                rig.NextDay(8, 0, 5);
                rig.Engine.Tick();
                Check(r, rig.Count("run:") == 2, "次日同一时刻应再次执行", "实际 " + rig.Count("run:"));
            }
        }

        private static void BackoffAndSuspend(SelfTestReport r)
        {
            var rule = WindowRule("flaky", "demo");
            rule.Limits = new RuleLimits { MaxFailures = 2, BackoffSeconds = 5 };
            var app = App("demo");
            using (var rig = new Rig(Config(rule), app))
            {
                rig.Actions.FailNext = true;
                rig.At(10, 0);
                var first = rig.Engine.Tick();
                Check(r, first.Any(x => !x.Ok), "首次执行应失败");

                var second = rig.Engine.Tick();
                Check(r, second.Any(x => x.Skipped && x.Detail.Contains("退避")), "退避期内应跳过",
                    second.Count > 0 ? second[0].Detail : "无结果");
                Check(r, rig.Count("start:") == 1, "退避期内不应再执行");

                rig.Clock.Value = rig.Clock.Value.AddSeconds(6);
                var third = rig.Engine.Tick();
                Check(r, third.Any(x => !x.Ok), "退避结束后应再次尝试");
                Check(r, rig.Engine.IsSuspended("flaky"), "连续失败达到上限应暂停规则");

                var fourth = rig.Engine.Tick();
                Check(r, fourth.Count == 0, "已暂停的规则不再产生动作", fourth.Count.ToString());
            }
        }

        private static void StopCountdown(SelfTestReport r)
        {
            var app = App("demo");
            var rule = Narrow("short-window", "demo", "08:00", "09:00", DesiredState.Running, 50, ExitPolicy.Stop);
            rule.Guards.ConfirmSeconds = -1; // fall back to the engine default
            using (var rig = new Rig(Config(rule), app))
            {
                rig.At(8, 10);
                rig.Engine.Tick();

                rig.At(9, 30);
                rig.Engine.Interactive = true;
                rig.Engine.StopCountdownSeconds = 3;
                var task = System.Threading.Tasks.Task.Run(() => rig.Engine.Tick());

                bool seen = false;
                for (int i = 0; i < 40 && !seen; i++)
                {
                    seen = rig.Engine.HasPendingStop("demo");
                    if (!seen) System.Threading.Thread.Sleep(50);
                }
                Check(r, seen, "停止前应进入倒计时");
                Check(r, rig.Engine.CancelPendingStop("demo"), "倒计时应可取消");
                task.Wait(6000);

                Check(r, !rig.Actions.Running.Contains("demo") == false, "取消后应用应仍在运行");
                Check(r, rig.Count("stop:") == 0, "取消后不应执行停止");

                rig.Engine.Interactive = false;
                rig.At(9, 31);
                rig.Engine.Tick();
                Check(r, rig.Count("stop:") == 1, "非交互模式应立即停止", "实际 " + rig.Count("stop:"));
            }
        }

        private static void SceneRun(SelfTestReport r)
        {
            var config = Config();
            config.Scenes.Add(new AutomationScene
            {
                Id = "morning",
                Name = "早上",
                Order = 10,
                Targets = new List<SceneTarget>
                {
                    new SceneTarget { Target = "alpha", Desired = DesiredState.Running },
                    new SceneTarget { Target = "beta", Desired = DesiredState.Running }
                }
            });
            using (var rig = new Rig(config, App("alpha"), App("beta")))
            {
                var results = rig.Engine.ExecuteScene("morning");
                Check(r, results.Count == 2 && results.All(x => x.Ok), "场景应逐个执行成功",
                    string.Join(";", results.Select(x => x.TargetId + "=" + x.Ok)));
                Check(r, rig.Actions.Running.Contains("alpha") && rig.Actions.Running.Contains("beta"), "场景目标都应运行");
                Check(r, rig.Engine.StartedBy.ContainsKey("alpha") &&
                    rig.Engine.StartedBy["alpha"].StartsWith("scene:", StringComparison.Ordinal), "场景启动归属应记录");
            }
        }

        private static void BootRules(SelfTestReport r)
        {
            var rule = new AutomationRule
            {
                Id = "boot-start",
                Name = "boot",
                When = new RuleWhen { Kind = TriggerKind.HubStart },
                Then = new RuleThen { Targets = new List<string> { "demo" }, Desired = DesiredState.Running },
                Guards = new RuleGuards { GraceSeconds = 0, ConfirmSeconds = 0 }
            };
            var config = Config(rule);
            config.BootMarker = "";
            config.BootRulesRan = false;
            using (var rig = new Rig(config, App("demo")))
            {
                Check(r, rig.Engine.ShouldRunBootRules(), "首次启动应执行开机规则");
                var results = rig.Engine.RunBootRules();
                Check(r, results.Count == 1 && rig.Count("start:") == 1, "开机规则应启动目标");

                rig.Engine.Config.BootMarker = AutomationBoot.Id;
                rig.Engine.Config.BootRulesRan = true;
                Check(r, !rig.Engine.ShouldRunBootRules(), "同一盘的标记存在时不再执行");
            }
        }

        private static void SnapshotAndPause(SelfTestReport r)
        {
            var app = App("demo");
            using (var rig = new Rig(Config(Narrow("work", "demo", "08:00", "09:00")), app))
            {
                rig.At(8, 10);
                rig.Engine.Tick();
                var snapshot = rig.Engine.Snapshot();
                Check(r, snapshot.RuleCount == 1, "快照应包含规则数");
                Check(r, snapshot.Rules.Count == 1 && snapshot.Rules[0].LastResult.Contains("成功"), "快照应包含最近结果");
                Check(r, snapshot.Rules[0].NextText.Length > 0, "窗口规则应有下次时间");

                rig.Engine.Pause(TimeSpan.FromMinutes(30));
                rig.At(8, 20);
                rig.Actions.Running.Remove("demo");
                var results = rig.Engine.Tick();
                Check(r, results.Count == 0, "暂停期间不应执行");
                snapshot = rig.Engine.Snapshot();
                Check(r, snapshot.PausedText.Length > 0 && snapshot.PausedUntil.HasValue, "暂停状态应可见");

                rig.Engine.Resume();
                snapshot = rig.Engine.Snapshot();
                Check(r, !snapshot.PausedUntil.HasValue, "恢复后应清除暂停");
            }
        }

        private static void ConfigRepair(SelfTestReport r)
        {
            var dir = TempDir();
            try
            {
                // A startup list that resolves to no installed app must not produce a hollow rule.
                var empty = AutomationStore.Seed(Apps(), new[] { "ghost" });
                Eq(r, empty.Rules.Count, 0, "没有可用启动项时不应生成空规则");

                // Earlier builds wrote such a hollow rule; loading heals exactly that shape.
                var path = Path.Combine(dir, AutomationStore.FileName);
                var legacy = new AutomationConfig();
                legacy.Rules.Add(new AutomationRule
                {
                    Id = "startup-apps",
                    Name = "legacy",
                    Enabled = false,
                    When = new RuleWhen { Kind = TriggerKind.HubStart },
                    Then = new RuleThen { Desired = DesiredState.Running }
                });
                AutomationStore.Save(path, legacy);

                List<AutomationIssue> issues;
                bool created;
                var loaded = AutomationStore.Load(path, Apps(), new string[0], out issues, out created);
                Check(r, !created, "已存在的配置不应视为新建");
                Eq(r, loaded.Rules.Count, 0, "空目标种子规则应被自动移除");
                Check(r, File.ReadAllText(path, Encoding.UTF8).IndexOf("startup-apps", StringComparison.Ordinal) < 0,
                    "修复结果应写回磁盘");
                Check(r, !AutomationStore.HasErrors(issues), "修复后不应残留错误", AutomationStore.DescribeIssues(issues, 3));

                // HasErrors only trips on error severity.
                Check(r, AutomationStore.HasErrors(new[] { new AutomationIssue(IssueSeverity.Error, "x", "e") }),
                    "存在错误时应拒绝执行");
                Check(r, !AutomationStore.HasErrors(new[] { new AutomationIssue(IssueSeverity.Warning, "x", "w") }),
                    "仅警告不影响执行");
                Check(r, !AutomationStore.HasErrors(null), "空问题表不阻塞");

                // A non-Latin rule name has no ASCII letters; ids must stay valid, distinct and stable
                // instead of collapsing to the generic "app" slug.
                var cnId = AutomationRules.NewId("午休 场景", new List<AutomationRule>());
                Check(r, cnId.StartsWith("rule-", StringComparison.Ordinal), "非拉丁规则名应得到 rule- 前缀 id", cnId);
                Check(r, AutomationRules.IsValidId(cnId), "生成 id 必须通过 id 校验", cnId);
                Eq(r, AutomationRules.NewId("午休 场景", new List<AutomationRule>()), cnId, "同一名称应得到稳定 id");
                Eq(r, AutomationRules.NewId("app", new List<AutomationRule>()), "app", "名称本身就是 app 时保留可读 id");
                var cnScene = AutomationRules.NewSceneId("回家模式", new List<AutomationScene>());
                Check(r, cnScene.StartsWith("scene-", StringComparison.Ordinal), "非拉丁场景名应得到 scene- 前缀 id", cnScene);

                // Scene validation is shared by the CLI and the editor.
                var sceneIssues = new List<AutomationIssue>();
                AutomationStore.ValidateScene(new AutomationScene
                {
                    Name = "s",
                    Targets = { new SceneTarget { Target = "missing" } }
                }, "scenes", Apps(), sceneIssues);
                Check(r, sceneIssues.Exists(i => i.Severity == IssueSeverity.Error && i.Message.Contains("未知应用")),
                    "场景未知应用应报错");

                sceneIssues.Clear();
                AutomationStore.ValidateScene(new AutomationScene { Name = "s" }, "scenes", Apps(), sceneIssues);
                Check(r, sceneIssues.Exists(i => i.Severity == IssueSeverity.Error), "空场景应报错");
            }
            finally
            {
                Cleanup(dir);
            }
        }

        private static void ImageMatching(SelfTestReport r)
        {
            var images = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "code.exe", "obs64.exe", "notepad.exe" };
            Check(r, AutomationEngine.ImagesMatch(images, "code.exe"), "完整名匹配");
            Check(r, AutomationEngine.ImagesMatch(images, "code"), "省略扩展名匹配");
            Check(r, AutomationEngine.ImagesMatch(images, "obs"), "部分名匹配");
            Check(r, !AutomationEngine.ImagesMatch(images, "ob"), "过短片段不匹配");
            Check(r, !AutomationEngine.ImagesMatch(null, "code"), "空集合不匹配");
        }

        // ------------------------------------------------------------- temp

        private static string TempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "lh-automation-selftest", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void Cleanup(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception) { }
        }
    }
}
