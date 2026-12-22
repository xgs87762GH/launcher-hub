using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.App
{
    /// <summary>Add/edit dialog for a scene: a named group of targets with one desired state.</summary>
    internal sealed class SceneDialog : ModernForm
    {
        private const int Pad = 20;
        private const int HeaderHeight = 78;
        private const int FooterHeight = 66;

        private readonly AutomationHost _host;
        private readonly AutomationScene _scene;
        private readonly bool _isNew;

        private FieldText _name;
        private FieldCheck _enabled;
        private TargetPicker _targets;
        private FieldSelect _desired;
        private FieldNumber _order;
        private Panel _body;

        public SceneDialog(AutomationScene scene, AutomationHost host)
        {
            _host = host;
            _isNew = scene == null || string.IsNullOrEmpty(scene.Id);
            _scene = scene == null
                ? new AutomationScene { Id = host.NewSceneId(), Name = "新场景", Enabled = true, Order = 100 }
                : Clone(scene);

            Text = _isNew ? "新建场景" : "编辑场景";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = ThemeManager.FitWindow(560, 590);
            BackColor = ThemeManager.Current.Bg;
            ForeColor = ThemeManager.Current.Text;
            Font = UiFont.Body;

            // Fixed header and footer; the fields scroll when the fitted window is short.
            _body = new Panel
            {
                AutoScroll = true,
                BackColor = ThemeManager.Current.Bg,
                Left = 0,
                Top = HeaderHeight,
                Width = ClientSize.Width,
                Height = ClientSize.Height - HeaderHeight - FooterHeight
            };
            Controls.Add(_body);
            BuildUi();
        }

        public AutomationScene Result { get; private set; }

        private static AutomationScene Clone(AutomationScene scene)
        {
            var copy = new AutomationScene
            {
                Id = scene.Id,
                Name = scene.Name,
                Enabled = scene.Enabled,
                Order = scene.Order
            };
            foreach (var target in scene.Targets)
                copy.Targets.Add(new SceneTarget { Target = target.Target, Desired = target.Desired });
            return copy;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyChrome();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            var p = ThemeManager.Current;
            Draw.Text(g, Text, UiFont.H1, p.Text, new Rectangle(Pad, 14, ClientSize.Width - Pad * 2, 32));
            Draw.Text(g, "场景是手动触发的一组动作：选中目标，选一个状态，运行时一次执行", UiFont.Small, p.TextDim,
                new Rectangle(Pad, 46, ClientSize.Width - Pad * 2, 18));
            using (var pen = new Pen(p.Border))
                g.DrawLine(pen, 0, HeaderHeight - 1, ClientSize.Width, HeaderHeight - 1);
            using (var pen = new Pen(p.Border))
                g.DrawLine(pen, 0, ClientSize.Height - FooterHeight, ClientSize.Width, ClientSize.Height - FooterHeight);
        }

        private void BuildUi()
        {
            int controlX = Pad + FieldMetrics.LabelWidth;
            int controlWidth = ClientSize.Width - controlX - Pad - 20;
            int y = 16;

            // name
            _name = new FieldText { Placeholder = "例如：下班模式" };
            _name.Text = _scene.Name;
            Label("场景名称", y);
            _name.SetBounds(controlX, y, controlWidth, FieldMetrics.Height);
            _body.Controls.Add(_name);
            y += FieldMetrics.Height + 10;

            _enabled = new FieldCheck { Text = "启用这个场景（出现在手动运行的候选里）" };
            _enabled.Checked = _scene.Enabled;
            _enabled.SetBounds(controlX, y, controlWidth, 30);
            _body.Controls.Add(_enabled);
            y += 30 + 14;

            // targets, on their own line
            Label("目标应用", y);
            _targets = new TargetPicker { Height = 202 };
            _targets.SetItems(
                _host.Apps.OrderBy(a => a.Value.Name, StringComparer.CurrentCulture)
                    .Select(a => new PickerItem(a.Key, a.Value.Name)),
                _scene.Targets.Select(t => t.Target));
            _targets.SetBounds(Pad, y + 30, ClientSize.Width - Pad * 2 - 20, 202);
            _body.Controls.Add(_targets);
            y += 30 + 202 + 12;

            _desired = new FieldSelect();
            _desired.AddRange("启动全部目标", "停止全部目标");
            bool anyStopped = _scene.Targets.Any(t => t.Desired == DesiredState.Stopped);
            _desired.SelectedIndex = anyStopped ? 1 : 0;
            Label("场景内状态", y);
            _desired.SetBounds(controlX, y, controlWidth, FieldMetrics.Height);
            _body.Controls.Add(_desired);
            y += FieldMetrics.Height + 10;

            _order = new FieldNumber { Minimum = 0, Maximum = 999, Value = Math.Max(0, Math.Min(999, _scene.Order)) };
            Label("排序", y);
            _order.SetBounds(controlX, y, 120, FieldMetrics.Height);
            _body.Controls.Add(_order);
            Caption("数字小的先出现在列表里", controlX + 128, y);

            var cancel = new ActionButton { Text = "取消", Kind = ButtonKind.Secondary, Width = 88, Height = 34 };
            var save = new ActionButton
            {
                Text = _isNew ? "创建场景" : "保存",
                Kind = ButtonKind.Primary,
                Width = 118,
                Height = 34
            };
            cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            save.Click += (s, e) => Save();
            cancel.SetBounds(ClientSize.Width - Pad - save.Width - 10 - cancel.Width,
                ClientSize.Height - FooterHeight + (FooterHeight - 34) / 2, cancel.Width, 34);
            save.SetBounds(ClientSize.Width - Pad - save.Width,
                ClientSize.Height - FooterHeight + (FooterHeight - 34) / 2, save.Width, 34);
            Controls.Add(cancel);
            Controls.Add(save);
        }

        /// <summary>Field caption painted straight onto the dialog, matching the rule dialog.</summary>
        private void Label(string text, int top)
        {
            var label = new Label
            {
                Text = text,
                AutoSize = false,
                Left = Pad,
                Top = top + (FieldMetrics.Height - 20) / 2,
                Width = FieldMetrics.LabelWidth - 12,
                Height = 20,
                ForeColor = ThemeManager.Current.TextMuted,
                BackColor = ThemeManager.Current.Bg,
                Font = UiFont.Small,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _body.Controls.Add(label);
        }

        private void Caption(string text, int left, int top)
        {
            var label = new Label
            {
                Text = text,
                AutoSize = false,
                Left = left,
                Top = top + (FieldMetrics.Height - 20) / 2,
                Width = ClientSize.Width - left - Pad - 20,
                Height = 20,
                ForeColor = ThemeManager.Current.TextDim,
                BackColor = ThemeManager.Current.Bg,
                Font = UiFont.Small,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _body.Controls.Add(label);
        }

        private void Save()
        {
            var name = (_name.Text ?? "").Trim();
            if (name.Length == 0)
            {
                MessageBox.Show(this, "请填写场景名称", "Launcher Hub", MessageBoxButtons.OK, MessageBoxIcon.Information);
                _name.FocusInput();
                return;
            }

            var scene = new AutomationScene
            {
                Id = _scene.Id,
                Name = name,
                Enabled = _enabled.Checked,
                Order = (int)_order.Value
            };
            var desired = _desired.SelectedIndex == 1 ? DesiredState.Stopped : DesiredState.Running;
            foreach (var item in _targets.CheckedItems)
                scene.Targets.Add(new SceneTarget { Target = item.Id, Desired = desired });

            if (scene.Targets.Count == 0)
            {
                MessageBox.Show(this, "场景至少需要一个目标应用", "Launcher Hub", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            Result = scene;
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
