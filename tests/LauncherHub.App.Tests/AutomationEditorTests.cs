using System;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using LauncherHub.App.ViewModels;
using LauncherHub.Core;
using LauncherHub.Core.Automation;
using LauncherHub.Core.Manifests;
using Xunit;

namespace LauncherHub.App.Tests;

public sealed class AutomationEditorTests
{
    [AvaloniaFact]
    public static async Task AutomationViewModelSavesAndDeletesRulesAndScenes()
    {
        using TempHome home = new();
        FakeShell shell = new();
        AppManifest app = TestApps.Demo();
        FakeCatalog catalog = new(app);
        AutomationRuntime runtime = TestApps.Runtime(home, app);
        try
        {
            AutomationViewModel vm = new(home, shell, runtime, catalog);
            Assert.Contains("已启用", vm.StateText, StringComparison.Ordinal);
            Assert.Equal("demo", vm.LoadApps()[0].Id);

            AutomationRule rule = new()
            {
                Name = "测试规则",
                When = new RuleWhen { Kind = TriggerKind.Window, Days = "weekdays", Start = "09:00", End = "18:00" },
                Then = new RuleThen { Targets = { "demo" }, Desired = DesiredState.Running },
            };
            rule.Id = AutomationRules.NewId(rule.Name, Array.Empty<AutomationRule>());

            Assert.True(await vm.SaveRuleAsync(rule));
            Assert.Single(vm.Rules);
            Assert.Equal(rule.Id, runtime.CopyConfiguration().Rules[0].Id);

            Assert.True(await vm.DeleteRuleAsync(rule.Id));
            Assert.Empty(vm.Rules);
            Assert.Empty(runtime.CopyConfiguration().Rules);

            AutomationScene scene = new()
            {
                Name = "回家",
                Targets = { new SceneTarget { Target = "demo", Desired = DesiredState.Stopped } },
            };
            scene.Id = AutomationRules.NewSceneId(scene.Name, Array.Empty<AutomationScene>());

            Assert.True(await vm.SaveSceneAsync(scene));
            Assert.Single(vm.Scenes);
            Assert.Equal(scene.Id, runtime.CopyConfiguration().Scenes[0].Id);

            Assert.True(await vm.DeleteSceneAsync(scene.Id));
            Assert.Empty(vm.Scenes);
            Assert.Empty(runtime.CopyConfiguration().Scenes);
        }
        finally
        {
            runtime.Dispose();
        }
    }
}
