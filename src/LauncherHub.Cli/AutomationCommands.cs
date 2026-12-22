using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using LauncherHub.Core;

namespace LauncherHub.Cli;

/// <summary>Rule and scene editing commands backed by the public automation model.</summary>
internal static class AutomationCommands
{
    public static async Task<int> RulesAsync(AutomationRuntime runtime, string[] args)
    {
        string sub = args.Length == 0 ? "list" : args[0].ToLowerInvariant();
        string[] rest = args.Skip(1).ToArray();
        return sub switch
        {
            "list" or "ls" => ListRules(runtime),
            "add" or "new" => await AddRuleAsync(runtime, rest).ConfigureAwait(false),
            "set" or "edit" => await EditRuleAsync(runtime, rest).ConfigureAwait(false),
            "rm" or "remove" or "delete" => await RemoveRuleAsync(runtime, rest).ConfigureAwait(false),
            "enable" => await SetRuleEnabledAsync(runtime, rest, true).ConfigureAwait(false),
            "disable" => await SetRuleEnabledAsync(runtime, rest, false).ConfigureAwait(false),
            "help" or "--help" or "-h" => RuleHelp(),
            _ => Unknown("rules", sub),
        };
    }

    public static async Task<int> ScenesAsync(AutomationRuntime runtime, string[] args)
    {
        string sub = args.Length == 0 ? "list" : args[0].ToLowerInvariant();
        string[] rest = args.Skip(1).ToArray();
        return sub switch
        {
            "list" or "ls" => ListScenes(runtime),
            "add" or "new" => await AddSceneAsync(runtime, rest).ConfigureAwait(false),
            "set" or "edit" => await EditSceneAsync(runtime, rest).ConfigureAwait(false),
            "rm" or "remove" or "delete" => await RemoveSceneAsync(runtime, rest).ConfigureAwait(false),
            "enable" => await SetSceneEnabledAsync(runtime, rest, true).ConfigureAwait(false),
            "disable" => await SetSceneEnabledAsync(runtime, rest, false).ConfigureAwait(false),
            "run" => await RunSceneAsync(runtime, rest).ConfigureAwait(false),
            "help" or "--help" or "-h" => SceneHelp(),
            _ => Unknown("scenes", sub),
        };
    }

    private static int ListRules(AutomationRuntime runtime)
    {
        AutomationConfigSnapshot snapshot = runtime.Snapshot();
        if (snapshot.Rules.Count == 0) Console.WriteLine("（暂无规则）");
        foreach (AutomationRuleInfo rule in snapshot.Rules)
            Console.WriteLine("rule   " + rule.Id + "  " + (rule.Enabled ? "启用" : "停用") + "  " + rule.Name);
        return 0;
    }

    private static int ListScenes(AutomationRuntime runtime)
    {
        AutomationConfigSnapshot snapshot = runtime.Snapshot();
        if (snapshot.Scenes.Count == 0) Console.WriteLine("（暂无场景）");
        foreach (AutomationSceneInfo scene in snapshot.Scenes)
            Console.WriteLine("scene  " + scene.Id + "  " + (scene.Enabled ? "启用" : "停用") + "  " + scene.Name);
        return 0;
    }

    private static async Task<int> AddRuleAsync(AutomationRuntime runtime, string[] args)
    {
        if (args.Length == 0) return RuleHelp();
        AutomationConfig config = runtime.CopyConfiguration();
        string name = args[0];
        AutomationRule rule = new()
        {
            Id = AutomationRules.NewId(name, config.Rules),
            Name = name,
        };
        ApplyRuleOptions(rule, args.Skip(1).ToArray());
        return await SaveRule(runtime, rule).ConfigureAwait(false);
    }

