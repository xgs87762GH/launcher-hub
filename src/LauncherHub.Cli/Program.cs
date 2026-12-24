using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using LauncherHub.Core;
using LauncherHub.Core.Automation;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Probing;
using LauncherHub.Core.Processes;
using LauncherHub.Core.Registration;
using LauncherHub.Core.Updates;
using LauncherHub.Platform.Desktop;

namespace LauncherHub.Cli;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args.Length == 0 || IsHelp(args[0]))
        {
            PrintHelp();
            return args.Length == 0 ? 2 : 0;
        }

        string command = args[0].ToLowerInvariant();
        string[] rest = args.Skip(1).ToArray();
        try
        {
            return command switch
            {
                "version" or "--version" or "-v" => PrintVersion(),
                "list" or "ls" => await ListAppsAsync(rest.Contains("--json")).ConfigureAwait(false),
                "validate" or "lint" => ValidateApps(),
                "status" => await StatusAsync(rest).ConfigureAwait(false),
                "start" => await RunAsync(rest, "start").ConfigureAwait(false),
                "stop" => await StopAsync(rest).ConfigureAwait(false),
                "restart" => await RunAsync(rest, "restart").ConfigureAwait(false),
                "register" or "import" => RegisterApps(rest),
                "automation" => await AutomationAsync(rest).ConfigureAwait(false),
                "rules" => await RulesAsync(rest).ConfigureAwait(false),
                "scenes" => await ScenesAsync(rest).ConfigureAwait(false),
                "update" => await UpdateAsync(rest).ConfigureAwait(false),
                "help" or "--help" or "-h" => PrintHelp(),
                _ => Unknown(command),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine("错误: " + ex.Message);
            return 1;
        }
    }

    private static bool IsHelp(string value) => value is "--help" or "-h" or "help" or "/?";

    private static int Unknown(string command)
    {
        Console.Error.WriteLine("未知命令: " + command);
        PrintHelp();
        return 2;
    }

    private static int PrintVersion()
    {
        Console.WriteLine(HubInfo.Version);
        return 0;
    }

    private static int PrintHelp()
    {
        Console.WriteLine("Launcher Hub " + HubInfo.Version + " — 跨平台命令行");
        Console.WriteLine("用法: launcher-hub <command> [options]");
        Console.WriteLine();
        Console.WriteLine("  version                    显示版本");
        Console.WriteLine("  list [--json]              列出已加载的应用与状态");
        Console.WriteLine("  validate                   校验应用清单并列出问题");
        Console.WriteLine("  status <id> [--json]       探测应用运行状态");
        Console.WriteLine("  start <id>                 启动应用");
        Console.WriteLine("  stop <id>                  停止应用并验证");
        Console.WriteLine("  restart <id>               重启应用");
        Console.WriteLine("  register <path>...         从脚本/快捷方式/文件夹/清单导入应用（--dry-run 只预览，--overwrite 覆盖）");
        Console.WriteLine("  automation status          显示自动化状态");
        Console.WriteLine("  automation list            列出规则与场景");
        Console.WriteLine("  automation enable|disable  启用或停用自动化");
        Console.WriteLine("  automation pause <30m|90|HH:mm>  暂停自动化");
        Console.WriteLine("  automation resume          恢复自动化");
        Console.WriteLine("  automation run <rule|scene> <id>  立即执行一条规则或场景");
        Console.WriteLine("  rules list|add|set|rm|enable|disable [id] [options]  管理规则");
        Console.WriteLine("  scenes list|add|set|rm|enable|disable|run [id] [options]  管理场景");
        Console.WriteLine("  update check [--force] [--feed URL] [--proxy URL] [--mirror URL]... [--no-mirror] [--json]");
        Console.WriteLine("                             检查版本更新（默认经 gh-proxy.com、ghfast.top 加速，失败回退直连）");
        Console.WriteLine("  update status              查看最近一次检查缓存");
        Console.WriteLine();
        Console.WriteLine("数据目录可用环境变量覆盖: LAUNCHERHUB_HOME / LAUNCHERHUB_APPS / LAUNCHERHUB_STATE");
        return 0;
    }

    private static ManifestRepository Catalog() => new(new DesktopAppPaths().AppsDirectory);

    private static int RegisterApps(string[] args)
    {
        bool dryRun = args.Contains("--dry-run", StringComparer.OrdinalIgnoreCase);
        bool overwrite = args.Contains("--overwrite", StringComparer.OrdinalIgnoreCase);
        List<string> paths = args.Where(arg => !arg.StartsWith("--", StringComparison.Ordinal)).ToList();
        if (paths.Count == 0)
        {
            Console.Error.WriteLine("用法: launcher-hub register <路径>... [--dry-run] [--overwrite]");
            return 2;
        }
        DesktopAppPaths pathsInfo = new();
        if (!dryRun) pathsInfo.EnsureDirectory(pathsInfo.AppsDirectory);
        ManifestRepository repository = new(pathsInfo.AppsDirectory);
        List<RegisterResult> results = Registrar.RegisterMany(paths, pathsInfo.AppsDirectory, repository.Load(),
            new RegisterOptions { DryRun = dryRun, Overwrite = overwrite }, new DesktopShortcutReader());
        foreach (RegisterResult result in results)
        {
            string status = result.Registered ? "OK" : result.Skipped ? "SKIP" : "FAIL";
            string id = string.IsNullOrWhiteSpace(result.Id) ? "-" : result.Id;
            Console.WriteLine(status + "  " + result.Name + " [" + id + "]  " + result.Reason);
            foreach (string note in result.Notes.Where(note => !string.IsNullOrWhiteSpace(note)).Distinct())
                Console.WriteLine("      " + note);
        }
        return results.Any(result => result.Fatal) ? 1 : 0;
    }

    private static int ValidateApps()
    {
        AppCatalogSnapshot snapshot = Catalog().Load();
        if (snapshot.Issues.Count == 0)
        {
            Console.WriteLine("清单正常: " + snapshot.Apps.Count + " 个应用");
            return 0;
        }

        bool errors = false;
        foreach (ManifestIssue issue in snapshot.Issues)
        {
            string level = issue.Level == ManifestIssueLevel.Error ? "错误" : issue.Level == ManifestIssueLevel.Warning ? "警告" : "提示";
            if (issue.Level == ManifestIssueLevel.Error) errors = true;
            Console.WriteLine("[" + level + "] " + issue.Message);
            Console.WriteLine("        " + issue.ManifestPath);
        }

        return errors ? 1 : 0;
    }

    private static async Task<int> ListAppsAsync(bool json)
    {
        using StatusProbe probe = new();
        AppCatalogSnapshot snapshot = Catalog().Load();
        List<object> rows = new();
        foreach (AppManifest app in snapshot.Apps.OrderBy(app => app.Order).ThenBy(app => app.Name, StringComparer.OrdinalIgnoreCase))
        {
            AppStatus status = await probe.ProbeAsync(app).ConfigureAwait(false);
            if (json)
            {
                rows.Add(new
                {
                    id = app.Id,
                    name = app.Name,
                    group = app.Group,
                    profile = app.Profile,
                    state = status.State.ToString().ToLowerInvariant(),
                    detail = status.Detail,
                    directory = app.WorkingDirectory,
                });
            }
            else
            {
                Console.WriteLine((app.Id + "                    ")[..20] + "  " +
                                  StateLabel(status.State).PadRight(4) + "  " + app.Name + "  [" + status.Detail + "]");
            }
        }

        if (json)
            Console.WriteLine(JsonSerializer.Serialize(rows, JsonOptions));

        return 0;
    }

    private static string StateLabel(AppRunState state) => state switch
    {
        AppRunState.Running => "运行中",
        AppRunState.Stopped => "已停止",
        AppRunState.Degraded => "异常",
        _ => "未知",
    };

    private static AppManifest Find(ManifestRepository catalog, string id)
    {
        AppCatalogSnapshot snapshot = catalog.Load();
        AppManifest? app = snapshot.Apps.FirstOrDefault(app =>
            string.Equals(app.Id, id, StringComparison.OrdinalIgnoreCase));
        if (app is null)
            throw new InvalidOperationException("找不到应用: " + id);
        return app;
    }

    private static async Task<int> StatusAsync(string[] args)
    {
        string? id = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal));
        if (string.IsNullOrWhiteSpace(id))
        {
            Console.Error.WriteLine("用法: launcher-hub status <id> [--json]");
            return 2;
        }

        using StatusProbe probe = new();
        AppManifest app = Find(Catalog(), id);
        AppStatus status = await probe.ProbeAsync(app).ConfigureAwait(false);
        if (args.Contains("--json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                id = app.Id,
                state = status.State.ToString().ToLowerInvariant(),
                detail = status.Detail,
                running = status.State == AppRunState.Running,
            }));
        }
        else
        {
            Console.WriteLine(app.Id + ": " + StateLabel(status.State) + " — " + status.Detail);
        }

        return status.State is AppRunState.Running or AppRunState.Degraded ? 0 : 1;
    }

    private static async Task<int> RunAsync(string[] args, string key)
    {
        string? id = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal));
        if (string.IsNullOrWhiteSpace(id))
        {
            Console.Error.WriteLine("用法: launcher-hub " + key + " <id>");
            return 2;
        }

        using StatusProbe probe = new();
        ProcessRunner runner = new(probe);
        AppManifest app = Find(Catalog(), id);
        RunResult result = key == "restart"
            ? await runner.RestartAsync(app).ConfigureAwait(false)
            : await runner.StartAsync(app).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(result.Output)) Console.WriteLine(result.Output);
        if (!string.IsNullOrEmpty(result.Error)) Console.Error.WriteLine(result.Error);
        Console.WriteLine(result.Message);
        return result.Ok ? 0 : 1;
    }

    private static async Task<int> StopAsync(string[] args)
    {
        string? id = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal));
        if (string.IsNullOrWhiteSpace(id))
        {
            Console.Error.WriteLine("用法: launcher-hub stop <id>");
            return 2;
        }

        using StatusProbe probe = new();
        ProcessRunner runner = new(probe);
        AppManifest app = Find(Catalog(), id);
        RunResult result = await runner.StopAsync(app).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(result.Output)) Console.WriteLine(result.Output);
        if (!string.IsNullOrEmpty(result.Error)) Console.Error.WriteLine(result.Error);
        Console.WriteLine(result.Message);
        return result.Ok ? 0 : 1;
    }

    private static async Task<int> AutomationAsync(string[] args)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            PrintHelp();
            return 0;
        }

        string sub = args[0].ToLowerInvariant();
        string[] rest = args.Skip(1).ToArray();
        DesktopAppPaths paths = new();
        ManifestRepository catalog = Catalog();
        AutomationRuntime runtime = new(paths.StateDirectory,
            () => catalog.Load().Apps.ToDictionary(app => app.Id, StringComparer.OrdinalIgnoreCase));
        try
        {
            switch (sub)
            {
                case "status":
                    PrintAutomationStatus(runtime);
                    return 0;
                case "list":
                    PrintAutomationList(runtime);
                    return 0;
                case "enable":
                case "on":
                    await runtime.SetEnabledAsync(true).ConfigureAwait(false);
                    Console.WriteLine("自动化已启用");
                    return 0;
                case "disable":
                case "off":
                    await runtime.SetEnabledAsync(false).ConfigureAwait(false);
                    Console.WriteLine("自动化已停用");
                    return 0;
                case "pause":
                    await runtime.PauseAsync(ParseDuration(rest.FirstOrDefault())).ConfigureAwait(false);
                    Console.WriteLine("自动化已暂停");
                    return 0;
                case "resume":
                    await runtime.ResumeAsync().ConfigureAwait(false);
                    Console.WriteLine("自动化已恢复");
                    return 0;
                case "run":
                    return await AutomationRunAsync(runtime, rest).ConfigureAwait(false);
                default:
                    Console.Error.WriteLine("未知自动化命令: " + sub);
                    return 2;
            }
        }
        finally
        {
            runtime.Dispose();
        }
    }

    private static AutomationRuntime CreateAutomationRuntime()
    {
        DesktopAppPaths paths = new();
        ManifestRepository catalog = Catalog();
        return new AutomationRuntime(paths.StateDirectory,
            () => catalog.Load().Apps.ToDictionary(app => app.Id, StringComparer.OrdinalIgnoreCase));
    }

    private static async Task<int> RulesAsync(string[] args)
    {
        using AutomationRuntime runtime = CreateAutomationRuntime();
        return await AutomationCommands.RulesAsync(runtime, args).ConfigureAwait(false);
    }

    private static async Task<int> ScenesAsync(string[] args)
    {
        using AutomationRuntime runtime = CreateAutomationRuntime();
        return await AutomationCommands.ScenesAsync(runtime, args).ConfigureAwait(false);
    }

    private static void PrintAutomationStatus(AutomationRuntime runtime)
    {
        AutomationConfigSnapshot snapshot = runtime.Snapshot();
        Console.WriteLine("自动化: " + (snapshot.Enabled ? "已启用" : "已停用"));
        Console.WriteLine("规则: " + snapshot.Rules.Count + " 条，场景: " + snapshot.Scenes.Count + " 个");
        if (snapshot.PausedUntil is not null) Console.WriteLine("暂停至: " + snapshot.PausedUntil);
        foreach (AutomationIssue issue in snapshot.Issues)
            Console.WriteLine((issue.Severity == IssueSeverity.Error ? "[错误] " : "[提示] ") + issue.Message);
    }

    private static void PrintAutomationList(AutomationRuntime runtime)
    {
        AutomationConfigSnapshot snapshot = runtime.Snapshot();
        foreach (AutomationRuleInfo rule in snapshot.Rules)
            Console.WriteLine("rule   " + rule.Id + "  " + (rule.Enabled ? "启用" : "停用") + "  " + rule.Name);
        foreach (AutomationSceneInfo scene in snapshot.Scenes)
            Console.WriteLine("scene  " + scene.Id + "  " + (scene.Enabled ? "启用" : "停用") + "  " + scene.Name);
    }

    private static async Task<int> AutomationRunAsync(AutomationRuntime runtime, string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("用法: launcher-hub automation run <rule|scene> <id>");
            return 2;
        }

        string kind = args[0].ToLowerInvariant();
        string id = args[1];
        AutomationRunResult result = kind switch
        {
            "rule" => await runtime.RunRuleAsync(id).ConfigureAwait(false),
            "scene" => await runtime.RunSceneAsync(id).ConfigureAwait(false),
            _ => throw new InvalidOperationException("run 的类型应为 rule 或 scene"),
        };
        Console.WriteLine(result.Detail);
        return result.Ok ? 0 : 1;
    }

    private static async Task<int> UpdateAsync(string[] args)
    {
        string sub = args.FirstOrDefault()?.ToLowerInvariant() ?? "check";
        DesktopAppPaths paths = new();
        string cachePath = UpdateStore.ResolveCachePath(paths.StateDirectory);
        if (sub == "status")
        {
            UpdateCache? cache = UpdateStore.Load(cachePath);
            if (cache is null)
            {
                Console.WriteLine("还没有检查记录");
                return 0;
            }

            Console.WriteLine(JsonSerializer.Serialize(cache, JsonOptions));
            return 0;
        }

        if (sub != "check")
        {
            Console.Error.WriteLine("未知 update 命令: " + sub);
            return 2;
        }

        string? feed = Environment.GetEnvironmentVariable("LAUNCHERHUB_UPDATE_URL");
        string? proxy = Environment.GetEnvironmentVariable("LAUNCHERHUB_UPDATE_PROXY");
        for (int i = 1; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--feed", StringComparison.OrdinalIgnoreCase)) feed = args[i + 1];
            if (string.Equals(args[i], "--proxy", StringComparison.OrdinalIgnoreCase)) proxy = args[i + 1];
        }

        if (!TryResolveCliMirrors(args, out IReadOnlyList<DownloadMirror> mirrors, out string? mirrorError))
        {
            Console.Error.WriteLine(mirrorError);
            return 2;
        }

        UpdateOptions options = new()
        {
            FeedUrl = string.IsNullOrWhiteSpace(feed) ? HubInfo.UpdateFeedUrl : feed,
            Token = Environment.GetEnvironmentVariable("LAUNCHERHUB_UPDATE_TOKEN"),
            Proxy = string.IsNullOrWhiteSpace(proxy) ? null : proxy.Trim(),
            Mirrors = mirrors,
            CachePath = cachePath,
            CurrentVersion = HubInfo.Version,
        };
        using UpdateService service = new();
        UpdateCheckResult result = await service.CheckAsync(options, args.Contains("--force")).ConfigureAwait(false);
        if (args.Contains("--json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
        }
        else if (!result.Ok)
        {
            Console.Error.WriteLine("检查更新失败: " + result.Error);
        }
        else if (result.HasUpdate)
        {
            string via = string.IsNullOrWhiteSpace(result.Via) ? string.Empty : " · 经 " + result.Via;
            Console.WriteLine("发现新版本 " + result.LatestVersion + "（当前 " + result.CurrentVersion + "）" + via);
            if (!string.IsNullOrEmpty(result.Url)) Console.WriteLine(result.Url);
        }
        else
        {
            Console.WriteLine("已是最新版本 " + result.CurrentVersion);
        }

        return result.Ok ? 0 : 1;
    }

    /// <summary>
    /// Resolves mirrors for <c>update check</c>: explicit <c>--mirror</c> entries win, then
    /// <c>--no-mirror</c>, then <c>LAUNCHERHUB_UPDATE_MIRRORS</c> (or <c>off</c> to disable),
    /// otherwise the built-in defaults (gh-proxy.com primary, ghfast.top backup).
    /// </summary>
    private static bool TryResolveCliMirrors(
        string[] args,
        out IReadOnlyList<DownloadMirror> mirrors,
        out string? error)
    {
        mirrors = DownloadMirrorPolicy.Defaults;
        error = null;
        List<string> custom = new();
        bool disable = false;
        for (int i = 1; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--no-mirror", StringComparison.OrdinalIgnoreCase)) disable = true;
            if (string.Equals(args[i], "--mirror", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                custom.Add(args[i + 1]);
        }
        if (disable && custom.Count > 0)
        {
            error = "--no-mirror 与 --mirror 不能同时使用";
            return false;
        }
        if (disable)
        {
            mirrors = Array.Empty<DownloadMirror>();
            return true;
        }
        if (custom.Count > 0)
        {
            List<string> invalid = new();
            IReadOnlyList<DownloadMirror> parsed = DownloadMirrorPolicy.Parse(string.Join("\n", custom), invalid);
            if (invalid.Count > 0)
            {
                error = "加速镜像地址无效: " + string.Join("、", invalid);
                return false;
            }
            mirrors = parsed;
            return true;
        }
        string? env = Environment.GetEnvironmentVariable("LAUNCHERHUB_UPDATE_MIRRORS");
        if (string.IsNullOrWhiteSpace(env)) return true;
        string value = env!.Trim();
        if (value.Equals("off", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            value == "0")
        {
            mirrors = Array.Empty<DownloadMirror>();
            return true;
        }
        mirrors = DownloadMirrorPolicy.Resolve(value, enabled: true);
        return true;
    }

    private static TimeSpan ParseDuration(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return TimeSpan.FromMinutes(30);
        if (value.EndsWith('m') && int.TryParse(value[..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes))
            return TimeSpan.FromMinutes(Math.Clamp(minutes, 1, 24 * 60));
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int raw))
            return TimeSpan.FromMinutes(Math.Clamp(raw, 1, 24 * 60));
        if (TimeSpan.TryParseExact(value, @"hh\:mm", CultureInfo.InvariantCulture, out TimeSpan time))
        {
            TimeSpan now = DateTime.Now.TimeOfDay;
            TimeSpan span = time > now ? time - now : time + TimeSpan.FromDays(1) - now;
            return span;
        }
        throw new InvalidOperationException("无法识别暂停时长: " + value + "（示例: 30m、90、18:30）");
    }
}
