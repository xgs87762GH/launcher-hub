using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.App
{
    /// <summary>
    /// One palette = every colour the UI is allowed to use. Controls never invent a colour:
    /// if a shade is missing it belongs here, so light/dark stay in step.
    /// </summary>
    internal sealed class Palette
    {
        public string Name;
        public bool Dark;

        // Surfaces, from the page inwards: page -> rail -> card -> inset.
        public Color Bg;
        public Color Sidebar;
        public Color Surface;
        public Color SurfaceAlt;
        public Color SurfaceHover;
        public Color SurfaceSelected;
        public Color Border;
        public Color BorderStrong;

        public Color Text;
        public Color TextMuted;
        public Color TextDim;

        public Color Accent;
        public Color AccentSoft;
        public Color AccentInk;
        public Color Success;
        public Color Warn;
        public Color Danger;
        public Color Info;

        public Color ChipBg;
        public Color LogBg;
        public Color LogText;
        public Color TitleBar;
        public Color Shadow;

        /// <summary>Height of the top page header; kept in one place because three pages share it.</summary>
        public int HeaderHeight = 72;
    }

    /// <summary>One place that knows how the app looks. Swapping the palette repaints everything.</summary>
    internal static class ThemeManager
    {
        public static Palette Current { get; private set; }

        public static event Action Changed;

        static ThemeManager()
        {
            Current = Dark("blue");
        }

        public static void Apply(HubSettings s)
        {
            var accent = s.Appearance.Accent;
            bool dark = IsDarkRequested(s.Appearance.Theme);

            Current = dark ? Dark(accent) : Light(accent);
            UiFont.Reset((float)s.Appearance.FontScale);
            UiFont.Scale = (float)s.Appearance.FontScale;
            var handler = Changed;
            if (handler != null) handler();
        }

        /// <summary>True when the current setting resolves to the dark palette.</summary>
        public static bool IsDarkRequested(string theme)
        {
            if (IsSystemTheme(theme)) return !SystemUsesLightTheme();
            return !string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSystemTheme(string theme)
        {
            return string.Equals(theme, "system", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Windows' own "app mode" switch. Read on demand: the registry value changes while the
        /// hub is running, and "follow system" has to mean something.
        /// </summary>
        public static bool SystemUsesLightTheme()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var value = key != null ? key.GetValue("AppsUseLightTheme") : null;
                    if (value is int) return (int)value != 0;
                }
            }
            catch
            {
                // No registry access: fall back to the Windows 11 default.
            }
            return false;
        }

        /// <summary>
        /// Clamp a dialog's designed client size to the current work area so a fixed-size
        /// dialog never opens with its footer or title bar outside a small display.
        /// </summary>
        public static Size FitWindow(int width, int height)
        {
            var work = Screen.PrimaryScreen != null
                ? Screen.PrimaryScreen.WorkingArea
                : new Rectangle(0, 0, width + 80, height + 120);
            return new Size(
                Math.Min(width, Math.Max(360, work.Width - 40)),
                Math.Min(height, Math.Max(260, work.Height - 64)));
        }

        public static Color StatusColor(AppState state)
        {
            var p = Current;
            switch (state)
            {
                case AppState.Running: return p.Success;
                case AppState.Degraded: return p.Warn;
                case AppState.Starting:
                case AppState.Stopping: return p.Info;
                case AppState.Error: return p.Danger;
                case AppState.Stopped: return p.TextDim;
                default: return p.TextMuted;
            }
        }

        public static Color Alpha(Color c, int a)
        {
            return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c);
        }

        public static Color Mix(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        /// <summary>True when white text is the readable choice on this fill.</summary>
        public static bool IsLightColor(Color c)
        {
            return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0 > 0.62;
        }

        private static Palette Dark(string accent)
        {
            var p = new Palette
            {
                Name = "dark",
                Dark = true,
                Bg = FromHex("#0A0C11"),
                Sidebar = FromHex("#0C0F15"),
                Surface = FromHex("#11141C"),
                SurfaceAlt = FromHex("#0D1017"),
                SurfaceHover = FromHex("#181D27"),
                SurfaceSelected = FromHex("#1B2231"),
                Border = FromHex("#1F2531"),
                BorderStrong = FromHex("#2C3444"),
                Text = FromHex("#E9EDF5"),
                TextMuted = FromHex("#98A2B5"),
                TextDim = FromHex("#707A8D"),
                ChipBg = FromHex("#181D27"),
                LogBg = FromHex("#0B0E14"),
                LogText = FromHex("#C4CDDD"),
                Success = FromHex("#43D9A0"),
                Warn = FromHex("#F5B84B"),
                Danger = FromHex("#FF7373"),
                Info = FromHex("#6FA8FF")
            };
            ApplyAccent(p, accent);
            p.TitleBar = p.Bg;
            p.Shadow = Color.FromArgb(110, 0, 0, 0);
            return p;
        }

        private static Palette Light(string accent)
        {
            var p = new Palette
            {
                Name = "light",
                Dark = false,
                // Bg vs Surface stay one step apart so white cards read as cards; hover and
                // chips need to be visibly darker than both or the whole page turns to mush.
                Bg = FromHex("#F4F6FA"),
                Sidebar = FromHex("#FBFCFE"),
                Surface = FromHex("#FFFFFF"),
                SurfaceAlt = FromHex("#F7F9FC"),
                SurfaceHover = FromHex("#EDF1F7"),
                SurfaceSelected = FromHex("#E8F0FF"),
                Border = FromHex("#E7EAF1"),
                BorderStrong = FromHex("#D3D9E5"),
                Text = FromHex("#0F1424"),
                TextMuted = FromHex("#525E75"),
                // #8A94A6 measured 2.6:1 on the page background: unreadable at 8pt.
                TextDim = FromHex("#5F6B80"),
                ChipBg = FromHex("#EFF2F8"),
                // A light UI gets a light log surface; the old dark panel made the red
                // "failed" lines (drawn dark on purpose) invisible.
                LogBg = FromHex("#F8FAFD"),
                LogText = FromHex("#1F2937"),
                Success = FromHex("#0E9F6E"),
                Warn = FromHex("#B45309"),
                Danger = FromHex("#DC2626"),
                Info = FromHex("#2563EB")
            };
            ApplyAccent(p, accent);
            p.TitleBar = p.Bg;
            p.Shadow = Color.FromArgb(34, 24, 36, 66);
            return p;
        }

        private static void ApplyAccent(Palette p, string accent)
        {
            switch ((accent ?? "blue").ToLowerInvariant())
            {
                case "violet":
                    p.Accent = p.Dark ? FromHex("#A78BFA") : FromHex("#7C3AED");
                    break;
                case "emerald":
                    p.Accent = p.Dark ? FromHex("#34D399") : FromHex("#059669");
                    break;
                case "amber":
                    p.Accent = p.Dark ? FromHex("#F5B443") : FromHex("#D97706");
                    break;
                default:
                    p.Accent = p.Dark ? FromHex("#5B8CFF") : FromHex("#2F6BFF");
                    break;
            }
            p.AccentSoft = p.Dark
                ? Mix(p.Surface, p.Accent, 0.22)
                : Mix(p.Surface, p.Accent, 0.12);
            p.AccentInk = IsLightColor(p.Accent) ? Color.FromArgb(18, 22, 32) : Color.White;
        }

        public static Color FromHex(string hex)
        {
            return ColorTranslator.FromHtml(hex);
        }
    }

    /// <summary>Font cache: creating Font objects inside OnPaint leaks GDI handles fast.</summary>
    internal static class UiFont
    {
        private static readonly Dictionary<string, Font> Cache = new Dictionary<string, Font>();
        // Prefer a modern CJK UI face when the machine has one. Noto Sans SC ships with
        // recent Windows builds and many users install HarmonyOS Sans/MiSans; Microsoft YaHei
        // stays as the universal fallback so the layout never depends on one vendor font.
        private static readonly string UiFamily = PickFamily(
            new[]
            {
                "Noto Sans SC", "HarmonyOS Sans SC", "MiSans", "Alibaba PuHuiTi 2.0 55 Regular",
                "Microsoft YaHei UI", "Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei"
            });
        private static readonly string MonoFamily = PickFamily(
            new[] { "Cascadia Mono", "Cascadia Code", "Consolas", "Courier New" });

        public static float Scale = 1f;

        public static string FamilyName { get { return UiFamily; } }

        public static void Reset(float scale)
        {
            // Colour/theme changes do not change font metrics. Rebuilding identical fonts
            // leaks GDI handles, while disposing them is unsafe because visible controls
            // still hold the old Font objects. So only reset when the scale really changed.
            if (Cache.Count > 0 && Math.Abs(Scale - scale) < 0.001f) return;
            Cache.Clear();
        }

        private static string PickFamily(string[] candidates)
        {
            try
            {
                using (var installed = new InstalledFontCollection())
                {
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var f in installed.Families) names.Add(f.Name);
                    foreach (var c in candidates)
                        if (names.Contains(c)) return c;
                }
            }
            catch
            {
                // fall through
            }
            return candidates[candidates.Length - 1];
        }

        public static Font Get(float points, FontStyle style = FontStyle.Regular, bool mono = false)
        {
            var size = (float)Math.Round(points * Scale * 2) / 2f;
            var key = (mono ? "m" : "u") + size.ToString("0.0") + "/" + (int)style;
            Font f;
            if (Cache.TryGetValue(key, out f)) return f;
            f = new Font(mono ? MonoFamily : UiFamily, size, style, GraphicsUnit.Point);
            Cache[key] = f;
            return f;
        }

        public static Font Display { get { return Get(19f, FontStyle.Bold); } }
        public static Font H1 { get { return Get(16f, FontStyle.Bold); } }
        public static Font Title { get { return Get(12f, FontStyle.Bold); } }
        public static Font Body { get { return Get(10f); } }
        public static Font BodyStrong { get { return Get(10f, FontStyle.Bold); } }
        public static Font Small { get { return Get(9f); } }
        public static Font SmallStrong { get { return Get(9f, FontStyle.Bold); } }
        public static Font Tiny { get { return Get(8.5f); } }
        public static Font Mono { get { return Get(9.2f, FontStyle.Regular, true); } }
        public static Font Button { get { return Get(9.5f, FontStyle.Bold); } }
    }

    internal static class Draw
    {
        public static GraphicsPath Round(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            if (radius <= 0)
            {
                path.AddRectangle(r);
                return path;
            }
            int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRound(Graphics g, Rectangle r, int radius, Color color)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (var path = Round(r, radius))
            using (var brush = new SolidBrush(color))
                g.FillPath(brush, path);
        }

        public static void StrokeRound(Graphics g, Rectangle r, int radius, Color color, float width = 1f)
        {
            if (r.Width <= 1 || r.Height <= 1) return;
            var rr = new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1);
            using (var path = Round(rr, radius))
            using (var pen = new Pen(color, width))
                g.DrawPath(pen, path);
        }

        /// <summary>
        /// Soft drop shadow: a handful of inflated rounded rects with a low alpha each. Cheap
        /// enough for a few cards per paint and a lot more convincing than a hard 1px border.
        /// </summary>
        public static void Shadow(Graphics g, Rectangle r, int radius, Color color, int blur, int offsetY)
        {
            for (int i = blur; i >= 1; i--)
            {
                int a = (int)(color.A * (1.0 - (i - 1) / (double)blur) / 3.0);
                if (a <= 0) continue;
                var rr = new Rectangle(r.X - i, r.Y - i + offsetY, r.Width + i * 2, r.Height + i * 2);
                using (var path = Round(rr, radius + i))
                using (var brush = new SolidBrush(Color.FromArgb(a, color)))
                    g.FillPath(brush, path);
            }
        }

        public static void Text(Graphics g, string text, Font font, Color color, Rectangle bounds,
            TextFormatFlags extra = TextFormatFlags.Left)
        {
            if (string.IsNullOrEmpty(text)) return;
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                        TextFormatFlags.VerticalCenter | extra;
            TextRenderer.DrawText(g, text, font, bounds, color, flags);
        }

        public static void TextEnd(Graphics g, string text, Font font, Color color, Rectangle bounds)
        {
            Text(g, text, font, color, bounds, TextFormatFlags.Right | TextFormatFlags.EndEllipsis);
        }

        public static void TextEllipsis(Graphics g, string text, Font font, Color color, Rectangle bounds)
        {
            Text(g, text, font, color, bounds, TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }

        /// <summary>Centred single line, clipped with an ellipsis instead of spilling.</summary>
        public static void TextCenter(Graphics g, string text, Font font, Color color, Rectangle bounds)
        {
            Text(g, text, font, color, bounds,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
        }

        public static void Dot(Graphics g, int cx, int cy, int diameter, Color color)
        {
            using (var brush = new SolidBrush(color))
                g.FillEllipse(brush, cx - diameter / 2, cy - diameter / 2, diameter, diameter);
        }

        /// <summary>Dot with a soft ring of the same colour: reads as "live" at 7px.</summary>
        public static void LiveDot(Graphics g, int cx, int cy, int diameter, Color color, int glowAlpha)
        {
            Dot(g, cx, cy, diameter + 8, Alpha(color, Math.Max(0, glowAlpha / 3)));
            Dot(g, cx, cy, diameter + 4, Alpha(color, glowAlpha));
            Dot(g, cx, cy, diameter, color);
        }

        public static void Glow(Graphics g, Point center, int diameter, Color color, int alpha)
        {
            var r = new Rectangle(center.X - diameter / 2, center.Y - diameter / 2, diameter, diameter);
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(r);
                using (var brush = new PathGradientBrush(path))
                {
                    brush.CenterColor = Alpha(color, alpha);
                    brush.SurroundColors = new[] { Alpha(color, 0) };
                    g.FillPath(brush, path);
                }
            }
        }

        public static int MeasureWidth(string text, Font font)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            return TextRenderer.MeasureText(text, font).Width;
        }

        public static Color Alpha(Color c, int a)
        {
            return Color.FromArgb(Math.Max(0, Math.Min(255, a)), c.R, c.G, c.B);
        }

        /// <summary>Rounded "pill" with tinted background and matching text — the status vocabulary.</summary>
        public static Rectangle Pill(Graphics g, string text, Font font, Color color, Rectangle bounds,
            out int width)
        {
            width = Math.Min(bounds.Width, MeasureWidth(text, font) + 26);
            var r = new Rectangle(bounds.X, bounds.Y + (bounds.Height - 24) / 2, width, 24);
            FillRound(g, r, 12, Alpha(color, 28));
            Dot(g, r.X + 13, r.Y + 12, 7, color);
            Text(g, text, font, color, new Rectangle(r.X + 22, r.Y, r.Width - 26, r.Height));
            return r;
        }
    }
}
