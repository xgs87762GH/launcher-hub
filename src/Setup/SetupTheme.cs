using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using LauncherHub.Core;
using Microsoft.Win32;

namespace LauncherHub.Setup
{
    /// <summary>
    /// The installer keeps its own copy of the product palette instead of linking the app:
    /// the setup binary has to run before (and after) the app exists, and pulling in
    /// Settings/Theme would drag half of the hub along with it. Values mirror
    /// src\App\Theme.cs, so the wizard and the app look like one product.
    /// </summary>
    internal sealed class SetupPalette
    {
        public bool Dark;
        public Color Bg;
        public Color Surface;
        public Color SurfaceAlt;
        public Color SurfaceHover;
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
        public Color RailTop;
        public Color RailBottom;
        public Color RailText;
        public Color RailMuted;
        public Color LogBg;
        public Color LogText;
    }

    internal static class SetupTheme
    {
        public static SetupPalette P = Dark();
        public static float Scale = 1f;
        /// <summary>DPI multiplier the form was laid out for; fonts keep their visual size when Scale is capped to fit the screen.</summary>
        public static float DpiScale = 1f;

        private static readonly Dictionary<string, Font> Fonts = new Dictionary<string, Font>();
        private static readonly string Family = PickFamily(new[]
        {
            "Noto Sans SC", "HarmonyOS Sans SC", "MiSans", "Alibaba PuHuiTi 2.0 55 Regular",
            "Microsoft YaHei UI", "Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei"
        });
        private static readonly string MonoFamily = PickFamily(new[]
        {
            "Cascadia Mono", "Cascadia Code", "Consolas", "Courier New"
        });

        public static void Load()
        {
            P = SystemUsesLightTheme() ? Light() : Dark();
            Fonts.Clear();
        }

        /// <summary>Density-independent pixels. Every coordinate in the wizard goes through this.</summary>
        public static int S(int value)
        {
            return (int)Math.Round(value * Scale);
        }

        private static float EffectivePoints(float points)
        {
            float ratio = DpiScale > 0.01f && Math.Abs(Scale - DpiScale) > 0.001f ? Scale / DpiScale : 1f;
            return Math.Max(5f, points * ratio);
        }

        public static Font Get(float points, FontStyle style = FontStyle.Regular)
        {
            float effective = EffectivePoints(points);
            var key = effective.ToString("0.##") + "|" + (int)style;
            Font font;
            if (Fonts.TryGetValue(key, out font)) return font;
            font = new Font(Family, effective, style, GraphicsUnit.Point);
            Fonts[key] = font;
            return font;
        }

        public static Font Mono(float points)
        {
            float effective = EffectivePoints(points);
            var key = "mono|" + effective.ToString("0.##");
            Font font;
            if (Fonts.TryGetValue(key, out font)) return font;
            font = new Font(MonoFamily, effective, FontStyle.Regular, GraphicsUnit.Point);
            Fonts[key] = font;
            return font;
        }

        /// <summary>Height of one unclipped line for the given font, including a small breathing margin.</summary>
        public static int LineHeight(float points, FontStyle style = FontStyle.Regular)
        {
            var measured = TextRenderer.MeasureText("国Ag", Get(points, style), new Size(0, 0),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            return Math.Max(1, measured.Height + S(2));
        }

        /// <summary>Height needed for wrapped text at the given width; used before laying out rows.</summary>
        public static int WrappedHeight(string text, float points, int width)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            var measured = TextRenderer.MeasureText(text, Get(points), new Size(Math.Max(20, width), 0),
                TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
            return Math.Max(1, measured.Height + S(2));
        }

        public static Color Alpha(Color color, int alpha)
        {
            return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), color);
        }

