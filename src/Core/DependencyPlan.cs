using System;
using System.Collections.Generic;
using System.Linq;

namespace LauncherHub.Core
{
    public enum DependencyIssueKind
    {
        /// <summary>dependsOn names an app that is not in the directory.</summary>
        Missing,
        /// <summary>The app depends on itself.</summary>
        Self,
        /// <summary>A group of apps depends on each other; no order can satisfy it.</summary>
        Cycle
    }

    public sealed class DependencyIssue
    {
        public DependencyIssueKind Kind;
        public string AppId;
        public string Detail;

        public override string ToString()
        {
            return AppId + ": " + Detail;
        }

        public string KindText
        {
            get
            {
                switch (Kind)
                {
                    case DependencyIssueKind.Missing: return "缺失依赖";
                    case DependencyIssueKind.Self: return "自依赖";
                    default: return "循环依赖";
                }
            }
        }
    }

    /// <summary>
    /// Start/stop order derived from manifest <c>dependsOn</c>.
    /// Starting goes dependencies-first; stopping is the exact reverse, so a VM is stopped
    /// after the containers that live inside it. Ties fall back to order, then name, then id:
    /// the same directory always produces the same plan.
    /// </summary>
    public sealed class DependencyPlan
    {
        private readonly Dictionary<string, int> _depth =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public List<AppManifest> StartOrder = new List<AppManifest>();
        public List<AppManifest> StopOrder = new List<AppManifest>();
        public List<DependencyIssue> Issues = new List<DependencyIssue>();

        /// <summary>1-based position in StartOrder; 0 when the app is not in the plan.</summary>
        public int Position(string id)
        {
            for (int i = 0; i < StartOrder.Count; i++)
                if (string.Equals(StartOrder[i].Id, id, StringComparison.OrdinalIgnoreCase)) return i + 1;
            return 0;
        }

        /// <summary>0 for an app without dependencies; deeper apps start later.</summary>
        public int Depth(string id)
        {
            int d;
            return id != null && _depth.TryGetValue(id, out d) ? d : 0;
        }

        public bool HasIssues { get { return Issues.Count > 0; } }

        /// <summary>Direct dependencies that actually exist, in manifest order.</summary>
        public List<AppManifest> DependenciesOf(AppManifest app, IEnumerable<AppManifest> apps)
        {
            var result = new List<AppManifest>();
            if (app == null || app.DependsOn.Count == 0) return result;
            var map = ById(apps);
            foreach (var id in app.DependsOn)
            {
                AppManifest dep;
                if (id != null && map.TryGetValue(id.Trim(), out dep)) result.Add(dep);
            }
            return result;
        }

        internal void SetDepth(string id, int value)
        {
            _depth[id] = value;
        }

        public static Dictionary<string, AppManifest> ById(IEnumerable<AppManifest> apps)
        {
            var map = new Dictionary<string, AppManifest>(StringComparer.OrdinalIgnoreCase);
            if (apps == null) return map;
            foreach (var app in apps)
            {
                if (app == null || string.IsNullOrEmpty(app.Id)) continue;
                map[app.Id] = app;
            }
            return map;
        }

        public List<Dictionary<string, object>> ToRows()
        {
            var rows = new List<Dictionary<string, object>>();
            foreach (var app in StartOrder)
            {
                rows.Add(new Dictionary<string, object>
                {
                    { "id", app.Id },
                    { "name", app.DisplayName },
                    { "group", app.Group },
                    { "order", app.Order },
                    { "depth", Depth(app.Id) },
                    { "position", Position(app.Id) },
                    { "dependsOn", app.DependsOn }
                });
            }
            return rows;
        }
    }

    public static class DependencyPlanner
    {
        /// <summary>
        /// Builds a plan for the whole directory. Never throws on bad data: a missing or
        /// cyclic dependency becomes an issue and the affected app is still placed — a batch
        /// start should degrade to "the old order" instead of refusing to run at all.
        /// </summary>
        public static DependencyPlan Build(IEnumerable<AppManifest> apps)
        {
            var plan = new DependencyPlan();
            var map = DependencyPlan.ById(apps);
            if (map.Count == 0) return plan;

            var list = map.Values.ToList();
            foreach (var app in list) Normalize(app);

            // ---- issues: missing targets and self references
            foreach (var app in list)
            {
                foreach (var dep in app.DependsOn)
                {
                    if (string.Equals(dep, app.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        plan.Issues.Add(new DependencyIssue
                        {
                            Kind = DependencyIssueKind.Self,
                            AppId = app.Id,
                            Detail = "依赖了自己，已忽略"
                        });
                    }
                    else if (!map.ContainsKey(dep))
                    {
                        plan.Issues.Add(new DependencyIssue
                        {
                            Kind = DependencyIssueKind.Missing,
                            AppId = app.Id,
                            Detail = "依赖的项目不存在: " + dep
                        });
                    }
                }
            }

            // ---- depths (cycle-safe: a back edge contributes nothing)
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in list) DepthOf(app, map, plan, visiting, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));

