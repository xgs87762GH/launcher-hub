using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using LauncherHub.Core.IO;
using LauncherHub.Core.Manifests;

namespace LauncherHub.Core;

/// <summary>
/// Reads/writes state/automation.json and validates a configuration against the installed
/// manifests. Validation is data-only, so the UI, the CLI and the engine agree on what a valid
/// rule is.
/// </summary>
public static class AutomationStore
{
    public const string FileName = "automation.json";

    public static string PathFor(string settingsPath)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(settingsPath)) ?? Directory.GetCurrentDirectory();
        return Path.Combine(dir, FileName);
    }

    public static AutomationConfig Load(string path, IDictionary<string, AppManifest> apps,
        IList<string>? startupApps, out List<AutomationIssue> issues, out bool created)
    {
        issues = new List<AutomationIssue>();
        created = false;
        AutomationConfig? config = null;
        try
        {
            if (File.Exists(path))
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                config = AutomationConfig.FromMap(Json.ParseObject(text));
            }
        }
        catch (Exception ex)
        {
            issues.Add(new AutomationIssue(IssueSeverity.Error, "automation.json", "读取失败: " + ex.Message));
        }

        if (config is not null && RepairSeeded(config))
        {
            try { Save(path, config); }
            catch (IOException) { }
        }

        if (config is null)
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

        issues.AddRange(Validate(config, apps));
        return config;
    }

    /// <summary>First-run configuration: the old "start with the hub" list becomes a visible rule.</summary>
    public static AutomationConfig Seed(IDictionary<string, AppManifest> apps, IList<string>? startupApps)
    {
        var config = new AutomationConfig();
        var targets = new List<string>();
        if (startupApps is not null)
        {
            foreach (string id in startupApps)
            {
                if (string.IsNullOrEmpty(id) || targets.Contains(id)) continue;
                if (!apps.ContainsKey(id)) continue;
                targets.Add(id);
            }
        }

        var startTargets = new List<string>();
        var runTargets = new List<string>();
        foreach (string id in targets)
        {
            bool actionProfile = apps.TryGetValue(id, out AppManifest? app) && app.EffectiveProfile == AppProfile.Action;
            (actionProfile ? runTargets : startTargets).Add(id);
        }

        if (startTargets.Count == 0) return config;

        config.Rules.Add(new AutomationRule
        {
            Id = "startup-apps",
            Name = "开机启动应用",
            Enabled = true,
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

    private static bool RepairSeeded(AutomationConfig config)
    {
        int before = config.Rules.Count;
        config.Rules.RemoveAll(rule =>
            rule is not null && !rule.Enabled && rule.When is not null && rule.When.Kind == TriggerKind.HubStart &&
            rule.Then is not null && (rule.Then.Targets is null || rule.Then.Targets.Count == 0) &&
            (rule.Id == "startup-apps" || rule.Id == "startup-run"));
        return config.Rules.Count != before;
    }

    public static bool HasErrors(IEnumerable<AutomationIssue>? issues)
    {
        if (issues is null) return false;
        foreach (AutomationIssue issue in issues)
            if (issue is not null && issue.Severity == IssueSeverity.Error) return true;
        return false;
    }

    public static void Save(string path, AutomationConfig config)
    {
        string text = Json.StringifyIndented(config.ToMap()) + "\n";
        AtomicFile.WriteAllText(path, text);
    }

    public static List<AutomationIssue> Validate(AutomationConfig? config, IDictionary<string, AppManifest> apps)
    {
        var issues = new List<AutomationIssue>();
        if (config is null)
        {
            issues.Add(new AutomationIssue(IssueSeverity.Error, "automation", "配置为空"));
            return issues;
        }

        var ruleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < config.Rules.Count; i++)
        {
            AutomationRule rule = config.Rules[i];
            string path = "rules[" + i.ToString(CultureInfo.InvariantCulture) + "]";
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
            AutomationScene scene = config.Scenes[i];
            string path = "scenes[" + i.ToString(CultureInfo.InvariantCulture) + "]";
            if (!AutomationRules.IsValidId(scene.Id))
                issues.Add(new AutomationIssue(IssueSeverity.Error, path, "id 无效: " + (scene.Id ?? "")));
            else if (!sceneIds.Add(scene.Id))
                issues.Add(new AutomationIssue(IssueSeverity.Error, path, "id 重复: " + scene.Id));
            if (string.IsNullOrWhiteSpace(scene.Name))
                issues.Add(new AutomationIssue(IssueSeverity.Warning, path, "名称为空"));
            if (scene.Targets.Count == 0)
                issues.Add(new AutomationIssue(IssueSeverity.Warning, path, "场景没有目标"));
            foreach (SceneTarget target in scene.Targets)
            {
                if (string.IsNullOrEmpty(target.Target))
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path, "目标为空"));
                else if (!apps.ContainsKey(target.Target))
                    issues.Add(new AutomationIssue(IssueSeverity.Warning, path, "目标不存在（应用可能已卸载）: " + target.Target));
            }
        }

        return issues;
    }

    public static void ValidateRule(AutomationRule? rule, string path, IDictionary<string, AppManifest> apps, List<AutomationIssue> issues)
    {
        if (rule is null) return;
        ValidateWhen(rule, path, issues);
        ValidateThen(rule, path, apps, issues);
    }

    public static void ValidateScene(AutomationScene? scene, string path, IDictionary<string, AppManifest> apps, List<AutomationIssue> issues)
    {
        if (scene is null) return;
        if (string.IsNullOrWhiteSpace(scene.Name))
            issues.Add(new AutomationIssue(IssueSeverity.Warning, path, "名称为空"));
        if (scene.Targets.Count == 0)
            issues.Add(new AutomationIssue(IssueSeverity.Error, path, "至少要有一个目标应用"));
        foreach (SceneTarget target in scene.Targets)
        {
            if (string.IsNullOrEmpty(target.Target))
                issues.Add(new AutomationIssue(IssueSeverity.Error, path, "目标为空"));
            else if (!apps.ContainsKey(target.Target))
                issues.Add(new AutomationIssue(IssueSeverity.Error, path, "未知应用: " + target.Target));
        }
    }

    private static void ValidateWhen(AutomationRule rule, string path, List<AutomationIssue> issues)
    {
        RuleWhen when = rule.When;
        switch (when.Kind)
        {
            case TriggerKind.Window:
                if (!RuleSchedule.TryWindow(when, out _, out _, out _, out string? error))
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".when", error ?? "时间窗口无效"));
                break;
            case TriggerKind.Clock:
                if (!RuleSchedule.TryParseDays(when.Days, out _, out string? dayError))
                    issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".when", dayError ?? "星期无效"));
                if (!RuleSchedule.TryParseTime(when.At, out _))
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
        else if (rule.When.Kind is TriggerKind.Window or TriggerKind.Idle or TriggerKind.Process)
        {
            if (rule.Then.Desired == DesiredState.None)
                issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".then", "该触发方式需要 desired（running/stopped）"));
        }

        foreach (string target in rule.Then.Targets)
        {
            if (string.IsNullOrEmpty(target))
            {
                issues.Add(new AutomationIssue(IssueSeverity.Error, path + ".then", "目标为空"));
                continue;
            }
            if (apps.TryGetValue(target, out AppManifest? app))
            {
                if (app.EffectiveProfile == AppProfile.Action && rule.Then.Desired != DesiredState.None && rule.Then.Action == RuleActionKind.None)
                    issues.Add(new AutomationIssue(IssueSeverity.Warning, path + ".then",
                        target + " 是一次性动作应用，建议用 action=run 而不是 desired"));
            }
            else
            {
                issues.Add(new AutomationIssue(IssueSeverity.Warning, path + ".then", "目标不存在（应用可能已卸载）: " + target));
            }
        }
    }

    public static string DescribeIssues(IList<AutomationIssue>? issues, int max)
    {
        if (issues is null || issues.Count == 0) return "无问题";
        var sb = new StringBuilder();
        for (int i = 0; i < issues.Count && i < max; i++)
        {
            if (i > 0) sb.Append('；');
            sb.Append(issues[i]);
        }
        if (issues.Count > max) sb.Append("；…共 ").Append(issues.Count.ToString(CultureInfo.InvariantCulture)).Append(" 条");
        return sb.ToString();
    }

    public static string FormatPaused(DateTime? pausedUntil, DateTime now)
    {
        if (!pausedUntil.HasValue || pausedUntil.Value <= now) return "";
        TimeSpan left = pausedUntil.Value - now;
        if (left.TotalHours >= 1)
            return "已暂停，约 " + ((int)Math.Round(left.TotalHours)).ToString(CultureInfo.InvariantCulture) + " 小时后恢复";
        return "已暂停，约 " + Math.Max(1, (int)Math.Round(left.TotalMinutes)).ToString(CultureInfo.InvariantCulture) + " 分钟后恢复";
    }

    public static string DescribeOnExit(ExitPolicy policy) => policy == ExitPolicy.Stop ? "离开时停止" : "离开时不处理";

    public static string DescribeConfirm(int seconds)
    {
        if (seconds < 0) return "按默认";
        return seconds == 0 ? "立即" : seconds.ToString(CultureInfo.InvariantCulture) + " 秒可取消";
    }

    public static string DescribePriority(int priority) => priority >= 80 ? "高" : priority >= 40 ? "中" : "低";

    internal static string Invariant(DateTime time) => time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
