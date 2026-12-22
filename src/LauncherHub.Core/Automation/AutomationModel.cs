#nullable disable
#pragma warning disable CA1805
using LauncherHub.Core.Manifests;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace LauncherHub.Core
{
    /// <summary>How a rule gets its trigger. Each kind has exactly one clock/time meaning.</summary>
    public enum TriggerKind
    {
        Window,   // keep desired state inside a time window, react on exit
        Clock,    // run one action at a time of day (edge, not state)
        Manual,   // only runs when a scene or the CLI asks for it
        Process,  // state follows "process image is running" (edge in/out)
        Idle,     // state follows "user has been idle for N minutes"
        HubStart  // runs once when the engine starts for the current boot
    }

    public enum DesiredState { None, Running, Stopped }

    public enum RuleActionKind { None, Start, Stop, Restart, Run }

    public enum ExitPolicy { Leave, Stop }

    public enum IssueSeverity { Error, Warning }

    public sealed class AutomationIssue
    {
        public IssueSeverity Severity;
        public string Path;
        public string Message;

        public AutomationIssue() { }
        public AutomationIssue(IssueSeverity severity, string path, string message)
        {
            Severity = severity;
            Path = path;
            Message = message;
        }

        public override string ToString()
        {
            return (Severity == IssueSeverity.Error ? "error" : "warn") + " " + Path + ": " + Message;
        }
    }

    /// <summary>Trigger payload. Only the fields that belong to Kind are read; the rest stay null.</summary>
    public sealed class RuleWhen
    {
        public TriggerKind Kind = TriggerKind.Window;
        public string Days = "*";       // "*", "weekdays", "weekend", "mon,wed,fri", "1,3,5"
        public string Start = "";       // "08:00"  (window)
        public string End = "";         // "18:00"  (window; may be before Start = crosses midnight)
        public string At = "";          // "18:30"  (clock)
        public int AfterMinutes = 10;   // idle: how long the user has been idle
        public string Image = "";       // process: image name, full or partial ("obs64")
        public bool Appear = true;      // process: true = on process appearing, false = disappearing
        public string Scene = "";       // manual: scene id this rule belongs to (optional)

        public RuleWhen Clone()
        {
            return (RuleWhen)MemberwiseClone();
        }

        public Dictionary<string, object> ToMap()
        {
            var m = new Dictionary<string, object>();
            m["kind"] = TriggerKindText(Kind);
            switch (Kind)
            {
                case TriggerKind.Window:
                    m["days"] = Days ?? "*";
                    m["start"] = Start;
                    m["end"] = End;
                    break;
                case TriggerKind.Clock:
                    m["days"] = Days ?? "*";
                    m["at"] = At;
                    break;
                case TriggerKind.Idle:
                    m["afterMinutes"] = AfterMinutes;
                    break;
                case TriggerKind.Process:
                    m["image"] = Image;
                    m["appear"] = Appear;
                    break;
                case TriggerKind.Manual:
                    if (!string.IsNullOrEmpty(Scene)) m["scene"] = Scene;
                    break;
            }
            return m;
        }

        public static RuleWhen FromMap(Dictionary<string, object> d)
        {
            var w = new RuleWhen();
            if (d == null) return w;
            w.Kind = ParseTriggerKind(Json.Str(d, "kind", "window"));
            w.Days = Json.Str(d, "days", "*");
            w.Start = Json.Str(d, "start");
            w.End = Json.Str(d, "end");
            w.At = Json.Str(d, "at");
            w.AfterMinutes = Json.Int(d, "afterMinutes", 10);
            w.Image = Json.Str(d, "image");
            w.Appear = Json.Bool(d, "appear", true);
            w.Scene = Json.Str(d, "scene");
            return w;
        }

        public static string TriggerKindText(TriggerKind kind)
        {
            switch (kind)
            {
                case TriggerKind.Clock: return "clock";
                case TriggerKind.Manual: return "manual";
                case TriggerKind.Process: return "process";
                case TriggerKind.Idle: return "idle";
                case TriggerKind.HubStart: return "hub-start";
                default: return "window";
            }
        }

        public static TriggerKind ParseTriggerKind(string text)
        {
            switch ((text ?? "").Trim().ToLowerInvariant())
            {
                case "clock": case "time": case "at": return TriggerKind.Clock;
                case "manual": case "scene": return TriggerKind.Manual;
                case "process": case "app": return TriggerKind.Process;
                case "idle": return TriggerKind.Idle;
                case "hub-start": case "hubstart": case "startup": case "boot": return TriggerKind.HubStart;
                default: return TriggerKind.Window;
            }
        }

        public string Describe()
        {
            switch (Kind)
            {
                case TriggerKind.Window:
                    return "时间段 " + (Days ?? "*") + " " + Start + "-" + End;
                case TriggerKind.Clock:
                    return "时刻 " + (Days ?? "*") + " " + At;
                case TriggerKind.Process:
                    return "进程 " + (Appear ? "出现 " : "消失 ") + Image;
                case TriggerKind.Idle:
                    return "闲置 " + AfterMinutes + " 分钟";
                case TriggerKind.Manual:
                    return string.IsNullOrEmpty(Scene) ? "手动" : "场景 " + Scene;
                default:
                    return "启动时";
            }
        }
    }

    /// <summary>What the rule wants. Convergent triggers use Desired; edge triggers use Action.</summary>
    public sealed class RuleThen
    {
        public List<string> Targets = new List<string>();
        public DesiredState Desired = DesiredState.None;
        public RuleActionKind Action = RuleActionKind.None;

        public Dictionary<string, object> ToMap()
        {
            var m = new Dictionary<string, object>();
            m["targets"] = new List<object>(Targets.ToArray());
            if (Desired != DesiredState.None) m["desired"] = DesiredStateText(Desired);
            if (Action != RuleActionKind.None) m["action"] = ActionText(Action);
            return m;
        }

        public static RuleThen FromMap(Dictionary<string, object> d)
        {
            var t = new RuleThen();
            if (d == null) return t;
            t.Targets = Json.StrList(d, "targets");
            if (t.Targets.Count == 0)
            {
                var single = Json.Str(d, "target");
                if (!string.IsNullOrEmpty(single)) t.Targets.Add(single);
            }
            t.Desired = ParseDesired(Json.Str(d, "desired"));
            t.Action = ParseAction(Json.Str(d, "action"));
            return t;
        }

        public static string DesiredStateText(DesiredState s)
        {
            switch (s)
            {
                case DesiredState.Running: return "running";
                case DesiredState.Stopped: return "stopped";
                default: return "";
            }
        }

        public static DesiredState ParseDesired(string text)
        {
            switch ((text ?? "").Trim().ToLowerInvariant())
            {
                case "running": case "run": case "start": case "up": return DesiredState.Running;
                case "stopped": case "stop": case "down": return DesiredState.Stopped;
                default: return DesiredState.None;
            }
        }

        public static string ActionText(RuleActionKind a)
        {
            switch (a)
            {
                case RuleActionKind.Start: return "start";
                case RuleActionKind.Stop: return "stop";
                case RuleActionKind.Restart: return "restart";
                case RuleActionKind.Run: return "run";
                default: return "";
            }
        }

        public static RuleActionKind ParseAction(string text)
        {
            switch ((text ?? "").Trim().ToLowerInvariant())
            {
                case "start": return RuleActionKind.Start;
                case "stop": return RuleActionKind.Stop;
                case "restart": return RuleActionKind.Restart;
                case "run": case "exec": case "command": return RuleActionKind.Run;
                default: return RuleActionKind.None;
            }
        }

        public string Describe()
        {
            var names = Targets.Count == 0 ? "(无目标)" : string.Join(", ", Targets.ToArray());
            var what = Desired != DesiredState.None
                ? (Desired == DesiredState.Running ? "启动" : "停止")
                : (Action != RuleActionKind.None ? ActionText(Action) : "不变");
            return what + " " + names;
        }
    }

    public sealed class RuleGuards
    {
        public int GraceSeconds = 0;                 // wait after the trigger before acting
        public int ConfirmSeconds = -1;              // -1 = use manifest/default, 0 = no countdown
        public string OnlyIfStartedBy = "automation"; // "automation" | "any"
        public int OnlyIfIdleMinutes = 0;            // extra guard: skip while the user is active

        public RuleGuards Clone() { return (RuleGuards)MemberwiseClone(); }

        public Dictionary<string, object> ToMap()
        {
            var m = new Dictionary<string, object>();
            if (GraceSeconds > 0) m["graceSeconds"] = GraceSeconds;
            if (ConfirmSeconds >= 0) m["confirmSeconds"] = ConfirmSeconds;
            if (!string.Equals(OnlyIfStartedBy, "automation", StringComparison.OrdinalIgnoreCase)) m["onlyIfStartedBy"] = OnlyIfStartedBy;
            if (OnlyIfIdleMinutes > 0) m["onlyIfIdleMinutes"] = OnlyIfIdleMinutes;
            return m;
        }

        public static RuleGuards FromMap(Dictionary<string, object> d)
        {
            var g = new RuleGuards();
            if (d == null) return g;
            g.GraceSeconds = Json.Int(d, "graceSeconds", 0);
            g.ConfirmSeconds = Json.Int(d, "confirmSeconds", -1);
            var owner = Json.Str(d, "onlyIfStartedBy", "automation");
            g.OnlyIfStartedBy = string.Equals(owner, "any", StringComparison.OrdinalIgnoreCase) ? "any" : "automation";
            g.OnlyIfIdleMinutes = Json.Int(d, "onlyIfIdleMinutes", 0);
            return g;
        }
    }

    public sealed class RuleLimits
    {
        public int MaxFailures = 3;
        public int BackoffSeconds = 30;

        public Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object> { { "maxFailures", MaxFailures }, { "backoffSeconds", BackoffSeconds } };
        }

        public static RuleLimits FromMap(Dictionary<string, object> d)
        {
            var l = new RuleLimits();
            if (d == null) return l;
            l.MaxFailures = Math.Max(1, Json.Int(d, "maxFailures", 3));
            l.BackoffSeconds = Math.Max(5, Json.Int(d, "backoffSeconds", 30));
            return l;
        }
    }

    public sealed class AutomationRule
    {
        public string Id = "";
        public string Name = "";
        public bool Enabled = true;
        public int Priority = 50;
        public RuleWhen When = new RuleWhen();
        public RuleThen Then = new RuleThen();
        public ExitPolicy OnExit = ExitPolicy.Leave;
        public RuleGuards Guards = new RuleGuards();
        public RuleLimits Limits = new RuleLimits();

        public AutomationRule Clone()
        {
            var r = (AutomationRule)MemberwiseClone();
            r.When = When.Clone();
            r.Guards = Guards.Clone();
            var t = new RuleThen();
            t.Targets = new List<string>(Then.Targets);
            t.Desired = Then.Desired;
            t.Action = Then.Action;
            r.Then = t;
            return r;
        }

        public Dictionary<string, object> ToMap()
        {
            var m = new Dictionary<string, object>();
            m["id"] = Id;
            m["name"] = Name;
            m["enabled"] = Enabled;
            m["priority"] = Priority;
            m["when"] = When.ToMap();
            m["then"] = Then.ToMap();
            m["onExit"] = OnExit == ExitPolicy.Stop ? "stop" : "leave";
            m["guards"] = Guards.ToMap();
            m["limits"] = Limits.ToMap();
            return m;
        }

        public static AutomationRule FromMap(Dictionary<string, object> d)
        {
            var r = new AutomationRule();
            if (d == null) return r;
            r.Id = Json.Str(d, "id");
            r.Name = Json.Str(d, "name", r.Id);
            r.Enabled = Json.Bool(d, "enabled", true);
            r.Priority = Json.Int(d, "priority", 50);
            r.When = RuleWhen.FromMap(Json.Obj(d, "when"));
            r.Then = RuleThen.FromMap(Json.Obj(d, "then"));
            r.OnExit = string.Equals(Json.Str(d, "onExit", "leave"), "stop", StringComparison.OrdinalIgnoreCase) ? ExitPolicy.Stop : ExitPolicy.Leave;
            r.Guards = RuleGuards.FromMap(Json.Obj(d, "guards"));
            r.Limits = RuleLimits.FromMap(Json.Obj(d, "limits"));
            return r;
        }
    }

    public sealed class SceneTarget
    {
        public string Target = "";
        public DesiredState Desired = DesiredState.Running;

        public Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object> { { "target", Target }, { "desired", RuleThen.DesiredStateText(Desired) } };
        }

        public static SceneTarget FromMap(Dictionary<string, object> d)
        {
            var t = new SceneTarget();
            if (d == null) return t;
            t.Target = Json.Str(d, "target");
            t.Desired = RuleThen.ParseDesired(Json.Str(d, "desired"));
            if (t.Desired == DesiredState.None) t.Desired = DesiredState.Running;
            return t;
        }
    }

    public sealed class AutomationScene
    {
        public string Id = "";
        public string Name = "";
        public bool Enabled = true;
        public int Order = 100;
        public List<SceneTarget> Targets = new List<SceneTarget>();

        public Dictionary<string, object> ToMap()
        {
            var list = new List<object>();
            foreach (var t in Targets) list.Add(t.ToMap());
            var m = new Dictionary<string, object>();
            m["id"] = Id;
            m["name"] = Name;
            m["enabled"] = Enabled;
            m["order"] = Order;
            m["targets"] = list;
            return m;
        }

        public static AutomationScene FromMap(Dictionary<string, object> d)
        {
            var s = new AutomationScene();
            if (d == null) return s;
            s.Id = Json.Str(d, "id");
            s.Name = Json.Str(d, "name", s.Id);
            s.Enabled = Json.Bool(d, "enabled", true);
            s.Order = Json.Int(d, "order", 100);
            var list = Json.Items(d, "targets");
            if (list != null)
            {
                foreach (var item in list)
                {
                    var map = item as Dictionary<string, object>;
                    if (map == null) continue;
                    s.Targets.Add(SceneTarget.FromMap(map));
                }
            }
            return s;
        }
    }

    public sealed class AutomationConfig
    {
        public const string SchemaId = "launcher-hub/automation/v1";

        public string Schema = SchemaId;
        public bool Enabled = true;
        public DateTime? PausedUntil;
        public List<AutomationRule> Rules = new List<AutomationRule>();
        public List<AutomationScene> Scenes = new List<AutomationScene>();
        public bool BootRulesRan;                 // written back after hub-start rules run for this boot
        public string BootMarker = "";             // boot identity the BootRulesRan flag belongs to

        public Dictionary<string, object> ToMap()
        {
            var rules = new List<object>();
            foreach (var r in Rules) rules.Add(r.ToMap());
            var scenes = new List<object>();
            foreach (var s in Scenes) scenes.Add(s.ToMap());
            var m = new Dictionary<string, object>();
            m["schema"] = SchemaId;
            m["enabled"] = Enabled;
            m["pausedUntil"] = PausedUntil.HasValue ? PausedUntil.Value.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) : null;
            m["rules"] = rules;
            m["scenes"] = scenes;
            if (BootRulesRan) m["bootRulesRan"] = true;
            if (!string.IsNullOrEmpty(BootMarker)) m["bootMarker"] = BootMarker;
            return m;
        }

        public static AutomationConfig FromMap(Dictionary<string, object> d)
        {
            var c = new AutomationConfig();
            if (d == null) return c;
            c.Enabled = Json.Bool(d, "enabled", true);
            var paused = Json.Str(d, "pausedUntil");
            DateTime parsed;
            if (!string.IsNullOrEmpty(paused) && DateTime.TryParse(paused, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                c.PausedUntil = parsed;
            var rules = Json.Items(d, "rules");
            if (rules != null)
            {
                foreach (var item in rules)
                {
                    var map = item as Dictionary<string, object>;
                    if (map != null) c.Rules.Add(AutomationRule.FromMap(map));
                }
            }
            var scenes = Json.Items(d, "scenes");
            if (scenes != null)
            {
                foreach (var item in scenes)
                {
                    var map = item as Dictionary<string, object>;
                    if (map != null) c.Scenes.Add(AutomationScene.FromMap(map));
                }
            }
            c.BootRulesRan = Json.Bool(d, "bootRulesRan", false);
            c.BootMarker = Json.Str(d, "bootMarker");
            return c;
        }

        public AutomationRule FindRule(string id)
        {
            foreach (var r in Rules)
                if (string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)) return r;
            return null;
        }

        public AutomationScene FindScene(string id)
        {
            foreach (var s in Scenes)
                if (string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }

        public bool IsPaused(DateTime now)
        {
            return PausedUntil.HasValue && PausedUntil.Value > now;
        }
    }

    /// <summary>Validation and small id helpers, kept away from the engine so the editor can reuse them.</summary>
    public static class AutomationRules
    {
        public static bool IsValidId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
            if (!char.IsLetterOrDigit(id[0]) || !(id[0] >= 'a' && id[0] <= 'z' || id[0] >= '0' && id[0] <= '9')) return false;
            foreach (char c in id)
            {
                var ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-';
                if (!ok) return false;
            }
            return true;
        }

        public static string NewId(string name, IEnumerable<AutomationRule> existing)
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in existing) taken.Add(r.Id);
            return Unique(BaseId(name, "rule"), taken);
        }

        public static string NewSceneId(string name, IEnumerable<AutomationScene> existing)
        {
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in existing) taken.Add(s.Id);
            return Unique(BaseId(name, "scene"), taken);
        }

        /// <summary>
        /// Latin-only names slug directly; a non-Latin name (the common case here) has no ASCII
        /// letters, so it would otherwise collapse to the generic "app". It gets a stable
        /// prefix+hash instead, which keeps ids readable, unique and independent of file order.
        /// </summary>
        private static string BaseId(string name, string prefix)
        {
            var slug = IdRules.Slug(name);
            if (slug != "app") return slug;

            var trimmed = (name ?? "").Trim().ToLowerInvariant();
            if (trimmed == "app") return slug;   // genuinely called "app": keep the readable id

            uint hash = 2166136261;
            foreach (var c in trimmed) { hash ^= c; hash *= 16777619; }
            return prefix + "-" + hash.ToString("x4");
        }

        private static string Unique(string baseId, HashSet<string> taken)
        {
            if (!taken.Contains(baseId)) return baseId;
            for (int i = 2; i < 1000; i++)
            {
                var candidate = baseId + "-" + i;
                if (!taken.Contains(candidate)) return candidate;
            }
            return baseId + "-" + DateTime.Now.Ticks.ToString("x");
        }

        /// <summary>Human summary used by the list view, the tray menu and the CLI table.</summary>
        public static string Summarize(AutomationRule rule)
        {
            if (rule == null) return "";
            switch (rule.When.Kind)
            {
                case TriggerKind.Window:
                    return RuleSchedule.DescribeDays(rule.When.Days) + " " + rule.When.Start + " → " + rule.When.End;
                case TriggerKind.Clock:
                    return RuleSchedule.DescribeDays(rule.When.Days) + " " + rule.When.At;
                case TriggerKind.Process:
                    return (rule.When.Appear ? "进程出现 " : "进程消失 ") + rule.When.Image;
                case TriggerKind.Idle:
                    return "闲置 " + rule.When.AfterMinutes + " 分钟后";
                case TriggerKind.Manual:
                    return string.IsNullOrEmpty(rule.When.Scene) ? "仅手动" : "场景 " + rule.When.Scene;
                default:
                    return "启动时";
            }
        }
    }
}
