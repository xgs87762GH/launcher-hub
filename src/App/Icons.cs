using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace LauncherHub.App
{
    /// <summary>
    /// Vector icon set drawn on a 24x24 grid and scaled to the requested box. Text glyphs
    /// ("▤", "⌖", "⟳") fall back to whatever font happens to be installed and look wrong at
    /// 14px; these keep one weight, one join style and one visual language across the app.
    /// </summary>
    internal static class Icons
    {
        public const string Apps = "apps";
        public const string Clock = "clock";
        public const string Sliders = "sliders";
        public const string Play = "play";
        public const string Stop = "stop";
        public const string Restart = "restart";
        public const string External = "external";
        public const string Folder = "folder";
        public const string Target = "target";
        public const string Pulse = "pulse";
        public const string Check = "check";
        public const string CheckCircle = "check-circle";
        public const string Close = "close";
        public const string Plus = "plus";
        public const string Search = "search";
        public const string ChevronDown = "chevron-down";
        public const string ChevronRight = "chevron-right";
        public const string ArrowUp = "arrow-up";
        public const string ArrowDown = "arrow-down";
        public const string Dots = "dots";
        public const string Terminal = "terminal";
        public const string Trash = "trash";
        public const string Doc = "doc";
        public const string Bolt = "bolt";
        public const string Filter = "filter";
        public const string Edit = "edit";
        public const string Copy = "copy";

        public static void Draw(Graphics g, string name, Rectangle box, Color color, float weight = 1.6f)
        {
            if (string.IsNullOrEmpty(name) || box.Width < 4 || box.Height < 4) return;

            int size = Math.Min(box.Width, box.Height);
            var frame = new Rectangle(box.X + (box.Width - size) / 2, box.Y + (box.Height - size) / 2, size, size);

            var state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                Paint(g, name, new Map(frame), color, weight);
            }
            finally
            {
                g.Restore(state);
            }
        }

        /// <summary>Maps the 24-unit design grid onto a device rectangle.</summary>
        private struct Map
        {
            private readonly Rectangle _box;

            public Map(Rectangle box) { _box = box; }

            public float S(float v) { return v * _box.Width / 24f; }
            public float X(float v) { return _box.X + S(v); }
            public float Y(float v) { return _box.Y + S(v); }
            public PointF P(float x, float y) { return new PointF(X(x), Y(y)); }
        }

        private static Pen Stroke(Map m, Color color, float weight)
        {
            return new Pen(color, Math.Max(1f, m.S(weight)))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
        }

        private static GraphicsPath Poly(Map m, params float[] xy)
        {
            var path = new GraphicsPath();
            if (xy.Length < 4) return path;
            path.AddLine(m.P(xy[0], xy[1]), m.P(xy[2], xy[3]));
            for (int i = 4; i + 1 < xy.Length; i += 2)
                path.AddLine(m.P(xy[i - 2], xy[i - 1]), m.P(xy[i], xy[i + 1]));
            return path;
        }

        private static void Line(Graphics g, Pen pen, Map m, float x1, float y1, float x2, float y2)
        {
            g.DrawLine(pen, m.P(x1, y1), m.P(x2, y2));
        }

        private static void Paint(Graphics g, string name, Map m, Color color, float weight)
        {
            using (var pen = Stroke(m, color, weight))
            using (var brush = new SolidBrush(color))
            {
                switch (name)
                {
                    case Apps:
                    {
                        int r = Math.Max(1, (int)Math.Round(m.S(1.8f)));
                        foreach (var origin in new[] { new[] { 3.4f, 3.4f }, new[] { 13.4f, 3.4f },
                                                       new[] { 3.4f, 13.4f }, new[] { 13.4f, 13.4f } })
                        {
                            var cell = new Rectangle((int)Math.Round(m.X(origin[0])), (int)Math.Round(m.Y(origin[1])),
                                (int)Math.Round(m.S(7.2f)), (int)Math.Round(m.S(7.2f)));
                            using (var path = global::LauncherHub.App.Draw.Round(cell, r))
                                g.DrawPath(pen, path);
                        }
                        return;
                    }
                    case Clock:
                        g.DrawEllipse(pen, m.X(3.6f), m.Y(3.6f), m.S(16.8f), m.S(16.8f));
                        using (var path = Poly(m, 12f, 7.2f, 12f, 12.4f, 15.6f, 14f))
                            g.DrawPath(pen, path);
                        return;

                    case Sliders:
                        Line(g, pen, m, 3.4f, 7f, 20.6f, 7f);
                        Line(g, pen, m, 3.4f, 12f, 20.6f, 12f);
                        Line(g, pen, m, 3.4f, 17f, 20.6f, 17f);
                        g.DrawEllipse(pen, m.X(7.2f), m.Y(4.9f), m.S(4.2f), m.S(4.2f));
                        g.DrawEllipse(pen, m.X(14.2f), m.Y(9.9f), m.S(4.2f), m.S(4.2f));
                        g.DrawEllipse(pen, m.X(5.2f), m.Y(14.9f), m.S(4.2f), m.S(4.2f));
                        return;

                    case Play:
                        using (var path = Poly(m, 8.2f, 5.4f, 18.4f, 12f, 8.2f, 18.6f))
                        {
                            path.CloseFigure();
                            g.FillPath(brush, path);
                        }
                        return;

                    case Stop:
                    {
                        var r = new Rectangle((int)Math.Round(m.X(6.4f)), (int)Math.Round(m.Y(6.4f)),
                            (int)Math.Round(m.S(11.2f)), (int)Math.Round(m.S(11.2f)));
                        using (var path = global::LauncherHub.App.Draw.Round(r, Math.Max(2, (int)Math.Round(m.S(2.6f)))))
                            g.FillPath(brush, path);
                        return;
                    }
                    case Restart:
                    {
                        g.DrawArc(pen, m.X(3.8f), m.Y(3.8f), m.S(16.4f), m.S(16.4f), -50f, 280f);
                        // arrow head at the arc's open end (top right)
                        float hx = 12f + 8.2f * (float)Math.Cos(-50 * Math.PI / 180);
                        float hy = 12f + 8.2f * (float)Math.Sin(-50 * Math.PI / 180);
                        using (var path = Poly(m, hx - 3.4f, hy + 0.2f, hx, hy, hx + 1.6f, hy - 3.4f))
                            g.DrawPath(pen, path);
                        return;
                    }
                    case External:
                        using (var box = Poly(m, 13.6f, 4.6f, 4.6f, 4.6f, 4.6f, 19.4f, 19.4f, 19.4f, 19.4f, 10.4f))
                            g.DrawPath(pen, box);
                        Line(g, pen, m, 10.6f, 13.4f, 19.4f, 4.6f);
                        using (var head = Poly(m, 14.2f, 4.6f, 19.4f, 4.6f, 19.4f, 9.8f))
                            g.DrawPath(pen, head);
                        return;

                    case Folder:
                        using (var path = Poly(m, 3.4f, 18.8f, 3.4f, 7.2f, 9.6f, 7.2f, 11.6f, 9.6f,
                                                 20.6f, 9.6f, 20.6f, 18.8f))
                        {
                            path.CloseFigure();
                            g.DrawPath(pen, path);
                        }
                        return;

                    case Target:
                        g.DrawEllipse(pen, m.X(4.2f), m.Y(4.2f), m.S(15.6f), m.S(15.6f));
                        g.DrawEllipse(pen, m.X(9.4f), m.Y(9.4f), m.S(5.2f), m.S(5.2f));
                        Line(g, pen, m, 12f, 1.8f, 12f, 4.2f);
                        Line(g, pen, m, 12f, 19.8f, 12f, 22.2f);
                        Line(g, pen, m, 1.8f, 12f, 4.2f, 12f);
                        Line(g, pen, m, 19.8f, 12f, 22.2f, 12f);
                        return;

                    case Pulse:
                        using (var path = Poly(m, 3f, 12.6f, 7f, 12.6f, 9.6f, 6.8f, 13.2f, 17.6f, 15.6f, 12.6f, 21f, 12.6f))
                            g.DrawPath(pen, path);
                        return;

                    case Check:
                        using (var path = Poly(m, 5.2f, 12.6f, 10f, 17.4f, 19f, 6.8f))
                            g.DrawPath(pen, path);
                        return;

                    case CheckCircle:
                        g.DrawEllipse(pen, m.X(3.6f), m.Y(3.6f), m.S(16.8f), m.S(16.8f));
                        using (var path = Poly(m, 8.2f, 12.2f, 10.8f, 14.8f, 15.6f, 9.4f))
                            g.DrawPath(pen, path);
                        return;

                    case Close:
                        Line(g, pen, m, 6.4f, 6.4f, 17.6f, 17.6f);
                        Line(g, pen, m, 17.6f, 6.4f, 6.4f, 17.6f);
                        return;

                    case Plus:
                        Line(g, pen, m, 12f, 5.4f, 12f, 18.6f);
                        Line(g, pen, m, 5.4f, 12f, 18.6f, 12f);
                        return;

                    case Search:
                        g.DrawEllipse(pen, m.X(4.2f), m.Y(4.2f), m.S(12.8f), m.S(12.8f));
                        Line(g, pen, m, 15.4f, 15.4f, 20.2f, 20.2f);
                        return;

                    case ChevronDown:
                        using (var path = Poly(m, 7f, 9.8f, 12f, 14.8f, 17f, 9.8f))
                            g.DrawPath(pen, path);
                        return;

                    case ArrowUp:
                        Line(g, pen, m, 12f, 19f, 12f, 5.4f);
                        using (var path = Poly(m, 6.4f, 10.6f, 12f, 5f, 17.6f, 10.6f))
                            g.DrawPath(pen, path);
                        return;
                    case ArrowDown:
                        Line(g, pen, m, 12f, 5f, 12f, 18.6f);
                        using (var path = Poly(m, 6.4f, 13.4f, 12f, 19f, 17.6f, 13.4f))
                            g.DrawPath(pen, path);
                        return;
                    case ChevronRight:
                        using (var path = Poly(m, 9.6f, 6.4f, 15.2f, 12f, 9.6f, 17.6f))
                            g.DrawPath(pen, path);
                        return;

                    case Dots:
                        foreach (var x in new[] { 5.8f, 12f, 18.2f })
                            g.FillEllipse(brush, m.X(x - 1.7f), m.Y(10.3f), m.S(3.4f), m.S(3.4f));
                        return;

                    case Terminal:
                    {
                        var r = new Rectangle((int)Math.Round(m.X(2.8f)), (int)Math.Round(m.Y(4.4f)),
                            (int)Math.Round(m.S(18.4f)), (int)Math.Round(m.S(15.2f)));
                        using (var path = global::LauncherHub.App.Draw.Round(r, Math.Max(2, (int)Math.Round(m.S(3f)))))
                            g.DrawPath(pen, path);
                        using (var path = Poly(m, 6.8f, 9.6f, 9.4f, 12f, 6.8f, 14.4f))
                            g.DrawPath(pen, path);
                        Line(g, pen, m, 12.4f, 15.4f, 17f, 15.4f);
                        return;
                    }
                    case Trash:
                        Line(g, pen, m, 4.6f, 7.2f, 19.4f, 7.2f);
                        using (var path = Poly(m, 9.4f, 4.6f, 9.4f, 7.2f, 14.6f, 7.2f, 14.6f, 4.6f))
                            g.DrawPath(pen, path);
                        using (var path = Poly(m, 7f, 7.2f, 7f, 17.4f, 9.2f, 19.6f, 14.8f, 19.6f, 17f, 17.4f, 17f, 7.2f))
                            g.DrawPath(pen, path);
                        Line(g, pen, m, 10.6f, 11f, 10.6f, 16f);
                        Line(g, pen, m, 13.4f, 11f, 13.4f, 16f);
                        return;

                    case Doc:
                    {
                        var r = new Rectangle((int)Math.Round(m.X(5.6f)), (int)Math.Round(m.Y(3.6f)),
                            (int)Math.Round(m.S(12.8f)), (int)Math.Round(m.S(16.8f)));
                        using (var path = global::LauncherHub.App.Draw.Round(r, Math.Max(2, (int)Math.Round(m.S(2.4f)))))
                            g.DrawPath(pen, path);
                        Line(g, pen, m, 9f, 9f, 15f, 9f);
                        Line(g, pen, m, 9f, 12.6f, 15f, 12.6f);
                        Line(g, pen, m, 9f, 16.2f, 13f, 16.2f);
                        return;
                    }
                    case Bolt:
                        using (var path = Poly(m, 13.4f, 2.6f, 6.2f, 13.4f, 11.2f, 13.4f,
                                                 10.4f, 21.4f, 18f, 10.2f, 13f, 10.2f))
                        {
                            path.CloseFigure();
                            g.FillPath(brush, path);
                        }
                        return;

                    case Filter:
                        Line(g, pen, m, 4f, 7f, 20f, 7f);
                        Line(g, pen, m, 6.6f, 12f, 17.4f, 12f);
                        Line(g, pen, m, 9.6f, 17f, 14.4f, 17f);
                        return;

                    case Edit:
                        using (var path = Poly(m, 4.6f, 19.4f, 4.6f, 15.6f, 15.2f, 5.0f,
                                                 19.0f, 8.8f, 8.4f, 19.4f))
                        {
                            path.CloseFigure();
                            g.DrawPath(pen, path);
                        }
                        Line(g, pen, m, 13.5f, 6.7f, 17.3f, 10.5f);
                        Line(g, pen, m, 4.6f, 19.4f, 8.4f, 19.4f);
                        return;

                    case Copy:
                    {
                        var back = new Rectangle((int)Math.Round(m.X(8.4f)), (int)Math.Round(m.Y(3.6f)),
                            (int)Math.Round(m.S(11.6f)), (int)Math.Round(m.S(13.2f)));
                        using (var path = global::LauncherHub.App.Draw.Round(back, Math.Max(2, (int)Math.Round(m.S(2.4f)))))
                            g.DrawPath(pen, path);
                        var front = new Rectangle((int)Math.Round(m.X(4f)), (int)Math.Round(m.Y(7.2f)),
                            (int)Math.Round(m.S(11.6f)), (int)Math.Round(m.S(13.2f)));
                        using (var path = global::LauncherHub.App.Draw.Round(front, Math.Max(2, (int)Math.Round(m.S(2.4f)))))
                            g.DrawPath(pen, path);
                        return;
                    }
                }
            }
        }
    }
}
