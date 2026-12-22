using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.App
{
    /// <summary>
    /// Data and behavior layer for the automation page. Holds no UI state so the page,
    /// the CLI and tests all speak to the same configuration file through one API.
    /// </summary>
    internal sealed class AutomationHost
    {
        private readonly ManifestStore _store;
        private readonly HubSettings _settings;
        private readonly string _path;
        private readonly string _settingsPath;
        private DateTime _configStamp = DateTime.MinValue;
        private List<AutomationIssue> _issues = new List<AutomationIssue>();

        // Display helpers ask for app names once per rule/target. Reloading every manifest
        // for each of those lookups is measurable on a one-second refresh, so the table
        // lives for two seconds (and is cheap to rebuild when it expires).
        private readonly object _appsGate = new object();
        private Dictionary<string, AppManifest> _appsCache;
        private DateTime _appsAt = DateTime.MinValue;

        private readonly object _eventsGate = new object();
        private List<AutomationEventRow> _eventsCache;
        private DateTime _eventsStamp = DateTime.MinValue;
        private long _eventsLength = -1;

        public AutomationHost(ManifestStore store, HubSettings settings, string settingsPath)
        {
            _store = store;
            _settings = settings;
            _path = AutomationStore.PathFor(settingsPath);
            _settingsPath = settingsPath;
            Reload();
        }

        public AutomationConfig Config { get; private set; }
        public IList<AutomationIssue> Issues { get { return _issues; } }
        public bool SeedCreated { get; private set; }
        public string ConfigPath { get { return _path; } }

        /// <summary>
        /// App table for names and validation. Cached for two seconds because the page asks
        /// for it several times per repaint; callers must treat it as read-only.
        /// </summary>
        public Dictionary<string, AppManifest> Apps
        {
            get
            {
                lock (_appsGate)
                {
                    if (_appsCache != null && (DateTime.UtcNow - _appsAt).TotalSeconds < 2)
                        return _appsCache;
                }

                var map = new Dictionary<string, AppManifest>(StringComparer.OrdinalIgnoreCase);
                foreach (var result in _store.LoadAll())
                    if (result.App != null && !result.Fatal) map[result.App.Id] = result.App;

                lock (_appsGate)
                {
                    _appsCache = map;
                    _appsAt = DateTime.UtcNow;
                }
                return map;
            }
        }

        public string AppName(string id)
        {
            AppManifest app;
            return Apps.TryGetValue(id, out app) && !string.IsNullOrEmpty(app.Name) ? app.Name : id;
        }

        // ------------------------------------------------------------- config

        public bool Reload()
        {
            try
            {
                var apps = Apps;
                bool created;
                _configStamp = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;
                Config = AutomationStore.Load(_path, apps, StartupIds(), out _issues, out created);
                SeedCreated = created;
                return true;
            }
            catch (Exception ex)
            {
                _issues = new List<AutomationIssue> { new AutomationIssue(IssueSeverity.Error, _path, "读取失败: " + ex.Message) };
                if (Config == null) Config = new AutomationConfig();
                return false;
            }
        }

        /// <summary>Re-reads the file when another process (CLI or daemon) rewrote it.</summary>
        public bool RefreshIfChanged()
        {
            var stamp = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;
            if (stamp == _configStamp) return false;
            Reload();
            return true;
        }

        public void Save()
        {
            AutomationStore.Save(_path, Config);
            _configStamp = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;
            _issues = AutomationStore.Validate(Config, Apps);
        }

        /// <summary>Adds hub-start rules for registered startup apps that do not have one yet.</summary>
        public void ApplyStartupMigration()
        {
            if (Config.BootRulesRan) return;
            foreach (var id in StartupIds())
            {
                if (Config.Rules.Any(r => r.When.Kind == TriggerKind.HubStart &&
                                          r.Then.Targets.Any(t => string.Equals(t, id, StringComparison.OrdinalIgnoreCase))))
                    continue;
                var rule = new AutomationRule
                {
                    Id = NextId("hubstart-"),
                    Name = AppName(id) + " 开机启动",
                    Enabled = true,
                    Priority = 20,
                    When = new RuleWhen { Kind = TriggerKind.HubStart },
                    Then = new RuleThen { Targets = new List<string> { id }, Desired = DesiredState.Running },
                    OnExit = ExitPolicy.Leave,
                    Guards = new RuleGuards(),
                    Limits = new RuleLimits()
                };
                Config.Rules.Add(rule);
            }
            Config.BootRulesRan = true;
            Config.BootMarker = DateTime.Now.ToString("s");
            Save();
        }

        private List<string> StartupIds()
        {
            var list = new List<string>();
            if (_settings == null || _settings.Startup == null) return list;
            foreach (var id in _settings.Startup.StartApps)
                if (!string.IsNullOrEmpty(id) && !list.Contains(id)) list.Add(id);
            return list;
        }

        private string NextId(string prefix)
        {
            for (int i = 1; i < 100; i++)
            {
                var candidate = prefix + i.ToString(CultureInfo.InvariantCulture);
                if (!Config.Rules.Any(r => r.Id == candidate) && !Config.Scenes.Any(s => s.Id == candidate))
                    return candidate;
            }
            return prefix + DateTime.Now.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------- engine

        public AutomationStatus ReadStatus(int maxAgeSeconds = 15)
        {
            return AutomationStatus.Read(_store, maxAgeSeconds);
        }

        public bool EnsureDaemon(out string error)
        {
            error = null;
            try
            {
                if (!AutomationDaemon.EnsureRunning(_store, 5000, _settingsPath))
                {
                    error = "自动化服务未能在 5 秒内启动";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public void StopDaemon()
        {
            try { AutomationDaemon.SignalStop(_store); } catch (Exception) { }
        }

        public bool RunRule(string id, out string error)
        {
            error = null;
            try
            {
                AutomationControl.RequestRun(_store, "rule", id);
                return EnsureDaemon(out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public bool RunScene(string id, out string error)
        {
            error = null;
            try
            {
                AutomationControl.RequestRun(_store, "scene", id);
                return EnsureDaemon(out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // -------------------------------------------------------------- rules

        public bool SaveRule(AutomationRule rule, out string error)
        {
            error = null;
            if (rule == null) { error = "规则为空"; return false; }
            var issues = new List<AutomationIssue>();
            
            AutomationStore.ValidateRule(rule, _path + " rule " + rule.Id, Apps, issues);
            var errorIssue = issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error);
            if (errorIssue != null) { error = errorIssue.Message; return false; }

            var index = Config.Rules.FindIndex(r => r.Id == rule.Id);
            if (index >= 0) Config.Rules[index] = rule; else Config.Rules.Add(rule);
            Save();
            return true;
        }

        public bool DeleteRule(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            if (Config.Rules.RemoveAll(r => r.Id == id) == 0) return false;
            Save();
            return true;
        }

        public bool ToggleRule(string id)
        {
            var rule = Config.Rules.FirstOrDefault(r => r.Id == id);
            if (rule == null) return false;
            rule.Enabled = !rule.Enabled;
            Save();
            return true;
        }

        public bool MoveRule(string id, int delta)
        {
            if (delta == 0) return false;
            var index = Config.Rules.FindIndex(r => r.Id == id);
            if (index < 0) return false;
            var target = index + delta;
            if (target < 0 || target >= Config.Rules.Count) return false;
            var rule = Config.Rules[index];
            Config.Rules.RemoveAt(index);
            Config.Rules.Insert(target, rule);
            Save();
            return true;
        }

        // ------------------------------------------------------------- scenes

        public bool SaveScene(AutomationScene scene, out string error)
        {
            error = null;
            if (scene == null) { error = "场景为空"; return false; }
            
            if (string.IsNullOrEmpty(scene.Name)) { error = "场景名称不能为空"; return false; }
            if (scene.Targets.Count == 0) { error = "场景至少需要一个目标"; return false; }

            var index = Config.Scenes.FindIndex(s => s.Id == scene.Id);
            if (index >= 0) Config.Scenes[index] = scene; else Config.Scenes.Add(scene);
            Save();
            return true;
        }

        public bool DeleteScene(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            if (Config.Scenes.RemoveAll(s => s.Id == id) == 0) return false;
            Save();
            return true;
        }

        public bool ToggleScene(string id)
        {
            var scene = Config.Scenes.FirstOrDefault(s => s.Id == id);
            if (scene == null) return false;
            scene.Enabled = !scene.Enabled;
            Save();
            return true;
        }

        public bool MoveScene(string id, int delta)
        {
            if (delta == 0) return false;
            var index = Config.Scenes.FindIndex(s => s.Id == id);
            if (index < 0) return false;
            var target = index + delta;
            if (target < 0 || target >= Config.Scenes.Count) return false;
            var scene = Config.Scenes[index];
            Config.Scenes.RemoveAt(index);
            Config.Scenes.Insert(target, scene);
            Save();
            return true;
        }

        public List<string> SceneOptions()
        {
            var list = new List<string>();
            foreach (var scene in Config.Scenes)
                if (scene.Enabled) list.Add(scene.Id);
            return list;
        }

        // ------------------------------------------------------------- events

        /// <summary>
        /// Last events for the dashboard. Reads only the tail of the log (the file grows
        /// forever) and reuses the result for two seconds, including when the page repaints
        /// several times in one tick.
        /// </summary>
        public List<AutomationEventRow> TailEvents(int count)
        {
            var path = new HubAutomationLog(AutomationPaths.StateDirectory(_store)).FilePath;

            long length = -1;
            try
            {
                var info = new FileInfo(path);
                if (info.Exists) length = info.Length;
            }
            catch (Exception) { }

            lock (_eventsGate)
            {
                if (_eventsCache != null && length == _eventsLength &&
                    (DateTime.UtcNow - _eventsStamp).TotalSeconds < 2)
                    return new List<AutomationEventRow>(_eventsCache);
            }

            var rows = new List<AutomationEventRow>();
            try
            {
                int budget = Math.Max(4096, count * 512);
                string text = HubLog.TailText(path, budget);
                if (!string.IsNullOrEmpty(text))
                {
                    var lines = text.Split('\n');
                    for (int i = Math.Max(0, lines.Length - count); i < lines.Length; i++)
                    {
                        var line = lines[i].Trim('\r', ' ');
                        if (line.Length == 0) continue;
                        rows.Add(AutomationEventRow.Parse(line));
                    }
                }
            }
            catch (Exception) { }

            lock (_eventsGate)
            {
                _eventsCache = rows;
                _eventsStamp = DateTime.UtcNow;
                _eventsLength = length;
            }
            return new List<AutomationEventRow>(rows);
        }

        public void OpenLogFolder()
        {
            try
            {
                var path = new HubAutomationLog(AutomationPaths.StateDirectory(_store)).FilePath;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception) { }
        }

        // ----------------------------------------------------------- describe

        public string DescribeTrigger(RuleWhen when)
        {
            if (when == null) return "—";
            switch (when.Kind)
            {
                case TriggerKind.Window:
                    return DescribeDays(when.Days) + " " + (when.Start ?? "") + "–" + (when.End ?? "");
                case TriggerKind.Clock:
                    return DescribeDays(when.Days) + " " + (when.At ?? "");
                case TriggerKind.Process:
                    return "进程 “" + (when.Image ?? "") + "” " + (when.Appear ? "出现时" : "退出时");
                case TriggerKind.Idle:
                    return "空闲 " + when.AfterMinutes + " 分钟后";
                case TriggerKind.Manual:
                    return "手动触发";
                case TriggerKind.HubStart:
                    return "Hub 启动时";
                default:
                    return "—";
            }
        }

        private static string DescribeDays(string days)
        {
            if (string.IsNullOrEmpty(days) || days == "*") return "每天";
            if (days == "weekdays") return "工作日";
            if (days == "weekend") return "周末";
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "mon", "周一" }, { "tue", "周二" }, { "wed", "周三" }, { "thu", "周四" },
                { "fri", "周五" }, { "sat", "周六" }, { "sun", "周日" }
            };
            var parts = new List<string>();
            foreach (var token in days.Split(','))
            {
                var t = token.Trim();
                if (t.Length == 0) continue;
                string name;
                parts.Add(names.TryGetValue(t, out name) ? name : t);
            }
            return parts.Count == 0 ? "每天" : string.Join(" ", parts.ToArray());
        }

        public string DescribeAction(RuleThen then)
        {
            if (then == null) return "—";
            switch (then.Desired)
            {
                case DesiredState.Stopped: return "停止";
                case DesiredState.None: return then.Action == RuleActionKind.Run ? "执行启动命令" : "—";
                default:
                    if (then.Action == RuleActionKind.Restart) return "重启";
                    if (then.Action == RuleActionKind.Run) return "执行启动命令";
                    return "启动";
            }
        }

        public string DescribeTargets(AutomationRule rule)
        {
            if (rule == null || rule.Then == null || rule.Then.Targets.Count == 0) return "—";
            var names = new List<string>();
            foreach (var id in rule.Then.Targets) names.Add(AppName(id));
            var text = string.Join("、", names.ToArray());
            return text.Length > 30 ? text.Substring(0, 30) + "…" : text;
        }

        public string DescribeSceneTargets(AutomationScene scene)
        {
            if (scene == null || scene.Targets.Count == 0) return "—";
            var names = new List<string>();
            foreach (var target in scene.Targets) names.Add(AppName(target.Target));
            var text = string.Join("、", names.ToArray());
            return text.Length > 30 ? text.Substring(0, 30) + "…" : text;
        }

        public string NewRuleId() { return NextId("rule-"); }
        public string NewSceneId() { return NextId("scene-"); }
    }

    /// <summary>One line from <c>state\automation.log</c>, already parsed.</summary>
    internal sealed class AutomationEventRow
    {
        public DateTime At;
        public string Level = "INFO";
        public string Text = "";

        public static AutomationEventRow Parse(string line)
        {
            var row = new AutomationEventRow();
            if (string.IsNullOrEmpty(line)) return row;
            var close = line.IndexOf(']');
            if (close > 0)
            {
                var open = line.LastIndexOf('[', close);
                if (open > 0)
                {
                    row.Level = line.Substring(open + 1, close - open - 1);
                    row.Text = line.Substring(Math.Min(close + 1, line.Length)).Trim();
                    var time = line.Substring(0, open).Trim();
                    DateTime parsed;
                    if (DateTime.TryParseExact(time, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out parsed)) row.At = parsed;
                    return row;
                }
            }
            row.Text = line;
            return row;
        }
    }
}