    private static async Task<int> EditRuleAsync(AutomationRuntime runtime, string[] args)
    {
        if (args.Length == 0) return RuleHelp();
        AutomationConfig config = runtime.CopyConfiguration();
        AutomationRule? rule = config.Rules.FirstOrDefault(item =>
            string.Equals(item.Id, args[0], StringComparison.OrdinalIgnoreCase));
        if (rule is null)
        {
            Console.Error.WriteLine("找不到规则: " + args[0]);
            return 1;
        }
        ApplyRuleOptions(rule, args.Skip(1).ToArray());
        return await SaveRule(runtime, rule).ConfigureAwait(false);
    }

    private static async Task<int> RemoveRuleAsync(AutomationRuntime runtime, string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("用法: launcher-hub rules rm <id>");
            return 2;
        }
        AutomationRunResult result = await runtime.DeleteRuleAsync(args[0]).ConfigureAwait(false);
        Console.WriteLine(result.Detail);
        return result.Ok ? 0 : 1;
    }

    private static async Task<int> SetRuleEnabledAsync(AutomationRuntime runtime, string[] args, bool enabled)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("用法: launcher-hub rules " + (enabled ? "enable" : "disable") + " <id>");
            return 2;
        }
        AutomationConfig config = runtime.CopyConfiguration();
        AutomationRule? rule = config.Rules.FirstOrDefault(item =>
            string.Equals(item.Id, args[0], StringComparison.OrdinalIgnoreCase));
        if (rule is null)
        {
            Console.Error.WriteLine("找不到规则: " + args[0]);
            return 1;
        }
        rule.Enabled = enabled;
        return await SaveRule(runtime, rule).ConfigureAwait(false);
    }

    private static async Task<int> SaveRule(AutomationRuntime runtime, AutomationRule rule)
    {
        AutomationRunResult result = await runtime.SaveRuleAsync(rule).ConfigureAwait(false);
        Console.WriteLine(result.Detail);
        return result.Ok ? 0 : 1;
    }

    private static void ApplyRuleOptions(AutomationRule rule, string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string? value = i + 1 < args.Length ? args[i + 1] : null;
            switch (arg)
            {
                case "--name":
                    rule.Name = Require(value, arg);
                    i++;
                    break;
                case "--priority":
                    rule.Priority = ParseInt(Require(value, arg), arg);
                    i++;
                    break;
                case "--trigger":
                    rule.When.Kind = ParseTrigger(Require(value, arg));
                    i++;
                    break;
                case "--days":
                    rule.When.Days = Require(value, arg);
                    i++;
                    break;
                case "--start":
                    rule.When.Start = Require(value, arg);
                    i++;
                    break;
                case "--end":
                    rule.When.End = Require(value, arg);
                    i++;
                    break;
                case "--at":
                    rule.When.At = Require(value, arg);
                    i++;
                    break;
                case "--after":
                    rule.When.AfterMinutes = ParseInt(Require(value, arg), arg);
                    i++;
                    break;
                case "--image":
                    rule.When.Image = Require(value, arg);
                    i++;
                    break;
                case "--appear":
                    rule.When.Appear = true;
                    break;
                case "--vanish":
                    rule.When.Appear = false;
                    break;
                case "--scene":
                    rule.When.Scene = Require(value, arg);
                    i++;
                    break;
                case "--target":
                    foreach (string target in Require(value, arg).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!rule.Then.Targets.Contains(target, StringComparer.OrdinalIgnoreCase)) rule.Then.Targets.Add(target);
                    }
                    i++;
                    break;
                case "--desired":
                    rule.Then.Desired = ParseDesired(Require(value, arg));
                    i++;
                    break;
                case "--action":
                    rule.Then.Action = ParseAction(Require(value, arg));
                    i++;
                    break;
                case "--exit":
                    rule.OnExit = string.Equals(Require(value, arg), "stop", StringComparison.OrdinalIgnoreCase)
                        ? ExitPolicy.Stop
                        : ExitPolicy.Leave;
                    i++;
                    break;
                case "--grace":
                    rule.Guards.GraceSeconds = ParseInt(Require(value, arg), arg);
                    i++;
                    break;
                case "--confirm":
                    rule.Guards.ConfirmSeconds = ParseInt(Require(value, arg), arg);
                    i++;
                    break;
                case "--only":
                    rule.Guards.OnlyIfStartedBy = Require(value, arg).ToLowerInvariant();
                    i++;
                    break;
                case "--idle":
                    rule.Guards.OnlyIfIdleMinutes = ParseInt(Require(value, arg), arg);
                    i++;
                    break;
                case "--failures":
                    rule.Limits.MaxFailures = ParseInt(Require(value, arg), arg);
                    i++;
                    break;
                case "--backoff":
                    rule.Limits.BackoffSeconds = ParseInt(Require(value, arg), arg);
                    i++;
                    break;
                case "--enabled":
                    rule.Enabled = true;
                    break;
                case "--disabled":
                    rule.Enabled = false;
                    break;
                default:
                    throw new InvalidOperationException("未知规则选项: " + arg);
            }
        }

        if (rule.Then.Desired == DesiredState.None && rule.Then.Action == RuleActionKind.None)
            rule.Then.Desired = DesiredState.Running;
    }

    private static async Task<int> AddSceneAsync(AutomationRuntime runtime, string[] args)
    {
        if (args.Length == 0) return SceneHelp();
        AutomationConfig config = runtime.CopyConfiguration();
        AutomationScene scene = new()
        {
            Id = AutomationRules.NewSceneId(args[0], config.Scenes),
            Name = args[0],
        };
        ApplySceneOptions(scene, args.Skip(1).ToArray());
        return await SaveScene(runtime, scene).ConfigureAwait(false);
    }

    private static async Task<int> EditSceneAsync(AutomationRuntime runtime, string[] args)
    {
        if (args.Length == 0) return SceneHelp();
        AutomationConfig config = runtime.CopyConfiguration();
        AutomationScene? scene = config.Scenes.FirstOrDefault(item =>
            string.Equals(item.Id, args[0], StringComparison.OrdinalIgnoreCase));
        if (scene is null)
        {
            Console.Error.WriteLine("找不到场景: " + args[0]);
            return 1;
        }
        ApplySceneOptions(scene, args.Skip(1).ToArray());
        return await SaveScene(runtime, scene).ConfigureAwait(false);
    }

    private static async Task<int> RemoveSceneAsync(AutomationRuntime runtime, string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("用法: launcher-hub scenes rm <id>");
            return 2;
        }
        AutomationRunResult result = await runtime.DeleteSceneAsync(args[0]).ConfigureAwait(false);
        Console.WriteLine(result.Detail);
        return result.Ok ? 0 : 1;
    }

    private static async Task<int> SetSceneEnabledAsync(AutomationRuntime runtime, string[] args, bool enabled)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("用法: launcher-hub scenes " + (enabled ? "enable" : "disable") + " <id>");
            return 2;
        }
        AutomationConfig config = runtime.CopyConfiguration();
        AutomationScene? scene = config.Scenes.FirstOrDefault(item =>
            string.Equals(item.Id, args[0], StringComparison.OrdinalIgnoreCase));
        if (scene is null)
        {
            Console.Error.WriteLine("找不到场景: " + args[0]);
            return 1;
        }
        scene.Enabled = enabled;
        return await SaveScene(runtime, scene).ConfigureAwait(false);
    }

    private static async Task<int> RunSceneAsync(AutomationRuntime runtime, string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("用法: launcher-hub scenes run <id>");
            return 2;
        }
        AutomationRunResult result = await runtime.RunSceneAsync(args[0]).ConfigureAwait(false);
        Console.WriteLine(result.Detail);
        return result.Ok ? 0 : 1;
    }

    private static async Task<int> SaveScene(AutomationRuntime runtime, AutomationScene scene)
    {
        AutomationRunResult result = await runtime.SaveSceneAsync(scene).ConfigureAwait(false);
        Console.WriteLine(result.Detail);
        return result.Ok ? 0 : 1;
    }

    private static void ApplySceneOptions(AutomationScene scene, string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string? value = i + 1 < args.Length ? args[i + 1] : null;
            switch (arg)
            {
                case "--name":
                    scene.Name = Require(value, arg);
                    i++;
                    break;
                case "--order":
                    scene.Order = ParseInt(Require(value, arg), arg);
                    i++;
                    break;
                case "--target":
                    foreach (string raw in Require(value, arg).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        string[] parts = raw.Split('=', 2, StringSplitOptions.TrimEntries);
                        SceneTarget target = new() { Target = parts[0] };
                        if (parts.Length == 2) target.Desired = ParseDesired(parts[1]);
                        scene.Targets.RemoveAll(item => string.Equals(item.Target, target.Target, StringComparison.OrdinalIgnoreCase));
                        scene.Targets.Add(target);
                    }
                    i++;
                    break;
                case "--enabled":
                    scene.Enabled = true;
                    break;
                case "--disabled":
                    scene.Enabled = false;
                    break;
                default:
                    throw new InvalidOperationException("未知场景选项: " + arg);
            }
        }
    }

    private static string Require(string? value, string option)
    {
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException(option + " 需要一个值")
            : value;
    }

    private static int ParseInt(string value, string option)
    {
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
            ? number
            : throw new InvalidOperationException(option + " 需要整数: " + value);
    }

    private static TriggerKind ParseTrigger(string value) => value.ToLowerInvariant() switch
    {
        "window" => TriggerKind.Window,
        "clock" or "time" or "at" => TriggerKind.Clock,
        "process" or "app" => TriggerKind.Process,
        "idle" => TriggerKind.Idle,
        "hub-start" or "hubstart" or "boot" or "startup" => TriggerKind.HubStart,
        "manual" or "scene" => TriggerKind.Manual,
        _ => throw new InvalidOperationException("未知触发器: " + value),
    };

    private static DesiredState ParseDesired(string value) => value.ToLowerInvariant() switch
    {
        "running" or "run" => DesiredState.Running,
        "stopped" or "stop" => DesiredState.Stopped,
        "none" => DesiredState.None,
        _ => throw new InvalidOperationException("--desired 只能是 running 或 stopped"),
    };

    private static RuleActionKind ParseAction(string value) => value.ToLowerInvariant() switch
    {
        "start" => RuleActionKind.Start,
        "stop" => RuleActionKind.Stop,
        "restart" => RuleActionKind.Restart,
        "run" => RuleActionKind.Run,
        "none" => RuleActionKind.None,
        _ => throw new InvalidOperationException("--action 只能是 start、stop、restart 或 run"),
    };

    private static int RuleHelp()
    {
        Console.WriteLine("用法: launcher-hub rules <list|add|set|rm|enable|disable> [name-or-id] [options]");
        Console.WriteLine("  --trigger window|clock|process|idle|hub-start|manual");
        Console.WriteLine("  --days <*|weekdays|weekend|mon,tue>  --start HH:mm --end HH:mm --at HH:mm");
        Console.WriteLine("  --after <minutes>  --image <process>  --appear|--vanish  --scene <id>");
        Console.WriteLine("  --target <app[,app]>  --desired running|stopped  --action start|stop|restart|run");
        Console.WriteLine("  --exit leave|stop  --grace <s>  --confirm <s>  --only automation|any");
        Console.WriteLine("  --idle <minutes>  --failures <n>  --backoff <s>  --priority <n>");
        Console.WriteLine("  --name <text>  --enabled|--disabled");
        return 0;
    }

    private static int SceneHelp()
    {
        Console.WriteLine("用法: launcher-hub scenes <list|add|set|rm|enable|disable|run> [name-or-id] [options]");
        Console.WriteLine("  --target <app[=running|stopped]>  --order <n>  --name <text>  --enabled|--disabled");
        return 0;
    }

    private static int Unknown(string group, string sub)
    {
        Console.Error.WriteLine("未知 " + group + " 命令: " + sub);
        return 2;
    }
}
