using System;
using System.Collections.Generic;
using LauncherHub.Core;
using LauncherHub.Core.Manifests;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class AutomationEngineTests
{
    private sealed class FakeActions : IAutomationActions
    {
        public HashSet<string> Running { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Calls { get; } = new();
        public Func<string, bool, AutomationOutcome>? Handler { get; set; }
        public bool IsRunning(AppManifest app) => Running.Contains(app.Id);
        public AutomationOutcome Start(AppManifest app) => Run(app, "start", true);
        public AutomationOutcome Stop(AppManifest app) => Run(app, "stop", false);
        public AutomationOutcome Restart(AppManifest app)
        {
            Calls.Add("restart:" + app.Id);
            Running.Add(app.Id);
            return new AutomationOutcome { Ok = true, Command = "restart" };
        }
        public AutomationOutcome RunCommand(AppManifest app) => Start(app);
        private AutomationOutcome Run(AppManifest app, string kind, bool running)
        {
            Calls.Add(kind + ":" + app.Id);
            AutomationOutcome? custom = Handler?.Invoke(app.Id, running);
            if (custom is not null) return custom;
            if (running) Running.Add(app.Id); else Running.Remove(app.Id);
            return new AutomationOutcome { Ok = true, Command = kind };
        }
    }

    private static AppManifest App(string id, bool allowAutoStop = false) => new()
    {
        Id = id,
        Name = id,
        WorkingDirectory = ".",
        Automation = new AutomationSpec { AllowAutoStart = true, AllowAutoStop = allowAutoStop },
    };

    private static Dictionary<string, AppManifest> Apps(params AppManifest[] apps)
    {
        var map = new Dictionary<string, AppManifest>(StringComparer.OrdinalIgnoreCase);
        foreach (AppManifest app in apps) map[app.Id] = app;
        return map;
    }

    private sealed class Harness : IDisposable
    {
        public readonly FakeClock Clock = new();
        public readonly FakeIdleSource Idle = new();
        public readonly FakeProcessSource Process = new();
        public readonly FakeActions Actions = new();
        public readonly MemoryAutomationLog Log = new();
        public readonly Dictionary<string, AppManifest> Apps;
        public readonly AutomationEngine Engine;

        public Harness(params AppManifest[] apps)
        {
            Apps = AutomationEngineTests.Apps(apps);
            Engine = new AutomationEngine(() => Apps, Actions, Clock, Idle, Process, Log);
        }

        public List<AutomationExecution> Tick() => Engine.TickOnce(false);
        public List<AutomationDecision> Evaluate() => Engine.EvaluateOnce(Clock.Now);
        public void Dispose() => Engine.Dispose();
    }

    [Fact]
    public void WindowStartsAndRepeatsAreIdempotent()
    {
        AppManifest app = App("svc");
        var h = new Harness(app);
        h.Clock.Value = new DateTime(2026, 1, 5, 10, 0, 0); // Monday 10:00
        var config = new AutomationConfig();
        config.Rules.Add(new AutomationRule
        {
            Id = "work",
            Name = "work",
            When = new RuleWhen { Kind = TriggerKind.Window, Days = "weekdays", Start = "09:00", End = "18:00" },
            Then = new RuleThen { Desired = DesiredState.Running, Targets = new List<string> { "svc" } },
        });
        h.Engine.SetConfig(config);

        h.Tick();
        h.Clock.Value = h.Clock.Value.AddSeconds(10);
        h.Tick();

        Assert.Equal(new[] { "start:svc" }, h.Actions.Calls);
        Assert.Contains("svc", h.Actions.Running);
    }

    [Fact]
    public void AutoStopIsDeniedUnlessManifestAllowsIt()
    {
        AppManifest app = App("svc");
        var h = new Harness(app);
        h.Clock.Value = new DateTime(2026, 1, 5, 10, 0, 0);
        var config = new AutomationConfig();
        config.Rules.Add(new AutomationRule
        {
            Id = "work",
            When = new RuleWhen { Kind = TriggerKind.Window, Days = "weekdays", Start = "09:00", End = "18:00" },
            Then = new RuleThen { Desired = DesiredState.Running, Targets = new List<string> { "svc" } },
            OnExit = ExitPolicy.Stop,
        });
        h.Engine.SetConfig(config);
        h.Tick();
        h.Clock.Value = new DateTime(2026, 1, 5, 19, 0, 0);
        h.Tick();

        // allowAutoStop defaults to false, so leaving the window leaves the started app running.
        Assert.Equal(new[] { "start:svc" }, h.Actions.Calls);
        Assert.Contains("svc", h.Actions.Running);
    }

    [Fact]
    public void AutoStopRunsWhenManifestAllowsIt()
    {
        AppManifest app = App("svc", allowAutoStop: true);
        var h = new Harness(app);
        h.Clock.Value = new DateTime(2026, 1, 5, 10, 0, 0);
        var config = new AutomationConfig();
        config.Rules.Add(new AutomationRule
        {
            Id = "work",
            When = new RuleWhen { Kind = TriggerKind.Window, Days = "weekdays", Start = "09:00", End = "18:00" },
            Then = new RuleThen { Desired = DesiredState.Running, Targets = new List<string> { "svc" } },
            OnExit = ExitPolicy.Stop,
        });
        h.Engine.SetConfig(config);
        h.Tick();
        h.Clock.Value = new DateTime(2026, 1, 5, 19, 0, 0);
        h.Tick();

        Assert.Equal(new[] { "start:svc", "stop:svc" }, h.Actions.Calls);
        Assert.DoesNotContain("svc", h.Actions.Running);
    }

    [Fact]
    public void ClockFiresOnceAtTheMomentAndDoesNotReplay()
    {
        AppManifest app = App("svc");
        var h = new Harness(app);
        h.Clock.Value = new DateTime(2026, 1, 5, 10, 0, 0);
        var config = new AutomationConfig();
        config.Rules.Add(new AutomationRule
        {
            Id = "daily",
            When = new RuleWhen { Kind = TriggerKind.Clock, Days = "*", At = "10:05" },
            Then = new RuleThen { Action = RuleActionKind.Start, Targets = new List<string> { "svc" } },
        });
        h.Engine.SetConfig(config);
        h.Tick();
        Assert.Empty(h.Actions.Calls);

        h.Clock.Value = new DateTime(2026, 1, 5, 10, 5, 1);
        h.Tick();
        h.Clock.Value = new DateTime(2026, 1, 5, 10, 5, 20);
        h.Tick();

        Assert.Equal(new[] { "start:svc" }, h.Actions.Calls);
    }

    [Fact]
    public void ProcessEdgeAppearsAndDisappears()
    {
        AppManifest app = App("remote", allowAutoStop: true);
        app.Automation.AllowAutoStart = true;
        var h = new Harness(app);
        h.Clock.Value = new DateTime(2026, 1, 5, 10, 0, 0);
        var config = new AutomationConfig();
        config.Rules.Add(new AutomationRule
        {
            Id = "when-remote",
            When = new RuleWhen { Kind = TriggerKind.Process, Image = "remote-agent", Appear = true },
            Then = new RuleThen { Desired = DesiredState.Running, Targets = new List<string> { "remote" } },
            OnExit = ExitPolicy.Stop,
        });
        h.Engine.SetConfig(config);
        h.Process.Set.Add("remote-agent.exe");
        h.Tick();
        h.Process.Set.Clear();
        h.Clock.Value = h.Clock.Value.AddSeconds(30);
        h.Tick();

        Assert.Equal(new[] { "start:remote", "stop:remote" }, h.Actions.Calls);
        Assert.DoesNotContain("remote", h.Actions.Running);
    }

    [Fact]
    public void IdleRuleFiresOnlyAfterThreshold()
    {
        AppManifest app = App("sync", allowAutoStop: true);
        var h = new Harness(app);
        h.Clock.Value = new DateTime(2026, 1, 5, 10, 0, 0);
        var config = new AutomationConfig();
        config.Rules.Add(new AutomationRule
        {
            Id = "idle-stop",
            When = new RuleWhen { Kind = TriggerKind.Idle, AfterMinutes = 20 },
            Then = new RuleThen { Desired = DesiredState.Stopped, Targets = new List<string> { "sync" } },
            Guards = new RuleGuards { OnlyIfStartedBy = "any" },
        });
        h.Engine.SetConfig(config);
        h.Actions.Running.Add("sync");
        h.Idle.Value = TimeSpan.FromMinutes(5);
        h.Tick();
        Assert.Empty(h.Actions.Calls);

        h.Idle.Value = TimeSpan.FromMinutes(21);
        h.Clock.Value = h.Clock.Value.AddSeconds(30);
        h.Tick();
        Assert.Equal(new[] { "stop:sync" }, h.Actions.Calls);
    }

    [Fact]
    public void ConflictPrefersHigherPriorityThenStop()
    {
        AppManifest app = App("svc");
        var h = new Harness(app);
        h.Clock.Value = new DateTime(2026, 1, 5, 10, 0, 0);
        var config = new AutomationConfig();
        config.Rules.Add(new AutomationRule
        {
            Id = "a-start",
            Priority = 50,
            When = new RuleWhen { Kind = TriggerKind.Window, Days = "*", Start = "09:00", End = "18:00" },
            Then = new RuleThen { Desired = DesiredState.Running, Targets = new List<string> { "svc" } },
        });
        config.Rules.Add(new AutomationRule
        {
            Id = "b-stop",
            Priority = 50,
            When = new RuleWhen { Kind = TriggerKind.Window, Days = "*", Start = "09:00", End = "18:00" },
            Then = new RuleThen { Desired = DesiredState.Stopped, Targets = new List<string> { "svc" } },
        });
        h.Engine.SetConfig(config);
        List<AutomationDecision> decisions = h.Evaluate();
        AutomationDecision only = Assert.Single(decisions);
        Assert.False(only.Start);
        Assert.Equal("b-stop", only.RuleId);
    }

    [Fact]
    public void FailureBackoffThenSuspendsRule()
    {
        AppManifest app = App("svc");
        var h = new Harness(app);
        h.Actions.Handler = (_, _) => new AutomationOutcome { Ok = false, Detail = "boom" };
        h.Clock.Value = new DateTime(2026, 1, 5, 10, 0, 0);
        var config = new AutomationConfig();
        config.Rules.Add(new AutomationRule
        {
            Id = "flaky",
            When = new RuleWhen { Kind = TriggerKind.Window, Days = "*", Start = "09:00", End = "18:00" },
            Then = new RuleThen { Desired = DesiredState.Running, Targets = new List<string> { "svc" } },
            Limits = new RuleLimits { MaxFailures = 2, BackoffSeconds = 30 },
        });
        h.Engine.SetConfig(config);
        h.Tick();
        int first = h.Actions.Calls.Count;
        h.Clock.Value = h.Clock.Value.AddSeconds(10);
        h.Tick();
        Assert.Equal(first, h.Actions.Calls.Count); // backoff suppresses retries

        h.Clock.Value = h.Clock.Value.AddSeconds(60);
        h.Tick();
        h.Clock.Value = h.Clock.Value.AddSeconds(100);
        h.Tick();
        h.Clock.Value = h.Clock.Value.AddSeconds(100);
        h.Tick();
        Assert.True(h.Engine.IsSuspended("flaky"));
    }

    [Fact]
    public void ManualSceneBypassesAutoStopGate()
    {
        AppManifest app = App("svc");
        var h = new Harness(app);
        var config = new AutomationConfig();
        config.Scenes.Add(new AutomationScene
        {
            Id = "home",
            Targets = new List<SceneTarget> { new() { Target = "svc", Desired = DesiredState.Stopped } },
        });
        h.Engine.SetConfig(config);
        h.Actions.Running.Add("svc");

        List<AutomationExecution> results = h.Engine.ExecuteScene("home");

        Assert.Equal(new[] { "stop:svc" }, h.Actions.Calls);
        Assert.DoesNotContain("svc", h.Actions.Running);
        AutomationExecution execution = Assert.Single(results);
        Assert.True(execution.Ok);
    }

    [Fact]
    public void PausedOrDisabledConfigDoesNothing()
    {
        AppManifest app = App("svc");
        var h = new Harness(app);
        var config = new AutomationConfig { Enabled = false };
        config.Rules.Add(new AutomationRule
        {
            Id = "work",
            When = new RuleWhen { Kind = TriggerKind.Window, Days = "*", Start = "09:00", End = "18:00" },
            Then = new RuleThen { Desired = DesiredState.Running, Targets = new List<string> { "svc" } },
        });
        h.Engine.SetConfig(config);
        Assert.Empty(h.Tick());
        Assert.Empty(h.Actions.Calls);
    }
}