        public static Color Mix(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        public static Color Hex(string text)
        {
            return ColorTranslator.FromHtml(text);
        }

        public static bool IsLight(Color color)
        {
            return (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255.0 > 0.62;
        }

        private static SetupPalette Dark()
        {
            return new SetupPalette
            {
                Dark = true,
                Bg = Hex("#0A0C11"),
                Surface = Hex("#11141C"),
                SurfaceAlt = Hex("#0D1017"),
                SurfaceHover = Hex("#181D27"),
                Border = Hex("#1F2531"),
                BorderStrong = Hex("#2C3444"),
                Text = Hex("#E9EDF5"),
                TextMuted = Hex("#98A2B5"),
                TextDim = Hex("#707A8D"),
                Accent = Hex("#5B8CFF"),
                AccentSoft = Hex("#1B2231"),
                AccentInk = Color.White,
                Success = Hex("#43D9A0"),
                Warn = Hex("#F5B84B"),
                Danger = Hex("#FF7373"),
                Info = Hex("#6FA8FF"),
                RailTop = Hex("#101626"),
                RailBottom = Hex("#0A0C11"),
                RailText = Hex("#E9EDF5"),
                RailMuted = Hex("#8B94A8"),
                LogBg = Hex("#0B0E14"),
                LogText = Hex("#C4CDDD")
            };
        }

        private static SetupPalette Light()
        {
            return new SetupPalette
            {
                Dark = false,
                Bg = Hex("#F4F6FA"),
                Surface = Hex("#FFFFFF"),
                SurfaceAlt = Hex("#F7F9FC"),
                SurfaceHover = Hex("#EDF1F7"),
                Border = Hex("#E7EAF1"),
                BorderStrong = Hex("#D3D9E5"),
                Text = Hex("#0F1424"),
                TextMuted = Hex("#525E75"),
                TextDim = Hex("#5F6B80"),
                Accent = Hex("#2F6BFF"),
                AccentSoft = Hex("#E8F0FF"),
                AccentInk = Color.White,
                Success = Hex("#0E9F6E"),
                Warn = Hex("#B45309"),
                Danger = Hex("#DC2626"),
                Info = Hex("#2563EB"),
                RailTop = Hex("#15203A"),
                RailBottom = Hex("#0C1120"),
                RailText = Hex("#F2F5FC"),
                RailMuted = Hex("#9AA6BF"),
                LogBg = Hex("#F8FAFD"),
                LogText = Hex("#1F2937")
            };
        }

        /// <summary>Windows' own light/dark switch: the wizard should not flash white at night.</summary>
        public static bool SystemUsesLightTheme()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var value = key != null ? key.GetValue("AppsUseLightTheme") : null;
                    if (value is int) return (int)value != 0;
                }
            }
            catch
            {
                // No registry access: keep the product's dark identity.
            }
            return false;
        }

        private static string PickFamily(string[] candidates)
        {
            try
            {
                using (var installed = new InstalledFontCollection())
                {
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var family in installed.Families) names.Add(family.Name);
                    foreach (var candidate in candidates)
                        if (names.Contains(candidate)) return candidate;
                }
            }
            catch
            {
                // fall through
            }
            return candidates[candidates.Length - 1];
        }
    }

    /// <summary>Small painting vocabulary. Everything is drawn, nothing relies on native control chrome.</summary>
    internal static class Art
    {
        public static GraphicsPath Round(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            if (rect.Width <= 0 || rect.Height <= 0) return path;
            int r = Math.Max(0, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2));
            if (r == 0)
            {
                path.AddRectangle(rect);
                return path;
            }
            int d = r * 2;
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRound(Graphics g, Rectangle rect, int radius, Color color)
        {
            using (var path = Round(rect, radius))
            using (var brush = new SolidBrush(color))
                g.FillPath(brush, path);
        }

        public static void StrokeRound(Graphics g, Rectangle rect, int radius, Color color, float width = 1f)
        {
            var r = new Rectangle(rect.X, rect.Y, Math.Max(1, rect.Width - 1), Math.Max(1, rect.Height - 1));
            using (var path = Round(r, radius))
            using (var pen = new Pen(color, width))
                g.DrawPath(pen, path);
        }

        public static void Text(Graphics g, string text, Font font, Color color, Rectangle rect,
            TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix)
        {
            TextRenderer.DrawText(g, text ?? string.Empty, font, rect, color, flags);
        }

        public static void TextEnd(Graphics g, string text, Font font, Color color, Rectangle rect)
        {
            Text(g, text, font, color, rect,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        public static void Ellipsis(Graphics g, string text, Font font, Color color, Rectangle rect)
        {
            Text(g, text, font, color, rect,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                TextFormatFlags.EndEllipsis | TextFormatFlags.PathEllipsis);
        }

        public static void Line(Graphics g, Color color, float width, Point a, Point b)
        {
            using (var pen = new Pen(color, width))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, a, b);
            }
        }

        public static void Check(Graphics g, Rectangle box, Color color, float width = 2f)
        {
            var a = new Point(box.Left + (int)(box.Width * 0.20), box.Top + (int)(box.Height * 0.53));
            var b = new Point(box.Left + (int)(box.Width * 0.43), box.Top + (int)(box.Height * 0.75));
            var c = new Point(box.Left + (int)(box.Width * 0.82), box.Top + (int)(box.Height * 0.28));
            using (var pen = new Pen(color, width))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, new[] { a, b, c });
            }
        }

        public static void Cross(Graphics g, Rectangle box, Color color, float width = 2f)
        {
            int pad = (int)(box.Width * 0.30);
            var a = new Point(box.Left + pad, box.Top + pad);
            var b = new Point(box.Right - pad, box.Bottom - pad);
            var c = new Point(box.Right - pad, box.Top + pad);
            var d = new Point(box.Left + pad, box.Bottom - pad);
            using (var pen = new Pen(color, width))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, a, b);
                g.DrawLine(pen, c, d);
            }
        }

        public static void Chevron(Graphics g, Rectangle box, Color color, bool down, float width = 2f)
        {
            int cx = box.Left + box.Width / 2;
            int cy = box.Top + box.Height / 2;
            int half = (int)(box.Width * 0.22);
            var a = new Point(cx - half, down ? cy - half / 2 : cy + half / 2);
            var b = new Point(cx, down ? cy + half / 2 : cy - half / 2);
            var c = new Point(cx + half, down ? cy - half / 2 : cy + half / 2);
            using (var pen = new Pen(color, width))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, new[] { a, b, c });
            }
        }

        public static void Folder(Graphics g, Rectangle box, Color color, float width = 1.6f)
        {
            int x = box.Left + box.Width / 8;
            int y = box.Top + box.Height / 4;
            int w = box.Width - box.Width / 4;
            int h = box.Height / 2;
            var outer = new Rectangle(x, y, w, h);
            using (var pen = new Pen(color, width))
            {
                pen.LineJoin = LineJoin.Round;
                using (var path = new GraphicsPath())
                {
                    path.AddLines(new[]
                    {
                        new Point(outer.Left, outer.Bottom),
                        new Point(outer.Left, outer.Top + box.Height / 8),
                        new Point(outer.Left + w / 3, outer.Top + box.Height / 8),
                        new Point(outer.Left + w / 3 + box.Width / 12, outer.Top),
                        new Point(outer.Right, outer.Top),
                        new Point(outer.Right, outer.Bottom)
                    });
                    path.CloseFigure();
                    g.DrawPath(pen, path);
                }
            }
        }

        public static void Play(Graphics g, Rectangle box, Color color)
        {
            var points = new[]
            {
                new Point(box.Left + box.Width / 4, box.Top + box.Height / 5),
                new Point(box.Left + box.Width / 4, box.Bottom - box.Height / 5),
                new Point(box.Right - box.Width / 5, box.Top + box.Height / 2)
            };
            using (var brush = new SolidBrush(color))
                g.FillPolygon(brush, points);
        }

        public static void Trash(Graphics g, Rectangle box, Color color, float width = 1.6f)
        {
            int left = box.Left + box.Width / 4;
            int right = box.Right - box.Width / 4;
            int top = box.Top + box.Height / 4;
            int bottom = box.Bottom - box.Height / 6;
            using (var pen = new Pen(color, width))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLine(pen, left - width, top, right + width, top);
                g.DrawLine(pen, box.Left + box.Width / 2, top - box.Height / 8, box.Left + box.Width / 2, top);
                g.DrawLines(pen, new[]
                {
                    new Point(left, top), new Point(left + box.Width / 16, bottom),
                    new Point(right - box.Width / 16, bottom), new Point(right, top)
                });
                g.DrawLine(pen, box.Left + box.Width / 2 - box.Width / 10, top + box.Height / 6,
                    box.Left + box.Width / 2 - box.Width / 10, bottom - box.Height / 6);
                g.DrawLine(pen, box.Left + box.Width / 2 + box.Width / 10, top + box.Height / 6,
                    box.Left + box.Width / 2 + box.Width / 10, bottom - box.Height / 6);
            }
        }

        public static void Info(Graphics g, Rectangle box, Color color)
        {
            using (var pen = new Pen(color, 1.6f))
            {
                g.DrawEllipse(pen, box.Left + box.Width / 4, box.Top + box.Height / 4, box.Width / 2, box.Height / 2);
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLine(pen, box.Left + box.Width / 2, box.Top + box.Height / 2,
                    box.Left + box.Width / 2, box.Bottom - box.Height / 3);
                g.DrawLine(pen, box.Left + box.Width / 2, box.Top + box.Height / 3,
                    box.Left + box.Width / 2, box.Top + box.Height / 3);
            }
        }
        public static void Power(Graphics g, Rectangle box, Color color, float width = 2f)
        {
            int pad = Math.Max(2, box.Width / 6);
            var ring = new Rectangle(box.Left + pad, box.Top + pad + box.Height / 16,
                box.Width - pad * 2, box.Height - pad * 2 - box.Height / 16);
            using (var pen = new Pen(color, width))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawArc(pen, ring, -58f, 296f);
                float cx = box.Left + box.Width / 2f;
                g.DrawLine(pen, cx, box.Top + box.Height / 8f, cx, box.Top + box.Height / 2f);
            }
        }
    }
}
