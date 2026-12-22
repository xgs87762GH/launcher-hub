using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace LauncherHub.Core
{
    /// <summary>Canonical paths for everything the automation runtime writes.</summary>
    internal static class AutomationPaths
    {
        public static string StateDirectory(ManifestStore store)
        {
            var settings = SettingsStore.DefaultPath(store.AppsDirectory);
            var dir = Path.GetDirectoryName(Path.GetFullPath(settings));
            return string.IsNullOrEmpty(dir) ? Directory.GetCurrentDirectory() : dir;
        }

        public static string Root(ManifestStore store)
        {
            return Path.Combine(StateDirectory(store), "automation");
        }

        public static string StatusFile(ManifestStore store) { return Path.Combine(Root(store), "status.json"); }
        public static string RequestFile(ManifestStore store) { return Path.Combine(Root(store), "request.json"); }
        public static string CancelFile(ManifestStore store) { return Path.Combine(Root(store), "cancel.txt"); }
        public static string DaemonPidFile(ManifestStore store) { return Path.Combine(Root(store), "daemon.pid"); }

        public static string Ensure(ManifestStore store)
        {
            var dir = Root(store);
            if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>Loaded settings + config + engine factory shared by the GUI, the CLI and the daemon.</summary>
    internal sealed class AutomationContext
    {
        public ManifestStore Store { get; private set; }
        public HubSettings Settings { get; private set; }
        public AutomationConfig Config { get; private set; }
        public List<AutomationIssue> Issues { get; private set; }
        public string SettingsPath { get; private set; }
        public string ConfigPath { get; private set; }
        public string StateDirectory { get; private set; }
        public bool ConfigCreated { get; private set; }
        public DateTime ConfigWriteTime { get; private set; }

        private Dictionary<string, AppManifest> _apps;

        private AutomationContext() { }

        public static AutomationContext Load(ManifestStore store)
        {
            var ctx = new AutomationContext();
            ctx.Store = store;
            ctx.SettingsPath = SettingsStore.DefaultPath(store.AppsDirectory);
            string loadError;
            ctx.Settings = SettingsStore.Load(ctx.SettingsPath, out loadError);
            if (ctx.Settings == null) ctx.Settings = HubSettings.Default();
            ctx.StateDirectory = Path.GetDirectoryName(Path.GetFullPath(ctx.SettingsPath));
            ctx.ConfigPath = AutomationStore.PathFor(ctx.SettingsPath);
            ctx.RefreshApps();
            ctx.ReloadConfig();
            ctx.MigrateLegacyAutomationSettings();
            return ctx;
        }

        /// <summary>
        /// 0.9.9 exposed automation on/off through state\settings.json while the engine read
        /// state\automation.json; the CLI switch therefore did nothing. Fold that old block
        /// into the config once, then let SettingsStore.Save drop it from settings.json.
        /// </summary>
        private void MigrateLegacyAutomationSettings()
        {
            bool configChanged = false;
            if (!Settings.Automation.Enabled && Config.Enabled)
            {
                Config.Enabled = false;
                configChanged = true;
            }
            var legacyPause = Settings.Automation.PausedUntil;
            if (legacyPause.HasValue && legacyPause.Value > DateTime.Now
                && (!Config.PausedUntil.HasValue || Config.PausedUntil.Value < legacyPause.Value))
            {
                Config.PausedUntil = legacyPause;
                configChanged = true;
            }

            if (configChanged)
            {
                try { SaveConfig(); }
                catch (Exception) { }
            }

            if (!Settings.Automation.Enabled || Settings.Automation.PausedUntil.HasValue)
            {
                Settings.Automation.Enabled = true;
                Settings.Automation.PausedUntil = null;
                try { SettingsStore.Save(SettingsPath, Settings); }
                catch (Exception) { }
            }
        }

        public Dictionary<string, AppManifest> AppsMap { get { return _apps; } }

        public void RefreshApps()
        {
            var map = new Dictionary<string, AppManifest>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var result in Store.LoadAll())
                {
                    if (result.App == null || result.Fatal) continue;
                    map[result.App.Id] = result.App;
                }
            }
            catch (Exception)
            {
                // Keep whatever was loaded; the engine logs per-target probe failures itself.
            }
            _apps = map;
        }

        public void ReloadConfig()
        {
            List<AutomationIssue> issues;
            bool created;
            Config = AutomationStore.Load(ConfigPath, _apps, Settings.Startup.StartApps, out issues, out created);
            Issues = issues;
            ConfigCreated = created;
            try { ConfigWriteTime = File.GetLastWriteTimeUtc(ConfigPath); } catch (Exception) { ConfigWriteTime = DateTime.MinValue; }
        }

        public void SaveConfig()
        {
            AutomationStore.Save(ConfigPath, Config);
            try { ConfigWriteTime = File.GetLastWriteTimeUtc(ConfigPath); } catch (Exception) { }
        }

        public bool ConfigChangedOnDisk()
        {
            try
            {
                if (!File.Exists(ConfigPath)) return false;
                return File.GetLastWriteTimeUtc(ConfigPath) != ConfigWriteTime;
            }
            catch (Exception) { return false; }
        }

        public HubAutomationLog CreateLog()
        {
            return new HubAutomationLog(AutomationPaths.Ensure(Store));
        }

        public AutomationEngine CreateEngine(string owner, bool interactive)
        {
            var engine = new AutomationEngine(() => _apps, new ProcessAutomationActions(),
                new SystemClock(), new SystemIdleSource(), new SystemProcessSource(), CreateLog())
            {
                OwnerName = owner,
                Interactive = interactive,
                TickSeconds = 5
            };
            engine.SetConfig(Config);
            return engine;
        }

        public string AppsDirectoryForManifest { get { return Store.AppsDirectory; } }
    }

    /// <summary>Snapshot published by the daemon so the GUI and the CLI can render live state.</summary>
    internal sealed class AutomationStatus
    {
        public bool EngineRunning;
        public bool Fresh;
        public string Owner = "";
        public int Pid;
        public DateTime UpdatedAt = DateTime.MinValue;
        public bool Enabled = true;
        public string PausedText = "";
        public DateTime? PausedUntil;
        public DateTime LastTick = DateTime.MinValue;
        public int RuleCount;
        public int SceneCount;
        public List<AutomationRuleStatus> Rules = new List<AutomationRuleStatus>();
        public List<AutomationScene> Scenes = new List<AutomationScene>();
        public List<string> Pending = new List<string>();

        public bool HasSnapshot { get { return UpdatedAt != DateTime.MinValue; } }

        public static AutomationStatus Read(ManifestStore store, int maxAgeSeconds = 30)
        {
            var status = new AutomationStatus();
            try
            {
                var path = AutomationPaths.StatusFile(store);
                if (!File.Exists(path)) return status;
                var map = Json.ParseObject(File.ReadAllText(path, Encoding.UTF8));
                status.Owner = Json.Str(map, "owner", "");
                status.Pid = Json.Int(map, "pid", 0);
                status.EngineRunning = Json.Bool(map, "engineRunning", false);
                status.Enabled = Json.Bool(map, "enabled", true);
                status.PausedText = Json.Str(map, "pausedText", "");
                status.RuleCount = Json.Int(map, "ruleCount", 0);
                status.SceneCount = Json.Int(map, "sceneCount", 0);
                status.UpdatedAt = ParseTime(Json.Str(map, "updatedAt", ""));
                var paused = Json.Str(map, "pausedUntil", null);
                if (!string.IsNullOrEmpty(paused)) status.PausedUntil = ParseTime(paused);
                status.LastTick = ParseTime(Json.Str(map, "lastTick", ""));

                var rules = Json.Get(map, "rules") as System.Collections.IEnumerable;
                if (rules != null)
                {
                    foreach (var item in rules)
                    {
                        var d = item as Dictionary<string, object>;
                        if (d == null) continue;
                        status.Rules.Add(new AutomationRuleStatus
                        {
                            Id = Json.Str(d, "id", ""),
                            Name = Json.Str(d, "name", ""),
                            Enabled = Json.Bool(d, "enabled", true),
                            Kind = Json.Str(d, "kind", ""),
                            Summary = Json.Str(d, "summary", ""),
                            Targets = Json.Str(d, "targets", ""),
                            OnExit = Json.Str(d, "onExit", ""),
                            Confirm = Json.Str(d, "confirm", ""),
                            Priority = Json.Str(d, "priority", ""),
                            NextText = Json.Str(d, "nextText", ""),
                            LastResult = Json.Str(d, "lastResult", ""),
                            Suspended = Json.Bool(d, "suspended", false),
                            SuspendReason = Json.Str(d, "suspendReason", ""),
                            Failures = Json.Int(d, "failures", 0)
                        });
                    }
                }
                var scenes = Json.Get(map, "scenes") as System.Collections.IEnumerable;
                if (scenes != null)
                {
                    foreach (var item in scenes)
                    {
                        var d = item as Dictionary<string, object>;
                        if (d != null) status.Scenes.Add(AutomationScene.FromMap(d));
                    }
                }
                var pending = Json.Get(map, "pending") as System.Collections.IEnumerable;
                if (pending != null)
                    foreach (var item in pending)
                    {
                        var text = item as string;
                        if (!string.IsNullOrEmpty(text)) status.Pending.Add(text);
                    }

                status.Fresh = status.UpdatedAt != DateTime.MinValue &&
                    (DateTime.Now - status.UpdatedAt).TotalSeconds <= maxAgeSeconds;
            }
            catch (Exception)
            {
                status.Fresh = false;
            }
            return status;
        }

        private static DateTime ParseTime(string text)
        {
            DateTime value;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out value)) return value;
            return DateTime.MinValue;
        }

        public static void Write(ManifestStore store, AutomationSnapshot snapshot, bool running, string owner, IEnumerable<string> pending)
        {
            try
            {
                AutomationPaths.Ensure(store);
                var map = snapshot == null ? new Dictionary<string, object>() : snapshot.ToMap();
                map["engineRunning"] = running;
                map["owner"] = owner ?? "";
                map["pid"] = Process.GetCurrentProcess().Id;
                map["updatedAt"] = DateTime.Now.ToString("s");
                map["pending"] = pending == null ? new List<object>() : pending.Cast<object>().ToList();
                AtomicFile.WriteAllText(AutomationPaths.StatusFile(store), JsonWriter.Pretty(map), new UTF8Encoding(false));
            }
            catch (Exception)
            {
                // Status is a best-effort view; the log remains the source of truth.
            }
        }
    }

    /// <summary>File-based control channel between the GUI/CLI and the daemon.</summary>
    internal static class AutomationControl
    {
        public static void RequestRun(ManifestStore store, string kind, string id)
        {
            AutomationPaths.Ensure(store);
            var map = new Dictionary<string, object> { { "kind", kind ?? "rule" }, { "id", id ?? "" }, { "at", DateTime.Now.ToString("s") } };
            AtomicFile.WriteAllText(AutomationPaths.RequestFile(store), JsonWriter.Pretty(map), new UTF8Encoding(false));
        }

        public static Dictionary<string, object> TakeRequest(ManifestStore store)
        {
            var path = AutomationPaths.RequestFile(store);
            if (!File.Exists(path)) return null;
            try
            {
                var map = Json.ParseObject(File.ReadAllText(path, Encoding.UTF8));
                File.Delete(path);
                return map;
            }
            catch (Exception)
            {
                try { File.Delete(path); } catch (Exception) { }
                return null;
            }
        }

        public static void RequestCancel(ManifestStore store, string targetId)
        {
            AutomationPaths.Ensure(store);
            var path = AutomationPaths.CancelFile(store);
            var targets = new List<string>();
            try
            {
                if (File.Exists(path)) targets.AddRange(File.ReadAllLines(path, Encoding.UTF8).Where(x => !string.IsNullOrWhiteSpace(x)));
            }
            catch (Exception) { }
            if (!targets.Any(x => string.Equals(x, targetId, StringComparison.OrdinalIgnoreCase))) targets.Add(targetId);
            AtomicFile.WriteAllLines(path, targets, new UTF8Encoding(false));
        }

        public static bool ConsumeCancel(ManifestStore store, string targetId)
        {
            var path = AutomationPaths.CancelFile(store);
            if (!File.Exists(path)) return false;
            try
            {
                var targets = File.ReadAllLines(path, Encoding.UTF8).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
                var hit = targets.Any(x => string.Equals(x, targetId, StringComparison.OrdinalIgnoreCase));
                if (!hit) return false;
                var rest = targets.Where(x => !string.Equals(x, targetId, StringComparison.OrdinalIgnoreCase)).ToList();
                if (rest.Count == 0) File.Delete(path);
                else AtomicFile.WriteAllLines(path, rest, new UTF8Encoding(false));
                return true;
            }
            catch (Exception) { return false; }
        }

        public static void ClearCancel(ManifestStore store)
        {
            try
            {
                var path = AutomationPaths.CancelFile(store);
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception) { }
        }
    }

    /// <summary>The always-on automation host. One daemon per user session, owned by a named mutex.</summary>
    internal static class AutomationDaemon
    {
        public const string MutexName = @"Local\LauncherHub.Automation.Daemon";
        public const string StopEventName = @"Local\LauncherHub.Automation.Stop";

        public static int Run(ManifestStore store, bool console)
        {
            using (var mutex = new Mutex(false, MutexName))
            {
                bool owned;
                try { owned = mutex.WaitOne(0, false); }
                catch (AbandonedMutexException) { owned = true; }
                if (!owned)
                {
                    if (console) Console.WriteLine("自动化主机已在运行。");
                    return 0;
                }

                AutomationPaths.Ensure(store);
                var ctx = AutomationContext.Load(store);
                var log = ctx.CreateLog();
                log.Info("自动化主机启动（pid " + Process.GetCurrentProcess().Id + "）");
                WritePid(store);

                EventWaitHandle stop = null;
                try { stop = new EventWaitHandle(false, EventResetMode.AutoReset, StopEventName); }
                catch (Exception ex) { log.Warn("无法创建停止事件: " + ex.Message); }

                AutomationEngine engine = null;
                try
                {
                    var blocked = AutomationStore.HasErrors(ctx.Issues);
                    if (blocked)
                        log.Error("automation config has errors, rules are paused: " + AutomationStore.DescribeIssues(ctx.Issues, 3));

                    engine = ctx.CreateEngine("daemon", false);
                    engine.CancelRequested = target => AutomationControl.ConsumeCancel(store, target);
                    engine.Event += e =>
                    {
                        try { AutomationStatus.Write(store, engine.Snapshot(), true, "daemon", PendingOf(engine)); }
                        catch (Exception) { }
                    };
                    if (!blocked) engine.Start();

                    if (engine.ShouldRunBootRules())
                    {
                        log.Info("执行开机规则");
                        var results = engine.RunBootRules();
                        ctx.Config.BootRulesRan = true;
                        ctx.Config.BootMarker = AutomationBoot.Id;
                        try { ctx.SaveConfig(); } catch (Exception ex) { log.Warn("保存开机标记失败: " + ex.Message); }
                        if (console) PrintResults(results);
                    }

                    // The status file is a UI/CLI view, not a heartbeat protocol. Writing it on
                    // every two-second loop means ~43k snapshots and file replacements a day;
                    // ten seconds stays well inside the 15/30 second freshness windows while
                    // cutting that I/O by five. Engine events still write immediately.
                    var lastStatus = DateTime.MinValue;
                    var lastApps = DateTime.UtcNow;
                    while (true)
                    {
                        if (stop != null && stop.WaitOne(2000)) break;
                        if (stop == null) Thread.Sleep(2000);

                        var now = DateTime.Now;
                        if ((now - lastStatus).TotalSeconds >= 10)
                        {
                            lastStatus = now;
                            AutomationStatus.Write(store, engine.Snapshot(), true, "daemon", PendingOf(engine));
                        }

                        if (ctx.ConfigChangedOnDisk())
                        {
                            ctx.ReloadConfig();
                            engine.SetConfig(ctx.Config);
                            var reloadBlocked = AutomationStore.HasErrors(ctx.Issues);
                            if (reloadBlocked != blocked)
                            {
                                if (reloadBlocked)
                                    log.Error("automation config became invalid, rules paused: " + AutomationStore.DescribeIssues(ctx.Issues, 3));
                                else
                                    log.Info("automation config is valid again, rules resumed");
                                blocked = reloadBlocked;
                                if (blocked) engine.Stop(); else engine.Start();
                            }
                            log.Info("自动化配置已重新加载");
                        }

                        var request = AutomationControl.TakeRequest(store);
                        if (request != null)
                        {
                            var kind = Json.Str(request, "kind", "rule");
                            var id = Json.Str(request, "id", "");
                            List<AutomationExecution> results;
                            if (kind == "scene") results = engine.ExecuteScene(id);
                            else results = new List<AutomationExecution> { engine.ExecuteRule(id) };
                            if (console) PrintResults(results);
                            AutomationStatus.Write(store, engine.Snapshot(), true, "daemon", PendingOf(engine));
                        }

                        if ((DateTime.UtcNow - lastApps).TotalSeconds >= 30)
                        {
                            lastApps = DateTime.UtcNow;
                            ctx.RefreshApps();
                        }
                    }

                    log.Info("自动化主机收到停止信号");
                }
                catch (Exception ex)
                {
                    log.Error("自动化主机异常: " + ex);
                    if (console) Console.Error.WriteLine(ex.Message);
                    return 1;
                }
                finally
                {
                    if (engine != null)
                    {
                        try { AutomationStatus.Write(store, engine.Snapshot(), false, "daemon", null); } catch (Exception) { }
                        engine.Dispose();
                    }
                    if (stop != null) stop.Close();
                    RemovePid(store);
                }
                return 0;
            }
        }

        private static List<string> PendingOf(AutomationEngine engine)
        {
            var list = new List<string>();
            if (engine == null) return list;
            try
            {
                foreach (var rule in engine.Config.Rules)
                    foreach (var target in rule.Then.Targets)
                        if (engine.HasPendingStop(target)) list.Add(target);
            }
            catch (Exception) { }
            return list;
        }

        public static void SignalStop(ManifestStore store)
        {
            try
            {
                EventWaitHandle handle;
                if (EventWaitHandle.TryOpenExisting(StopEventName, out handle))
                {
                    handle.Set();
                    handle.Close();
                }
            }
            catch (Exception) { }
        }

        public static bool EnsureRunning(ManifestStore store, int waitMs, string settingsPath = null)
        {
            if (AutomationStatus.Read(store, 15).Fresh) return true;
            try
            {
                var exe = AutoStart.ExecutablePath;
                ProcessStartInfo psi;
                if (string.Equals(Path.GetFileName(exe), "hub.exe", StringComparison.OrdinalIgnoreCase))
                    psi = new ProcessStartInfo(exe, "--automation-daemon");
                else
                    psi = new ProcessStartInfo(exe, "automation daemon");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory;

                // The daemon is a separate process: inherit the caller's concrete apps and
                // state roots instead of letting it rediscover a different installation.
                // This matters for --apps/--settings, portable folders and test sandboxes.
                var effectiveSettings = string.IsNullOrEmpty(settingsPath)
                    ? SettingsStore.DefaultPath(store.AppsDirectory)
                    : Path.GetFullPath(settingsPath);
                var stateDir = Path.GetDirectoryName(effectiveSettings);
                psi.EnvironmentVariables[ManifestStore.EnvVar] = store.AppsDirectory;
                if (!string.IsNullOrEmpty(stateDir))
                    psi.EnvironmentVariables[SettingsStore.EnvVar] = stateDir;
                Process.Start(psi);
            }
            catch (Exception)
            {
                return false;
            }

            var deadline = DateTime.UtcNow.AddMilliseconds(waitMs);
            while (DateTime.UtcNow < deadline)
            {
                if (AutomationStatus.Read(store, 15).Fresh) return true;
                Thread.Sleep(150);
            }
            return AutomationStatus.Read(store, 15).Fresh;
        }

        private static void WritePid(ManifestStore store)
        {
            try { File.WriteAllText(AutomationPaths.DaemonPidFile(store), Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture)); }
            catch (Exception) { }
        }

        private static void RemovePid(ManifestStore store)
        {
            try
            {
                var path = AutomationPaths.DaemonPidFile(store);
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception) { }
        }

        public static void PrintResults(List<AutomationExecution> results)
        {
            foreach (var r in results)
            {
                var mark = r.Skipped ? "空白" : (r.Ok ? "ok" : "失败");
                Console.WriteLine("  " + mark + " " + r.TargetId + " " + r.Action + " " + r.Detail);
            }
        }
    }
}
