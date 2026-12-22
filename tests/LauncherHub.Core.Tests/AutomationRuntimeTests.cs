using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LauncherHub.Core;
using LauncherHub.Core.Automation;
using LauncherHub.Core.Manifests;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class AutomationRuntimeTests : IDisposable
{
    private readonly string _stateDirectory = Path.Combine(Path.GetTempPath(), "lh-runtime-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_stateDirectory)) Directory.Delete(_stateDirectory, recursive: true); }
        catch (IOException) { }
    }

    private AutomationRuntime CreateRuntime() =>
        new(_stateDirectory, () => new Dictionary<string, AppManifest>(StringComparer.OrdinalIgnoreCase));

    [Fact]
    public void SeedsConfigurationWhenMissing()
    {
        using AutomationRuntime runtime = CreateRuntime();
        AutomationConfigSnapshot snapshot = runtime.Snapshot();
        Assert.True(snapshot.Enabled);
        Assert.Null(snapshot.PausedUntil);
        Assert.Empty(snapshot.Rules);
        Assert.Empty(snapshot.Scenes);
        Assert.Empty(snapshot.Issues);
        Assert.True(File.Exists(Path.Combine(_stateDirectory, "automation.json")));
    }

    [Fact]
    public async Task ToggleEnablePersistsAndPublishesSnapshot()
    {
        using AutomationRuntime runtime = CreateRuntime();
        await runtime.SetEnabledAsync(false);
        Assert.False(runtime.Enabled);
        Assert.False(runtime.Snapshot().Enabled);

        using AutomationRuntime reloaded = CreateRuntime();
        Assert.False(reloaded.Enabled);
    }

    [Fact]
    public async Task PauseAndResumePersist()
    {
        using AutomationRuntime runtime = CreateRuntime();
        await runtime.PauseAsync(TimeSpan.FromMinutes(30));
        Assert.NotNull(runtime.PausedUntil);

        using AutomationRuntime reloaded = CreateRuntime();
        Assert.NotNull(reloaded.PausedUntil);
        await reloaded.ResumeAsync();
        Assert.Null(reloaded.PausedUntil);
    }

    [Fact]
    public void ReloadPicksUpExternalConfigurationChanges()
    {
        using AutomationRuntime runtime = CreateRuntime();
        Assert.Empty(runtime.Snapshot().Rules);

        AutomationConfig config = new() { Enabled = true };
        config.Rules.Add(new AutomationRule
        {
            Id = "rule-test",
            Name = "测试规则",
            Enabled = true,
            Priority = 50,
            When = new RuleWhen { Kind = TriggerKind.Idle, AfterMinutes = 5 },
            Then = new RuleThen { Desired = DesiredState.Stopped, Targets = { "demo" } },
        });
        AutomationStore.Save(Path.Combine(_stateDirectory, "automation.json"), config);

        runtime.Reload();
        AutomationConfigSnapshot snapshot = runtime.Snapshot();
        Assert.Single(snapshot.Rules);
        Assert.Equal("rule-test", snapshot.Rules[0].Id);
        Assert.Contains("闲置", snapshot.Rules[0].Trigger, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SaveAndDeleteRulePersistAndRejectInvalidRules()
    {
        using AutomationRuntime runtime = CreateRuntime();
        AutomationRule rule = new()
        {
            Id = "rule-idle",
            Name = "闲置测试",
            When = new RuleWhen { Kind = TriggerKind.Idle, AfterMinutes = 5 },
            Then = new RuleThen { Desired = DesiredState.Running, Targets = { "demo" } },
        };

        AutomationRunResult saved = await runtime.SaveRuleAsync(rule);
        Assert.True(saved.Ok, saved.Detail);
        Assert.Single(runtime.Snapshot().Rules);
        using AutomationRuntime reloaded = CreateRuntime();
        Assert.Single(reloaded.Snapshot().Rules);

        AutomationRule invalid = new()
        {
            Id = "rule-bad",
            Name = "坏规则",
            When = new RuleWhen { Kind = TriggerKind.Clock, Days = "weekdays", At = "99:99" },
            Then = new RuleThen { Action = RuleActionKind.Start, Targets = { "demo" } },
        };
        AutomationRunResult rejected = await runtime.SaveRuleAsync(invalid);
        Assert.False(rejected.Ok);
        Assert.DoesNotContain(runtime.Snapshot().Rules, item => item.Id == "rule-bad");

        AutomationRunResult deleted = await runtime.DeleteRuleAsync("rule-idle");
        Assert.True(deleted.Ok, deleted.Detail);
        Assert.Empty(runtime.Snapshot().Rules);
        Assert.False((await runtime.DeleteRuleAsync("rule-idle")).Ok);
    }

    [Fact]
    public async Task SaveAndDeleteScenePersist()
    {
        using AutomationRuntime runtime = CreateRuntime();
        AutomationScene scene = new()
        {
            Id = "scene-test",
            Name = "场景测试",
            Targets = { new SceneTarget { Target = "demo", Desired = DesiredState.Stopped } },
        };

        AutomationRunResult saved = await runtime.SaveSceneAsync(scene);
        Assert.True(saved.Ok, saved.Detail);
        AutomationConfigSnapshot snapshot = runtime.Snapshot();
        Assert.Single(snapshot.Scenes);
        Assert.Contains("stopped", snapshot.Scenes[0].Targets, StringComparison.Ordinal);

        AutomationScene copy = runtime.CopyConfiguration().Scenes[0];
        copy.Name = "改名场景";
        Assert.True((await runtime.SaveSceneAsync(copy)).Ok);
        Assert.Equal("改名场景", runtime.Snapshot().Scenes[0].Name);

        Assert.True((await runtime.DeleteSceneAsync("scene-test")).Ok);
        Assert.Empty(runtime.Snapshot().Scenes);
    }

    [Fact]
    public void DisposeIsIdempotent()
    {
        AutomationRuntime runtime = CreateRuntime();
        runtime.Start();
        Assert.True(runtime.IsStarted);
        runtime.Dispose();
        runtime.Dispose();
        Assert.False(runtime.IsStarted);
    }
}
