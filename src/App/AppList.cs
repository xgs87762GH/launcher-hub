using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.App
{
    internal sealed class AppRow
    {
        public AppManifest App;
        public ProbeResult Probe;
        public LoadResult Load;
        public bool Busy;
        public string BusyText;
        public string LastRunText;
        public bool LastRunFailed;
        public bool Enabled = true;
        public int LintErrors;
        public int LintWarns;

        public string StateKey
        {
            get
            {
                if (Load != null && Load.Fatal) return "error";
                if (Busy) return "busy";
                return Probe != null ? Probe.State.ToString().ToLowerInvariant() : "unknown";
            }
        }

        public AppState State
        {
            get
            {
                if (Busy) return AppState.Starting;
                return Probe != null ? Probe.State : AppState.Unknown;
            }
        }

        public string Detail
        {
            get
            {
                if (Busy) return BusyText ?? "执行中…";
                if (Load != null && Load.Fatal)
                {
                    var first = Load.Errors != null ? System.Linq.Enumerable.FirstOrDefault(Load.Errors) : null;
                    return first != null ? first.Message : "配置错误";
                }
                return Probe != null ? Probe.Detail : "";
            }
        }
    }

    /// <summary>One painted line of the list: either a group header or an app card.</summary>
    internal sealed class AppListEntry
    {
        public bool Header;
        public string Group;
        public int Row = -1;
        public int Y;
        public int Height;
    }

    /// <summary>
    /// Card list: hand-drawn so it can carry an icon, two text rows and a status pill.
    /// Rows are grouped by manifest group, and every group header offers start/stop for
    /// the whole group (a group is the unit that has a dependency order: the VM before
    /// the containers that need it).
    /// </summary>
    internal sealed class AppList : Control
    {
        private const int HeaderHeight = 34;
        private const int HeaderHeightCompact = 30;
        private const int GroupButtonWidth = 40;
        private const int GroupButtonGap = 4;
        private const int GroupButtonHeight = 22;

        private readonly List<AppRow> _rows = new List<AppRow>();
        private readonly List<AppListEntry> _layout = new List<AppListEntry>();
        private int _selected = -1;
        private int _hoverEntry = -1;
        private int _scroll;
        private bool _compact;
        private Point _mouse;

        public AppList()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = ThemeManager.Current.Bg;
            TabStop = true;
        }

        public event EventHandler SelectionChanged;
        public event EventHandler ItemActivated;

        /// <summary>Raised with (group, "start"|"stop") when a header button is clicked.</summary>
        public event Action<string, string> GroupActionRequested;

        public IList<AppRow> Rows { get { return _rows; } }

        public AppRow SelectedRow
        {
            get { return _selected >= 0 && _selected < _rows.Count ? _rows[_selected] : null; }
        }

        public bool Compact
        {
            get { return _compact; }
            set
            {
                if (_compact == value) return;
                _compact = value;
                Relayout();
            }
        }

        public int ItemHeight { get { return _compact ? 58 : 72; } }

        public void SetRows(List<AppRow> rows, string keepId)
        {
            _rows.Clear();
            if (rows != null) _rows.AddRange(rows);
            _scroll = 0;
            _selected = -1;
            if (!string.IsNullOrEmpty(keepId))
            {
                for (int i = 0; i < _rows.Count; i++)
                {
                    if (_rows[i].App != null && string.Equals(_rows[i].App.Id, keepId, StringComparison.OrdinalIgnoreCase))
                    {
                        _selected = i;
                        break;
                    }
                }
            }
            if (_selected < 0 && _rows.Count > 0) _selected = 0;
            Relayout();
            RaiseSelection();
        }

        /// <summary>
        /// A status refresh changes colors and labels but never the row set or heights, so
        /// repainting is enough. Rebuilding the layout here was pure overhead once per tick.
        /// </summary>
        public void RefreshState()
        {
            Invalidate();
        }

        public void SelectIndex(int index)
        {
            if (index < 0 || index >= _rows.Count || index == _selected) return;
            _selected = index;
            EnsureVisible(index);
            Invalidate();
            RaiseSelection();
        }

        public void MoveSelection(int delta)
        {
            if (_rows.Count == 0) return;
            int next = Math.Max(0, Math.Min(_rows.Count - 1, _selected + delta));
            SelectIndex(next);
        }

        private void RaiseSelection()
        {
            var h = SelectionChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        /// <summary>
        /// Rebuilds the painted lines. Rows keep the order they arrive in except that a
        /// group is contiguous: groups appear in order of first appearance, and rows inside
        /// a group keep their relative order (order, then display name).
        /// </summary>
        private void Relayout()
        {
            _layout.Clear();
            int headerH = _compact ? HeaderHeightCompact : HeaderHeight;
            int y = 4;
            var grouped = _rows
                .Select((row, index) => new { Row = row, Index = index })
                .OrderBy(x => x.Index)
                .ToList();
            // stable partition: group key by first appearance
            var order = new List<string>();
            foreach (var item in grouped)
            {
                var key = GroupOf(item.Row);
                if (!order.Contains(key)) order.Add(key);
            }
            foreach (var key in order)
            {
                var members = grouped.Where(x => string.Equals(GroupOf(x.Row), key, StringComparison.Ordinal)).ToList();
                _layout.Add(new AppListEntry { Header = true, Group = key, Y = y, Height = headerH });
                y += headerH;
                foreach (var member in members)
                {
                    _layout.Add(new AppListEntry { Row = member.Index, Y = y, Height = ItemHeight });
                    y += ItemHeight;
                }
            }
            ClampScroll();
            Invalidate();
        }

        private static string GroupOf(AppRow row)
        {
            if (row == null) return "";
            if (row.App == null) return "配置错误";
            var group = row.App.Group;
            return string.IsNullOrEmpty(group) ? "未分组" : group;
        }

        private int ContentHeight
        {
            get
            {
                if (_layout.Count == 0) return 12;
                var last = _layout[_layout.Count - 1];
                return last.Y + last.Height + 8;
            }
        }

        private void ClampScroll()
        {
            int max = Math.Max(0, ContentHeight - Height);
            _scroll = Math.Max(0, Math.Min(_scroll, max));
        }

        private void EnsureVisible(int rowIndex)
        {
            for (int i = 0; i < _layout.Count; i++)
            {
                var entry = _layout[i];
                if (entry.Header || entry.Row != rowIndex) continue;
                if (entry.Y - 4 < _scroll) _scroll = entry.Y - 4;
                else if (entry.Y + entry.Height + 8 > _scroll + Height) _scroll = entry.Y + entry.Height + 8 - Height;
                ClampScroll();
                return;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scroll -= Math.Sign(e.Delta) * ItemHeight;
            ClampScroll();
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mouse = e.Location;
            int entry = EntryAt(e.Y);
            if (entry != _hoverEntry)
            {
                _hoverEntry = entry;
                Cursor = entry >= 0 && _layout[entry].Header ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            else if (entry >= 0 && _layout[entry].Header)
            {
                // hovering across the two header buttons still needs a repaint
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverEntry = -1;
            Cursor = Cursors.Default;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            int index = EntryAt(e.Y);
            if (index < 0) return;
            var entry = _layout[index];
            if (entry.Header)
            {
                string command = GroupButtonAt(index, e.Location);
                if (command != null)
                {
                    var h = GroupActionRequested;
                    if (h != null) h(entry.Group, command);
                    return;
                }
                // clicking anywhere else on a header selects its first app
                if (index + 1 < _layout.Count && !_layout[index + 1].Header)
                    SelectIndex(_layout[index + 1].Row);
                return;
            }
            SelectIndex(entry.Row);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int index = EntryAt(e.Y);
            if (index < 0 || _layout[index].Header) return;
            SelectIndex(_layout[index].Row);
            var h = ItemActivated;
            if (h != null) h(this, EventArgs.Empty);
        }

        private int EntryAt(int y)
        {
            int absolute = y + _scroll;
            for (int i = 0; i < _layout.Count; i++)
            {
                var entry = _layout[i];
                if (absolute >= entry.Y && absolute < entry.Y + entry.Height) return i;
            }
            return -1;
        }

        /// <summary>Bounding box of a header's stop/start pair, in client coordinates.</summary>
        private Rectangle HeaderButtonsRect(AppListEntry entry)
        {
            int width = GroupButtonWidth * 2 + GroupButtonGap;
            int y = entry.Y - _scroll + (entry.Height - GroupButtonHeight) / 2;
            return new Rectangle(Width - 20 - width, y, width, GroupButtonHeight);
        }

        private Rectangle GroupButtonRect(AppListEntry entry, bool start)
        {
            var box = HeaderButtonsRect(entry);
            int x = start ? box.X + GroupButtonWidth + GroupButtonGap : box.X;
            return new Rectangle(x, box.Y, GroupButtonWidth, box.Height);
        }

        /// <summary>"start", "stop" or null for the header that was pressed.</summary>
        private string GroupButtonAt(int entryIndex, Point location)
        {
            if (entryIndex < 0 || entryIndex >= _layout.Count) return null;
            var entry = _layout[entryIndex];
            if (!entry.Header) return null;
            if (GroupButtonRect(entry, true).Contains(location)) return "start";
            if (GroupButtonRect(entry, false).Contains(location)) return "stop";
            return null;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;
            g.Clear(p.Bg);

            if (_rows.Count == 0)
            {
                PaintEmpty(g, p);
                return;
            }

            int first = 0;
            while (first < _layout.Count && _layout[first].Y + _layout[first].Height < _scroll) first++;

            for (int i = first; i < _layout.Count; i++)
            {
                var entry = _layout[i];
                int y = entry.Y - _scroll;
                if (y > Height) break;
                if (entry.Header) PaintHeader(g, entry, y);
                else PaintCard(g, _rows[entry.Row], entry.Row, new Rectangle(8, y + 3, Width - 16, entry.Height - 6));
            }

            PaintScrollbar(g);
        }

        private void PaintEmpty(Graphics g, Palette p)
        {
            int cy = Math.Max(40, Height / 3);
            Draw.FillRound(g, new Rectangle(Width / 2 - 26, cy - 26, 52, 52), 16, p.ChipBg);
            Icons.Draw(g, Icons.Search, new Rectangle(Width / 2 - 11, cy - 11, 22, 22), p.TextDim, 1.7f);
            Draw.TextCenter(g, "没有匹配的项目", UiFont.BodyStrong, p.TextMuted,
                new Rectangle(20, cy + 36, Width - 40, 22));
            Draw.TextCenter(g, "换个关键词，或清空搜索后重试", UiFont.Small, p.TextDim,
                new Rectangle(20, cy + 58, Width - 40, 20));
        }

        private void PaintHeader(Graphics g, AppListEntry entry, int y)
        {
            var p = ThemeManager.Current;
            int count = 0;
            int running = 0;
            foreach (var row in _rows)
            {
                if (!string.Equals(GroupOf(row), entry.Group, StringComparison.Ordinal)) continue;
                count++;
                if (row.State == AppState.Running || row.State == AppState.Degraded) running++;
            }

            var box = HeaderButtonsRect(entry);
            int titleWidth = Math.Max(60, box.X - 20 - 12);
            int labelY = y + (entry.Height - 18) / 2;

            Draw.Text(g, entry.Group, UiFont.SmallStrong, p.TextMuted,
                new Rectangle(20, labelY, titleWidth, 18));

            // count chip right after the group name
            int nameWidth = Math.Min(titleWidth, Draw.MeasureWidth(entry.Group, UiFont.SmallStrong));
            string badge = running > 0 ? running + "/" + count : count + " 个";
            int badgeWidth = Draw.MeasureWidth(badge, UiFont.Tiny) + 12;
            var badgeRect = new Rectangle(20 + nameWidth + 8, labelY + 2, badgeWidth, 16);
            if (badgeRect.Right < box.X - 8)
            {
                Draw.FillRound(g, badgeRect, 8, p.ChipBg);
                Draw.Text(g, badge, UiFont.Tiny, running > 0 ? p.Success : p.TextDim,
                    badgeRect, TextFormatFlags.HorizontalCenter);
            }

            bool hover = _hoverEntry >= 0 && _hoverEntry < _layout.Count && _layout[_hoverEntry] == entry;
            var stopRect = GroupButtonRect(entry, false);
            var startRect = GroupButtonRect(entry, true);
            PaintGroupButton(g, stopRect, "停止", p.TextMuted, hover && stopRect.Contains(_mouse));
            PaintGroupButton(g, startRect, "启动", p.Accent, hover && startRect.Contains(_mouse));
        }

        private void PaintGroupButton(Graphics g, Rectangle r, string text, Color color, bool hot)
        {
            var p = ThemeManager.Current;
            if (hot) Draw.FillRound(g, r, 7, ThemeManager.Alpha(color, p.Dark ? 44 : 28));
            Draw.Text(g, text, UiFont.Tiny, hot ? color : ThemeManager.Alpha(color, p.Dark ? 190 : 210),
                r, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private void PaintCard(Graphics g, AppRow row, int index, Rectangle card)
        {
            var p = ThemeManager.Current;
            bool selected = index == _selected;
            bool hover = _hoverEntry >= 0 && _hoverEntry < _layout.Count &&
                         !_layout[_hoverEntry].Header && _layout[_hoverEntry].Row == index;

            if (selected)
            {
                Draw.FillRound(g, card, 12, p.SurfaceSelected);
                Draw.StrokeRound(g, card, 12, ThemeManager.Alpha(p.Accent, p.Dark ? 70 : 46));
                Draw.FillRound(g, new Rectangle(card.X + 5, card.Y + 14, 3, card.Height - 28), 2, p.Accent);
            }
            else if (hover)
            {
                Draw.FillRound(g, card, 12, p.SurfaceHover);
            }

            PaintRow(g, row, card, selected);
        }

        private void PaintRow(Graphics g, AppRow row, Rectangle card, bool selected)
        {
            var p = ThemeManager.Current;
            var app = row.App;
            string name = app != null ? app.DisplayName : "配置错误";
            var state = row.State;
            bool fatal = row.Load != null && row.Load.Fatal;
            var stateColor = fatal ? p.Danger : (row.Busy ? p.Info : ThemeManager.StatusColor(state));

            string label = row.Busy ? "执行中" : Display.StateLabel(state);
            if (fatal) label = "配置错误";
            int pillWidth = Math.Min(96, Draw.MeasureWidth(label, UiFont.SmallStrong) + 26);

            int iconSize = _compact ? 30 : 36;
            var iconRect = new Rectangle(card.X + 16, card.Y + (card.Height - iconSize) / 2, iconSize, iconSize);

            Image img = null;
            if (app != null && !string.IsNullOrEmpty(app.Icon))
            {
                var iconPath = LauncherHub.Core.PathUtil.Resolve(app.Icon, app.JsonPath);
                img = IconCache.Get(iconPath, iconSize);
            }
            if (img != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(img, iconRect);
            }
            else
            {
                var tile = IconCache.LetterTile(name, iconSize, p.Accent);
                g.DrawImage(tile, iconRect);
            }

            int textLeft = iconRect.Right + 13;
            int rightZone = pillWidth + 18;
            int textWidth = Math.Max(40, card.Right - textLeft - rightZone);

            int nameTop = card.Y + (_compact ? 11 : 15);
            var nameRect = new Rectangle(textLeft, nameTop, textWidth, 22);
            if (row.LintErrors > 0 || row.LintWarns > 0)
            {
                var lintColor = row.LintErrors > 0 ? p.Danger : p.Warn;
                Draw.Dot(g, textLeft + 4, nameRect.Y + 11, 7, lintColor);
                if (row.LintErrors > 0) Draw.Glow(g, new Point(textLeft + 4, nameRect.Y + 11), 18, lintColor, 50);
                nameRect = new Rectangle(textLeft + 15, nameRect.Y, Math.Max(30, textWidth - 15), 22);
            }
            Draw.TextEllipsis(g, name, UiFont.Title, p.Text, nameRect);

            var subRect = new Rectangle(textLeft, card.Y + (_compact ? 33 : 39), textWidth, 18);
            var subtitle = row.Detail;
            if (app != null && app.DependsOn.Count > 0) subtitle = "← " + app.DependsOnText + "  ·  " + subtitle;
            Draw.TextEllipsis(g, subtitle, UiFont.Small, p.TextMuted, subRect);

            var pill = new Rectangle(card.Right - 12 - pillWidth, card.Y + (card.Height - 24) / 2, pillWidth, 24);
            Draw.FillRound(g, pill, 12, ThemeManager.Alpha(stateColor, p.Dark ? 30 : 22));
            int dotX = pill.X + 12;
            if (state == AppState.Running && !row.Busy)
                Draw.LiveDot(g, dotX, pill.Y + 12, 7, stateColor, p.Dark ? 60 : 40);
            else
                Draw.Dot(g, dotX, pill.Y + 12, 7, stateColor);
            Draw.Text(g, label, UiFont.SmallStrong, stateColor,
                new Rectangle(pill.X + 21, pill.Y, pill.Width - 25, pill.Height),
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }

        private void PaintScrollbar(Graphics g)
        {
            int max = ContentHeight - Height;
            if (max <= 0) return;
            var p = ThemeManager.Current;
            int trackH = Height - 8;
            int thumbH = Math.Max(30, (int)(trackH * (Height / (double)ContentHeight)));
            int y = 4 + (int)((trackH - thumbH) * (_scroll / (double)max));
            Draw.FillRound(g, new Rectangle(Width - 7, y, 3, thumbH), 2, ThemeManager.Alpha(p.TextDim, 90));
        }

    }
}
