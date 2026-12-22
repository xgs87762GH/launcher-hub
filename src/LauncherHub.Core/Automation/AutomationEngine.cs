#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using LauncherHub.Core.Manifests;

namespace LauncherHub.Core
{
    internal sealed class AutomationDecision
    {
        public string TargetId;
        public string RuleId;
        public string RuleName;
        public bool Start;
        public RuleActionKind Action = RuleActionKind.None;
        public string Reason;
        public int Priority;
        public bool Allowed = true;
        public string DeniedReason;
        public bool Edge;
        public bool NoOp;
        public bool Manual;
        public string SceneId;

        public string Describe()
        {
            var what = Start ? "启动" : "停止";
            if (!Allowed) return "跳过 " + TargetId + "（" + (DeniedReason ?? "未允许") + "）";
            return what + " " + TargetId + "（" + RuleName + "：" + Reason + "）";
        }
    }

    internal sealed class AutomationExecution
    {
        public string TargetId;
        public string RuleId;
        public string Action;
        public bool Ok;
        public bool Skipped;
        public string Detail = "";
        public int DurationMs;
    }

    internal sealed class AutomationEvent
    {
        public DateTime Time;
        public string Kind;
        public string RuleId;
        public string RuleName;
        public string TargetId;
        public string Message;
        public int Seconds;
    }

    internal sealed class AutomationRuleStatus
    {
        public string Id;
        public string Name;
        public bool Enabled;
        public string Kind;
        public string Summary;
        public string Targets;
        public string OnExit;
        public string Confirm;
        public string Priority;
        public string NextText;
        public string LastResult;
        public bool Suspended;
        public string SuspendReason;
        public int Failures;

