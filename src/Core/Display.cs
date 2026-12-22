using System;
using System.Text;

namespace LauncherHub.Core
{
    /// <summary>Console/table helpers that understand CJK double-width characters.</summary>
    public static class Display
    {
        public static int Width(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            int w = 0;
            foreach (char c in s) w += CharWidth(c);
            return w;
        }

        private static int CharWidth(char c)
        {
            // Combining / zero width
            if (c == '\u200b' || c == '\ufeff') return 0;
            if (c < 0x1100) return 1;
            if ((c >= 0x1100 && c <= 0x115F) ||   // Hangul Jamo
                (c >= 0x2E80 && c <= 0xA4CF) ||   // CJK radicals, kana, hanzi
                (c >= 0xAC00 && c <= 0xD7A3) ||   // Hangul syllables
                (c >= 0xF900 && c <= 0xFAFF) ||   // CJK compatibility
                (c >= 0xFE30 && c <= 0xFE6F) ||   // CJK forms
                (c >= 0xFF00 && c <= 0xFF60) ||   // fullwidth forms
                (c >= 0xFFE0 && c <= 0xFFE6))
                return 2;
            return 1;
        }

        public static string Pad(string s, int width)
        {
            s = s ?? string.Empty;
            int pad = width - Width(s);
            return pad <= 0 ? s : s + new string(' ', pad);
        }

        public static string Truncate(string s, int width)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            if (Width(s) <= width) return s;
            var sb = new StringBuilder();
            int w = 0;
            foreach (char c in s)
            {
                int cw = CharWidth(c);
                if (w + cw > width - 1) break;
                sb.Append(c);
                w += cw;
            }
            return sb.Append('~').ToString();
        }

        public static string StateLabel(AppState state)
        {
            switch (state)
            {
                case AppState.Running: return "运行中";
                case AppState.Stopped: return "已停止";
                case AppState.Starting: return "启动中";
                case AppState.Stopping: return "停止中";
                case AppState.Degraded: return "异常";
                case AppState.Error: return "失败";
                default: return "未知";
            }
        }

        public static string StateGlyph(AppState state)
        {
            switch (state)
            {
                case AppState.Running: return "●";
                case AppState.Degraded: return "◐";
                case AppState.Starting:
                case AppState.Stopping: return "◌";
                case AppState.Error: return "✕";
                case AppState.Stopped: return "○";
                default: return "·";
            }
        }

        public static string StateColorHex(AppState state)
        {
            switch (state)
            {
                case AppState.Running: return "#2E7D32";
                case AppState.Degraded: return "#EF6C00";
                case AppState.Starting:
                case AppState.Stopping: return "#1565C0";
                case AppState.Error: return "#C62828";
                case AppState.Stopped: return "#757575";
                default: return "#9E9E9E";
            }
        }
    }
}
