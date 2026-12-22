using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.App
{
    /// <summary>One row of the dashboard activity feed (newest first).</summary>
    internal sealed class DashboardActivity
    {
        public DateTime At;
        public string Text = "";
        public bool Failed;
        public bool Warn;
    }

    /// <summary>One scheduled rule, pre-resolved to its next moment for the dashboard list.</summary>
    internal sealed class DashboardRule
    {
        public string Name = "";
        public string NextText = "";
        public bool Enabled;
    }

    /// <summary>Automation facts the dashboard needs, already resolved by the shell.</summary>
    internal sealed class DashboardAutomation
    {
        public bool Configured;
        public bool Enabled;
        public bool Paused;
        public bool EngineRunning;
        public string PausedText = "";
        public int RulesOn;
        public int RulesTotal;
        public int Scenes;
        public string NextText = "";
        public string NextRule = "";
        public List<DashboardRule> Rules = new List<DashboardRule>();
    }

    /// <summary>
    /// Immutable snapshot handed to <see cref="DashboardPage"/>. The page never reads files,
    /// probes processes or starts anything: the shell composes the data and the page paints it.
    /// </summary>
    internal sealed class DashboardData
    {
        public List<AppRow> Apps = new List<AppRow>();
        public DashboardAutomation Automation = new DashboardAutomation();
        public List<DashboardActivity> Activity = new List<DashboardActivity>();
        public bool Autostart;
        public int AutostartApps;
        public int LintErrors;
        public string DateText = "";
    }

    /// <summary>
    /// Pure geometry for the dashboard. Kept separate from the control so layout can be
    /// asserted in tests without a window, a theme or any I/O.
    /// </summary>
    internal sealed class DashboardLayout
    {
        public const int Pad = 26;
        public const int Gap = 16;
        public const int KpiHeight = 104;
        public const int TileHeight = 62;
        public const int TileGap = 10;
        public const int MinTileWidth = 196;
        public const int MaxColumns = 4;

        public Rectangle Title;
        public Rectangle Subtitle;
        public readonly List<Rectangle> Kpis = new List<Rectangle>(4);
        public Rectangle AppsCard;
        public Rectangle AppsHeader;
        public Rectangle AppsLink;
        public Rectangle AppsViewport;
        public Rectangle EmptyAddLink;
        public readonly List<Rectangle> Tiles = new List<Rectangle>();
        public int Columns;
        public int ContentHeight;
        public int ScrollMax;
        public int Scroll;
        public bool Scrollable;
        public int VisibleTiles;
        public Rectangle AutomationCard;
        public Rectangle AutomationLink;
        public Rectangle ActivityCard;
        public Rectangle ActivityLink;

        public static DashboardLayout Build(int width, int height, int appCount, int scroll)
        {
            var l = new DashboardLayout();
            width = Math.Max(480, width);
            height = Math.Max(360, height);

            int innerW = width - Pad * 2;
            l.Title = new Rectangle(Pad, 12, 300, 40);
            l.Subtitle = new Rectangle(Pad, 52, Math.Max(160, innerW - 330), 20);

            int kpiW = (innerW - Gap * 3) / 4;
            for (int i = 0; i < 4; i++)
                l.Kpis.Add(new Rectangle(Pad + i * (kpiW + Gap), 86, kpiW, KpiHeight));

            // The project grid spans the full width and grows by whole rows, so a page with
            // six apps does not leave half a card empty. More than two rows scroll in place.
            int top = 86 + KpiHeight + Gap;
            int gridW = Math.Max(120, innerW - 34);
            int gapX = TileGap;
            int cols = Math.Max(1, Math.Min(MaxColumns, (gridW + gapX) / (MinTileWidth + gapX)));
            l.Columns = cols;
            int rows = appCount > 0 ? (appCount + cols - 1) / cols : 0;
            // Leave room for the bottom band (its cards need a readable height) before
            // deciding how many project rows the viewport can show on a short window.
            int maxViewport = Math.Max(0, height - top - 168);
            int softViewport = Math.Max(0, maxViewport - 36);
            int fitRows = maxViewport >= TileHeight
                ? Math.Max(1, (softViewport + TileGap) / (TileHeight + TileGap))
                : 0;
            int visibleRows = appCount == 0 ? 0 : Math.Min(rows, Math.Min(2, fitRows));
            int viewportH = appCount == 0
                ? Math.Min(118, maxViewport)
                : visibleRows * TileHeight + Math.Max(0, visibleRows - 1) * TileGap;

            l.AppsCard = new Rectangle(Pad, top, innerW, 50 + viewportH + 16);
            l.AppsHeader = new Rectangle(l.AppsCard.X + 18, l.AppsCard.Y + 13, l.AppsCard.Width - 130, 26);
            l.AppsLink = new Rectangle(l.AppsCard.Right - 18 - 92, l.AppsCard.Y + 11, 92, 28);
            l.AppsViewport = new Rectangle(l.AppsCard.X + 12, l.AppsCard.Y + 50, gridW, viewportH);

            int tileW = (gridW - (cols - 1) * gapX) / cols;
            l.ContentHeight = rows > 0 ? rows * (TileHeight + TileGap) - TileGap : 0;
            l.ScrollMax = Math.Max(0, l.ContentHeight - l.AppsViewport.Height);
            l.Scroll = Math.Max(0, Math.Min(scroll, l.ScrollMax));
            l.Scrollable = l.ScrollMax > 0;

            for (int i = 0; i < appCount; i++)
            {
                int col = i % cols;
                int row = i / cols;
                var tile = new Rectangle(
                    l.AppsViewport.X + col * (tileW + gapX),
                    l.AppsViewport.Y + row * (TileHeight + TileGap) - l.Scroll,
                    tileW, TileHeight);
                l.Tiles.Add(tile);
                if (tile.Bottom > l.AppsViewport.Y && tile.Top < l.AppsViewport.Bottom) l.VisibleTiles++;
            }

            // Bottom band: activity (wide, left) and automation (right). The activity card gets
            // the leftover width, which is what makes the feed readable at a glance.
            int bandTop = l.AppsCard.Bottom + Gap;
            int bandH = Math.Max(84, height - 18 - bandTop);
            int autoW = Math.Max(300, Math.Min(420, (int)Math.Round(innerW * 0.34)));
            l.AutomationCard = new Rectangle(Pad + innerW - autoW, bandTop, autoW, bandH);
            l.AutomationLink = new Rectangle(l.AutomationCard.Right - 18 - 66, l.AutomationCard.Y + 11, 66, 28);
            l.ActivityCard = new Rectangle(Pad, bandTop, Math.Max(240, innerW - autoW - Gap), bandH);
            l.ActivityLink = new Rectangle(l.ActivityCard.Right - 18 - 60, l.ActivityCard.Y + 11, 60, 28);

            if (appCount == 0)
            {
                int cy = l.AppsViewport.Y + l.AppsViewport.Height / 2;
                l.EmptyAddLink = new Rectangle(l.AppsViewport.Right - 18 - 124, cy - 14, 124, 28);
            }
            return l;
        }

        public int HitTestKpi(Point point)
        {
            for (int i = 0; i < Kpis.Count; i++)
                if (Kpis[i].Contains(point)) return i;
            return -1;
        }

        public int HitTestTile(Point point)
        {
            if (!AppsViewport.Contains(point)) return -1;
            for (int i = 0; i < Tiles.Count; i++)
            {
                var t = Tiles[i];
                if (t.Top >= AppsViewport.Top && t.Bottom <= AppsViewport.Bottom && t.Contains(point))
                    return i;
            }
            // A partially visible first/last row is still clickable inside the viewport.
            for (int i = 0; i < Tiles.Count; i++)
            {
                var t = Tiles[i];
                if (t.Contains(point)) return i;
            }
            return -1;
        }
    }

    /// <summary>
    /// Landing page: a status dashboard instead of a scrollable list. It answers "what is
    /// running, what needs attention, what happens next" at a glance and hands every action
    /// back to the shell through events, so the page owns no process or file concern.
    /// </summary>
    internal sealed class DashboardPage : Control
    {
        private readonly ActionButton _btnStartAll;
        private readonly ActionButton _btnRefresh;

        private DashboardData _data = new DashboardData();
        private DashboardLayout _layout;
        private int _scroll;
        private int _hoverKpi = -1;
        private int _hoverTile = -1;
        private int _hoverLink;

        public DashboardPage()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = ThemeManager.Current.Bg;

            _btnStartAll = new ActionButton
            {
                Text = "全部启动",
                Kind = ButtonKind.Primary,
                Icon = Icons.Play,
                Height = 36,
                Backdrop = SurfaceLayer.Page
            };
            _btnStartAll.Width = Math.Max(112, _btnStartAll.PreferredWidth);
            _btnStartAll.Click += (s, e) => Raise(StartAllRequested);

            _btnRefresh = new ActionButton
            {
                Text = "刷新",
                Kind = ButtonKind.Secondary,
                Icon = Icons.Restart,
                Height = 36,
                Backdrop = SurfaceLayer.Page
            };
            _btnRefresh.Width = Math.Max(88, _btnRefresh.PreferredWidth);
            _btnRefresh.Click += (s, e) => Raise(RefreshRequested);

            Controls.Add(_btnStartAll);
            Controls.Add(_btnRefresh);
            LayoutUi();
        }

        public event EventHandler StartAllRequested;
        public event EventHandler RefreshRequested;
        public event EventHandler SettingsRequested;
        public event EventHandler AutomationRequested;
        public event EventHandler LogFolderRequested;
        public event EventHandler<string> AppsRequested;
        public event EventHandler<string> AppActivated;
        public event EventHandler AddRequested;

        private static void Raise(EventHandler handler)
        {
            if (handler != null) handler(null, EventArgs.Empty);
        }

        public void Bind(DashboardData data)
        {
            _data = data ?? new DashboardData();
            LayoutUi();
            Invalidate();
        }

        public void ApplyTheme()
        {
            BackColor = ThemeManager.Current.Bg;
            _btnStartAll.Invalidate();
            _btnRefresh.Invalidate();
            Invalidate(true);
        }

        // ---------------------------------------------------------------- layout

        private void LayoutUi()
        {
            int w = Math.Max(480, Width);
            int h = Math.Max(360, Height);
            _layout = DashboardLayout.Build(w, h, _data.Apps.Count, _scroll);
            _scroll = _layout.Scroll;

            _btnStartAll.SetBounds(w - DashboardLayout.Pad - _btnStartAll.Width, 16, _btnStartAll.Width, 36);
            _btnRefresh.SetBounds(_btnStartAll.Left - 8 - _btnRefresh.Width, 16, _btnRefresh.Width, 36);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutUi();
        }

        // -------------------------------------------------------------- painting

        private struct Counts
        {
            public int Total;
            public int Running;
            public int Stopped;
            public int Unknown;
            public int Issues;
        }

        private Counts Count()
        {
            var c = new Counts();
            c.Total = _data.Apps.Count;
            foreach (var row in _data.Apps)
            {
                if (row.Load != null && row.Load.Fatal) { c.Issues++; c.Unknown++; continue; }
                switch (row.State)
                {
                    case AppState.Running:
                    case AppState.Degraded:
                        c.Running++;
                        if (row.State == AppState.Degraded) c.Issues++;
                        break;
                    case AppState.Stopped:
                        c.Stopped++;
                        break;
                    case AppState.Error:
                        c.Issues++;
                        break;
                    default:
                        c.Unknown++;
                        break;
                }
            }
            return c;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(ThemeManager.Current.Bg);

            var p = ThemeManager.Current;
            var counts = Count();
            if (_layout == null) LayoutUi();

            PaintHeader(g, p);
            PaintKpis(g, p, counts);
            PaintApps(g, p, counts);
            PaintAutomation(g, p);
            PaintActivity(g, p);
        }

        private void PaintHeader(Graphics g, Palette p)
        {
            Draw.Text(g, "仪表盘", UiFont.Display, p.Text, new Rectangle(26, 12, 260, 40));
            string sub = string.IsNullOrEmpty(_data.DateText)
                ? "所有项目、自动化与最近动态都汇总在这里。"
                : _data.DateText;
            Draw.TextEllipsis(g, sub, UiFont.Small, p.TextMuted,
                new Rectangle(26, 52, Math.Max(160, Width - 380), 20));
        }

        private void PaintCard(Graphics g, Palette p, Rectangle card, bool hover)
        {
            Draw.FillRound(g, card, 14, hover ? p.SurfaceHover : p.Surface);
            if (!p.Dark) Draw.StrokeRound(g, card, 14, p.Border);
        }

        private void PaintKpis(Graphics g, Palette p, Counts c)
        {
            for (int i = 0; i < _layout.Kpis.Count; i++)
                PaintKpi(g, p, i, _layout.Kpis[i], c);
        }

        private void PaintKpi(Graphics g, Palette p, int index, Rectangle card, Counts c)
        {
            bool hover = _hoverKpi == index;
            PaintCard(g, p, card, hover);

            string icon;
            Color color;
            string label;
            string value;
            string suffix;
            string caption;
            double bar = -1;

            switch (index)
            {
                case 0:
                    icon = Icons.Pulse;
                    color = p.Success;
                    label = "运行中";
                    value = c.Running.ToString();
                    suffix = "/ " + c.Total;
                    caption = "已停止 " + c.Stopped + (c.Unknown > 0 ? " · 未知 " + c.Unknown : "");
                    bar = c.Total > 0 ? Math.Min(1.0, c.Running / (double)c.Total) : 0;
                    break;
                case 1:
                    icon = c.Issues > 0 ? Icons.Pulse : Icons.CheckCircle;
                    color = c.Issues > 0 ? p.Warn : p.Success;
                    label = "需关注";
                    value = c.Issues.ToString();
                    suffix = "项";
                    caption = c.Issues == 0
                        ? (c.Total == 0 ? "还没有项目" : "运行正常")
                        : "异常或配置错误";
                    if (_data.LintErrors > 0) caption += " · 规范 " + _data.LintErrors;
                    break;
                case 2:
                    icon = Icons.Clock;
                    color = !_data.Automation.Configured || !_data.Automation.Enabled
                        ? p.TextDim
                        : (_data.Automation.Paused ? p.Warn
                            : (_data.Automation.EngineRunning ? p.Info : p.TextDim));
                    label = "自动化";
                    value = _data.Automation.RulesOn.ToString();
                    suffix = "条规则";
                    caption = _data.Automation.RulesTotal == 0
                        ? "还没有规则"
                        : (_data.Automation.Paused ? "已暂停"
                            : (_data.Automation.EngineRunning ? "引擎运行中" : "引擎未运行"));
                    break;
                default:
                    icon = Icons.Bolt;
                    color = _data.Autostart ? p.Success : p.TextDim;
                    label = "开机自启";
                    value = _data.Autostart ? "已开启" : "已关闭";
                    suffix = "";
                    caption = _data.Autostart
                        ? "登录时启动 " + _data.AutostartApps + " 个项目"
                        : "在设置中启用";
                    break;
            }

            var iconBox = new Rectangle(card.X + 16, card.Y + 16, 40, 40);
            Draw.FillRound(g, iconBox, 12, ThemeManager.Alpha(color, p.Dark ? 34 : 22));
            Icons.Draw(g, icon, new Rectangle(iconBox.X + 10, iconBox.Y + 10, 20, 20), color, 1.7f);

            Draw.Text(g, label, UiFont.Small, p.TextMuted,
                new Rectangle(card.X + 66, card.Y + 13, card.Width - 78, 18));

            var valueRect = new Rectangle(card.X + 65, card.Y + 31, card.Width - 76, 32);
            Draw.Text(g, value, UiFont.Display, p.Text, valueRect);
            if (suffix.Length > 0)
            {
                int vw = Draw.MeasureWidth(value, UiFont.Display);
                Draw.Text(g, suffix, UiFont.Small, p.TextDim,
                    new Rectangle(valueRect.X + vw + 5, card.Y + 40, Math.Max(20, card.Width - vw - 80), 20));
            }

            Draw.TextEllipsis(g, caption, UiFont.Small, p.TextDim,
                new Rectangle(card.X + 16, card.Y + 72, card.Width - 32, 18));

            if (bar >= 0)
            {
                var track = new Rectangle(card.X + 16, card.Bottom - 14, card.Width - 32, 4);
                Draw.FillRound(g, track, 2, ThemeManager.Alpha(p.TextDim, p.Dark ? 50 : 32));
                if (bar > 0)
                    Draw.FillRound(g, new Rectangle(track.X, track.Y,
                        Math.Max(3, (int)Math.Round(track.Width * bar)), 4), 2, color);
            }
        }

        private void PaintApps(Graphics g, Palette p, Counts c)
        {
            var card = _layout.AppsCard;
            PaintCard(g, p, card, false);

            Draw.Text(g, "项目状态", UiFont.Title, p.Text, _layout.AppsHeader);
            string meta = c.Total == 0 ? "空" : c.Total + " 个";
            if (c.Issues > 0) meta += " · " + c.Issues + " 个需关注";
            else if (c.Total > 0) meta += " · 全部正常";
            int titleW = Draw.MeasureWidth("项目状态", UiFont.Title);
            Draw.Text(g, meta, UiFont.Small, c.Issues > 0 ? p.Warn : p.TextDim,
                new Rectangle(_layout.AppsHeader.X + titleW + 10, _layout.AppsHeader.Y,
                    Math.Max(40, _layout.AppsHeader.Width - titleW - 10), 22));

            PaintLink(g, p, _layout.AppsLink, "管理应用  ›", _hoverLink == 1);

            if (c.Total == 0) { PaintAppsEmpty(g, p); return; }

            var previous = g.Clip;
            g.SetClip(_layout.AppsViewport);
            for (int i = 0; i < _data.Apps.Count; i++)
            {
                var tile = _layout.Tiles[i];
                if (tile.Bottom < _layout.AppsViewport.Top || tile.Top > _layout.AppsViewport.Bottom) continue;
                PaintAppTile(g, p, tile, _data.Apps[i], _hoverTile == i);
            }
            g.Clip = previous;

            if (_layout.Scrollable) PaintScrollbar(g, p);
        }

        private void PaintAppsEmpty(Graphics g, Palette p)
        {
            var view = _layout.AppsViewport;
            int cy = view.Y + view.Height / 2;
            var chip = new Rectangle(view.X + 18, cy - 26, 52, 52);
            Draw.FillRound(g, chip, 16, p.ChipBg);
            Icons.Draw(g, Icons.Apps, new Rectangle(chip.X + 14, chip.Y + 14, 24, 24), p.TextDim, 1.7f);
            Draw.Text(g, "还没有项目", UiFont.BodyStrong, p.Text,
                new Rectangle(chip.Right + 16, cy - 24, 240, 22));
            Draw.TextEllipsis(g, "把脚本拖进窗口，或点右上角「添加」", UiFont.Small, p.TextDim,
                new Rectangle(chip.Right + 16, cy + 1, Math.Max(120, view.Right - chip.Right - 150), 18));
            PaintLink(g, p, _layout.EmptyAddLink, "+ 添加项目", _hoverLink == 4);
        }

        private void PaintAppTile(Graphics g, Palette p, Rectangle tile, AppRow row, bool hover)
        {
            Draw.FillRound(g, tile, 10, hover ? p.SurfaceHover : p.SurfaceAlt);
            if (hover && !p.Dark)
                Draw.StrokeRound(g, tile, 10, ThemeManager.Alpha(p.Accent, 40));

            var app = row.App;
            string name = app != null ? app.DisplayName : "配置错误";
            bool fatal = row.Load != null && row.Load.Fatal;
            var state = row.State;
            var color = fatal ? p.Danger : (row.Busy ? p.Info : ThemeManager.StatusColor(state));

            int iconSize = 28;
            var iconRect = new Rectangle(tile.X + 12, tile.Y + (tile.Height - iconSize) / 2, iconSize, iconSize);
            Image img = null;
            if (app != null && !string.IsNullOrEmpty(app.Icon))
            {
                try { img = IconCache.Get(PathUtil.Resolve(app.Icon, app.JsonPath), iconSize); }
                catch { }
            }
            if (img != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(img, iconRect);
            }
            else
            {
                var letter = IconCache.LetterTile(name, iconSize, p.Accent);
                g.DrawImage(letter, iconRect);
            }

            int textLeft = iconRect.Right + 12;
            var nameRect = new Rectangle(textLeft, tile.Y + 8, Math.Max(30, tile.Right - textLeft - 12), 20);
            Draw.TextEllipsis(g, name, UiFont.BodyStrong, p.Text, nameRect);

            string stateLabel = fatal ? "配置错误" : (row.Busy ? "执行中" : Display.StateLabel(state));
            int metaY = tile.Y + 31;
            Draw.Dot(g, tile.X + 52, metaY + 8, 6, color);
            if (state == AppState.Running && !fatal) Draw.Glow(g, new Point(tile.X + 52, metaY + 8), 16, color, 36);

            int labelX = tile.X + 61;
            int labelW = Draw.MeasureWidth(stateLabel, UiFont.Small);
            Draw.Text(g, stateLabel, UiFont.Small, fatal ? p.Danger : p.TextMuted,
                new Rectangle(labelX, metaY, Math.Max(20, labelW + 2), 18));
            if (app != null && !string.IsNullOrEmpty(app.Group))
            {
                int restX = labelX + labelW + 8;
                int restW = tile.Right - 10 - restX;
                if (restW > 24)
                    Draw.TextEllipsis(g, "· " + app.Group, UiFont.Small, p.TextDim,
                        new Rectangle(restX, metaY, restW, 18));
            }
        }

        private void PaintScrollbar(Graphics g, Palette p)
        {
            var view = _layout.AppsViewport;
            int trackX = _layout.AppsCard.Right - 9;
            int thumbH = Math.Max(24, (int)Math.Round(view.Height * (view.Height / (double)_layout.ContentHeight)));
            double ratio = _layout.ScrollMax > 0 ? _layout.Scroll / (double)_layout.ScrollMax : 0;
            int thumbY = view.Y + (int)Math.Round((view.Height - thumbH) * ratio);
            Draw.FillRound(g, new Rectangle(trackX, view.Y, 3, view.Height), 2,
                ThemeManager.Alpha(p.TextDim, 28));
            Draw.FillRound(g, new Rectangle(trackX, thumbY, 3, thumbH), 2,
                ThemeManager.Alpha(p.TextDim, p.Dark ? 120 : 90));
        }

        private void PaintAutomation(Graphics g, Palette p)
        {
            var card = _layout.AutomationCard;
            PaintCard(g, p, card, false);
            Draw.Text(g, "自动化", UiFont.Title, p.Text, new Rectangle(card.X + 18, card.Y + 13, 120, 24));
            PaintLink(g, p, _layout.AutomationLink, "打开  ›", _hoverLink == 2);

            var a = _data.Automation;
            string status;
            Color color;
            if (!a.Configured || !a.Enabled) { status = a.Configured ? "已关闭" : "未启用"; color = p.TextDim; }
            else if (a.Paused) { status = "已暂停"; color = p.Warn; }
            else if (a.EngineRunning) { status = "运行中"; color = p.Success; }
            else { status = "引擎未连接"; color = p.TextDim; }

            int pillWidth;
            Draw.Pill(g, status, UiFont.SmallStrong, color,
                new Rectangle(card.X + 18, card.Y + 44, 120, 24), out pillWidth);
            if (a.Paused && !string.IsNullOrEmpty(a.PausedText))
                Draw.Text(g, "至 " + a.PausedText, UiFont.Tiny, p.TextDim,
                    new Rectangle(card.X + 18 + pillWidth + 8, card.Y + 45, card.Width - pillWidth - 44, 20));

            string ruleText = a.RulesTotal == 0
                ? "还没有规则 · " + a.Scenes + " 个场景"
                : a.RulesOn + " 条启用 / 共 " + a.RulesTotal + " 条 · " + a.Scenes + " 个场景";
            Draw.TextEllipsis(g, ruleText, UiFont.Small, p.TextMuted,
                new Rectangle(card.X + 18, card.Y + 78, card.Width - 36, 18));

            string next = string.IsNullOrEmpty(a.NextText) ? "暂无计划中的触发" : a.NextText;
            if (!string.IsNullOrEmpty(a.NextRule)) next += " · " + a.NextRule;
            Draw.Text(g, "下一个", UiFont.Tiny, p.TextDim, new Rectangle(card.X + 18, card.Y + 102, 48, 16));
            Draw.TextEllipsis(g, next, UiFont.Small, string.IsNullOrEmpty(a.NextText) ? p.TextDim : p.Text,
                new Rectangle(card.X + 66, card.Y + 100, card.Width - 84, 18));

            int lineY = card.Y + 130;
            var rules = a.Rules ?? new List<DashboardRule>();
            bool roomForRules = card.Height >= 250;
            if (!roomForRules)
            {
                if (!a.EngineRunning && a.Enabled)
                    Draw.TextEllipsis(g, "守护进程未运行", UiFont.Tiny, p.Warn,
                        new Rectangle(card.X + 18, card.Bottom - 24, card.Width - 36, 16));
                return;
            }

            using (var pen = new Pen(p.Border))
                g.DrawLine(pen, card.X + 18, lineY, card.Right - 18, lineY);
            Draw.Text(g, "接下来的规则", UiFont.Tiny, p.TextDim,
                new Rectangle(card.X + 18, lineY + 10, card.Width - 36, 16));

            int y = lineY + 32;
            int limit = card.Bottom - 18;
            if (rules.Count == 0)
            {
                Draw.TextEllipsis(g, "在自动化页新建规则：按时间段、进程出现", UiFont.Small, p.TextDim,
                    new Rectangle(card.X + 18, y, card.Width - 36, 18));
                Draw.TextEllipsis(g, "或闲置状态自动启停项目。", UiFont.Small, p.TextDim,
                    new Rectangle(card.X + 18, y + 20, card.Width - 36, 18));
            }
            else
            {
                for (int i = 0; i < rules.Count && y + 34 <= limit; i++)
                {
                    var rule = rules[i];
                    var nameColor = rule.Enabled ? p.Text : p.TextDim;
                    Draw.TextEllipsis(g, rule.Name, UiFont.SmallStrong, nameColor,
                        new Rectangle(card.X + 18, y, card.Width - 36, 18));
                    Draw.Dot(g, card.X + 18, y + 26, 5, rule.Enabled ? p.Accent : p.TextDim);
                    string meta = (rule.Enabled ? "已启用" : "已停用") +
                                  (string.IsNullOrEmpty(rule.NextText) ? "" : " · " + rule.NextText);
                    Draw.TextEllipsis(g, meta, UiFont.Tiny, p.TextDim,
                        new Rectangle(card.X + 28, y + 18, card.Width - 46, 16));
                    y += 42;
                }
            }

            if (!a.EngineRunning && a.Enabled && card.Height >= 250)
                Draw.TextEllipsis(g, "守护进程未运行，规则暂不生效", UiFont.Tiny, p.Warn,
                    new Rectangle(card.X + 18, card.Bottom - 26, card.Width - 36, 16));
        }

        private void PaintActivity(Graphics g, Palette p)
        {
            var card = _layout.ActivityCard;
            PaintCard(g, p, card, false);
            Draw.Text(g, "最近动态", UiFont.Title, p.Text, new Rectangle(card.X + 18, card.Y + 13, 120, 24));
            PaintLink(g, p, _layout.ActivityLink, "日志  ›", _hoverLink == 3);

            var items = _data.Activity;
            if (items == null || items.Count == 0)
            {
                Draw.TextCenter(g, "还没有活动记录", UiFont.Small, p.TextDim,
                    new Rectangle(card.X + 18, card.Y + 74, card.Width - 36, 20));
                Draw.TextCenter(g, "启动或停止项目后，这里会显示最近发生的事", UiFont.Tiny, p.TextDim,
                    new Rectangle(card.X + 18, card.Y + 96, card.Width - 36, 18));
                return;
            }

            int rows = Math.Max(1, Math.Min(10, (card.Height - 56) / 28));
            int y = card.Y + 50;
            for (int i = 0; i < items.Count && i < rows; i++)
            {
                var item = items[i];
                var dotColor = item.Failed ? p.Danger : (item.Warn ? p.Warn : p.Success);
                Draw.Text(g, item.At.ToString("HH:mm"), UiFont.Small, p.TextDim,
                    new Rectangle(card.X + 18, y, 38, 18));
                Draw.Dot(g, card.X + 64, y + 9, 6, dotColor);
                Draw.TextEllipsis(g, item.Text, UiFont.Small,
                    item.Failed ? p.Text : p.TextMuted,
                    new Rectangle(card.X + 74, y, card.Width - 92, 18));
                y += 28;
            }
        }

        private void PaintLink(Graphics g, Palette p, Rectangle link, string text, bool hover)
        {
            Draw.TextEnd(g, text, UiFont.SmallStrong, hover ? p.Accent : p.TextMuted, link);
        }

        // ----------------------------------------------------------------- input

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_layout == null) return;
            int kpi = _layout.HitTestKpi(e.Location);
            int tile = kpi < 0 ? _layout.HitTestTile(e.Location) : -1;
            int link = kpi >= 0 || tile >= 0 ? 0 : HitLink(e.Location);

            bool interactive = kpi >= 0 || tile >= 0 || link != 0;
            Cursor = interactive ? Cursors.Hand : Cursors.Default;

            if (kpi != _hoverKpi || tile != _hoverTile || link != _hoverLink)
            {
                _hoverKpi = kpi;
                _hoverTile = tile;
                _hoverLink = link;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverKpi = -1;
            _hoverTile = -1;
            _hoverLink = 0;
            Cursor = Cursors.Default;
            Invalidate();
        }

        private int HitLink(Point point)
        {
            if (_layout.AppsLink.Contains(point)) return 1;
            if (_layout.AutomationLink.Contains(point)) return 2;
            if (_layout.ActivityLink.Contains(point)) return 3;
            if (_layout.EmptyAddLink.Contains(point)) return 4;
            return 0;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (_layout == null || e.Button != MouseButtons.Left) return;

            int kpi = _layout.HitTestKpi(e.Location);
            if (kpi >= 0) { OnKpi(kpi); return; }

            int tile = _layout.HitTestTile(e.Location);
            if (tile >= 0 && tile < _data.Apps.Count)
            {
                var app = _data.Apps[tile].App;
                if (app != null)
                {
                    var handler = AppActivated;
                    if (handler != null) handler(this, app.Id);
                }
                return;
            }

            switch (HitLink(e.Location))
            {
                case 1:
                    {
                        var handler = AppsRequested;
                        if (handler != null) handler(this, "");
                        break;
                    }
                case 2:
                    Raise(AutomationRequested);
                    break;
                case 3:
                    Raise(LogFolderRequested);
                    break;
                case 4:
                    Raise(AddRequested);
                    break;
            }
        }

        private void OnKpi(int index)
        {
            switch (index)
            {
                case 0:
                    {
                        var handler = AppsRequested;
                        if (handler != null) handler(this, "running");
                        break;
                    }
                case 1:
                    {
                        var handler = AppsRequested;
                        if (handler != null) handler(this, "issues");
                        break;
                    }
                case 2:
                    Raise(AutomationRequested);
                    break;
                case 3:
                    Raise(SettingsRequested);
                    break;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_layout == null || !_layout.AppsCard.Contains(e.Location)) return;
            if (!_layout.Scrollable) return;
            int step = DashboardLayout.TileHeight + DashboardLayout.TileGap;
            _scroll = Math.Max(0, Math.Min(_layout.ScrollMax, _scroll - Math.Sign(e.Delta) * step * 2));
            LayoutUi();
            Invalidate();
        }
    }
}
