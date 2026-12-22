using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace LauncherHub.Core
{
    /// <summary>
    /// Reads/writes state/automation.json and validates a configuration against the installed
    /// manifests. Validation is data-only, so the editor, the CLI and the engine agree on what
    /// a valid rule is.
    /// </summary>
    internal static class AutomationStore
    {
        public const string FileName = "automation.json";

        public static string PathFor(string settingsPath)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(settingsPath));
            if (string.IsNullOrEmpty(dir)) dir = Directory.GetCurrentDirectory();
            return Path.Combine(dir, FileName);
        }

        public static AutomationConfig Load(string path, IDictionary<string, AppManifest> apps,
            IList<string> startupApps, out List<AutomationIssue> issues, out bool created)
        {
            issues = new List<AutomationIssue>();
            created = false;
            AutomationConfig config = null;
            try
            {
                if (File.Exists(path))
                {
                    var text = File.ReadAllText(path, Encoding.UTF8);
                    var map = Json.ParseObject(text);
                    config = AutomationConfig.FromMap(map);
                }
            }
            catch (Exception ex)
            {
                issues.Add(new AutomationIssue(IssueSeverity.Error, "automation.json", "读取失败: " + ex.Message));
            }

            if (config != null && RepairSeeded(config))
            {
                try { Save(path, config); }
                catch (Exception) { }
            }

            if (config == null)
            {
                config = Seed(apps, startupApps);
                created = true;
                try
                {
                    Save(path, config);
                }
                catch (Exception ex)
                {
                    issues.Add(new AutomationIssue(IssueSeverity.Warning, "automation.json", "初始配置写入失败: " + ex.Message));
                }
            }

            foreach (var issue in Validate(config, apps)) issues.Add(issue);
            return config;
        }

        /// <summary>First-run configuration: today's "start with the hub" list becomes a visible rule.</summary>
        public static AutomationConfig Seed(IDictionary<string, AppManifest> apps, IList<string> startupApps)
        {
            var config = new AutomationConfig();
            var targets = new List<string>();
            if (startupApps != null)
            {
                foreach (var id in startupApps)
                {
                    if (string.IsNullOrEmpty(id) || targets.Contains(id)) continue;
                    if (apps != null && !apps.ContainsKey(id)) continue;
                    targets.Add(id);
                }
            }
            // One-shot apps are "run once", long-running apps are "start and keep"; splitting them
            // keeps the seed warning-free (ValidateThen recommends action=run for action profiles).
            var startTargets = new List<string>();
            var runTargets = new List<string>();
            foreach (var id in targets)
            {
                AppManifest app;
                bool actionProfile = apps != null && apps.TryGetValue(id, out app) && app.EffectiveProfile == "action";
                (actionProfile ? runTargets : startTargets).Add(id);
            }

            if (startTargets.Count == 0) return config;

            config.Rules.Add(new AutomationRule
            {
                Id = "startup-apps",
                Name = "开机启动应用",
                Enabled = startTargets.Count > 0,
                Priority = 90,
                When = new RuleWhen { Kind = TriggerKind.HubStart },
                Then = new RuleThen { Targets = startTargets, Desired = DesiredState.Running },
                OnExit = ExitPolicy.Leave
            });

            if (runTargets.Count > 0)
            {
                config.Rules.Add(new AutomationRule
                {
                    Id = "startup-run",
                    Name = "开机执行一次性任务",
                    Enabled = true,
                    Priority = 90,
                    When = new RuleWhen { Kind = TriggerKind.HubStart },
                    Then = new RuleThen { Targets = runTargets, Desired = DesiredState.None, Action = RuleActionKind.Run },
                    OnExit = ExitPolicy.Leave
                });
            }
            return config;
        }

        /// <summary>
        /// Heals the rule an earlier build wrote when the startup list was empty: it had no
        /// targets, failed validation, and could never do anything. Only that exact shape is
        /// removed, so hand-written rules are never touched.
        /// </summary>
        private static bool RepairSeeded(AutomationConfig config)
        {
            var before = config.Rules.Count;
            config.Rules.RemoveAll(rule =>
                rule != null && !rule.Enabled && rule.When != null && rule.When.Kind == TriggerKind.HubStart &&
                rule.Then != null && (rule.Then.Targets == null || rule.Then.Targets.Count == 0) &&
                (rule.Id == "startup-apps" || rule.Id == "startup-run"));
            return config.Rules.Count != before;
        }

        /// <summary>True when at least one error-severity issue would make execution unsafe.</summary>
        public static bool HasErrors(IEnumerable<AutomationIssue> issues)
        {
            if (issues == null) return false;
            foreach (var issue in issues)
                if (issue != null && issue.Severity == IssueSeverity.Error) return true;
            return false;
        }

        public static void Save(string path, AutomationConfig config)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            var text = JsonWriter.Pretty(config.ToMap()) + "\n";
            AtomicFile.WriteAllText(path, text, new UTF8Encoding(false));
        }

        public static List<AutomationIssue> Validate(AutomationConfig config, IDictionary<string, AppManifest> apps)
        {
            var issues = new List<AutomationIssue>();
            if (config == null)
            {
                issues.Add(new AutomationIssue(IssueSeverity.Error, "automation", "配置为空"));
                return issues;
            }

            var ruleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < config.Rules.Count; i++)
            {
                var rule = config.Rules[i];
                var path = "rules[" + i + "]";
                if (!AutomationRules.IsValidId(rule.Id))
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path, "id 无效（小写字母/数字/.-_，字母或数字开头）: " + (rule.Id ?? "")));
                else if (!ruleIds.Add(rule.Id))
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path, "id 重复: " + rule.Id));
                if (string.IsNullOrWhiteSpace(rule.Name))
                    issues.Add(new AutomationIssue(IssueSeverity.Warning, path, "名称为空"));

                ValidateWhen(rule, path, issues);
                ValidateThen(rule, path, apps, issues);

                if (rule.Guards.OnlyIfStartedBy != "automation" && rule.Guards.OnlyIfStartedBy != "any")
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".guards", "onlyIfStartedBy 只能是 automation 或 any"));
                if (rule.Guards.GraceSeconds < 0 || rule.Guards.GraceSeconds > 3600)
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".guards", "graceSeconds 超出 0..3600"));
                if (rule.Guards.ConfirmSeconds > 600)
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".guards", "confirmSeconds 超出 0..600"));
            }

            var sceneIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < config.Scenes.Count; i++)
            {
                var scene = config.Scenes[i];
                var path = "scenes[" + i + "]";
                if (!AutomationRules.IsValidId(scene.Id))
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path, "id 无效: " + (scene.Id ?? "")));
                else if (!sceneIds.Add(scene.Id))
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path, "id 重复: " + scene.Id));
                if (string.IsNullOrWhiteSpace(scene.Name))
                    issues.Add(new AutomationIssue(IssueSeverity.Warning, path, "名称为空"));
                if (scene.Targets.Count == 0)
                    issues.Add(new AutomationIssue(IssueSeverity.Warning, path, "场景没有目标"));
                foreach (var target in scene.Targets)
                {
                    if (string.IsNullOrEmpty(target.Target))
                        issues.Add(new AutomationIssue(IssueSeverity.Error, path, "目标为空"));
                    else if (apps != null && !apps.ContainsKey(target.Target))
                        issues.Add(new AutomationIssue(IssueSeverity.Warning, path, "目标不存在（应用可能已卸载）: " + target.Target));
                }
            }

            return issues;
        }

        /// <summary>Validate one rule in place (used by the CLI when adding or updating a rule).</summary>
        public static void ValidateRule(AutomationRule rule, string path, IDictionary<string, AppManifest> apps, List<AutomationIssue> issues)
        {
            if (rule == null) return;
            ValidateWhen(rule, path, issues);
            ValidateThen(rule, path, apps, issues);
        }

        /// <summary>Validate one scene in place (used by the CLI when adding or updating a scene).</summary>
        public static void ValidateScene(AutomationScene scene, string path, IDictionary<string, AppManifest> apps, List<AutomationIssue> issues)
        {
            if (scene == null) return;
            if (string.IsNullOrWhiteSpace(scene.Name))
                issues.Add(new AutomationIssue(IssueSeverity.Warning, path, "名称为空"));
            if (scene.Targets.Count == 0)
                issues.Add(new AutomationIssue(IssueSeverity.Error, path, "至少要有一个目标应用"));
            foreach (var target in scene.Targets)
            {
                if (string.IsNullOrEmpty(target.Target))
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path, "目标为空"));
                else if (apps != null && !apps.ContainsKey(target.Target))
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path, "未知应用: " + target.Target));
            }
        }

        private static void ValidateWhen(AutomationRule rule, string path, List<AutomationIssue> issues)
        {
            var when = rule.When;
            string error;
            bool[] days;
            switch (when.Kind)
            {
                case TriggerKind.Window:
                    TimeSpan start, end;
                    if (!RuleSchedule.TryWindow(when, out days, out start, out end, out error))
                        issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".when", error));
                    break;
                case TriggerKind.Clock:
                    if (!RuleSchedule.TryParseDays(when.Days, out days, out error))
                        issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".when", error));
                    TimeSpan at;
                    if (!RuleSchedule.TryParseTime(when.At, out at))
                        issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".when", "at 无效（用 HH:mm）"));
                    break;
                case TriggerKind.Idle:
                    if (when.AfterMinutes < 1 || when.AfterMinutes > 1440)
                        issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".when", "afterMinutes 超出 1..1440"));
                    break;
                case TriggerKind.Process:
                    if (string.IsNullOrWhiteSpace(when.Image))
                        issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".when", "image 不能为空"));
                    break;
            }
        }

        private static void ValidateThen(AutomationRule rule, string path, IDictionary<string, AppManifest> apps, List<AutomationIssue> issues)
        {
            if (rule.Then.Targets.Count == 0)
                issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".then", "至少要有一个目标应用"));
            if (rule.Then.Desired == DesiredState.None && rule.Then.Action == RuleActionKind.None)
                issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".then", "desired 或 action 必须填一个"));

            if (rule.When.Kind == TriggerKind.Clock)
            {
                if (rule.Then.Action == RuleActionKind.None && rule.Then.Desired == DesiredState.None)
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".then", "时刻触发需要 action（start/stop/restart/run）"));
            }
            else if (rule.When.Kind == TriggerKind.Window || rule.When.Kind == TriggerKind.Idle ||
                     rule.When.Kind == TriggerKind.Process)
            {
                if (rule.Then.Desired == DesiredState.None)
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".then", "该触发方式需要 desired（running/stopped）"));
            }

            foreach (var target in rule.Then.Targets)
            {
                if (string.IsNullOrEmpty(target))
                {
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".then", "目标为空"));
                    continue;
                }
                AppManifest app;
                if (apps != null && apps.TryGetValue(target, out app))
                {
                    if (app.EffectiveProfile == "action" && rule.Then.Desired != DesiredState.None && rule.Then.Action == RuleActionKind.None)
                        issues.Add(new AutomationIssue(IssueSeverity.Warning, path + ".then",
                            target + " 是一次性动作应用，建议用 action=run 而不是 desired"));
                }
                else if (apps != null)
                {
                    issues.Add(new AutomationIssue(IssueSeverity.Warning, path + ".then", "目标不存在（应用可能已卸载）: " + target));
                }
            }
        }

        public static string DescribeIssues(List<AutomationIssue> issues, int max)
        {
            if (issues == null || issues.Count == 0) return "无问题";
            var sb = new StringBuilder();
            for (int i = 0; i < issues.Count && i < max; i++)
            {
                if (i > 0) sb.Append("；");
                sb.Append(issues[i].ToString());
            }
            if (issues.Count > max) sb.Append("；…共 " + issues.Count + " 条");
            return sb.ToString();
        }

        public static string FormatPaused(DateTime? pausedUntil, DateTime now)
        {
            if (!pausedUntil.HasValue || pausedUntil.Value <= now) return "";
            var left = pausedUntil.Value - now;
            if (left.TotalHours >= 1) return "已暂停，约 " + ((int)Math.Round(left.TotalHours)) + " 小时后恢复";
            return "已暂停，约 " + Math.Max(1, (int)Math.Round(left.TotalMinutes)) + " 分钟后恢复";
        }

        public static string DescribeOnExit(ExitPolicy policy)
        {
            return policy == ExitPolicy.Stop ? "离开时停止" : "离开时不处理";
        }

        public static string DescribeConfirm(int seconds)
        {
            if (seconds < 0) return "按默认";
            return seconds == 0 ? "立即" : seconds + " 秒可取消";
        }

        public static string DescribePriority(int priority)
        {
            if (priority >= 80) return "高";
            if (priority >= 40) return "中";
            return "低";
        }

        internal static string Invariant(DateTime time)
        {
            return time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
    }
}
