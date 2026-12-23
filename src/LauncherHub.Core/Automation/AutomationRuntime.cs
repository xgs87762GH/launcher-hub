using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Probing;

namespace LauncherHub.Core;

public sealed record AutomationRunResult(bool Ok, string Detail);

/// <summary>
/// Hosts the automation engine inside the desktop process. The configuration file is the single
/// source of truth: edits made by the UI (or any other tool) are picked up on the next tick.
/// </summary>
public sealed class AutomationRuntime : IDisposable
{
    private readonly string _configPath;
    private readonly Func<IDictionary<string, AppManifest>> _apps;
    private readonly AutomationEngine _engine;
    private AutomationConfig _config;
    private IReadOnlyList<AutomationIssue> _issues = Array.Empty<AutomationIssue>();
    private readonly Timer _timer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _loadedWrite;
    private long _loadedLength;
    private int _started;
    private bool _disposed;

    public AutomationRuntime(string stateDirectory, Func<IDictionary<string, AppManifest>> apps, IAppStatusProbe? probe = null)
    {
        _configPath = Path.Combine(stateDirectory, AutomationStore.FileName);
        _apps = apps;
        _config = LoadConfig(out _issues);
        _engine = new AutomationEngine(apps, new ProcessAutomationActions(probe), new SystemClock(),
            new SystemIdleSource(), new SystemProcessSource(), new HubAutomationLog(stateDirectory));
        _engine.SetConfig(_config);
        _timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public string ConfigPath => _configPath;

    public bool IsStarted => Volatile.Read(ref _started) != 0;

    public bool Enabled => _config.Enabled;

    public DateTime? PausedUntil => _config.PausedUntil;

    public IReadOnlyList<AutomationIssue> Issues => _issues;

    public AutomationConfigSnapshot Snapshot() => new(_config, _issues, _engine.Snapshot());

    public event Action? Changed;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        _timer.Change(0, 5000);
    }

    public void Stop()
    {
        if (Interlocked.Exchange(ref _started, 0) == 0) return;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _engine.Stop();
    }

    public void Reload()
    {
        ReloadCore();
        Changed?.Invoke();
    }

    public Task SetEnabledAsync(bool enabled)
    {
        return UpdateConfigAsync(config => config.Enabled = enabled);
    }

    public Task PauseAsync(TimeSpan span)
    {
        return UpdateConfigAsync(config => config.PausedUntil = DateTime.Now.Add(span));
    }

    public Task ResumeAsync()
    {
        return UpdateConfigAsync(config => config.PausedUntil = null);
    }