        public Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object>
            {
                { "id", Id },
                { "name", Name },
                { "enabled", Enabled },
                { "kind", Kind },
                { "summary", Summary },
                { "targets", Targets },
                { "onExit", OnExit },
                { "confirm", Confirm },
                { "priority", Priority },
                { "nextText", NextText },
                { "lastResult", LastResult },
                { "suspended", Suspended },
                { "suspendReason", SuspendReason },
                { "failures", Failures }
            };
        }
    }

    internal sealed class AutomationSnapshot
    {
        public bool Enabled;
        public bool EngineRunning;
        public string Owner = "";
        public DateTime? PausedUntil;
        public string PausedText = "";
        public DateTime LastTick;
        public int RuleCount;
        public int SceneCount;
        public List<AutomationRuleStatus> Rules = new List<AutomationRuleStatus>();
        public List<AutomationScene> Scenes = new List<AutomationScene>();

        public Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object>
            {
                { "enabled", Enabled },
                { "engineRunning", EngineRunning },
                { "owner", Owner },
                { "pausedUntil", PausedUntil.HasValue ? (object)PausedUntil.Value.ToString("s") : null },
                { "pausedText", PausedText },
                { "lastTick", LastTick.ToString("s") },
                { "ruleCount", RuleCount },
                { "sceneCount", SceneCount },
                { "rules", Rules.Select(x => (object)x.ToMap()).ToList() },
                { "scenes", Scenes.Select(x => (object)x.ToMap()).ToList() }
            };
        }
    }

    internal sealed class AttemptState
    {
        public int Failures;
        public DateTime NextAttempt = DateTime.MinValue;
    }

    /// <summary>
    /// The convergence engine. It never owns a child process: it compares the desired state the
    /// rules declare with the state the probes report, then asks the same ProcessRunner the UI
    /// uses to start/stop. All I/O (clock, idle, process table, actions, log) is injected, which
    /// keeps the decision logic deterministic and testable.
    /// </summary>
    internal sealed class AutomationEngine : IDisposable
    {
        private readonly object _gate = new object();
        private readonly Func<IDictionary<string, AppManifest>> _apps;
        private readonly IAutomationActions _actions;
        private readonly IAutomationClock _clock;
        private readonly IIdleSource _idle;
        private readonly IProcessSource _process;
        private readonly IAutomationLog _log;

        private AutomationConfig _config = new AutomationConfig();
        private bool _running;
        private Thread _thread;
        private readonly ManualResetEventSlim _wake = new ManualResetEventSlim(false);
        private volatile bool _stopping;

        private DateTime _lastTick;
        private readonly Dictionary<string, bool> _windowInside = new Dictionary<string, bool>();
        private readonly Dictionary<string, bool> _processInside = new Dictionary<string, bool>();
        private readonly Dictionary<string, bool> _idleInside = new Dictionary<string, bool>();
        private readonly Dictionary<string, DateTime> _clockFired = new Dictionary<string, DateTime>();
        private readonly Dictionary<string, string> _startedBy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _overrides = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        // Targets whose countdown stop was cancelled: the window edge is already consumed, so the
        // engine must keep retrying the "left the window" stop until it completes.
        private readonly HashSet<string> _stopRetry = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AttemptState> _attempts = new Dictionary<string, AttemptState>();
        private readonly Dictionary<string, string> _suspended = new Dictionary<string, string>();
        private readonly Dictionary<string, string> _lastResult = new Dictionary<string, string>();
        private readonly Dictionary<string, DateTime> _lastResultAt = new Dictionary<string, DateTime>();
        private readonly HashSet<string> _inflight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _loggedDenials = new HashSet<string>();
        private readonly Dictionary<string, DateTime> _stopDeadline = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _stopCancelled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public int TickSeconds = 15;
        /// <summary>Seconds between "about to stop" and the stop, so a human can cancel. 0 = immediate.</summary>
        public int StopCountdownSeconds;
        public bool Interactive;
        public string OwnerName = "gui";

        /// <summary>Optional probe used by the countdown, e.g. "the user pressed cancel in the GUI".</summary>
        public Func<string, bool> CancelRequested;

        public event Action<AutomationEvent> Event;

        public AutomationEngine(Func<IDictionary<string, AppManifest>> apps, IAutomationActions actions,
            IAutomationClock clock, IIdleSource idle, IProcessSource process, IAutomationLog log)
        {
            _apps = apps;
            _actions = actions ?? new ProcessAutomationActions();
            _clock = clock ?? new SystemClock();
            _idle = idle ?? new SystemIdleSource();
            _process = process ?? new SystemProcessSource();
            _log = log ?? new MemoryAutomationLog();
            // Without a baseline the first Tick scans back to DateTime.MinValue and replays
            // yesterday's clock event; anchoring the baseline at construction avoids that burst.
            lock (_gate) { _lastTick = _clock.Now; }
        }

        public bool Running { get { return _running; } }
        public AutomationConfig Config { get { lock (_gate) return _config; } }
        public DateTime LastTick { get { lock (_gate) return _lastTick; } }

        public void SetConfig(AutomationConfig config)
        {
            lock (_gate)
            {
                _config = config ?? new AutomationConfig();
                PruneStateLocked();
                // Editing a rule is also how a user un-suspends it.
                foreach (var rule in _config.Rules)
                {
                    if (!_suspended.ContainsKey(rule.Id)) continue;
                    string reason;
                    _suspended.TryGetValue(rule.Id, out reason);
                    foreach (var key in _attempts.Keys
                        .Where(k => k.StartsWith(rule.Id + "|", StringComparison.Ordinal)).ToList())
                    {
                        _attempts[key].Failures = 0;
                        _attempts[key].NextAttempt = DateTime.MinValue;
                    }
                    _suspended.Remove(rule.Id);
                    _log.Info("规则解除暂停: " + rule.Id + "（配置已更新）");
                }
            }
            _wake.Set();
        }

        /// <summary>
        /// Drops bookkeeping for rules/targets that no longer exist. Without this, deleting a
        /// rule left its suspension/attempt/clock entries in memory for the daemon's lifetime.
        /// Caller must hold _gate. In-flight executions are intentionally not touched.
        /// </summary>
        private void PruneStateLocked()
        {
            var ruleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var targetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in _config.Rules)
            {
                if (rule == null) continue;
                ruleIds.Add(rule.Id);
                if (rule.Then == null || rule.Then.Targets == null) continue;
                foreach (var target in rule.Then.Targets) targetIds.Add(target);
            }
            foreach (var scene in _config.Scenes)
            {
                if (scene == null || scene.Targets == null) continue;
                foreach (var target in scene.Targets) if (target != null) targetIds.Add(target.Target);
            }

            foreach (var key in _windowInside.Keys.ToList()) if (!ruleIds.Contains(key)) _windowInside.Remove(key);
            foreach (var key in _processInside.Keys.ToList()) if (!ruleIds.Contains(key)) _processInside.Remove(key);
            foreach (var key in _idleInside.Keys.ToList()) if (!ruleIds.Contains(key)) _idleInside.Remove(key);
            foreach (var key in _clockFired.Keys.ToList()) if (!ruleIds.Contains(key)) _clockFired.Remove(key);
            foreach (var key in _suspended.Keys.ToList()) if (!ruleIds.Contains(key)) _suspended.Remove(key);
            foreach (var key in _attempts.Keys.ToList())
            {
                int sep = key.IndexOf('|');
                if (sep <= 0 || !ruleIds.Contains(key.Substring(0, sep))) _attempts.Remove(key);
            }
            _loggedDenials.RemoveWhere(k =>
            {
                int sep = k.IndexOf('|');
                return sep <= 0 || !ruleIds.Contains(k.Substring(0, sep));
            });

            foreach (var key in _startedBy.Keys.ToList()) if (!targetIds.Contains(key)) _startedBy.Remove(key);
            foreach (var key in _overrides.Keys.ToList()) if (!targetIds.Contains(key)) _overrides.Remove(key);
            foreach (var key in _lastResult.Keys.ToList()) if (!targetIds.Contains(key)) _lastResult.Remove(key);
            foreach (var key in _lastResultAt.Keys.ToList()) if (!targetIds.Contains(key)) _lastResultAt.Remove(key);
            foreach (var key in _stopRetry.ToList()) if (!targetIds.Contains(key)) _stopRetry.Remove(key);
            foreach (var key in _stopCancelled.ToList()) if (!targetIds.Contains(key)) _stopCancelled.Remove(key);
        }

        public void Start()
        {
            if (_running) return;
            _stopping = false;
            _running = true;
            lock (_gate)
            {
                _lastTick = _clock.Now;
            }
            _thread = new Thread(Loop) { IsBackground = true, Name = "launcher-hub-automation" };
            _thread.Start();
            _log.Info("自动化引擎启动（tick " + TickSeconds + "s，宿主 " + OwnerName + "）");
        }

        public void Stop()
        {
            if (!_running) return;
            _stopping = true;
            _wake.Set();
            var thread = _thread;
            if (thread != null) thread.Join(5000);
            _running = false;
            _thread = null;
            _log.Info("自动化引擎停止");
        }

        public void Dispose()
        {
            Stop();
            _wake.Dispose();
        }

        private void Loop()
        {
            while (!_stopping)
            {
                try
                {
                    _wake.Wait(TickSeconds * 1000);
                    _wake.Reset();
                    if (_stopping) break;
                    Tick();
                }
                catch (Exception ex)
                {
                    _log.Error("引擎循环异常: " + ex.Message);
                    try { Thread.Sleep(1000); } catch (Exception) { }
                }
            }
        }

        /// <summary>One evaluation + execution pass (also used by the CLI and the self test).</summary>
        public List<AutomationExecution> Tick()
        {
            var now = _clock.Now;
            var decisions = Evaluate(now, false);
            var results = Execute(decisions, false);
            lock (_gate)
            {
                _lastTick = now;
            }
            return results;
        }

        public List<AutomationExecution> TickOnce(bool waitGrace)
        {
            var now = _clock.Now;
            var decisions = Evaluate(now, false);
            var results = Execute(decisions, !waitGrace);
            lock (_gate)
            {
                _lastTick = now;
            }
            return results;
        }

        /// <summary>Decision-only pass; never touches the app processes.</summary>
        public List<AutomationDecision> EvaluateOnce(DateTime now)
        {
            return Evaluate(now, true);
        }

        private List<AutomationDecision> Evaluate(DateTime now, bool baseline)
        {
            var decisions = new List<AutomationDecision>();
            AutomationConfig config;
            lock (_gate) config = _config;

            if (config == null) return decisions;
            if (!config.Enabled || config.IsPaused(now))
            {
                RememberOnly(config, now);
                return decisions;
            }

            IDictionary<string, AppManifest> apps;
            try { apps = _apps() ?? new Dictionary<string, AppManifest>(); }
            catch (Exception ex)
            {
                _log.Error("读取应用清单失败: " + ex.Message);
                return decisions;
            }

            var idleFor = SafeIdle();
            HashSet<string> images = null;
            if (config.Rules.Any(r => r.Enabled && r.When.Kind == TriggerKind.Process))
            {
                try { images = _process.Images() ?? new HashSet<string>(); }
                catch (Exception ex)
                {
                    _log.Warn("读取进程表失败: " + ex.Message);
                    images = new HashSet<string>();
                }
            }

            var runningCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var ordered = config.Rules
                .Where(r => r.Enabled && r.When.Kind != TriggerKind.HubStart)
                .OrderByDescending(r => r.Priority)
                .ThenBy(r => r.Id, StringComparer.Ordinal)
                .ToList();

            foreach (var rule in ordered)
            {
                lock (_gate)
                {
                    string suspended;
                    if (_suspended.TryGetValue(rule.Id, out suspended)) continue;
                }
                switch (rule.When.Kind)
                {
                    case TriggerKind.Window:
                        EvaluateWindow(rule, now, apps, runningCache, decisions, baseline);
                        break;
                    case TriggerKind.Clock:
                        EvaluateClock(rule, now, apps, decisions, baseline);
                        break;
                    case TriggerKind.Process:
                        EvaluateProcess(rule, now, apps, images ?? new HashSet<string>(), decisions, baseline);
                        break;
                    case TriggerKind.Idle:
                        EvaluateIdle(rule, now, apps, idleFor, decisions, baseline);
                        break;
                }
            }

            decisions = ResolveConflicts(decisions);
            foreach (var decision in decisions) ApplyGuards(decision, now, apps, idleFor, runningCache);
            return decisions.OrderBy(d => d.Start ? 1 : 0)
                .ThenBy(d => d.TargetId, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// One action per target per tick. A higher-priority rule wins; equal priorities prefer
        /// the stop (safer) and then the lower rule id, so the winner is deterministic.
        /// </summary>
        private static List<AutomationDecision> ResolveConflicts(List<AutomationDecision> decisions)
        {
            var winners = new List<AutomationDecision>();
            foreach (var group in decisions.GroupBy(d => d.TargetId, StringComparer.OrdinalIgnoreCase))
            {
                AutomationDecision best = null;
                foreach (var candidate in group)
                {
                    if (best == null) { best = candidate; continue; }
                    if (candidate.Priority > best.Priority) { best = candidate; continue; }
                    if (candidate.Priority < best.Priority) continue;
                    if (best.Start && !candidate.Start) { best = candidate; continue; }
                    if (best.Start == candidate.Start &&
                        string.Compare(candidate.RuleId, best.RuleId, StringComparison.Ordinal) < 0) best = candidate;
                }
                if (best != null) winners.Add(best);
            }
            return winners;
        }

        /// <summary>While paused/disabled the engine still watches edges, so resuming does not replay them.</summary>
        private void RememberOnly(AutomationConfig config, DateTime now)
        {
            lock (_gate) { _lastTick = now; }
            foreach (var rule in config.Rules)
            {
                if (rule.When.Kind != TriggerKind.Window) continue;
                bool[] days; TimeSpan start, end; string error;
                if (!RuleSchedule.TryWindow(rule.When, out days, out start, out end, out error)) continue;
                DateTime ws, we;
                _windowInside[rule.Id] = RuleSchedule.WindowContains(days, start, end, now, out ws, out we);
            }
        }

        private void EvaluateWindow(AutomationRule rule, DateTime now, IDictionary<string, AppManifest> apps,
            Dictionary<string, bool> runningCache, List<AutomationDecision> decisions, bool baseline)
        {
            bool[] days; TimeSpan start, end; string error;
            if (!RuleSchedule.TryWindow(rule.When, out days, out start, out end, out error))
            {
                LogDeniedOnce(rule.Id + "|when", "规则时间无效: " + error);
                return;
            }
            DateTime windowStart, windowEnd;
            var inside = RuleSchedule.WindowContains(days, start, end, now, out windowStart, out windowEnd);
            bool previous;
            _windowInside.TryGetValue(rule.Id, out previous);
            _windowInside[rule.Id] = inside;

            foreach (var target in rule.Then.Targets)
            {
                AppManifest app;
                if (!apps.TryGetValue(target, out app)) continue;
                if (inside)
                {
                    _stopRetry.Remove(target);
                    if (rule.Then.Desired == DesiredState.None) continue;
                    decisions.Add(NewDecision(rule, target, rule.Then.Desired == DesiredState.Running,
                        "处于时间段 " + RuleSchedule.FormatTime(start) + "-" + RuleSchedule.FormatTime(end), false));
                }
                else if (!baseline && (previous || _stopRetry.Contains(target)) && rule.OnExit == ExitPolicy.Stop && rule.Then.Desired == DesiredState.Running)
                {
                    string startedBy;
                    if (!_startedBy.TryGetValue(target, out startedBy)) continue;
                    decisions.Add(NewDecision(rule, target, false, "离开时间段", true));
                }
            }
        }

        private void EvaluateClock(AutomationRule rule, DateTime now, IDictionary<string, AppManifest> apps,
            List<AutomationDecision> decisions, bool baseline)
        {
            if (baseline) return;
            bool[] days; TimeSpan at; string error;
            if (!RuleSchedule.TryParseDays(rule.When.Days, out days, out error) ||
                !RuleSchedule.TryParseTime(rule.When.At, out at))
            {
                LogDeniedOnce(rule.Id + "|when", "规则时间无效: " + (error ?? "at"));
                return;
            }
            DateTime fire;
            DateTime after;
            lock (_gate) after = _lastTick;
            if (!RuleSchedule.ClockFiresBetween(days, at, after, now, out fire)) return;
            DateTime last;
            if (_clockFired.TryGetValue(rule.Id, out last) && last >= fire) return;
            _clockFired[rule.Id] = fire;

            foreach (var target in rule.Then.Targets)
            {
                AppManifest app;
                if (!apps.TryGetValue(target, out app)) continue;
                var action = rule.Then.Action;
                if (action == RuleActionKind.None)
                    action = rule.Then.Desired == DesiredState.Stopped ? RuleActionKind.Stop : RuleActionKind.Start;
                decisions.Add(NewDecision(rule, target, action != RuleActionKind.Stop,
                    "到达时刻 " + RuleSchedule.FormatTime(at), true, action));
            }
        }

        private void EvaluateProcess(AutomationRule rule, DateTime now, IDictionary<string, AppManifest> apps,
            HashSet<string> images, List<AutomationDecision> decisions, bool baseline)
        {
            if (string.IsNullOrWhiteSpace(rule.When.Image)) return;
            var present = ImagesMatch(images, rule.When.Image.Trim());
            var inside = present == rule.When.Appear;
            bool previous;
            _processInside.TryGetValue(rule.Id, out previous);
            _processInside[rule.Id] = inside;

            if (baseline)
            {
                // An app that is already up when the engine starts is not "appearing"; but the
                // rule's desired state still applies, so convergence is not lost.
                if (inside && rule.Then.Desired != DesiredState.None)
                    foreach (var target in rule.Then.Targets)
                    {
                        AppManifest app;
                        if (!apps.TryGetValue(target, out app)) continue;
                        decisions.Add(NewDecision(rule, target, rule.Then.Desired == DesiredState.Running,
                            "进程" + (present ? "正在运行" : "未运行"), false));
                    }
                return;
            }

            if (inside != previous)
            {
                if (inside && rule.Then.Desired != DesiredState.None)
                {
                    foreach (var target in rule.Then.Targets)
                    {
                        AppManifest app;
                        if (!apps.TryGetValue(target, out app)) continue;
                        decisions.Add(NewDecision(rule, target, rule.Then.Desired == DesiredState.Running,
                            "进程" + (present ? "出现 " : "消失 ") + rule.When.Image, true));
                    }
                }
                else if (!inside && rule.OnExit == ExitPolicy.Stop)
                {
                    foreach (var target in rule.Then.Targets)
                    {
                        AppManifest app;
                        if (!apps.TryGetValue(target, out app)) continue;
                        string startedBy;
                        if (!_startedBy.TryGetValue(target, out startedBy)) continue;
                        decisions.Add(NewDecision(rule, target, false, "进程" + (present ? "出现" : "消失"), true));
                    }
                }
            }
        }

        private void EvaluateIdle(AutomationRule rule, DateTime now, IDictionary<string, AppManifest> apps,
            TimeSpan idleFor, List<AutomationDecision> decisions, bool baseline)
        {
            var threshold = TimeSpan.FromMinutes(Math.Max(1, rule.When.AfterMinutes));
            var inside = idleFor >= threshold;
            bool previous;
            _idleInside.TryGetValue(rule.Id, out previous);
            _idleInside[rule.Id] = inside;

            if (baseline)
            {
                if (inside && rule.Then.Desired != DesiredState.None)
                    foreach (var target in rule.Then.Targets)
                    {
                        AppManifest app;
                        if (!apps.TryGetValue(target, out app)) continue;
                        decisions.Add(NewDecision(rule, target, rule.Then.Desired == DesiredState.Running,
                            "用户已闲置 " + (int)idleFor.TotalMinutes + " 分钟", false));
                    }
                return;
            }

            if (inside != previous)
            {
                if (inside && rule.Then.Desired != DesiredState.None)
                {
                    foreach (var target in rule.Then.Targets)
                    {
                        AppManifest app;
                        if (!apps.TryGetValue(target, out app)) continue;
                        decisions.Add(NewDecision(rule, target, rule.Then.Desired == DesiredState.Running,
                            "用户闲置满 " + rule.When.AfterMinutes + " 分钟", true));
                    }
                }
                else if (!inside && rule.OnExit == ExitPolicy.Stop)
                {
                    foreach (var target in rule.Then.Targets)
                    {
                        AppManifest app;
                        if (!apps.TryGetValue(target, out app)) continue;
                        string startedBy;
                        if (!_startedBy.TryGetValue(target, out startedBy)) continue;
                        decisions.Add(NewDecision(rule, target, false, "用户恢复活动", true));
                    }
                }
            }
        }

        private static AutomationDecision NewDecision(AutomationRule rule, string target, bool start, string reason,
            bool edge, RuleActionKind action = RuleActionKind.None)
        {
            return new AutomationDecision
            {
                TargetId = target,
                RuleId = rule.Id,
                RuleName = rule.Name,
                Start = start,
                Action = action,
                Reason = reason,
                Priority = rule.Priority,
                Edge = edge
            };
        }

        private void ApplyGuards(AutomationDecision d, DateTime now, IDictionary<string, AppManifest> apps,
            TimeSpan idleFor, Dictionary<string, bool> runningCache)
        {
            AppManifest app;
            if (!apps.TryGetValue(d.TargetId, out app))
            {
                d.Allowed = false;
                d.DeniedReason = "应用不存在";
                return;
            }
            var rule = FindRule(d.RuleId);

            if (rule != null && rule.Guards.OnlyIfIdleMinutes > 0 && idleFor < TimeSpan.FromMinutes(rule.Guards.OnlyIfIdleMinutes))
            {
                d.Allowed = false;
                d.DeniedReason = "用户仍活跃（阈值 " + rule.Guards.OnlyIfIdleMinutes + " 分钟）";
                return;
            }

            DateTime until;
            if (d.Start && _overrides.TryGetValue(d.TargetId, out until) && until > now)
            {
                d.Allowed = false;
                d.DeniedReason = "手动操作后暂不接管";
                return;
            }

            AttemptState attempt;
            if (rule != null && _attempts.TryGetValue(AttemptKey(d.RuleId, d.TargetId), out attempt) && attempt.NextAttempt > now)
            {
                d.Allowed = false;
                d.DeniedReason = "失败退避中";
                return;
            }

            var running = IsRunningCached(d.TargetId, app, runningCache);
            if (d.Start)
            {
                if (running) { d.Allowed = false; d.NoOp = true; d.DeniedReason = "已在运行"; }
                else if (!d.Manual && !app.Automation.AllowAutoStart)
                {
                    d.Allowed = false;
                    d.DeniedReason = "manifest 未允许自动启动";
                }
                return;
            }

            if (!running) { d.Allowed = false; d.NoOp = true; d.DeniedReason = "未在运行"; return; }
            if (d.Manual) return;
            if (!app.Automation.AllowAutoStop)
            {
                d.Allowed = false;
                d.DeniedReason = "manifest 未允许自动停止";
                return;
            }
            string startedBy;
            if (_startedBy.TryGetValue(d.TargetId, out startedBy)) return;
            if (rule != null && rule.Guards.OnlyIfStartedBy == "automation")
            {
                d.Allowed = false;
                d.DeniedReason = "该实例不是自动化启动的";
            }
        }

        private AutomationRule FindRule(string id)
        {
            var config = _config;
            return config == null ? null : config.FindRule(id);
        }

        private bool IsRunningCached(string target, AppManifest app, Dictionary<string, bool> cache)
        {
            bool value;
            if (cache.TryGetValue(target, out value)) return value;
            try { value = _actions.IsRunning(app); }
            catch (Exception ex)
            {
                _log.Warn("探测状态失败 " + target + ": " + ex.Message);
                value = false;
            }
            cache[target] = value;
            return value;
        }

        private TimeSpan SafeIdle()
        {
            try
            {
                var value = _idle.IdleFor;
                return value < TimeSpan.Zero ? TimeSpan.Zero : value;
            }
            catch (Exception)
            {
                return TimeSpan.Zero;
            }
        }

        public static bool ImagesMatch(HashSet<string> images, string token)
        {
            if (images == null || images.Count == 0 || string.IsNullOrEmpty(token)) return false;
            var name = token.Trim().ToLowerInvariant();
            if (images.Contains(name)) return true;
            if (!name.EndsWith(".exe") && images.Contains(name + ".exe")) return true;
            if (name.Length >= 3)
            {
                foreach (var image in images)
                    if (image.Contains(name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private List<AutomationExecution> Execute(List<AutomationDecision> decisions, bool skipGrace)
        {
            var results = new List<AutomationExecution>();
            foreach (var d in decisions)
            {
                if (d.NoOp) continue;
                if (!d.Allowed)
                {
                    results.Add(new AutomationExecution
                    {
                        TargetId = d.TargetId,
                        RuleId = d.RuleId,
                        Action = d.Start ? "start" : "stop",
                        Ok = false,
                        Skipped = true,
                        Detail = d.DeniedReason ?? "未允许"
                    });
                    if (_loggedDenials.Add(d.RuleId + "|" + d.TargetId + "|" + d.DeniedReason))
                        _log.Info("跳过 " + d.TargetId + "：" + d.DeniedReason + "（" + d.RuleName + "）");
                    Raise("skip", d.RuleId, d.RuleName, d.TargetId, d.DeniedReason ?? "未允许", 0);
                    continue;
                }
                var executed = ExecuteOne(d, skipGrace);
                if (executed != null) results.Add(executed);
            }
            return results;
        }

        private AutomationExecution ExecuteOne(AutomationDecision d, bool skipGrace)
        {
            lock (_gate)
            {
                if (_inflight.Contains(d.TargetId)) return null;
                _inflight.Add(d.TargetId);
            }
            try
            {
                if (!d.Start && !d.Manual && Interactive && StopCountdownSeconds > 0)
                {
                    var cancelled = WaitCountdown(d);
                    if (cancelled)
                    {
                        lock (_gate)
                        {
                            _overrides[d.TargetId] = _clock.Now.AddMinutes(30);
                            _stopRetry.Add(d.TargetId);
                        }
                        _log.Info("停止被取消: " + d.TargetId + "（" + d.RuleName + "）");
                        Raise("cancelled", d.RuleId, d.RuleName, d.TargetId, "已取消停止", 0);
                        return new AutomationExecution
                        {
                            TargetId = d.TargetId, RuleId = d.RuleId, Action = "stop", Ok = true, Skipped = true, Detail = "已取消"
                        };
                    }
                }

                var rule = FindRule(d.RuleId);
                int grace = rule == null ? 0 : rule.Guards.GraceSeconds;
                if (!skipGrace && grace > 0 && !d.Manual)
                {
                    if (!SleepInterruptible(TimeSpan.FromSeconds(grace))) return null;
                }
                if (_stopping) return null;

                var apps = _apps();
                AppManifest app;
                if (!apps.TryGetValue(d.TargetId, out app)) return Fail(d, "应用不存在", 0);

                var started = DateTime.Now;
                AutomationOutcome outcome;
                string verb;
                if (d.Start)
                {
                    if (d.Action == RuleActionKind.Restart) { outcome = _actions.Restart(app); verb = "重启"; }
                    else if (d.Action == RuleActionKind.Run) { outcome = _actions.RunCommand(app); verb = "执行"; }
                    else { outcome = _actions.Start(app); verb = "启动"; }
                }
                else
                {
                    outcome = _actions.Stop(app);
                    verb = "停止";
                }
                var elapsed = (int)(DateTime.Now - started).TotalMilliseconds;

                if (outcome.Ok)
                {
                    lock (_gate)
                    {
                        if (d.Start) _startedBy[d.TargetId] = string.IsNullOrEmpty(d.SceneId) ? d.RuleId : "scene:" + d.SceneId;
                        else _startedBy.Remove(d.TargetId);
                        if (!d.Start) _stopRetry.Remove(d.TargetId);
                        var key = AttemptKey(d.RuleId, d.TargetId);
                        AttemptState st;
                        if (_attempts.TryGetValue(key, out st))
                        {
                            st.Failures = 0;
                            st.NextAttempt = DateTime.MinValue;
                        }
                        _lastResult[d.TargetId] = verb + "成功 " + DateTime.Now.ToString("HH:mm");
                        _lastResultAt[d.TargetId] = DateTime.Now;
                        _loggedDenials.RemoveWhere(k => k.StartsWith(d.RuleId + "|", StringComparison.Ordinal));
                    }
                    _log.Info(verb + " " + d.TargetId + " 成功（" + d.RuleName + "：" + d.Reason + "） " + outcome.Detail);
                    Raise("ok", d.RuleId, d.RuleName, d.TargetId, verb + "成功", 0);
                    return new AutomationExecution { TargetId = d.TargetId, RuleId = d.RuleId, Action = d.Start ? "start" : "stop", Ok = true, Detail = verb + "成功 " + outcome.Detail, DurationMs = elapsed };
                }
                return Fail(d, outcome.Detail, elapsed);
            }
            catch (Exception ex)
            {
                return Fail(d, ex.Message, 0);
            }
            finally
            {
                lock (_gate) _inflight.Remove(d.TargetId);
            }
        }

        private AutomationExecution Fail(AutomationDecision d, string detail, int elapsed)
        {
            if (string.IsNullOrEmpty(detail)) detail = "失败";
            d.Allowed = false;
            d.DeniedReason = detail;
            lock (_gate)
            {
                var key = AttemptKey(d.RuleId, d.TargetId);
                AttemptState st;
                if (!_attempts.TryGetValue(key, out st)) { st = new AttemptState(); _attempts[key] = st; }
                st.Failures++;
                var rule = FindRule(d.RuleId);
                int baseSeconds = rule == null ? 30 : Math.Max(5, rule.Limits.BackoffSeconds);
                int maxFailures = rule == null ? 3 : Math.Max(1, rule.Limits.MaxFailures);
                int wait = Math.Min(600, baseSeconds * (int)Math.Pow(2, Math.Max(0, st.Failures - 1)));
                st.NextAttempt = _clock.Now.AddSeconds(wait);
                if (st.Failures >= maxFailures && rule != null)
                {
                    _suspended[rule.Id] = "连续失败 " + st.Failures + " 次: " + detail;
                    _log.Error("规则暂停: " + rule.Id + "（" + detail + "）");
                    Raise("suspended", d.RuleId, d.RuleName, d.TargetId, "连续失败已暂停规则", 0);
                }
                _lastResult[d.TargetId] = "失败 " + DateTime.Now.ToString("HH:mm") + " " + detail;
                _lastResultAt[d.TargetId] = DateTime.Now;
            }
            _log.Warn("执行失败 " + d.TargetId + "（" + d.RuleName + "）：" + detail);
            Raise("fail", d.RuleId, d.RuleName, d.TargetId, detail, 0);
            return new AutomationExecution { TargetId = d.TargetId, RuleId = d.RuleId, Action = d.Start ? "start" : "stop", Ok = false, Detail = detail, DurationMs = elapsed };
        }

        private bool WaitCountdown(AutomationDecision d)
        {
            var seconds = StopCountdownSeconds;
            var rule = FindRule(d.RuleId);
            if (rule != null && rule.Guards.ConfirmSeconds >= 0) seconds = rule.Guards.ConfirmSeconds;
            if (seconds <= 0) return false;
            lock (_gate)
            {
                _stopCancelled.Remove(d.TargetId);
                _stopDeadline[d.TargetId] = _clock.Now.AddSeconds(seconds);
            }
            _log.Info("准备停止 " + d.TargetId + "，" + seconds + " 秒后执行（可取消）");
            Raise("countdown", d.RuleId, d.RuleName, d.TargetId, "即将停止", seconds);
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < deadline)
            {
                lock (_gate)
                {
                    if (_stopCancelled.Remove(d.TargetId)) { _stopDeadline.Remove(d.TargetId); return true; }
                    if (!_stopDeadline.ContainsKey(d.TargetId)) { _stopDeadline.Remove(d.TargetId); return true; }
                }
                var probe = CancelRequested;
                if (probe != null)
                {
                    bool wanted = false;
                    try { wanted = probe(d.TargetId); } catch (Exception) { }
                    if (wanted)
                    {
                        lock (_gate) _stopDeadline.Remove(d.TargetId);
                        _log.Info("停止被取消: " + d.TargetId);
                        Raise("cancelled", d.RuleId, d.RuleName, d.TargetId, "已取消停止", 0);
                        return true;
                    }
                }
                if (_stopping) return true;
                Thread.Sleep(250);
            }
            lock (_gate) _stopDeadline.Remove(d.TargetId);
            return false;
        }

        private bool SleepInterruptible(TimeSpan span)
        {
            var deadline = DateTime.UtcNow + span;
            while (DateTime.UtcNow < deadline)
            {
                if (_stopping) return false;
                Thread.Sleep(200);
            }
            return true;
        }

        public bool CancelPendingStop(string targetId)
        {
            lock (_gate)
            {
                if (!_stopDeadline.ContainsKey(targetId)) return false;
                _stopCancelled.Add(targetId);
                _stopDeadline.Remove(targetId);
            }
            _log.Info("用户取消停止: " + targetId);
            return true;
        }

        public bool HasPendingStop(string targetId)
        {
            lock (_gate) return _stopDeadline.ContainsKey(targetId);
        }

        public void NoteManual(string targetId, bool stopped)
        {
            lock (_gate)
            {
                _overrides[targetId] = _clock.Now.AddMinutes(30);
                _stopRetry.Remove(targetId);
                if (stopped) _startedBy.Remove(targetId);
                _lastResult[targetId] = (stopped ? "手动停止 " : "手动启动 ") + DateTime.Now.ToString("HH:mm");
                _lastResultAt[targetId] = DateTime.Now;
            }
        }

        public void ClearOverride(string targetId)
        {
            lock (_gate) _overrides.Remove(targetId);
        }

        public void Pause(TimeSpan span)
        {
            AutomationConfig config;
            lock (_gate)
            {
                config = _config;
                config.PausedUntil = _clock.Now.Add(span);
            }
            _log.Info("自动化暂停到 " + AutomationStore.Invariant(config.PausedUntil.Value));
            _wake.Set();
        }

        public void Resume()
        {
            lock (_gate)
            {
                _config.PausedUntil = null;
                _lastTick = _clock.Now;
            }
            _log.Info("自动化已恢复");
            _wake.Set();
        }

        /// <summary>Manual invocation of one rule (CLI `rules run`, UI "立即运行").</summary>
        public AutomationExecution ExecuteRule(string ruleId)
        {
            AutomationConfig config;
            lock (_gate) config = _config;
            var rule = config.FindRule(ruleId);
            if (rule == null) return new AutomationExecution { RuleId = ruleId, Ok = false, Detail = "规则不存在" };
            var results = ExecuteRuleCore(rule);
            return results.Count > 0 ? results[0] : new AutomationExecution { RuleId = ruleId, Ok = false, Detail = "没有可执行的目标" };
        }

        private List<AutomationExecution> ExecuteRuleCore(AutomationRule rule)
        {
            var list = new List<AutomationExecution>();
            var apps = _apps();
            foreach (var target in rule.Then.Targets)
            {
                AppManifest app;
                if (!apps.TryGetValue(target, out app))
                {
                    list.Add(new AutomationExecution { TargetId = target, RuleId = rule.Id, Ok = false, Detail = "应用不存在" });
                    continue;
                }
                var action = rule.Then.Action;
                bool start;
                if (action == RuleActionKind.Stop) start = false;
                else if (action != RuleActionKind.None) start = true;
                else start = rule.Then.Desired != DesiredState.Stopped;

                var decision = new AutomationDecision
                {
                    TargetId = target,
                    RuleId = rule.Id,
                    RuleName = rule.Name,
                    Start = start,
                    Action = action,
                    Reason = "手动运行",
                    Priority = rule.Priority,
                    Manual = true
                };
                var execution = ExecuteOne(decision, true);
                list.Add(execution ?? new AutomationExecution { TargetId = target, RuleId = rule.Id, Ok = false, Detail = "正在执行中" });
            }
            return list;
        }

        public List<AutomationExecution> ExecuteScene(string sceneId)
        {
            AutomationConfig config;
            lock (_gate) config = _config;
            var scene = config.FindScene(sceneId);
            var list = new List<AutomationExecution>();
            if (scene == null)
            {
                list.Add(new AutomationExecution { RuleId = sceneId, Ok = false, Detail = "场景不存在" });
                return list;
            }
            var apps = _apps();
            foreach (var target in scene.Targets)
            {
                AppManifest app;
                if (!apps.TryGetValue(target.Target, out app))
                {
                    list.Add(new AutomationExecution { TargetId = target.Target, RuleId = sceneId, Ok = false, Detail = "应用不存在" });
                    continue;
                }
                var decision = new AutomationDecision
                {
                    TargetId = target.Target,
                    RuleId = "scene:" + scene.Id,
                    RuleName = "场景 " + scene.Name,
                    Start = target.Desired == DesiredState.Running,
                    Reason = "手动场景",
                    Priority = 100,
                    Manual = true,
                    SceneId = scene.Id
                };
                var execution = ExecuteOne(decision, true);
                list.Add(execution ?? new AutomationExecution { TargetId = target.Target, RuleId = sceneId, Ok = false, Detail = "正在执行中" });
            }
            return list;
        }

        /// <summary>Hub-start rules run once per boot, even across daemon → GUI handoff.</summary>
        public bool ShouldRunBootRules()
        {
            AutomationConfig config;
            lock (_gate) config = _config;
            if (config == null || !config.Enabled) return false;
            return !(config.BootRulesRan && config.BootMarker == AutomationBoot.Id);
        }

        public List<AutomationExecution> RunBootRules()
        {
            AutomationConfig config;
            lock (_gate) config = _config;
            var list = new List<AutomationExecution>();
            if (config == null) return list;
            var apps = _apps();
            foreach (var rule in config.Rules.Where(r => r.Enabled && r.When.Kind == TriggerKind.HubStart))
            {
                foreach (var target in rule.Then.Targets)
                {
                    AppManifest app;
                    if (!apps.TryGetValue(target, out app))
                    {
                        list.Add(new AutomationExecution { TargetId = target, RuleId = rule.Id, Ok = false, Detail = "应用不存在" });
                        continue;
                    }
                    var decision = new AutomationDecision
                    {
                        TargetId = target,
                        RuleId = rule.Id,
                        RuleName = rule.Name,
                        Start = rule.Then.Desired != DesiredState.Stopped,
                        Action = rule.Then.Action,
                        Reason = "本次登录首次启动",
                        Priority = rule.Priority
                    };
                    var execution = ExecuteOne(decision, true);
                    list.Add(execution ?? new AutomationExecution { TargetId = target, RuleId = rule.Id, Ok = false, Detail = "正在执行中" });
                }
            }
            lock (_gate)
            {
                config.BootRulesRan = true;
                config.BootMarker = AutomationBoot.Id;
            }
            return list;
        }

        public AutomationSnapshot Snapshot()
        {
            AutomationConfig config;
            lock (_gate) config = _config;
            var now = _clock.Now;
            var snap = new AutomationSnapshot
            {
                Enabled = config.Enabled,
                EngineRunning = _running,
                Owner = OwnerName,
                PausedUntil = config.PausedUntil,
                LastTick = _lastTick,
                RuleCount = config.Rules.Count,
                SceneCount = config.Scenes.Count
            };
            snap.PausedText = AutomationStore.FormatPaused(config.PausedUntil, now);
            foreach (var rule in config.Rules.OrderByDescending(r => r.Priority).ThenBy(r => r.Id, StringComparer.Ordinal))
            {
                var status = new AutomationRuleStatus
                {
                    Id = rule.Id,
                    Name = rule.Name,
                    Enabled = rule.Enabled,
                    Kind = RuleWhen.TriggerKindText(rule.When.Kind),
                    Summary = AutomationRules.Summarize(rule),
                    Targets = string.Join(", ", rule.Then.Targets.ToArray()),
                    OnExit = AutomationStore.DescribeOnExit(rule.OnExit),
                    Confirm = AutomationStore.DescribeConfirm(rule.Guards.ConfirmSeconds),
                    Priority = AutomationStore.DescribePriority(rule.Priority),
                    Failures = FailureCount(rule.Id)
                };
                string suspended;
                if (_suspended.TryGetValue(rule.Id, out suspended))
                {
                    status.Suspended = true;
                    status.SuspendReason = suspended;
                }
                var occurrence = RuleSchedule.NextOccurrences(rule, now, 1);
                status.NextText = occurrence.Count > 0 ? RuleSchedule.FormatMoment(occurrence[0], now) : (rule.When.Kind == TriggerKind.Manual || rule.When.Kind == TriggerKind.HubStart ? "—" : "无后续");
                status.LastResult = LastResultFor(rule);
                snap.Rules.Add(status);
            }
            snap.Scenes.AddRange(config.Scenes);
            return snap;
        }

        private int FailureCount(string ruleId)
        {
            var max = 0;
            lock (_gate)
            {
                foreach (var pair in _attempts)
                {
                    if (!pair.Key.StartsWith(ruleId + "|", StringComparison.Ordinal)) continue;
                    if (pair.Value.Failures > max) max = pair.Value.Failures;
                }
            }
            return max;
        }

        private string LastResultFor(AutomationRule rule)
        {
            string best = null;
            DateTime bestAt = DateTime.MinValue;
            lock (_gate)
            {
                foreach (var target in rule.Then.Targets)
                {
                    string text;
                    DateTime at;
                    if (!_lastResult.TryGetValue(target, out text)) continue;
                    _lastResultAt.TryGetValue(target, out at);
                    if (at >= bestAt) { bestAt = at; best = text; }
                }
            }
            return best ?? "";
        }

        private void Raise(string kind, string ruleId, string ruleName, string target, string message, int seconds)
        {
            var handler = Event;
            if (handler == null) return;
            try
            {
                handler(new AutomationEvent
                {
                    Time = DateTime.Now,
                    Kind = kind,
                    RuleId = ruleId,
                    RuleName = ruleName,
                    TargetId = target,
                    Message = message,
                    Seconds = seconds
                });
            }
            catch (Exception)
            {
                // A broken subscriber must not break the engine.
            }
        }

        private void LogDeniedOnce(string key, string message)
        {
            lock (_gate)
            {
                if (!_loggedDenials.Add(key)) return;
            }
            _log.Warn(message);
        }

        private static string AttemptKey(string ruleId, string target)
        {
            return ruleId + "|" + target;
        }

        public IReadOnlyDictionary<string, string> StartedBy
        {
            get { lock (_gate) return new Dictionary<string, string>(_startedBy, StringComparer.OrdinalIgnoreCase); }
        }

        public IReadOnlyDictionary<string, DateTime> Overrides
        {
            get { lock (_gate) return new Dictionary<string, DateTime>(_overrides, StringComparer.OrdinalIgnoreCase); }
        }

        public bool IsSuspended(string ruleId)
        {
            lock (_gate) return _suspended.ContainsKey(ruleId);
        }

        public void ResumeRule(string ruleId)
        {
            lock (_gate)
            {
                _suspended.Remove(ruleId);
                foreach (var pair in _attempts.ToList())
                    if (pair.Key.StartsWith(ruleId + "|", StringComparison.Ordinal))
                    {
                        pair.Value.Failures = 0;
                        pair.Value.NextAttempt = DateTime.MinValue;
                    }
            }
        }

        public string TimeText(DateTime time)
        {
            return RuleSchedule.FormatMoment(time, _clock.Now);
        }

        internal static string Invariant(DateTime time)
        {
            return time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
    }
}
