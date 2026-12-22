using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LauncherHub.App
{
    /// <summary>
    /// Left navigation rail: brand, four pages and the autostart/version footer. Everything is
    /// painted here so the rail can carry its own hierarchy instead of looking like a column of
    /// buttons. Live counts moved to the dashboard, which is now a page of its own.
    /// </summary>
    internal sealed class Sidebar : Control
    {
        private readonly string[] _items = { "仪表盘", "应用", "自动化", "设置" };
        private readonly string[] _icons = { Icons.Pulse, Icons.Apps, Icons.Clock, Icons.Sliders };
        private readonly Rectangle[] _rects = new Rectangle[4];
        private int _selected;
        private int _hover = -1;
        private bool _autostartOn;
        private string _version = "";
        private string _updateVersion = "";
        private Rectangle _updateRect;
        private bool _updateHover;

        private const int NavTop = 96;
        private const int NavHeight = 38;
        private const int NavGap = 4;

        public Sidebar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Width = 226;
            Cursor = Cursors.Hand;
        }

        public event Action<int> NavChanged;

        /// <summary>Raised when the version badge for an available update is clicked.</summary>
        public event Action UpdateClicked;

        public int SelectedIndex
        {
            get { return _selected; }
            set { _selected = value; Invalidate(); }
        }

        public void SetStatus(bool autostartOn, string version)
        {
            _autostartOn = autostartOn;
            _version = version;
            Invalidate();
        }

        public void SetUpdate(string latestVersion)
        {
            latestVersion = latestVersion ?? "";
            if (string.Equals(_updateVersion, latestVersion, StringComparison.OrdinalIgnoreCase)) return;
            _updateVersion = latestVersion;
            _updateHover = false;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitTest(e.Location);
            bool overUpdate = _updateRect.Contains(e.Location);
            if (idx != _hover || overUpdate != _updateHover)
            {
                _hover = idx;
                _updateHover = overUpdate;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = -1;
            _updateHover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_updateRect.Contains(e.Location) && !string.IsNullOrEmpty(_updateVersion))
            {
                var u = UpdateClicked;
                if (u != null) u();
                return;
            }
            int idx = HitTest(e.Location);
            if (idx >= 0 && idx != _selected)
            {
                SelectedIndex = idx;
                var h = NavChanged;
                if (h != null) h(idx);
            }
        }

        private int HitTest(Point p)
        {
            for (int i = 0; i < _rects.Length; i++)
                if (_rects[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;

            g.Clear(p.Sidebar);
            using (var pen = new Pen(p.Border))
                g.DrawLine(pen, Width - 1, 0, Width - 1, Height);

            PaintBrand(g, p);
            PaintNav(g, p, out int navBottom);
            PaintFooter(g, p);
        }

        private void PaintBrand(Graphics g, Palette p)
        {
            var icon = IconCache.Get(IconCache.HubIconPath, 30);
            var tile = new Rectangle(18, 18, 34, 34);
            if (icon != null)
            {
                // A whisper of light behind the mark so it does not float on the rail.
                Draw.FillRound(g, new Rectangle(tile.X - 2, tile.Y - 2, tile.Width + 4, tile.Height + 4), 12,
                    p.Dark ? ThemeManager.Alpha(p.Accent, 22) : ThemeManager.Alpha(p.Accent, 14));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(icon, new Rectangle(tile.X + 2, tile.Y + 2, 30, 30));
            }

            Draw.Text(g, "Launcher Hub", UiFont.BodyStrong, p.Text, new Rectangle(60, 21, Width - 70, 18));
            Draw.Text(g, "启动器控制台", UiFont.Tiny, p.TextDim, new Rectangle(60, 38, Width - 70, 16));
        }

        private void PaintNav(Graphics g, Palette p, out int bottom)
        {
            Draw.Text(g, "导航", UiFont.Tiny, p.TextDim, new Rectangle(20, NavTop - 22, Width - 32, 16));

            int y = NavTop;
            for (int i = 0; i < _items.Length; i++)
            {
                var r = new Rectangle(12, y, Width - 24, NavHeight);
                _rects[i] = r;

                bool sel = i == _selected;
                if (sel) Draw.FillRound(g, r, 10, p.AccentSoft);
                else if (i == _hover) Draw.FillRound(g, r, 10, p.SurfaceHover);

                var color = sel ? p.Text : (i == _hover ? p.Text : p.TextMuted);
                var iconColor = sel ? p.Accent : (i == _hover ? p.TextMuted : p.TextDim);
                Icons.Draw(g, _icons[i], new Rectangle(r.X + 13, r.Y + (r.Height - 17) / 2, 17, 17), iconColor, 1.7f);
                Draw.Text(g, _items[i], sel ? UiFont.BodyStrong : UiFont.Body, color,
                    new Rectangle(r.X + 40, r.Y, r.Width - 46, r.Height));

                y += NavHeight + NavGap;
            }
            bottom = y + 12;
        }

        private void PaintFooter(Graphics g, Palette p)
        {
            int fy = Height - 84;
            using (var pen = new Pen(p.Border))
                g.DrawLine(pen, 18, fy, Width - 18, fy);

            var card = new Rectangle(12, fy + 12, Width - 24, 42);
            Draw.FillRound(g, card, 10, p.Dark ? p.Surface : p.Bg);

            var color = _autostartOn ? p.Success : p.TextDim;
            Draw.Dot(g, card.X + 15, card.Y + 16, 7, color);
            if (_autostartOn) Draw.Glow(g, new Point(card.X + 15, card.Y + 16), 22, color, 40);
            Draw.Text(g, "开机自启", UiFont.Small, p.TextMuted, new Rectangle(card.X + 28, card.Y + 6, card.Width - 40, 18));
            Draw.Text(g, _autostartOn ? "已开启" : "已关闭", UiFont.Tiny,
                _autostartOn ? p.Success : p.TextDim, new Rectangle(card.X + 28, card.Y + 22, card.Width - 40, 16));

            if (!string.IsNullOrEmpty(_updateVersion))
            {
                _updateRect = new Rectangle(16, fy + 55, Width - 32, 24);
                Draw.FillRound(g, _updateRect, 8,
                    _updateHover ? ThemeManager.Alpha(p.Accent, p.Dark ? 42 : 28) : p.AccentSoft);
                Draw.Dot(g, _updateRect.X + 10, _updateRect.Y + _updateRect.Height / 2, 6, p.Accent);
                Draw.TextEllipsis(g, "发现新版 v" + _updateVersion, UiFont.Tiny, p.Accent,
                    new Rectangle(_updateRect.X + 22, _updateRect.Y, _updateRect.Width - 28, _updateRect.Height));
            }
            else
            {
                _updateRect = Rectangle.Empty;
                Draw.Text(g, "v" + _version, UiFont.Tiny, p.TextDim, new Rectangle(20, fy + 60, Width - 40, 16));
            }
        }
    }

    /// <summary>Bottom status strip: counts on the left, last refresh on the right.</summary>
    internal sealed class StatusBar : Control
    {
        private string _left = "就绪";
        private string _right = "";

        public StatusBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = 32;
        }

        public void SetText(string left, string right)
        {
            if (_left == left && _right == right) return;
            _left = left;
            _right = right;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var p = ThemeManager.Current;
            g.Clear(p.Bg);

            using (var pen = new Pen(p.Border))
                g.DrawLine(pen, 0, 0, Width, 0);

            Draw.TextEllipsis(g, _left, UiFont.Small, p.TextMuted, new Rectangle(20, 0, Width - 240, Height));
            if (!string.IsNullOrEmpty(_right))
            {
                var w = Draw.MeasureWidth(_right, UiFont.Small) + 4;
                Draw.Text(g, _right, UiFont.Small, p.TextDim,
                    new Rectangle(Width - 22 - w, 0, w, Height), TextFormatFlags.Right);
            }
        }
    }

    /// <summary>Dark menu strip so the tray/context menus match the window.</summary>
    internal sealed class ThemedMenu : ContextMenuStrip
    {
        public ThemedMenu()
        {
            var p = ThemeManager.Current;
            BackColor = p.Surface;
            ForeColor = p.Text;
            Font = UiFont.Body;
            Renderer = new ThemedRenderer(p);
            ShowImageMargin = false;
            Padding = new Padding(4, 6, 4, 6);
        }
    }

    internal sealed class ThemedRenderer : ToolStripProfessionalRenderer
    {
        private readonly Palette _p;

        public ThemedRenderer(Palette p) : base(new ThemedColors(p))
        {
            _p = p;
            RoundedEdges = false;
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            if (e.Item.Selected)
                Draw.FillRound(g, r, 6, _p.SurfaceHover);
            else if (e.Item.Pressed)
                Draw.FillRound(g, r, 6, _p.AccentSoft);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? _p.Text : _p.TextDim;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            var y = e.Item.Height / 2;
            using (var pen = new Pen(_p.Border))
                e.Graphics.DrawLine(pen, 12, y, e.Item.Width - 12, y);
        }
    }

    internal sealed class ThemedColors : ProfessionalColorTable
    {
        private readonly Palette _p;

        public ThemedColors(Palette p) { _p = p; }

        public override Color ToolStripDropDownBackground { get { return _p.Surface; } }
        public override Color MenuBorder { get { return _p.BorderStrong; } }
        public override Color MenuItemBorder { get { return Color.Transparent; } }
        public override Color MenuItemSelected { get { return _p.SurfaceHover; } }
        public override Color ImageMarginGradientBegin { get { return _p.Surface; } }
        public override Color ImageMarginGradientMiddle { get { return _p.Surface; } }
        public override Color ImageMarginGradientEnd { get { return _p.Surface; } }
        public override Color SeparatorDark { get { return _p.Border; } }
        public override Color SeparatorLight { get { return _p.Border; } }
    }
}
