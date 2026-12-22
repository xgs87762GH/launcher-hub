using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.App
{
    /// <summary>
    /// Add/edit dialog for one automation rule. Works on a clone so Cancel never leaks edits.
    /// Fields are grouped in sections and drawn with the app's own widgets: a native combo box
    /// or spinner in the middle of a dark card is the one thing that cannot be themed.
    /// </summary>
    internal sealed class RuleDialog : ModernForm
    {
        private const int Pad = 20;
        private const int HeaderHeight = 78;
        private const int FooterHeight = 66;

        private readonly AutomationHost _host;
        private readonly AutomationRule _rule;
        private readonly bool _isNew;

        private readonly List<Row> _rows = new List<Row>();
        private readonly Panel _body;

        private FieldText _name;
        private FieldCheck _enabled;
        private FieldSelect _kind;
        private FieldText _days;
        private FieldText _start;
        private FieldText _end;
        private FieldText _at;
        private FieldNumber _afterMinutes;
        private FieldText _image;
        private FieldSelect _appear;
        private FieldSelect _scene;
        private TargetPicker _targets;
        private FieldSelect _action;
        private FieldSelect _onExit;
        private FieldNumber _confirm;
        private FieldNumber _grace;
        private FieldNumber _idleGuard;
        private FieldCheck _onlyIfStartedBy;
        private FieldNumber _maxFailures;
        private FieldNumber _backoff;
        private FieldNumber _priority;

        private ToolTip _tips;
        private Row _lastSection;
        private Row _targetsSection;

        public RuleDialog(AutomationRule rule, AutomationHost host, AppManifest unused)
        {
            _host = host;
            _isNew = rule == null || string.IsNullOrEmpty(rule.Id) || host.Config.FindRule(rule.Id) == null;
            _rule = rule == null ? CreateRule(host) : rule.Clone();

            Text = _isNew ? "新建规则" : "编辑规则";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = ThemeManager.FitWindow(640, 720);
            BackColor = ThemeManager.Current.Bg;
            ForeColor = ThemeManager.Current.Text;
            Font = UiFont.Body;

            _body = new Panel
            {
                AutoScroll = true,
                BackColor = ThemeManager.Current.Bg,
                Left = 0,
                Top = HeaderHeight,
                Width = ClientSize.Width,
                Height = ClientSize.Height - HeaderHeight - FooterHeight
            };
            _body.Paint += (s, e) => PaintBody(e.Graphics);
            BuildFooter();
            Controls.Add(_body);
            BuildFields();
            BindRule();
            Reflow();
        }

        public AutomationRule Result { get; private set; }

        public static AutomationRule CreateRule(AutomationHost host)
        {
            var rule = new AutomationRule
            {
                Id = host.NewRuleId(),
                Name = "新规则",
                Enabled = true,
                Priority = 50,
                When = new RuleWhen { Kind = TriggerKind.Window, Days = "*", Start = "08:00", End = "18:00" },
                Then = new RuleThen { Targets = new List<string>(), Desired = DesiredState.Running },
                OnExit = ExitPolicy.Leave,
                Guards = new RuleGuards { ConfirmSeconds = 10, OnlyIfStartedBy = "automation" },
                Limits = new RuleLimits { MaxFailures = 3, BackoffSeconds = 30 }
            };
            var apps = host.Apps;
            if (apps.Count > 0) rule.Then.Targets.Add(apps.Keys.First());
            return rule;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyChrome();
            foreach (Control c in _body.Controls) c.Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            var p = ThemeManager.Current;
            Draw.Text(g, Text, UiFont.H1, p.Text, new Rectangle(Pad, 14, ClientSize.Width - Pad * 2, 32));
            string subtitle = _isNew
                ? "保存后写入 state\\automation.json，由守护进程按触发器执行"
                : "id: " + _rule.Id;
            Draw.Text(g, subtitle, UiFont.Small, p.TextDim, new Rectangle(Pad, 46, ClientSize.Width - Pad * 2, 18));
            using (var pen = new Pen(p.Border))
                g.DrawLine(pen, 0, HeaderHeight - 1, ClientSize.Width, HeaderHeight - 1);
        }

        // ------------------------------------------------------------- layout

        private sealed class Row
        {
            public string Label;
            public bool Section;
            public Control Control;
            public Func<bool> Visible;
            public string Hint;
            public int Top;
            public bool VisibleNow = true;
        }

        private void AddSection(string title)
        {
            var row = new Row { Label = title, Section = true, Visible = () => true };
            _rows.Add(row);
            _lastSection = row;
        }

        /// <summary>One labelled field. A null label puts the control on its own line (lists).</summary>
        private void AddRow(string label, Control control, Func<bool> visible, string hint = null)
        {
            _rows.Add(new Row { Label = label, Control = control, Visible = visible, Hint = hint });
            _body.Controls.Add(control);
            if (!string.IsNullOrEmpty(hint))
            {
                if (_tips == null) _tips = new ToolTip();
                _tips.SetToolTip(control, hint);
            }
        }

        private void BuildFooter()
        {
            var footer = new Panel
            {
                BackColor = ThemeManager.Current.Bg,
                Left = 0,
                Top = ClientSize.Height - FooterHeight,
                Width = ClientSize.Width,
                Height = FooterHeight
            };
            footer.Paint += (s, e) =>
            {
                var p = ThemeManager.Current;
                using (var pen = new Pen(p.Border))
                    e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
            };

            var cancel = new ActionButton { Text = "取消", Kind = ButtonKind.Secondary, Width = 88, Height = 34 };
            var save = new ActionButton
            {
                Text = _isNew ? "创建规则" : "保存",
                Kind = ButtonKind.Primary,
                Width = 118,
                Height = 34
            };
            cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            save.Click += (s, e) => Save();
            footer.Controls.Add(cancel);
            footer.Controls.Add(save);
            footer.Resize += (s, e) => LayoutFooter(footer, cancel, save);
            Controls.Add(footer);
            LayoutFooter(footer, cancel, save);
        }

        private static void LayoutFooter(Panel footer, Control cancel, Control save)
        {
            save.SetBounds(footer.Width - Pad - save.Width, (FooterHeight - 34) / 2, save.Width, 34);
            cancel.SetBounds(save.Left - 10 - cancel.Width, (FooterHeight - 34) / 2, cancel.Width, 34);
        }

        private void BuildFields()
        {
            _name = new FieldText { Placeholder = "给这条规则起个名字" };
            _enabled = new FieldCheck { Text = "启用这条规则", Height = 30 };

            _kind = new FieldSelect();
            _kind.AddRange("时间窗口（在时段内保持状态）", "定时（每天某一时刻执行一次）", "进程（随进程出现或退出）",
                "空闲（用户闲置一段时间后）", "手动（仅由场景或按钮触发）", "Hub 启动时");
            _kind.SelectedIndexChanged += (s, e) => Reflow();

            _days = new FieldText { Placeholder = "每天 / 工作日 / 周末，或 mon,wed,fri" };
            _start = new FieldText { Placeholder = "08:00" };
            _end = new FieldText { Placeholder = "18:00" };
            _at = new FieldText { Placeholder = "04:30" };
            _afterMinutes = new FieldNumber { Minimum = 1, Maximum = 1440, Value = 10 };
            _image = new FieldText { Placeholder = "如 obs64，可只写一部分" };

            _appear = new FieldSelect();
            _appear.AddRange("出现时", "退出时");

            _scene = new FieldSelect();
            _scene.AddRange("（不指定场景）");
            if (_host.Config.Scenes.Count > 0)
                foreach (var scene in _host.Config.Scenes) _scene.AddRange(scene.Id + " · " + scene.Name);

            _targets = new TargetPicker { Height = 170 };
            _targets.SetItems(
                _host.Apps.OrderBy(a => a.Value.Name, StringComparer.CurrentCulture)
                    .Select(a => new PickerItem(a.Key, a.Value.Name)),
                _rule.Then.Targets);

            _action = new FieldSelect();
            _action.AddRange("启动并保持运行", "停止", "重启", "只执行启动命令（不跟踪状态）");

            _onExit = new FieldSelect();
            _onExit.AddRange("保持运行", "停止目标");

            _confirm = new FieldNumber { Minimum = 0, Maximum = 600, Value = 10 };
            _grace = new FieldNumber { Minimum = 0, Maximum = 3600, Value = 0 };
            _idleGuard = new FieldNumber { Minimum = 0, Maximum = 1440, Value = 0 };
            _onlyIfStartedBy = new FieldCheck { Text = "只操作由 Hub 启动的进程", Height = 30 };
            _maxFailures = new FieldNumber { Minimum = 1, Maximum = 20, Value = 3 };
            _backoff = new FieldNumber { Minimum = 5, Maximum = 3600, Value = 30 };
            _priority = new FieldNumber { Minimum = 0, Maximum = 999, Value = 50 };

            AddSection("基本信息");
            AddRow("名称", _name, () => true);
            AddRow(null, _enabled, () => true);

            AddSection("什么时候触发");
            AddRow("触发方式", _kind, () => true);
            AddRow("执行日", _days, () => IsWindow || IsClock, "每天 / 工作日 / 周末，或逗号分隔的 mon,wed,fri");
            AddRow("开始", _start, () => IsWindow, "24 小时制 HH:mm");
            AddRow("结束", _end, () => IsWindow, "可早于开始，表示跨过午夜");
            AddRow("时刻", _at, () => IsClock, "24 小时制 HH:mm");
            AddRow("空闲分钟", _afterMinutes, () => IsIdle);
            AddRow("进程名", _image, () => IsProcess, "进程映像名，可只写一部分，例如 obs64");
            AddRow("方向", _appear, () => IsProcess);
            AddRow("所属场景", _scene, () => IsManual, "可选；留空表示只能手动运行");

            AddSection("对谁做什么");
            _targetsSection = _lastSection;
            _targets.CheckedChanged += (s, e) => _body.Invalidate();
            AddRow(null, _targets, () => true);
            AddRow("动作", _action, () => true);
            AddRow("离开时段后", _onExit, () => IsWindow);

            AddSection("保护与限制");
            AddRow("执行前确认（秒）", _confirm, () => IsWindow || IsClock, "预留设置，0 为关闭；后台守护进程当前不执行倒计时");
            AddRow("触发宽限（秒）", _grace, () => IsWindow || IsClock || IsIdle, "触发后等待若干秒再执行，避免抖动");
            AddRow("空闲门槛（分钟）", _idleGuard, () => true, "执行前用户需已空闲这么久；0 表示不限制");
            AddRow(null, _onlyIfStartedBy, () => true);
            AddRow("连续失败上限", _maxFailures, () => true);
            AddRow("失败退避（秒）", _backoff, () => true);
            AddRow("优先级", _priority, () => true, "数字大的规则优先；冲突时由它决定目标状态");
        }

        private bool IsWindow { get { return _kind.SelectedIndex == 0; } }
        private bool IsClock { get { return _kind.SelectedIndex == 1; } }
        private bool IsProcess { get { return _kind.SelectedIndex == 2; } }
        private bool IsIdle { get { return _kind.SelectedIndex == 3; } }
        private bool IsManual { get { return _kind.SelectedIndex == 4; } }
        private bool IsHubStart { get { return _kind.SelectedIndex == 5; } }

        private void Reflow()
        {
            // The constructor sets ClientSize (and raises a resize) before the field rows exist;
            // an empty layout pass there would dereference them.
            if (_body == null || _rows == null || _kind == null) return;

            int width = _body.ClientSize.Width;
            int x = Pad + FieldMetrics.LabelWidth;
            int controlWidth = Math.Max(180, width - x - Pad - SystemInformation.VerticalScrollBarWidth);
            bool first = true;
            int y = 14;

            foreach (var row in _rows)
            {
                bool visible = row.Visible == null || row.Visible();
                row.VisibleNow = visible;
                if (!visible)
                {
                    if (row.Control != null) row.Control.Visible = false;
                    continue;
                }

                if (row.Section)
                {
                    y += first ? 0 : 14;
                    row.Top = y;
                    y += 28;
                    first = false;
                    continue;
                }

                row.Top = y;
                if (row.Control != null)
                {
                    row.Control.Visible = true;
                    if (row.Label == null)
                    {
                        row.Control.SetBounds(Pad, y, controlWidth + FieldMetrics.LabelWidth, row.Control.Height);
                        y += row.Control.Height + FieldMetrics.RowGap;
                    }
                    else
                    {
                        row.Control.SetBounds(x, y, controlWidth, row.Control.Height);
                        y += Math.Max(row.Control.Height, 30) + FieldMetrics.RowGap;
                    }
                }
            }

            _body.AutoScrollMinSize = new Size(0, y + 14);
            _body.Invalidate();
        }

        /// <summary>Section titles and field captions are painted, not 40 Label controls.</summary>
        private void PaintBody(Graphics g)
        {
            var p = ThemeManager.Current;
            int width = _body.ClientSize.Width;
            foreach (var row in _rows)
            {
                if (!row.VisibleNow) continue;
                if (row.Section)
                {
                    if (row.Top > 20)
                    {
                        using (var pen = new Pen(p.Border))
                            g.DrawLine(pen, Pad, row.Top - 12, width - Pad - SystemInformation.VerticalScrollBarWidth, row.Top - 12);
                    }
                    Draw.Text(g, row.Label, UiFont.SmallStrong, p.Accent, new Rectangle(Pad, row.Top, width - Pad * 2, 22));
                    if (row == _targetsSection && _targets != null)
                    {
                        string badge = "已选 " + _targets.CheckedCount + " / " + _targets.TotalCount;
                        Draw.TextEnd(g, badge, UiFont.Tiny, p.TextDim,
                            new Rectangle(Pad, row.Top + 3, width - Pad * 2 - SystemInformation.VerticalScrollBarWidth, 18));
                    }
                }
                else if (!string.IsNullOrEmpty(row.Label))
                {
                    var box = new Rectangle(Pad, row.Top + (FieldMetrics.Height - 20) / 2, FieldMetrics.LabelWidth - 12, 20);
                    Draw.Text(g, row.Label, UiFont.Small, p.TextMuted, box);
                }
            }
        }

        // -------------------------------------------------------------- bind

        private void BindRule()
        {
            _name.Text = _rule.Name;
            _enabled.Checked = _rule.Enabled;
            _kind.SelectedIndex = KindIndex(_rule.When.Kind);
            _days.Text = DaysText(_rule.When.Days);
            _start.Text = _rule.When.Start;
            _end.Text = _rule.When.End;
            _at.Text = _rule.When.At;
            _afterMinutes.Value = Clamp(_afterMinutes.Minimum, _afterMinutes.Maximum, _rule.When.AfterMinutes);
            _image.Text = _rule.When.Image;
            _appear.SelectedIndex = _rule.When.Appear ? 0 : 1;

            if (!string.IsNullOrEmpty(_rule.When.Scene))
            {
                for (int i = 1; i < _scene.Items.Count; i++)
                {
                    var text = _scene.Items[i];
                    if (text.StartsWith(_rule.When.Scene + " ", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(text, _rule.When.Scene, StringComparison.OrdinalIgnoreCase))
                    {
                        _scene.SelectedIndex = i;
                        break;
                    }
                }
            }

            _action.SelectedIndex = ActionIndex(_rule.Then);
            _onExit.SelectedIndex = _rule.OnExit == ExitPolicy.Stop ? 1 : 0;
            _confirm.Value = Clamp(_confirm.Minimum, _confirm.Maximum, _rule.Guards.ConfirmSeconds < 0 ? 10 : _rule.Guards.ConfirmSeconds);
            _grace.Value = Clamp(_grace.Minimum, _grace.Maximum, _rule.Guards.GraceSeconds);
            _idleGuard.Value = Clamp(_idleGuard.Minimum, _idleGuard.Maximum, _rule.Guards.OnlyIfIdleMinutes);
            _onlyIfStartedBy.Checked = !string.Equals(_rule.Guards.OnlyIfStartedBy, "any", StringComparison.OrdinalIgnoreCase);
            _maxFailures.Value = Clamp(_maxFailures.Minimum, _maxFailures.Maximum, _rule.Limits.MaxFailures);
            _backoff.Value = Clamp(_backoff.Minimum, _backoff.Maximum, _rule.Limits.BackoffSeconds);
            _priority.Value = Clamp(_priority.Minimum, _priority.Maximum, _rule.Priority);
            Reflow();
        }

        private static decimal Clamp(decimal min, decimal max, int value)
        {
            return Math.Max(min, Math.Min(max, value));
        }

        private static int KindIndex(TriggerKind kind)
        {
            switch (kind)
            {
                case TriggerKind.Clock: return 1;
                case TriggerKind.Process: return 2;
                case TriggerKind.Idle: return 3;
                case TriggerKind.Manual: return 4;
                case TriggerKind.HubStart: return 5;
                default: return 0;
            }
        }

        private static TriggerKind KindOf(int index)
        {
            switch (index)
            {
                case 1: return TriggerKind.Clock;
                case 2: return TriggerKind.Process;
                case 3: return TriggerKind.Idle;
                case 4: return TriggerKind.Manual;
                case 5: return TriggerKind.HubStart;
                default: return TriggerKind.Window;
            }
        }

        private static string DaysText(string days)
        {
            if (string.IsNullOrEmpty(days) || days == "*") return "每天";
            if (days == "weekdays") return "工作日";
            if (days == "weekend") return "周末";
            return days;
        }

        private static string DaysValue(string text)
        {
            var t = (text ?? "").Trim();
            if (t.Length == 0 || t == "每天") return "*";
            if (t == "工作日") return "weekdays";
            if (t == "周末") return "weekend";
            return t;
        }

        private static int ActionIndex(RuleThen then)
        {
            if (then.Desired == DesiredState.Stopped) return 1;
            if (then.Desired == DesiredState.Running && then.Action == RuleActionKind.Restart) return 2;
            if (then.Desired == DesiredState.None || then.Action == RuleActionKind.Run) return 3;
            return 0;
        }

        // -------------------------------------------------------------- save

        private void Save()
        {
            var rule = _rule.Clone();
            rule.Name = (_name.Text ?? "").Trim();
            if (rule.Name.Length == 0) { Warn("请填写规则名称"); _name.FocusInput(); return; }
            rule.Enabled = _enabled.Checked;
            rule.Priority = (int)_priority.Value;

            var when = new RuleWhen { Kind = KindOf(_kind.SelectedIndex) };
            when.Days = DaysValue(_days.Text);
            when.Start = (_start.Text ?? "").Trim();
            when.End = (_end.Text ?? "").Trim();
            when.At = (_at.Text ?? "").Trim();
            when.AfterMinutes = (int)_afterMinutes.Value;
            when.Image = (_image.Text ?? "").Trim();
            when.Appear = _appear.SelectedIndex != 1;
            if (_scene.SelectedIndex > 0)
            {
                var text = _scene.Items[_scene.SelectedIndex];
                when.Scene = text.Split(' ')[0];
            }

            if (when.Kind == TriggerKind.Window || when.Kind == TriggerKind.Clock)
            {
                if (!IsTime(when.Start) && when.Kind == TriggerKind.Window) { Warn("开始时间请用 HH:mm 格式"); _start.FocusInput(); return; }
                if (!IsTime(when.End) && when.Kind == TriggerKind.Window) { Warn("结束时间请用 HH:mm 格式"); _end.FocusInput(); return; }
                if (!IsTime(when.At) && when.Kind == TriggerKind.Clock) { Warn("时刻请用 HH:mm 格式"); _at.FocusInput(); return; }
            }
            if (when.Kind == TriggerKind.Process && when.Image.Length == 0) { Warn("请填写进程名"); _image.FocusInput(); return; }
            rule.When = when;

            var targets = _targets.CheckedItems.Select(t => t.Id).ToList();
            if (targets.Count == 0) { Warn("请至少选择一个目标应用"); _targets.Focus(); return; }

            var then = new RuleThen { Targets = targets };
            switch (_action.SelectedIndex)
            {
                case 1: then.Desired = DesiredState.Stopped; then.Action = RuleActionKind.Stop; break;
                case 2: then.Desired = DesiredState.Running; then.Action = RuleActionKind.Restart; break;
                case 3: then.Desired = DesiredState.None; then.Action = RuleActionKind.Run; break;
                default: then.Desired = DesiredState.Running; then.Action = RuleActionKind.Start; break;
            }
            rule.Then = then;
            rule.OnExit = _onExit.SelectedIndex == 1 ? ExitPolicy.Stop : ExitPolicy.Leave;
            rule.Guards.ConfirmSeconds = (int)_confirm.Value;
            rule.Guards.GraceSeconds = (int)_grace.Value;
            rule.Guards.OnlyIfIdleMinutes = (int)_idleGuard.Value;
            rule.Guards.OnlyIfStartedBy = _onlyIfStartedBy.Checked ? "automation" : "any";
            rule.Limits.MaxFailures = (int)_maxFailures.Value;
            rule.Limits.BackoffSeconds = (int)_backoff.Value;

            Result = rule;
            DialogResult = DialogResult.OK;
            Close();
        }

        private static bool IsTime(string text)
        {
            TimeSpan parsed;
            return TimeSpan.TryParseExact((text ?? "").Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out parsed);
        }

        private void Warn(string message)
        {
            MessageBox.Show(this, message, "Launcher Hub", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
