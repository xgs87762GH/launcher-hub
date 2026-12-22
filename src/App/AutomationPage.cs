using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.App
{
    /// <summary>
    /// The automation page: rule list, scene list, live daemon state and recent events.
    /// All persistence and engine calls go through <see cref="AutomationHost"/>.
    /// </summary>
    internal sealed class AutomationPage : UserControl
    {
        private readonly AutomationHost _host;
        private readonly Timer _timer;

        private ToggleSwitch _enabled;
        private ActionButton _pause;
        private Segmented _tabs;
        private ActionButton _add;
        private ActionButton _edit;
        private ActionButton _delete;
        private GlyphButton _up;
        private GlyphButton _down;
        private ActionButton _toggle;
        private ActionButton _run;
        private ActionButton _refresh;
        private int _masterLabelX = 24;
        private AutomationList _list;
        private StatusCard _side;

        private int _tab;
        private string _selectedId = "";
        private string _notice = "";
        private DateTime _noticeUntil = DateTime.MinValue;
        private bool _busy;

        public AutomationPage(AutomationHost host)
        {
            _host = host;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = ThemeManager.Current.Bg;
            BuildUi();

            _timer = new Timer { Interval = 3000 };
            _timer.Tick += (s, e) => { if (Visible && !_busy) RefreshView(false); };
            VisibleChanged += (s, e) => { _timer.Enabled = Visible; if (Visible) RefreshView(true); };
        }

        public AutomationHost Host { get { return _host; } }

        // ---------------------------------------------------------------- setup

        private void BuildUi()
        {
            _enabled = new ToggleSwitch { Size = new Size(46, 26), TabStop = true };
            _enabled.CheckedChanged += (s, e) => OnMasterToggle(_enabled.Checked);

            _pause = Make("暂停", ButtonKind.Ghost, 84, true);
            _pause.Click += (s, e) => PauseAutomation();

            _tabs = new Segmented { Backdrop = SurfaceLayer.Page };
            _tabs.SetOptions("规则", "场景");
            _tabs.SelectionChanged += (s, e) => { _tab = _tabs.SelectedIndex; _selectedId = ""; RefreshView(false); };

            _add = new ActionButton { Text = "新建", Kind = ButtonKind.Primary, Height = 34, Icon = Icons.Plus };
            _add.Width = Math.Max(96, _add.PreferredWidth);
            _edit = Make("编辑", ButtonKind.Ghost, 64, true);
            _delete = Make("删除", ButtonKind.Danger, 64, true);
            _up = new GlyphButton { Icon = Icons.ArrowUp, IconSize = 16, Tip = "上移", Size = new Size(32, 34), Backdrop = SurfaceLayer.Page };
            _down = new GlyphButton { Icon = Icons.ArrowDown, IconSize = 16, Tip = "下移", Size = new Size(32, 34), Backdrop = SurfaceLayer.Page };
            _toggle = Make("启停", ButtonKind.Ghost, 64, true);
            _run = new ActionButton { Text = "运行", Kind = ButtonKind.Secondary, Height = 34, Icon = Icons.Play };
            _run.Width = Math.Max(88, _run.PreferredWidth);
            _refresh = Make("刷新", ButtonKind.Ghost, 64, true);

            _add.Click += (s, e) => AddItem();
            _edit.Click += (s, e) => EditSelected();
            _delete.Click += (s, e) => DeleteSelected();
            _up.Click += (s, e) => MoveSelected(-1);
            _down.Click += (s, e) => MoveSelected(1);
            _toggle.Click += (s, e) => ToggleSelected();
            _run.Click += (s, e) => RunSelected();
            _refresh.Click += (s, e) => RefreshView(true);

            _list = new AutomationList();
            _list.SelectionChanged += (s, e) => OnSelectionChanged();
            _list.ItemActivated += (s, e) => EditSelected();
            _list.ToggleRequested += (s, e) => ToggleSelected();

            _side = new StatusCard();
            _side.OpenLogRequested += () => _host.OpenLogFolder();

            Controls.Add(_list);
            Controls.Add(_side);
            Controls.Add(_tabs);
            Controls.Add(_enabled);
            Controls.Add(_pause);
            Controls.Add(_add);
            Controls.Add(_edit);
            Controls.Add(_delete);
            Controls.Add(_up);
            Controls.Add(_down);
            Controls.Add(_toggle);
            Controls.Add(_run);
            Controls.Add(_refresh);
            LayoutUi();
        }

        private static ActionButton Make(string text, ButtonKind kind, int width, bool small = false)
        {
            var button = new ActionButton { Text = text, Kind = kind, Height = 34, Small = small, Backdrop = SurfaceLayer.Page };
            button.Width = Math.Max(width, button.PreferredWidth);
            return button;
        }

        private void LayoutUi()
        {
            int w = Width;
            int sideW = Math.Max(230, Math.Min(330, w / 4));
            int sideX = w - 26 - sideW;
            int listW = Math.Max(240, sideX - 12 - 26);

            _tabs.SetBounds(26, 96, 176, 32);
            int leftEnd = 26 + 176 + 12;
            _add.SetBounds(leftEnd, 95, _add.Width, 34); leftEnd += _add.Width + 6;
            _edit.SetBounds(leftEnd, 95, _edit.Width, 34); leftEnd += _edit.Width + 4;
            _delete.SetBounds(leftEnd, 95, _delete.Width, 34); leftEnd += _delete.Width;

            // The action cluster is right-aligned to the list card. On narrow pages it
            // moves to its own row instead of overlapping the left-hand verbs.
            int cluster = _refresh.Width + _run.Width + _toggle.Width + _down.Width + _up.Width + 16;
            int rightEdge = 26 + listW;
            bool wrapped = rightEdge - cluster < leftEnd + 8;
            int rightY = wrapped ? 135 : 95;
            int listTop = wrapped ? 178 : 140;

            _list.SetBounds(26, listTop, listW, Math.Max(120, Height - listTop - 16));
            _side.SetBounds(sideX, listTop, sideW, Math.Max(140, Height - listTop - 16));

            _refresh.SetBounds(rightEdge - _refresh.Width, rightY, _refresh.Width, 34);
            int x = rightEdge - _refresh.Width - 4;
            _run.SetBounds(x - _run.Width, rightY, _run.Width, 34); x -= _run.Width + 6;
            _toggle.SetBounds(x - _toggle.Width, rightY, _toggle.Width, 34); x -= _toggle.Width + 4;
            _down.SetBounds(x - _down.Width, rightY, _down.Width, 34); x -= _down.Width + 2;
            _up.SetBounds(x - _up.Width, rightY, _up.Width, 34);

            _pause.SetBounds(w - 26 - _pause.Width, 18, _pause.Width, 30);
            _enabled.SetBounds(_pause.Left - 14 - 46, 20, 46, 26);
            _masterLabelX = _enabled.Left - 62;
        }

        // ------------------------------------------------------------- binding

        public void RefreshView(bool reload)
        {
            if (_busy) return;
            if (reload) _host.RefreshIfChanged();
            try
            {
                var status = _host.ReadStatus();
                var config = _host.Config;
                _enabled.Checked = config.Enabled;
                _pause.Text = status.PausedUntil.HasValue && status.PausedUntil.Value > DateTime.Now
                    ? "恢复" : (config.PausedUntil.HasValue && config.PausedUntil.Value > DateTime.Now ? "恢复" : "暂停");

                var rows = new List<AutomationListRow>();
                if (_tab == 0)
                {
                    foreach (var rule in config.Rules)
                    {
                        AutomationRuleStatus live = FindRule(status, rule.Id);
                        rows.Add(new AutomationListRow
                        {
                            Id = rule.Id,
                            Name = rule.Name,
                            Enabled = rule.Enabled,
                            Trigger = _host.DescribeTrigger(rule.When),
                            Action = _host.DescribeAction(rule.Then),
                            Targets = _host.DescribeTargets(rule),
                            Next = live != null ? live.NextText : "",
                            Last = live != null ? live.LastResult : "",
                            Suspended = live != null && live.Suspended,
                            SuspendReason = live != null ? live.SuspendReason : "",
                            Kind = 0
                        });
                    }
                }
                else
                {
                    foreach (var scene in config.Scenes)
                    {
                        rows.Add(new AutomationListRow
                        {
                            Id = scene.Id,
                            Name = scene.Name,
                            Enabled = scene.Enabled,
                            Trigger = scene.Targets.Count + " 个目标",
                            Action = "场景",
                            Targets = _host.DescribeSceneTargets(scene),
                            Next = "",
                            Last = "",
                            Kind = 1
                        });
                    }
                }

                _list.SetRows(rows, _selectedId);
                if (string.IsNullOrEmpty(_selectedId) || !rows.Exists(r => r.Id == _selectedId))
                {
                    _selectedId = rows.Count > 0 ? rows[0].Id : "";
                    _list.SelectedId = _selectedId;
                }
                _list.ShowEmpty(_tab == 0
                    ? "还没有规则。点「新建」按时间、进程或空闲状态自动启动应用。"
                    : "还没有场景。场景把多个应用打包成一次手动触发的操作。");

                _side.Bind(status, config, _host.TailEvents(7));
                UpdateCommands();
            }
            catch (Exception ex)
            {
                SetNotice("读取自动化状态失败: " + ex.Message);
            }
            Invalidate();
        }

        private static AutomationRuleStatus FindRule(AutomationStatus status, string id)
        {
            foreach (var rule in status.Rules)
                if (string.Equals(rule.Id, id, StringComparison.OrdinalIgnoreCase)) return rule;
            return null;
        }

        private void OnSelectionChanged()
        {
            _selectedId = _list.SelectedId;
            UpdateCommands();
        }

        private void UpdateCommands()
        {
            bool has = !string.IsNullOrEmpty(_selectedId);
            _edit.Enabled = has;
            _delete.Enabled = has;
            _run.Enabled = has;
            _up.Enabled = has;
            _down.Enabled = has;
            _toggle.Enabled = has;
        }

        private bool IsSelectedEnabled()
        {
            if (string.IsNullOrEmpty(_selectedId)) return false;
            if (_tab == 0)
            {
                var rule = _host.Config.Rules.Find(r => r.Id == _selectedId);
                return rule != null && rule.Enabled;
            }
            var scene = _host.Config.Scenes.Find(s => s.Id == _selectedId);
            return scene != null && scene.Enabled;
        }

        private void SetNotice(string text)
        {
            _notice = text ?? "";
            _noticeUntil = DateTime.Now.AddSeconds(6);
        }

        // ------------------------------------------------------------ commands

        private void OnMasterToggle(bool on)
        {
            if (_busy) return;
            _busy = true;
            try
            {
                _host.Config.Enabled = on;
                _host.Save();
                if (on)
                {
                    string error;
                    if (!_host.EnsureDaemon(out error)) SetNotice("自动化服务启动失败: " + error);
                    else SetNotice("自动化已开启");
                }
                else
                {
                    _host.StopDaemon();
                    SetNotice("自动化已关闭");
                }
            }
            finally { _busy = false; }
            RefreshView(false);
        }

        private void PauseAutomation()
        {
            var status = _host.ReadStatus();
            bool paused = status.PausedUntil.HasValue && status.PausedUntil.Value > DateTime.Now;
            if (paused)
            {
                _host.Config.PausedUntil = null;
                _host.Save();
                SetNotice("已恢复自动化");
            }
            else
            {
                if (!_host.Config.Enabled)
                {
                    SetNotice("请先开启自动化总开关");
                    return;
                }
                _host.Config.PausedUntil = DateTime.Now.AddMinutes(30);
                _host.Save();
                SetNotice("已暂停 30 分钟");
            }
            RefreshView(false);
        }

        /// <summary>
        /// Opens the editor for the current tab. Used by the command line capture hook
        /// (<c>hub.exe --page automation --dialog rule|scene</c>) so the dialogs can be
        /// screenshotted without a human clicking.
        /// </summary>
        public void OpenEditor(bool scene)
        {
            _tab = scene ? 1 : 0;
            _tabs.SelectedIndex = _tab;
            RefreshView(false);
            AddItem();
        }

        private void AddItem()
        {
            if (_tab == 0)
            {
                var rule = RuleDialog.CreateRule(_host);
                using (var dialog = new RuleDialog(rule, _host, null))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    string error;
                    if (!_host.SaveRule(dialog.Result, out error)) { SetNotice("保存失败: " + error); return; }
                    _selectedId = dialog.Result.Id;
                    SetNotice("规则已保存");
                }
            }
            else
            {
                using (var dialog = new SceneDialog(null, _host))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    string error;
                    if (!_host.SaveScene(dialog.Result, out error)) { SetNotice("保存失败: " + error); return; }
                    _selectedId = dialog.Result.Id;
                    SetNotice("场景已保存");
                }
            }
            RefreshView(false);
        }

        private void EditSelected()
        {
            if (string.IsNullOrEmpty(_selectedId)) return;
            if (_tab == 0)
            {
                var rule = _host.Config.Rules.Find(r => r.Id == _selectedId);
                if (rule == null) return;
                using (var dialog = new RuleDialog(rule, _host, null))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    string error;
                    if (!_host.SaveRule(dialog.Result, out error)) { SetNotice("保存失败: " + error); return; }
                    SetNotice("规则已更新");
                }
            }
            else
            {
                var scene = _host.Config.Scenes.Find(s => s.Id == _selectedId);
                if (scene == null) return;
                using (var dialog = new SceneDialog(scene, _host))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    string error;
                    if (!_host.SaveScene(dialog.Result, out error)) { SetNotice("保存失败: " + error); return; }
                    SetNotice("场景已更新");
                }
            }
            RefreshView(false);
        }

        private void DeleteSelected()
        {
            if (string.IsNullOrEmpty(_selectedId)) return;
            var name = _list.SelectedName;
            if (MessageBox.Show(this, "删除“" + name + "”？此操作立即生效。", "Launcher Hub",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            if (_tab == 0) _host.DeleteRule(_selectedId); else _host.DeleteScene(_selectedId);
            _selectedId = "";
            SetNotice("已删除");
            RefreshView(false);
        }

        private void MoveSelected(int delta)
        {
            if (string.IsNullOrEmpty(_selectedId)) return;
            if (_tab == 0) _host.MoveRule(_selectedId, delta); else _host.MoveScene(_selectedId, delta);
            RefreshView(false);
        }

        private void ToggleSelected()
        {
            if (string.IsNullOrEmpty(_selectedId)) return;
            if (_tab == 0) _host.ToggleRule(_selectedId); else _host.ToggleScene(_selectedId);
            RefreshView(false);
        }

        private void RunSelected()
        {
            if (string.IsNullOrEmpty(_selectedId)) return;
            _busy = true;
            try
            {
                string error;
                bool ok = _tab == 0 ? _host.RunRule(_selectedId, out error) : _host.RunScene(_selectedId, out error);
                SetNotice(ok ? "已请求执行，稍后在事件里查看结果" : "执行失败: " + error);
            }
            finally { _busy = false; }
        }

        // ------------------------------------------------------------- painting

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutUi();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;

            Draw.Text(g, "自动化", UiFont.Display, p.Text, new Rectangle(26, 14, 300, 34));
            Draw.Text(g, "按时间、进程和空闲状态自动启动或停止应用，支持保护条件与失败退避。",
                UiFont.Small, p.TextMuted, new Rectangle(26, 54, Math.Max(300, Width - 460), 20));

            Draw.TextEnd(g, "总开关", UiFont.SmallStrong, p.TextMuted, new Rectangle(_masterLabelX, 23, 54, 22));

            if (_notice.Length > 0 && DateTime.Now < _noticeUntil)
            {
                int width = Math.Min(Width - 52, Draw.MeasureWidth(_notice, UiFont.Small) + 26);
                var box = new Rectangle(26, Height - 40, width, 26);
                Draw.FillRound(g, box, 10, p.AccentSoft);
                Draw.StrokeRound(g, box, 10, ThemeManager.Alpha(p.Accent, 70));
                Draw.Text(g, _notice, UiFont.Small, p.Accent, new Rectangle(box.X + 13, box.Y, box.Width - 22, box.Height));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _timer != null) _timer.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>One row model rendered by <see cref="AutomationList"/>.</summary>
    internal sealed class AutomationListRow
    {
        public string Id = "";
        public string Name = "";
        public bool Enabled = true;
        public string Trigger = "";
        public string Action = "";
        public string Targets = "";
        public string Next = "";
        public string Last = "";
        public bool Suspended;
        public string SuspendReason = "";
        public int Kind;   // 0 rule, 1 scene
    }

    /// <summary>
    /// Card list for rules and scenes. Two lines per row: the name with its action on the
    /// right, then the trigger summary with the next fire time. The inline switch toggles the
    /// row without opening the editor.
    /// </summary>
    internal sealed class AutomationList : Control
    {
        private readonly List<AutomationListRow> _rows = new List<AutomationListRow>();
        private string _selectedId = "";
        private int _hover = -1;
        private int _scroll;
        private string _empty = "";

        private const int HeaderHeight = 30;
        private const int RowHeight = 76;
        private const int CardHeight = 70;
        private const int SwitchWidth = 44;

        public AutomationList()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = ThemeManager.Current.Bg;
            Cursor = Cursors.Hand;
        }

        public event EventHandler SelectionChanged;
        public event EventHandler ItemActivated;
        public event EventHandler ToggleRequested;

        public string SelectedId
        {
            get { return _selectedId; }
            set { _selectedId = value ?? ""; Invalidate(); }
        }

        public string SelectedName
        {
            get
            {
                var row = _rows.Find(r => r.Id == _selectedId);
                return row == null ? "" : row.Name;
            }
        }

        public void SetRows(IList<AutomationListRow> rows, string selectedId)
        {
            _rows.Clear();
            if (rows != null) _rows.AddRange(rows);
            _selectedId = selectedId ?? "";
            _scroll = Math.Min(_scroll, MaxScroll);
            Invalidate();
        }

        public void ShowEmpty(string text) { _empty = text ?? ""; Invalidate(); }

        private int MaxScroll
        {
            get { return Math.Max(0, _rows.Count * RowHeight - Math.Max(0, Height - HeaderHeight - 6)); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int index = HitRow(e.Y);
            if (index != _hover) { _hover = index; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            int index = HitRow(e.Y);
            if (index >= 0)
            {
                var row = _rows[index];
                if (IsOnSwitch(e.X))
                {
                    _selectedId = row.Id;
                    var toggle = ToggleRequested;
                    if (toggle != null) toggle(this, EventArgs.Empty);
                    return;
                }
                if (_selectedId != row.Id)
                {
                    _selectedId = row.Id;
                    Invalidate();
                    var changed = SelectionChanged;
                    if (changed != null) changed(this, EventArgs.Empty);
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            int index = HitRow(e.Y);
            if (index >= 0 && !IsOnSwitch(e.X))
            {
                _selectedId = _rows[index].Id;
                var activate = ItemActivated;
                if (activate != null) activate(this, EventArgs.Empty);
            }
            base.OnMouseDoubleClick(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            _scroll = Math.Max(0, Math.Min(MaxScroll, _scroll - Math.Sign(e.Delta) * 40));
            Invalidate();
            base.OnMouseWheel(e);
        }

        private bool IsOnSwitch(int x) { return x >= Width - SwitchWidth - 26; }

        private int HitRow(int y)
        {
            if (y < HeaderHeight) return -1;
            int index = (y - HeaderHeight + _scroll - 2) / RowHeight;
            return index >= 0 && index < _rows.Count ? index : -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;
            g.Clear(p.Bg);

            int enabled = 0;
            foreach (var row in _rows) if (row.Enabled) enabled++;

            Draw.Text(g, _rows.Count == 0 ? "暂无条目" : _rows.Count + " 条" + (_rows.Count > 0 && _rows[0].Kind == 1 ? "场景" : "规则"),
                UiFont.SmallStrong, p.TextMuted, new Rectangle(2, 0, 160, HeaderHeight));
            if (_rows.Count > 0)
                Draw.TextEnd(g, "已启用 " + enabled + " / " + _rows.Count, UiFont.Small, p.TextDim,
                    new Rectangle(Width - 202, 0, 200, HeaderHeight));

            if (_rows.Count == 0)
            {
                int cy = Math.Max(80, Height / 3);
                Draw.FillRound(g, new Rectangle(Width / 2 - 26, cy - 26, 52, 52), 16, p.ChipBg);
                Icons.Draw(g, Icons.Clock,
                    new Rectangle(Width / 2 - 11, cy - 11, 22, 22), p.TextDim, 1.7f);
                Draw.TextCenter(g, _empty, UiFont.Small, p.TextMuted, new Rectangle(40, cy + 38, Width - 80, 40));
                return;
            }

            for (int i = 0; i < _rows.Count; i++)
            {
                int y = HeaderHeight + i * RowHeight - _scroll;
                if (y + CardHeight < HeaderHeight) continue;
                if (y > Height) break;
                PaintCard(g, i, new Rectangle(0, y, Width, CardHeight));
            }

            if (MaxScroll > 0)
            {
                int trackH = Height - HeaderHeight - 8;
                int thumbH = Math.Max(28, (int)(trackH * (Height / (double)(_rows.Count * RowHeight + HeaderHeight))));
                int y = HeaderHeight + 4 + (int)((trackH - thumbH) * (_scroll / (double)MaxScroll));
                Draw.FillRound(g, new Rectangle(Width - 6, y, 3, thumbH), 2, ThemeManager.Alpha(p.TextDim, 80));
            }
        }

        private void PaintCard(Graphics g, int index, Rectangle card)
        {
            var p = ThemeManager.Current;
            var row = _rows[index];
            bool selected = row.Id == _selectedId;
            bool hover = index == _hover;

            if (selected)
            {
                Draw.FillRound(g, card, 12, p.SurfaceSelected);
                Draw.StrokeRound(g, card, 12, ThemeManager.Alpha(p.Accent, p.Dark ? 70 : 46));
                Draw.FillRound(g, new Rectangle(card.X + 5, card.Y + 14, 3, card.Height - 28), 2, p.Accent);
            }
            else
            {
                Draw.FillRound(g, card, 12, hover ? p.SurfaceHover : p.Surface);
                if (!p.Dark) Draw.StrokeRound(g, card, 12, p.Border);
            }

            // Everything on the right stops before the switch: the action label sits on the
            // first line, the next fire time on the second. Both are right-aligned to the same
            // edge so the column reads straight down the list.
            int switchX = card.Right - 26 - SwitchWidth;
            int textRight = switchX - 14;
            int left = card.X + 20;

            var stateColor = row.Suspended ? p.Warn : (row.Enabled ? p.Success : p.TextDim);
            Draw.Dot(g, left + 3, card.Y + 22, 8, stateColor);

            int textLeft = left + 16;
            int actionWidth = string.IsNullOrEmpty(row.Action) ? 0 : Math.Min(56, Draw.MeasureWidth(row.Action, UiFont.SmallStrong) + 4);
            int titleWidth = Math.Max(60, textRight - textLeft - actionWidth - (actionWidth > 0 ? 10 : 0));
            Draw.TextEllipsis(g, string.IsNullOrEmpty(row.Name) ? row.Id : row.Name,
                UiFont.BodyStrong, row.Enabled ? p.Text : p.TextMuted,
                new Rectangle(textLeft, card.Y + 13, titleWidth, 20));

            if (actionWidth > 0)
            {
                var actionColor = row.Kind == 1 ? p.TextMuted : p.Accent;
                Draw.TextEnd(g, row.Action, UiFont.SmallStrong, actionColor,
                    new Rectangle(textRight - actionWidth, card.Y + 14, actionWidth, 18));
            }

            string meta = row.Suspended && row.SuspendReason.Length > 0
                ? "已暂停 · " + row.SuspendReason
                : row.Trigger;
            var metaColor = row.Suspended ? p.Warn : p.TextMuted;
            int nextWidth = 0;
            if (!row.Suspended && row.Next.Length > 0)
            {
                nextWidth = Math.Min(158, Draw.MeasureWidth(row.Next, UiFont.Small) + 2);
                Draw.TextEnd(g, row.Next, UiFont.Small, p.TextDim,
                    new Rectangle(textRight - nextWidth, card.Y + 40, nextWidth, 18));
            }

            int metaWidth = Math.Max(60, textRight - textLeft - nextWidth - (nextWidth > 0 ? 12 : 0));
            var metaRect = new Rectangle(textLeft, card.Y + 40, metaWidth, 18);
            Draw.TextEllipsis(g, meta, UiFont.Small, metaColor, metaRect);
            int metaUsed = Math.Min(metaWidth, Draw.MeasureWidth(meta, UiFont.Small));
            if (!row.Suspended && row.Targets.Length > 0 && metaUsed + 40 < metaWidth)
            {
                Draw.TextEllipsis(g, "· " + row.Targets, UiFont.Small, p.TextDim,
                    new Rectangle(textLeft + metaUsed + 8, card.Y + 40, Math.Max(30, metaWidth - metaUsed - 8), 18));
            }

            PaintSwitch(g, new Rectangle(switchX, card.Y + (CardHeight - 24) / 2, SwitchWidth, 24), row.Enabled);
        }

        private static void PaintSwitch(Graphics g, Rectangle track, bool on)
        {
            var p = ThemeManager.Current;
            Draw.FillRound(g, track, 12, on ? p.Accent : (p.Dark ? p.BorderStrong : p.ChipBg));
            int knob = 18;
            int x = on ? track.Right - knob - 3 : track.X + 3;
            using (var brush = new SolidBrush(on ? Color.White : (p.Dark ? p.TextMuted : Color.White)))
                g.FillEllipse(brush, x, track.Y + 3, knob, knob);
            if (!on) Draw.StrokeRound(g, new Rectangle(x, track.Y + 3, knob, knob), knob / 2, p.BorderStrong, 1f);
        }
    }

    /// <summary>Painted side card: engine state, pending confirmations and the newest events.</summary>
    internal sealed class StatusCard : Control
    {
        private AutomationStatus _status = new AutomationStatus();
        private AutomationConfig _config = new AutomationConfig();
        private List<AutomationEventRow> _events = new List<AutomationEventRow>();
        private string _notice = "";
        private Rectangle _logRect;

        public StatusCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = ThemeManager.Current.Surface;
            Cursor = Cursors.Hand;
        }

        public event Action OpenLogRequested;

        public void Bind(AutomationStatus status, AutomationConfig config, List<AutomationEventRow> events)
        {
            _status = status ?? new AutomationStatus();
            _config = config ?? new AutomationConfig();
            _events = events ?? new List<AutomationEventRow>();
            Invalidate();
        }

        public void SetNotice(string text) { _notice = text ?? ""; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (_logRect.Contains(e.Location))
            {
                var open = OpenLogRequested;
                if (open != null) open();
            }
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;

            Draw.FillRound(g, new Rectangle(0, 0, Width - 1, Height - 1), 14, p.Surface);
            Draw.StrokeRound(g, new Rectangle(0, 0, Width - 1, Height - 1), 14, p.Border);

            int x = 18;
            int y = 16;
            int inner = Width - x * 2;

            bool running = _status.EngineRunning && _status.Fresh;
            string engine = running ? "运行中" : (_status.HasSnapshot ? "未运行" : "未启动");
            Color engineColor = running ? p.Success : (_status.HasSnapshot ? p.Warn : p.TextDim);

            Draw.Text(g, "运行状态", UiFont.SmallStrong, p.TextDim, new Rectangle(x, y, 120, 18));
            y += 24;

            // engine pill
            int pillWidth = Draw.MeasureWidth(engine, UiFont.SmallStrong) + 34;
            var pill = new Rectangle(x, y, pillWidth, 26);
            Draw.FillRound(g, pill, 13, ThemeManager.Alpha(engineColor, p.Dark ? 30 : 22));
            if (running) Draw.LiveDot(g, pill.X + 13, pill.Y + 13, 7, engineColor, p.Dark ? 60 : 40);
            else Draw.Dot(g, pill.X + 13, pill.Y + 13, 7, engineColor);
            Draw.Text(g, engine, UiFont.SmallStrong, engineColor, new Rectangle(pill.X + 23, pill.Y, pill.Width - 28, pill.Height));
            Draw.TextEnd(g, "PID " + (_status.Pid > 0 ? _status.Pid.ToString(CultureInfo.InvariantCulture) : "—"),
                UiFont.Small, p.TextDim, new Rectangle(Width - x - 90, y, 90, 26));
            y += 38;

            string mode = !_config.Enabled ? "总开关已关闭"
                : (_status.PausedUntil.HasValue && _status.PausedUntil.Value > DateTime.Now
                    ? "已暂停到 " + _status.PausedUntil.Value.ToString("HH:mm")
                    : "已启用");
            y = PaintStat(g, x, y, inner, "模式", mode, p.Text);
            y = PaintStat(g, x, y, inner, "规则 / 场景", _config.Rules.Count + " / " + _config.Scenes.Count, p.Text);
            var updated = _status.UpdatedAt == DateTime.MinValue ? "—" : _status.UpdatedAt.ToString("HH:mm:ss");
            y = PaintStat(g, x, y, inner, "更新于", updated, p.TextMuted);
            y += 6;

            using (var pen = new Pen(p.Border)) g.DrawLine(pen, x, y, Width - x, y);
            y += 14;

            if (_status.Pending.Count > 0)
            {
                Draw.Text(g, "待确认", UiFont.SmallStrong, p.Warn, new Rectangle(x, y, inner, 18));
                y += 22;
                for (int i = 0; i < Math.Min(3, _status.Pending.Count); i++)
                {
                    Draw.TextEllipsis(g, _status.Pending[i], UiFont.Small, p.TextMuted,
                        new Rectangle(x, y, inner, 18));
                    y += 18;
                }
                y += 8;
            }

            Draw.Text(g, "最近事件", UiFont.SmallStrong, p.TextDim, new Rectangle(x, y, 120, 18));
            Draw.TextEnd(g, "打开日志 ›", UiFont.Small, p.Accent, new Rectangle(Width - x - 80, y, 80, 18));
            _logRect = new Rectangle(x, y, inner, 18);
            y += 24;

            if (_events.Count == 0)
            {
                Draw.Text(g, "暂无事件", UiFont.Small, p.TextDim, new Rectangle(x, y, inner, 18));
            }
            else
            {
                int max = Math.Max(1, (Height - y - 14) / 34);
                int start = Math.Max(0, _events.Count - max);
                for (int i = start; i < _events.Count; i++)
                {
                    var row = _events[i];
                    var color = row.Level == "ERROR" ? p.Danger : (row.Level == "WARN" ? p.Warn : p.TextMuted);
                    Draw.Dot(g, x + 3, y + 8, 5, ThemeManager.Alpha(color, 180));
                    var time = row.At == DateTime.MinValue ? "" : row.At.ToString("HH:mm");
                    Draw.TextEnd(g, time, UiFont.Tiny, p.TextDim, new Rectangle(Width - x - 36, y, 36, 15));
                    Draw.TextEllipsis(g, row.Text, UiFont.Small, color,
                        new Rectangle(x + 12, y, inner - 50, 16));
                    y += 20;
                }
            }

            if (_notice.Length > 0)
            {
                Draw.TextEllipsis(g, _notice, UiFont.Small, p.Accent,
                    new Rectangle(x, Height - 26, inner, 18));
            }
            else
            {
                // The daemon is not the window: closing the hub keeps the schedule alive.
                Draw.TextEllipsis(g, "关闭窗口后自动化仍在后台运行", UiFont.Tiny, p.TextDim,
                    new Rectangle(x, Height - 26, inner, 18));
            }
        }

        private static int PaintStat(Graphics g, int x, int y, int width, string label, string value, Color color)
        {
            var p = ThemeManager.Current;
            Draw.Text(g, label, UiFont.Small, p.TextDim, new Rectangle(x, y, 100, 22));
            Draw.TextEnd(g, value, UiFont.Small, color, new Rectangle(x + 100, y, width - 100, 22));
            return y + 24;
        }
    }
}
