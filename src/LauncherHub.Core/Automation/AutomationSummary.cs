using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace LauncherHub.Core.Automation;

public sealed record AutomationItemSummary(
    string Id,
    string Name,
    bool Enabled,
    string Trigger,
    string TargetText,
    string ActionText);

/// <summary>Lightweight read-only summary of the automation configuration for UI overviews.</summary>
public sealed class AutomationSummary
{
    private AutomationSummary(string path)
    {
        Path = path;
    }

    public string Path { get; }

    public bool Exists { get; private set; }

    public bool Enabled { get; private set; } = true;

    public string? PausedUntil { get; private set; }

    public IReadOnlyList<AutomationItemSummary> Rules { get; private set; } = Array.Empty<AutomationItemSummary>();

    public IReadOnlyList<AutomationItemSummary> Scenes { get; private set; } = Array.Empty<AutomationItemSummary>();

    public string? Error { get; private set; }

    public static AutomationSummary Load(string path)
    {
        AutomationSummary summary = new(path);
        if (!File.Exists(path)) return summary;

        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });

            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                summary.Error = "自动化配置的根节点必须是 JSON 对象";
                return summary;
            }

            summary.Exists = true;
            summary.Enabled = !TryGet(root, "enabled", out JsonElement enabled) ||
                               enabled.ValueKind != JsonValueKind.False;
            if (TryGet(root, "pausedUntil", out JsonElement paused) && paused.ValueKind == JsonValueKind.String)
                summary.PausedUntil = paused.GetString();

            List<AutomationItemSummary> rules = new();
            if (TryGet(root, "rules", out JsonElement ruleArray) && ruleArray.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement rule in ruleArray.EnumerateArray())
                {
                    if (rule.ValueKind != JsonValueKind.Object) continue;
                    string id = ReadString(rule, "id");
                    string name = ReadString(rule, "name");
                    bool ruleEnabled = rule.TryGetProperty("enabled", out JsonElement e) && e.ValueKind != JsonValueKind.False;
                    string trigger = string.Empty;
                    if (TryGet(rule, "when", out JsonElement when) && when.ValueKind == JsonValueKind.Object)
                        trigger = DescribeTrigger(when);
                    string targets = string.Empty;
                    string action = string.Empty;
                    if (TryGet(rule, "then", out JsonElement then) && then.ValueKind == JsonValueKind.Object)
                    {
                        targets = JoinTargets(then);
                        action = ReadString(then, "action");
                        string desired = ReadString(then, "desired");
                        if (!string.IsNullOrEmpty(desired))
                            action = string.IsNullOrEmpty(action) || action == "none" ? desired : action;
                    }

                    rules.Add(new AutomationItemSummary(
                        id,
                        string.IsNullOrEmpty(name) ? id : name,
                        ruleEnabled,
                        trigger,
                        targets,
                        action));
                }
            }

            List<AutomationItemSummary> scenes = new();
            if (TryGet(root, "scenes", out JsonElement sceneArray) && sceneArray.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement scene in sceneArray.EnumerateArray())
                {
                    if (scene.ValueKind != JsonValueKind.Object) continue;
                    string id = ReadString(scene, "id");
                    string name = ReadString(scene, "name");
                    bool sceneEnabled = scene.TryGetProperty("enabled", out JsonElement e) && e.ValueKind != JsonValueKind.False;
                    scenes.Add(new AutomationItemSummary(
                        id,
                        string.IsNullOrEmpty(name) ? id : name,
                        sceneEnabled,
                        "手动",
                        JoinTargets(scene),
                        "场景"));
                }
            }

            summary.Rules = rules;
            summary.Scenes = scenes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            summary.Error = ex.Message;
        }

        return summary;
    }

    private static string DescribeTrigger(JsonElement when)
    {
        string kind = ReadString(when, "kind");
        return kind switch
        {
            "window" => JoinNonEmpty("时间窗口", JoinNonEmpty(ReadString(when, "days"), JoinNonEmpty(ReadString(when, "start"), ReadString(when, "end"), "–")), string.Empty),
            "clock" => JoinNonEmpty("每日", JoinNonEmpty(ReadString(when, "days"), ReadString(when, "at"), " ")),
            "idle" => "闲置 " + ReadInt(when, "afterMinutes") + " 分钟后",
            "process" => "进程 " + ReadString(when, "image") +
                         (when.TryGetProperty("appear", out JsonElement appear) && appear.ValueKind == JsonValueKind.False ? " 消失" : " 出现"),
            "hubStart" => "系统启动",
            "manual" => "手动",
            _ => string.IsNullOrEmpty(kind) ? "未定义触发" : kind,
        };
    }

    private static string JoinTargets(JsonElement element)
    {
        List<string> parts = new();
        if (TryGet(element, "targets", out JsonElement targets) && targets.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement target in targets.EnumerateArray())
            {
                if (target.ValueKind == JsonValueKind.String)
                    parts.Add(target.GetString() ?? string.Empty);
                else if (target.ValueKind == JsonValueKind.Object)
                {
                    string id = ReadString(target, "target");
                    string desired = ReadString(target, "desired");
                    parts.Add(string.IsNullOrEmpty(desired) ? id : id + "=" + desired);
                }
            }
        }

        if (TryGet(element, "target", out JsonElement single) && single.ValueKind == JsonValueKind.String)
            parts.Add(single.GetString() ?? string.Empty);

        return string.Join(", ", parts);
    }

    private static string JoinNonEmpty(string first, string second, string separator = " ")
    {
        if (string.IsNullOrEmpty(first)) return second;
        if (string.IsNullOrEmpty(second)) return first;
        return first + separator + second;
    }

    private static bool TryGet(JsonElement parent, string name, out JsonElement value)
    {
        if (parent.TryGetProperty(name, out value)) return true;
        value = default;
        return false;
    }

    private static string ReadString(JsonElement parent, string name)
    {
        return TryGet(parent, name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
    }

    private static int ReadInt(JsonElement parent, string name)
    {
        return TryGet(parent, name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)
            ? number
            : 0;
    }
}
