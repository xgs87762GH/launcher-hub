#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace LauncherHub.Core
{
    /// <summary>
    /// Pure calendar arithmetic for rules: weekday sets, time windows (including windows that cross
    /// midnight) and next-boundary search. No I/O, no clock, no state - everything is passed in,
    /// which is what makes the engine testable and the semantics predictable.
    /// </summary>
    internal static class RuleSchedule
    {
        public static readonly string[] DayNames = { "mon", "tue", "wed", "thu", "fri", "sat", "sun" };
        private static readonly string[] DayLabels = { "周一", "周二", "周三", "周四", "周五", "周六", "周日" };

        public static bool TryParseTime(string text, out TimeSpan time)
        {
            time = TimeSpan.Zero;
            if (string.IsNullOrEmpty(text)) return false;
            var raw = text.Trim();
            DateTime parsed;
            if (DateTime.TryParseExact(raw, new[] { "H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss" },
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            {
                time = new TimeSpan(parsed.Hour, parsed.Minute, parsed.Second);
                return true;
            }
            return false;
        }

        public static string FormatTime(TimeSpan t)
        {
            return ((int)t.TotalHours).ToString("00", CultureInfo.InvariantCulture) + ":" + t.Minutes.ToString("00", CultureInfo.InvariantCulture);
        }

        /// <summary>Parses "*", "weekdays", "weekend", "mon,wed,fri" or "1,3,5" (1 = Monday).</summary>
        public static bool TryParseDays(string text, out bool[] days, out string error)
        {
            days = new bool[7];
            error = null;
            var raw = (text ?? "").Trim().ToLowerInvariant();
            if (raw.Length == 0 || raw == "*" || raw == "all" || raw == "daily" || raw == "每天" || raw == "每日")
            {
                for (int i = 0; i < 7; i++) days[i] = true;
                return true;
            }
            if (raw == "weekdays" || raw == "workdays" || raw == "工作日")
            {
                for (int i = 0; i < 5; i++) days[i] = true;
                return true;
            }
            if (raw == "weekend" || raw == "周末")
            {
                days[5] = days[6] = true;
                return true;
            }

            foreach (var tokenRaw in raw.Split(new[] { ',', ';', ' ', '、', '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var token = tokenRaw.Trim();
                int index = DayIndex(token);
                if (index < 0)
                {
                    error = "无法识别的星期: " + token;
                    return false;
                }
                days[index] = true;
            }
            for (int i = 0; i < 7; i++)
                if (days[i]) return true;
            error = "星期列表为空";
            return false;
        }

        private static int DayIndex(string token)
        {
            for (int i = 0; i < 7; i++)
                if (token == DayNames[i] || token == DayLabels[i]) return i;
            switch (token)
            {
                case "monday": case "一": return 0;
                case "tuesday": case "二": return 1;
                case "wednesday": case "三": return 2;
                case "thursday": case "四": return 3;
                case "friday": case "五": return 4;
                case "saturday": case "六": return 5;
                case "sunday": case "日": case "天": case "七": return 6;
            }
            int n;
            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n >= 1 && n <= 7)
                return n - 1;
            return -1;
        }

        public static bool DayOn(bool[] days, DateTime date)
        {
            if (days == null) return true;
            // DayOfWeek: Sunday = 0. Our array starts at Monday.
            int index = ((int)date.DayOfWeek + 6) % 7;
            return days[index];
        }

        public static bool WindowContains(bool[] days, TimeSpan start, TimeSpan end, DateTime now, out DateTime windowStart, out DateTime windowEnd)
        {
            windowStart = DateTime.MinValue;
            windowEnd = DateTime.MinValue;
            bool crosses = end <= start;
            for (int offset = 0; offset >= -1; offset--)
            {
                var startDay = now.Date.AddDays(offset);
                if (!DayOn(days, startDay)) continue;
                var ws = startDay + start;
                var we = crosses ? startDay.AddDays(1) + end : startDay + end;
                if (now >= ws && now < we)
                {
                    windowStart = ws;
                    windowEnd = we;
                    return true;
                }
            }
            return false;
        }

        /// <summary>Next instant at which the window opens or closes, strictly after <paramref name="after"/>.</summary>
        public static DateTime? NextBoundary(bool[] days, TimeSpan start, TimeSpan end, DateTime after)
        {
            bool crosses = end <= start;
            DateTime? best = null;
            for (int offset = 0; offset <= 10; offset++)
            {
                var startDay = after.Date.AddDays(offset);
                if (!DayOn(days, startDay)) continue;
                var ws = startDay + start;
                var we = crosses ? startDay.AddDays(1) + end : startDay + end;
                if (ws > after && (best == null || ws < best.Value)) best = ws;
                if (we > after && (best == null || we < best.Value)) best = we;
            }
            return best;
        }

        public static DateTime? NextClock(bool[] days, TimeSpan at, DateTime after)
        {
            for (int offset = 0; offset <= 10; offset++)
            {
                var day = after.Date.AddDays(offset);
                if (!DayOn(days, day)) continue;
                var fire = day + at;
                if (fire > after) return fire;
            }
            return null;
        }

        /// <summary>
        /// True when a clock rule should fire between the previous tick (exclusive) and now (inclusive).
        /// The first tick after engine start passes after == now, so a missed occurrence is never replayed.
        /// </summary>
        public static bool ClockFiresBetween(bool[] days, TimeSpan at, DateTime after, DateTime upto, out DateTime fireTime)
        {
            fireTime = DateTime.MinValue;
            if (upto <= after) return false;
            for (int offset = -1; offset <= 1; offset++)
            {
                var day = upto.Date.AddDays(offset);
                if (!DayOn(days, day)) continue;
                var fire = day + at;
                if (fire > after && fire <= upto)
                {
                    fireTime = fire;
                    return true;
                }
            }
            return false;
        }

        public static List<DateTime> NextOccurrences(AutomationRule rule, DateTime from, int count)
        {
            var list = new List<DateTime>();
            if (rule == null || count <= 0) return list;
            bool[] days; TimeSpan start, end, at; string error;
            switch (rule.When.Kind)
            {
                case TriggerKind.Window:
                    if (!TryWindow(rule.When, out days, out start, out end, out error)) return list;
                    var cursor = from;
                    while (list.Count < count)
                    {
                        var next = NextBoundary(days, start, end, cursor);
                        if (!next.HasValue || next.Value == cursor) break;
                        list.Add(next.Value);
                        cursor = next.Value;
                    }
                    break;
                case TriggerKind.Clock:
                    if (!TryParseDays(rule.When.Days, out days, out error)) return list;
                    if (!TryParseTime(rule.When.At, out at)) return list;
                    var clockCursor = from;
                    while (list.Count < count)
                    {
                        var next = NextClock(days, at, clockCursor);
                        if (!next.HasValue || next.Value == clockCursor) break;
                        list.Add(next.Value);
                        clockCursor = next.Value;
                    }
                    break;
            }
            return list;
        }

        public static bool TryWindow(RuleWhen when, out bool[] days, out TimeSpan start, out TimeSpan end, out string error)
        {
            days = null; start = TimeSpan.Zero; end = TimeSpan.Zero; error = null;
            if (when == null) { error = "缺少触发条件"; return false; }
            if (!TryParseDays(when.Days, out days, out error)) return false;
            if (!TryParseTime(when.Start, out start)) { error = "开始时间无效（用 HH:mm）"; return false; }
            if (!TryParseTime(when.End, out end)) { error = "结束时间无效（用 HH:mm）"; return false; }
            if (start == end) { error = "开始和结束时间相同"; return false; }
            return true;
        }

        public static string DescribeDays(string text)
        {
            bool[] days;
            string error;
            if (!TryParseDays(text, out days, out error)) return text ?? "";
            return DescribeDays(days);
        }

        public static string DescribeDays(bool[] days)
        {
            if (days == null) return "每天";
            int on = 0;
            for (int i = 0; i < 7; i++) if (days[i]) on++;
            if (on == 7) return "每天";
            if (on == 5 && days[0] && days[1] && days[2] && days[3] && days[4]) return "工作日";
            if (on == 2 && days[5] && days[6]) return "周末";
            var parts = new List<string>();
            for (int i = 0; i < 7; i++) if (days[i]) parts.Add(DayLabels[i]);
            return string.Join("、", parts.ToArray());
        }

        public static string DescribeWhen(AutomationRule rule)
        {
            if (rule == null) return "";
            if (rule.When.Kind == TriggerKind.Window)
            {
                bool[] days; TimeSpan start, end; string error;
                if (TryWindow(rule.When, out days, out start, out end, out error))
                    return DescribeDays(days) + " " + FormatTime(start) + " → " + FormatTime(end);
            }
            return rule.When.Describe();
        }

        public static string FormatMoment(DateTime time, DateTime now)
        {
            var delta = time - now;
            string relative;
            if (delta.TotalMinutes < 1) relative = "即将";
            else if (delta.TotalHours < 1) relative = ((int)delta.TotalMinutes) + " 分钟后";
            else if (delta.TotalDays < 1) relative = ((int)Math.Round(delta.TotalHours)) + " 小时后";
            else relative = ((int)delta.TotalDays) + " 天后";
            var sameDay = time.Date == now.Date;
            var stamp = sameDay ? time.ToString("HH:mm", CultureInfo.InvariantCulture)
                                : time.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
            return stamp + "（" + relative + "）";
        }

        public static string TriggerText(TriggerKind kind)
        {
            switch (kind)
            {
                case TriggerKind.Window: return "时段";
                case TriggerKind.Clock: return "定时";
                case TriggerKind.Idle: return "闲置";
                case TriggerKind.Process: return "进程";
                default: return "手动";
            }
        }
    }
}