    /// <summary>Returns a detached copy of the current automation configuration for editing.</summary>
    public AutomationConfig CopyConfiguration()
    {
        _gate.Wait();
        try
        {
            ReloadCore();
            return AutomationConfig.FromMap(_config.ToMap());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Validates and saves a rule, then reloads the engine. Returns an error detail instead of throwing.</summary>
    public Task<AutomationRunResult> SaveRuleAsync(AutomationRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return SaveConfigAsync(config =>
        {
            int index = config.Rules.FindIndex(existing =>
                string.Equals(existing.Id, rule.Id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) config.Rules[index] = rule;
            else config.Rules.Add(rule);
            return null;
        });
    }

    public Task<AutomationRunResult> DeleteRuleAsync(string ruleId)
    {
        return SaveConfigAsync(config =>
            config.Rules.RemoveAll(rule => string.Equals(rule.Id, ruleId, StringComparison.OrdinalIgnoreCase)) == 0
                ? "找不到规则: " + ruleId
                : null);
    }

    public Task<AutomationRunResult> SaveSceneAsync(AutomationScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return SaveConfigAsync(config =>
        {
            int index = config.Scenes.FindIndex(existing =>
                string.Equals(existing.Id, scene.Id, StringComparison.OrdinalIgnoreCase));
            if (index >= 0) config.Scenes[index] = scene;
            else config.Scenes.Add(scene);
            return null;
        });
    }

    public Task<AutomationRunResult> DeleteSceneAsync(string sceneId)
    {
        return SaveConfigAsync(config =>
            config.Scenes.RemoveAll(scene => string.Equals(scene.Id, sceneId, StringComparison.OrdinalIgnoreCase)) == 0
                ? "找不到场景: " + sceneId
                : null);
    }

    private async Task<AutomationRunResult> SaveConfigAsync(Func<AutomationConfig, string?> change)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ReloadCore();
            AutomationConfig candidate = LoadConfig(out _);
            string? error = change(candidate);
            if (error != null) return new(false, error);

            Dictionary<string, AppManifest> apps;
            try
            {
                apps = new Dictionary<string, AppManifest>(_apps(), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return new(false, "无法读取应用清单: " + ex.Message);
            }

            List<AutomationIssue> issues = AutomationStore.Validate(candidate, apps);
            _issues = issues;
            if (AutomationStore.HasErrors(issues))
                return new(false, AutomationStore.DescribeIssues(issues, 3));

            AutomationStore.Save(_configPath, candidate);
            _config = candidate;
            _loadedWrite = File.Exists(_configPath) ? File.GetLastWriteTimeUtc(_configPath) : DateTime.MinValue;
            _loadedLength = File.Exists(_configPath) ? new FileInfo(_configPath).Length : 0;
            _engine.SetConfig(_config);
            Changed?.Invoke();
            return new(true, "已保存");
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<AutomationRunResult> RunRuleAsync(string ruleId)
    {
        return RunAsync(() => new List<AutomationExecution> { _engine.ExecuteRule(ruleId) }, "规则");
    }

    public Task<AutomationRunResult> RunSceneAsync(string sceneId)
    {
        return RunAsync(() => _engine.ExecuteScene(sceneId), "场景");
    }

    private async Task<AutomationRunResult> RunAsync(Func<List<AutomationExecution>> run, string kind)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            List<AutomationExecution> results = await Task.Run(run).ConfigureAwait(false);
            if (results.Count == 0)
                return new AutomationRunResult(false, "没有可执行的目标（检查" + kind + "是否存在、目标是否已在期望状态）");
            bool ok = true;
            string detail = string.Empty;
            foreach (AutomationExecution item in results)
            {
                if (!item.Ok) ok = false;
                if (!string.IsNullOrEmpty(item.Detail)) detail = item.Detail;
            }
            Changed?.Invoke();
            return new AutomationRunResult(ok, detail.Length > 0 ? detail : ok ? "执行完成" : "执行失败");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task UpdateConfigAsync(Action<AutomationConfig> change)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ReloadCore();
            _config = LoadConfig(out _issues);
            change(_config);
            AutomationStore.Save(_configPath, _config);
            _loadedWrite = File.Exists(_configPath) ? File.GetLastWriteTimeUtc(_configPath) : DateTime.MinValue;
            _loadedLength = File.Exists(_configPath) ? new FileInfo(_configPath).Length : 0;
            _engine.SetConfig(_config);
            Changed?.Invoke();
        }
        finally
        {
            _gate.Release();
        }
    }

    private AutomationConfig LoadConfig(out IReadOnlyList<AutomationIssue> issues)
    {
        Dictionary<string, AppManifest> apps;
        try
        {
            apps = new Dictionary<string, AppManifest>(_apps(), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            apps = new Dictionary<string, AppManifest>(StringComparer.OrdinalIgnoreCase);
        }
        AutomationConfig config = AutomationStore.Load(_configPath, apps, null, out List<AutomationIssue> list, out _);
        issues = list;
        _loadedWrite = File.Exists(_configPath) ? File.GetLastWriteTimeUtc(_configPath) : DateTime.MinValue;
        _loadedLength = File.Exists(_configPath) ? new FileInfo(_configPath).Length : 0;
        return config;
    }

    private bool ReloadCore()
    {
        try
        {
            if (!File.Exists(_configPath)) return false;
            DateTime write = File.GetLastWriteTimeUtc(_configPath);
            long length = new FileInfo(_configPath).Length;
            if (write == _loadedWrite && length == _loadedLength) return false;
            AutomationConfig config = LoadConfig(out IReadOnlyList<AutomationIssue> issues);
            _issues = issues;
            bool changed = config.Enabled != _config.Enabled || config.PausedUntil != _config.PausedUntil ||
                           config.Rules.Count != _config.Rules.Count || config.Scenes.Count != _config.Scenes.Count;
            _config = config;
            _engine.SetConfig(_config);
            return changed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void Tick()
    {
        if (_disposed || !IsStarted) return;
        if (!_gate.Wait(0)) return;
        try
        {
            // Dispose may have completed while this queued callback was waiting for the gate.
            if (_disposed || !IsStarted) return;
            ReloadCore();
            _engine.TickOnce(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // The next tick retries; configuration issues are exposed through Issues.
        }
        finally
        {
            _gate.Release();
        }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _timer.Dispose();
        // Wait for an in-flight tick before disposing the engine. The semaphore itself is
        // intentionally left undisposed: a timer callback may already be queued and will
        // observe _disposed after acquiring it (SemaphoreSlim without a WaitHandle owns no
        // unmanaged resources).
        _gate.Wait();
        _gate.Release();
        _engine.Dispose();
    }
}

/// <summary>Public, UI-friendly snapshot of the runtime configuration and engine state.</summary>
public sealed class AutomationConfigSnapshot
{
    internal AutomationConfigSnapshot(AutomationConfig config, IReadOnlyList<AutomationIssue> issues, object engineSnapshot)
    {
        Enabled = config.Enabled;
        PausedUntil = config.PausedUntil;
        Issues = issues;
        foreach (AutomationRule rule in config.Rules)
        {
            Rules.Add(new AutomationRuleInfo(rule.Id, rule.Name, rule.Enabled, AutomationRuleText.Trigger(rule.When),
                string.Join(", ", rule.Then.Targets), AutomationRuleText.Action(rule.Then), rule.Priority,
                rule.Guards.OnlyIfStartedBy, rule.Limits.MaxFailures));
        }
        foreach (AutomationScene scene in config.Scenes)
        {
            Scenes.Add(new AutomationSceneInfo(scene.Id, scene.Name, scene.Enabled,
                string.Join(", ", scene.Targets.ConvertAll(target => target.Target + "=" + (target.Desired == DesiredState.Stopped ? "stopped" : "running")))));
        }
        Engine = engineSnapshot;
    }

    public bool Enabled { get; }

    public DateTime? PausedUntil { get; }

    public IReadOnlyList<AutomationIssue> Issues { get; }

    public List<AutomationRuleInfo> Rules { get; } = new();

    public List<AutomationSceneInfo> Scenes { get; } = new();

    public object Engine { get; }
}

public sealed record AutomationRuleInfo(
    string Id, string Name, bool Enabled, string Trigger, string Targets, string Action, int Priority,
    string OnlyIfStartedBy, int MaxFailures);

public sealed record AutomationSceneInfo(string Id, string Name, bool Enabled, string Targets);

internal static class AutomationRuleText
{
    public static string Trigger(RuleWhen when)
    {
        return when.Kind switch
        {
            TriggerKind.Window => "时间窗口 " + when.Days + " " + when.Start + "–" + when.End,
            TriggerKind.Clock => "每日 " + when.Days + " " + when.At,
            TriggerKind.Process => "进程 " + when.Image + (when.Appear ? " 出现" : " 消失"),
            TriggerKind.Idle => "闲置 " + when.AfterMinutes + " 分钟",
            TriggerKind.HubStart => "系统启动",
            TriggerKind.Manual => "手动",
            _ => "自动",
        };
    }

    public static string Action(RuleThen then)
    {
        if (then.Action != RuleActionKind.None)
            return then.Action.ToString().ToLowerInvariant();
        return then.Desired == DesiredState.Stopped ? "stop" : then.Desired == DesiredState.Running ? "running" : "none";
    }
}
