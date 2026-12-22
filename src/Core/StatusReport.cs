using System;
using System.Collections.Generic;
using System.Globalization;

namespace LauncherHub.Core
{
    /// <summary>
    /// The machine-readable status contract (docs/SCRIPT-SPEC.md LSC-013/014).
    ///
    /// A compliant `status -Json` writes exactly one JSON object to stdout and nothing
    /// else. This type is the only consumer of that contract: the hub degrades to the
    /// exit code when the object is missing or malformed, and never crashes on it.
    /// </summary>
    public class StatusReport
    {
        public string Schema;
        public string Id;
        public string State;            // running | degraded | stopped | unknown | error
        public string Detail;
        public int? Pid;
        public List<int> Ports = new List<int>();
        public string Url;
        public string CheckedAt;
        public string Raw;              // original stdout, for the log/detail panel

        public static readonly string[] KnownStates = { "running", "degraded", "stopped", "unknown", "error" };

        public AppState ToAppState()
        {
            return MapState(State);
        }

        public static AppState MapState(string state)
        {
            switch ((state ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "running": return AppState.Running;
                case "degraded": return AppState.Degraded;
                case "stopped": return AppState.Stopped;
                case "error": return AppState.Error;
                default: return AppState.Unknown;
            }
        }

        public static bool IsKnownState(string state)
        {
            var s = (state ?? string.Empty).Trim().ToLowerInvariant();
            foreach (var k in KnownStates) if (k == s) return true;
            return false;
        }

        /// <summary>
        /// Parse stdout that must be a single JSON object. Returns null and sets
        /// <paramref name="error"/> when the output violates LSC-013/014.
        /// </summary>
        public static StatusReport TryParse(string stdout, out string error)
        {
            error = null;
            var text = (stdout ?? string.Empty).Trim().TrimStart('\uFEFF');
            if (text.Length == 0)
            {
                error = "stdout 为空（LSC-013：-Json 必须输出一个 JSON 对象）";
                return null;
            }
            if (text[0] != '{' || text[text.Length - 1] != '}')
            {
                error = "stdout 不是单个 JSON 对象（LSC-013：-Json 模式不允许打印人读文本）";
                return null;
            }
            // A second '{' before the end would mean two objects or trailing text glued on.
            Dictionary<string, object> d;
            try
            {
                d = Json.ParseObject(text);
            }
            catch (Exception ex)
            {
                error = "JSON 解析失败: " + ex.Message;
                return null;
            }

            var r = new StatusReport
            {
                Raw = text,
                Schema = Json.Str(d, "schema"),
                Id = Json.Str(d, "id"),
                State = Json.Str(d, "state"),
                Detail = Json.Str(d, "detail"),
                Url = Json.Str(d, "url"),
                CheckedAt = Json.Str(d, "checkedAt"),
                Ports = Json.IntList(d, "ports")
            };

            var pid = Json.Int(d, "pid", 0);
            if (pid > 0) r.Pid = pid;

            if (string.IsNullOrEmpty(r.State))
            {
                error = "缺少 state 字段（LSC-014：running/degraded/stopped/unknown/error）";
                return null;
            }
            if (!IsKnownState(r.State))
            {
                error = "state 非法: '" + r.State + "'（LSC-014）";
                return null;
            }
            return r;
        }

        /// <summary>
        /// LSC-012: exit 0 iff state is "running"; every other state must exit non-zero.
        /// </summary>
        public bool AgreesWithExitCode(int exitCode, out string error)
        {
            error = null;
            var state = (State ?? string.Empty).Trim().ToLowerInvariant();
            bool running = state == "running";
            bool zero = exitCode == 0;
            if (running == zero) return true;
            error = running
                ? "state=running 但退出码是 " + exitCode + "（应为 0）"
                : "state=" + state + " 但退出码是 0（应为非 0，建议 5=stopped / 2=degraded / 8=error）";
            return false;
        }

        public string Summary()
        {
            var parts = new List<string>();
            parts.Add("state=" + (State ?? "?"));
            if (Pid.HasValue) parts.Add("pid " + Pid.Value.ToString(CultureInfo.InvariantCulture));
            if (Ports.Count > 0) parts.Add("ports " + string.Join("/", Ports.ConvertAll(x => x.ToString()).ToArray()));
            if (!string.IsNullOrEmpty(Detail)) parts.Add(Detail);
            return string.Join(" · ", parts.ToArray());
        }
    }
}