            // ---- Kahn, ready set sorted so the result is stable
            var indegree = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var dependents = new Dictionary<string, List<AppManifest>>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in list)
            {
                int count = 0;
                foreach (var dep in app.DependsOn)
                {
                    if (!map.ContainsKey(dep) || string.Equals(dep, app.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    count++;
                    List<AppManifest> bucket;
                    if (!dependents.TryGetValue(dep, out bucket))
                    {
                        bucket = new List<AppManifest>();
                        dependents[dep] = bucket;
                    }
                    bucket.Add(app);
                }
                indegree[app.Id] = count;
            }

            var ready = new List<AppManifest>();
            foreach (var app in list)
                if (indegree[app.Id] == 0) ready.Add(app);

            while (ready.Count > 0)
            {
                ready.Sort(Compare);
                var next = ready[0];
                ready.RemoveAt(0);
                plan.StartOrder.Add(next);

                List<AppManifest> bucket;
                if (!dependents.TryGetValue(next.Id, out bucket)) continue;
                foreach (var dependent in bucket)
                {
                    indegree[dependent.Id] = indegree[dependent.Id] - 1;
                    if (indegree[dependent.Id] == 0) ready.Add(dependent);
                }
            }

            if (plan.StartOrder.Count != list.Count)
            {
                // Whatever Kahn could not place sits in (or behind) a cycle. Say which apps,
                // then append them so starting still does something predictable.
                var stuck = list.Where(a => plan.StartOrder.All(s => !Same(s, a))).ToList();
                stuck.Sort(Compare);
                plan.Issues.Add(new DependencyIssue
                {
                    Kind = DependencyIssueKind.Cycle,
                    AppId = stuck[0].Id,
                    Detail = "循环依赖: " + string.Join(" → ", stuck.Select(a => a.Id).ToArray())
                });
                plan.StartOrder.AddRange(stuck);
            }

            for (int i = plan.StartOrder.Count - 1; i >= 0; i--)
                plan.StopOrder.Add(plan.StartOrder[i]);

            return plan;
        }

        /// <summary>Deduplicates, trims and drops empty entries in place.</summary>
        public static void Normalize(AppManifest app)
        {
            if (app == null || app.DependsOn == null) return;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var cleaned = new List<string>();
            foreach (var raw in app.DependsOn)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var id = raw.Trim();
                if (seen.Add(id)) cleaned.Add(id);
            }
            app.DependsOn = cleaned;
        }

        /// <summary>Apps that (transitively) depend on <paramref name="id"/>, in start order.</summary>
        public static List<AppManifest> Dependents(string id, IEnumerable<AppManifest> apps)
        {
            var result = new List<AppManifest>();
            if (string.IsNullOrEmpty(id) || apps == null) return result;
            var list = apps.Where(a => a != null).ToList();
            foreach (var app in list)
            {
                if (string.Equals(app.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
                if (DependsOnTransitively(app, id, DependencyPlan.ById(list), new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
                    result.Add(app);
            }
            return result;
        }

        private static bool DependsOnTransitively(AppManifest app, string target,
            Dictionary<string, AppManifest> map, HashSet<string> seen)
        {
            if (app == null || !seen.Add(app.Id)) return false;
            foreach (var dep in app.DependsOn)
            {
                if (string.Equals(dep, target, StringComparison.OrdinalIgnoreCase)) return true;
                AppManifest next;
                if (map.TryGetValue(dep, out next) && DependsOnTransitively(next, target, map, seen)) return true;
            }
            return false;
        }

        private static int DepthOf(AppManifest app, Dictionary<string, AppManifest> map,
            DependencyPlan plan, HashSet<string> visiting, Dictionary<string, int> memo)
        {
            int known;
            if (memo.TryGetValue(app.Id, out known)) return known;
            if (!visiting.Add(app.Id)) return 0; // back edge: stop, the cycle is reported separately

            int depth = 0;
            foreach (var dep in app.DependsOn)
            {
                AppManifest parent;
                if (!map.TryGetValue(dep, out parent)) continue;
                if (ReferenceEquals(parent, app)) continue;
                depth = Math.Max(depth, DepthOf(parent, map, plan, visiting, memo) + 1);
            }

            visiting.Remove(app.Id);
            memo[app.Id] = depth;
            plan.SetDepth(app.Id, depth);
            return depth;
        }

        private static bool Same(AppManifest a, AppManifest b)
        {
            return string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Stable tie-break: order, then name, then id.</summary>
        public static int Compare(AppManifest a, AppManifest b)
        {
            int c = a.Order.CompareTo(b.Order);
            if (c != 0) return c;
            c = string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
            if (c != 0) return c;
            return string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
        }
    }
}
