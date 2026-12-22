using System;
using System.Collections.Generic;
using System.Linq;
using LauncherHub.Core.Manifests;

namespace LauncherHub.Core.Dependencies;

public enum DependencyIssueKind
{
    Missing,
    Self,
    Cycle,
}

public sealed class DependencyIssue
{
    public DependencyIssueKind Kind { get; init; }

    public required string AppId { get; init; }

    public required string Detail { get; init; }

    public override string ToString() => AppId + ": " + Detail;

    public string KindText => Kind switch
    {
        DependencyIssueKind.Missing => "缺失依赖",
        DependencyIssueKind.Self => "自依赖",
        _ => "循环依赖",
    };
}

/// <summary>
/// Deterministic start/stop order derived from <see cref="AppManifest.DependsOn"/>. Starting goes
/// dependencies-first; stopping is the reverse. Ties fall back to order, name, then id.
/// </summary>
public sealed class DependencyPlan
{
    private readonly Dictionary<string, int> _depth = new(StringComparer.OrdinalIgnoreCase);

    public List<AppManifest> StartOrder { get; } = new();

    public List<AppManifest> StopOrder { get; } = new();

    public List<DependencyIssue> Issues { get; } = new();

    public bool HasIssues => Issues.Count > 0;

    /// <summary>1-based position in <see cref="StartOrder"/>; 0 when the app is not in the plan.</summary>
    public int Position(string id)
    {
        for (int i = 0; i < StartOrder.Count; i++)
            if (string.Equals(StartOrder[i].Id, id, StringComparison.OrdinalIgnoreCase)) return i + 1;
        return 0;
    }

    /// <summary>0 for an app without dependencies; deeper apps start later.</summary>
    public int Depth(string id) => _depth.TryGetValue(id, out int depth) ? depth : 0;

    internal void RememberDepth(string id, int depth) => _depth[id] = depth;
}

public static class DependencyPlanner
{
    /// <summary>
    /// Builds a plan for the whole directory. Missing, self, and cyclic dependencies are reported
    /// as issues while the affected apps are still placed, so a batch degrades to its old order
    /// instead of refusing to run.
    /// </summary>
    public static DependencyPlan Build(IEnumerable<AppManifest> apps)
    {
        DependencyPlan plan = new();
        Dictionary<string, AppManifest> map = ById(apps);
        if (map.Count == 0) return plan;

        List<AppManifest> list = map.Values.ToList();
        foreach (AppManifest app in list) Normalize(app);

        foreach (AppManifest app in list)
        {
            foreach (string dep in app.DependsOn)
            {
                if (string.Equals(dep, app.Id, StringComparison.OrdinalIgnoreCase))
                {
                    plan.Issues.Add(new DependencyIssue
                    {
                        Kind = DependencyIssueKind.Self,
                        AppId = app.Id,
                        Detail = "依赖了自己，已忽略",
                    });
                }
                else if (!map.ContainsKey(dep))
                {
                    plan.Issues.Add(new DependencyIssue
                    {
                        Kind = DependencyIssueKind.Missing,
                        AppId = app.Id,
                        Detail = "依赖的项目不存在: " + dep,
                    });
                }
            }
        }

        // Depths are cycle-safe: a back edge contributes nothing.
        HashSet<string> visiting = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> memo = new(StringComparer.OrdinalIgnoreCase);
        foreach (AppManifest app in list) DepthOf(app, map, plan, visiting, memo);

        Dictionary<string, int> indegree = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<AppManifest>> dependents = new(StringComparer.OrdinalIgnoreCase);
        foreach (AppManifest app in list)
        {
            int count = 0;
            foreach (string dep in app.DependsOn)
            {
                if (!map.ContainsKey(dep) || string.Equals(dep, app.Id, StringComparison.OrdinalIgnoreCase))
                    continue;
                count++;
                if (!dependents.TryGetValue(dep, out List<AppManifest>? bucket))
                {
                    bucket = new List<AppManifest>();
                    dependents[dep] = bucket;
                }
                bucket.Add(app);
            }
            indegree[app.Id] = count;
        }

        List<AppManifest> ready = new();
        foreach (AppManifest app in list)
            if (indegree[app.Id] == 0) ready.Add(app);

        while (ready.Count > 0)
        {
            ready.Sort(Compare);
            AppManifest next = ready[0];
            ready.RemoveAt(0);
            plan.StartOrder.Add(next);

            if (!dependents.TryGetValue(next.Id, out List<AppManifest>? bucket)) continue;
            foreach (AppManifest dependent in bucket)
            {
                indegree[dependent.Id]--;
                if (indegree[dependent.Id] == 0) ready.Add(dependent);
            }
        }

        if (plan.StartOrder.Count != list.Count)
        {
            List<AppManifest> stuck = list
                .Where(app => plan.StartOrder.All(placed => !string.Equals(placed.Id, app.Id, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            stuck.Sort(Compare);
            plan.Issues.Add(new DependencyIssue
            {
                Kind = DependencyIssueKind.Cycle,
                AppId = stuck[0].Id,
                Detail = "循环依赖: " + string.Join(" → ", stuck.Select(app => app.Id)),
            });
            plan.StartOrder.AddRange(stuck);
        }

        for (int i = plan.StartOrder.Count - 1; i >= 0; i--)
            plan.StopOrder.Add(plan.StartOrder[i]);

        return plan;
    }

    /// <summary>Deduplicates, trims, and removes empty dependency ids in place.</summary>
    public static void Normalize(AppManifest app)
    {
        if (app.DependsOn.Count == 0) return;
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<string> cleaned = new();
        foreach (string raw in app.DependsOn)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string id = raw.Trim();
            if (seen.Add(id)) cleaned.Add(id);
        }
        if (cleaned.Count == app.DependsOn.Count) return;
        app.DependsOn.Clear();
        app.DependsOn.AddRange(cleaned);
    }

    public static Dictionary<string, AppManifest> ById(IEnumerable<AppManifest> apps)
    {
        Dictionary<string, AppManifest> map = new(StringComparer.OrdinalIgnoreCase);
        foreach (AppManifest app in apps)
        {
            if (string.IsNullOrEmpty(app.Id)) continue;
            map[app.Id] = app;
        }
        return map;
    }

    /// <summary>Stable tie-break: order, then name, then id.</summary>
    public static int Compare(AppManifest left, AppManifest right)
    {
        int result = left.Order.CompareTo(right.Order);
        if (result != 0) return result;
        result = string.Compare(left.DisplayName, right.DisplayName, StringComparison.OrdinalIgnoreCase);
        if (result != 0) return result;
        return string.Compare(left.Id, right.Id, StringComparison.OrdinalIgnoreCase);
    }

    private static int DepthOf(AppManifest app, Dictionary<string, AppManifest> map, DependencyPlan plan,
        HashSet<string> visiting, Dictionary<string, int> memo)
    {
        if (memo.TryGetValue(app.Id, out int known)) return known;
        if (!visiting.Add(app.Id)) return 0;

        int depth = 0;
        foreach (string dep in app.DependsOn)
        {
            if (!map.TryGetValue(dep, out AppManifest? parent) || ReferenceEquals(parent, app)) continue;
            depth = Math.Max(depth, DepthOf(parent, map, plan, visiting, memo) + 1);
        }

        visiting.Remove(app.Id);
        memo[app.Id] = depth;
        plan.RememberDepth(app.Id, depth);
        return depth;
    }
}
