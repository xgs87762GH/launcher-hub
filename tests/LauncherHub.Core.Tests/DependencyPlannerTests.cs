using System.Collections.Generic;
using System.Linq;
using LauncherHub.Core.Dependencies;
using LauncherHub.Core.Manifests;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class DependencyPlannerTests
{
    private static AppManifest App(string id, int order = 100, params string[] dependsOn)
    {
        AppManifest app = new() { Id = id, Name = id, Order = order };
        app.DependsOn.AddRange(dependsOn);
        return app;
    }

    [Fact]
    public void DependenciesStartFirstAndStopLast()
    {
        DependencyPlan plan = DependencyPlanner.Build(new[]
        {
            App("web", 10, "db"),
            App("db", 90),
        });

        Assert.False(plan.HasIssues);
        Assert.Equal(new[] { "db", "web" }, plan.StartOrder.Select(a => a.Id).ToArray());
        Assert.Equal(new[] { "web", "db" }, plan.StopOrder.Select(a => a.Id).ToArray());
        Assert.Equal(1, plan.Depth("web"));
        Assert.Equal(0, plan.Depth("db"));
    }

    [Fact]
    public void IndependentAppsKeepOrderThenNameThenId()
    {
        DependencyPlan plan = DependencyPlanner.Build(new[]
        {
            App("zeta", 20),
            App("beta", 10),
            App("alpha", 20),
        });

        Assert.Equal(new[] { "beta", "alpha", "zeta" }, plan.StartOrder.Select(a => a.Id).ToArray());
    }

    [Fact]
    public void MissingAndSelfDependenciesAreReportedWithoutDroppingApps()
    {
        DependencyPlan plan = DependencyPlanner.Build(new[]
        {
            App("web", 10, "db", "ghost", "web"),
            App("db", 20),
        });

        Assert.Equal(new[] { "db", "web" }, plan.StartOrder.Select(a => a.Id).ToArray());
        Assert.Contains(plan.Issues, i => i.Kind == DependencyIssueKind.Missing && i.AppId == "web");
        Assert.Contains(plan.Issues, i => i.Kind == DependencyIssueKind.Self && i.AppId == "web");
    }

    [Fact]
    public void CycleIsReportedAndAppsAreStillPlaced()
    {
        DependencyPlan plan = DependencyPlanner.Build(new[]
        {
            App("a", 10, "b"),
            App("b", 20, "a"),
            App("c", 30),
        });

        Assert.True(plan.HasIssues);
        Assert.Equal(3, plan.StartOrder.Count);
        Assert.Equal(new[] { "c" }, plan.StartOrder.Take(1).Select(a => a.Id).ToArray());
        Assert.Contains(plan.Issues, i => i.Kind == DependencyIssueKind.Cycle);
    }

    [Fact]
    public void DuplicateAndBlankDependenciesAreNormalized()
    {
        AppManifest app = App("web", 10, " db ", "db", "", " ");
        DependencyPlanner.Normalize(app);

        Assert.Equal(new[] { "db" }, app.DependsOn.ToArray());
        Assert.Equal(2, DependencyPlanner.Build(new[] { app, App("db") }).Position("web"));
    }
}
