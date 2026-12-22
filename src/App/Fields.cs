using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LauncherHub.App
{
    /// <summary>
    /// Shared geometry for the form fields. Dialogs stack one field per row, so the height and
    /// the radius have to match everywhere or the form reads as a patchwork.
    /// </summary>
    internal static class FieldMetrics
    {
        public const int Height = 34;
        public const int Radius = 8;
        public const int RowGap = 8;
        public const int SectionHeight = 34;
        public const int LabelWidth = 120;
    }

    /// <summary>Rounded shell with a borderless native edit inside. Paints focus itself.</summary>
    internal class FieldText : Control
    {
        protected readonly TextBox Edit = new TextBox();
        private bool _focused;

        public FieldText()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            Height = FieldMetrics.Height;
            BackColor = ThemeManager.Current.Bg;

            Edit.BorderStyle = BorderStyle.None;
            Edit.BackColor = ThemeManager.Current.Surface;
            Edit.ForeColor = ThemeManager.Current.Text;
            Edit.Font = UiFont.Body;
            Edit.AutoSize = false;
            Controls.Add(Edit);
            Edit.GotFocus += (s, e) => { _focused = true; Invalidate(); };
            Edit.LostFocus += (s, e) => { _focused = false; Invalidate(); };
            Edit.TextChanged += (s, e) => { Invalidate(); RaiseTextChanged(); };
        }

        public new event EventHandler TextChanged;

        protected void RaiseTextChanged()
        {
            var h = TextChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        public override string Text
        {
            get { return Edit.Text; }
            set { Edit.Text = value ?? ""; }
        }

        public bool ReadOnly
        {
            get { return Edit.ReadOnly; }
            set { Edit.ReadOnly = value; }
        }

        public string Placeholder { get; set; }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!string.IsNullOrEmpty(Placeholder)) ApplyCue();
        }

        private void ApplyCue()
        {
            try { SendMessage(Edit.Handle, 0x1501, (IntPtr)1, Placeholder ?? ""); }
            catch { }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutEdit();
        }

        protected virtual void LayoutEdit()
        {
            int h = Edit.PreferredHeight;
            Edit.SetBounds(12, Math.Max(1, (Height - h) / 2), Math.Max(10, Width - 24), h);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Draw.FillRound(g, r, FieldMetrics.Radius, p.Surface);
            Draw.StrokeRound(g, r, FieldMetrics.Radius,
                _focused ? ThemeManager.Alpha(p.Accent, 190) : p.BorderStrong, _focused ? 1.6f : 1f);
        }

        public void FocusInput()
        {
            Edit.Focus();
            Edit.SelectAll();
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
    }

    /// <summary>Numeric field with its own stepper buttons; no native spinner to theme.</summary>
    internal sealed class FieldNumber : FieldText
    {
        private decimal _value;
        private decimal _min;
        private decimal _max = 100;
        private bool _syncing;

        public FieldNumber()
        {
            Edit.TextAlign = HorizontalAlignment.Left;
            Edit.TextChanged += (s, e) => Parse();
            Edit.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Up) { Step(1); e.Handled = true; }
                else if (e.KeyCode == Keys.Down) { Step(-1); e.Handled = true; }
            };
            Edit.LostFocus += (s, e) => { _syncing = true; Edit.Text = _value.ToString(CultureInfo.InvariantCulture); _syncing = false; };
        }

        public decimal Minimum
        {
            get { return _min; }
            set { _min = value; if (_value < _min) Value = _min; }
        }

        public decimal Maximum
        {
            get { return _max; }
            set { _max = value; if (_value > _max) Value = _max; }
        }

        public decimal Value
        {
            get { return _value; }
            set
            {
                var clamped = Math.Max(_min, Math.Min(_max, value));
                _value = clamped;
                if (!_syncing)
                {
                    _syncing = true;
                    Edit.Text = clamped.ToString(CultureInfo.InvariantCulture);
                    _syncing = false;
                }
            }
        }

        private void Parse()
        {
            if (_syncing) return;
            decimal parsed;
            if (decimal.TryParse(Edit.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out parsed))
                _value = Math.Max(_min, Math.Min(_max, parsed));
        }

        private void Step(int delta)
        {
            Value = _value + delta;
            Invalidate();
        }

        protected override void LayoutEdit()
        {
            int h = Edit.PreferredHeight;
            Edit.SetBounds(12, Math.Max(1, (Height - h) / 2), Math.Max(10, Width - 24 - 26), h);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.X < Width - 30) return;
            Step(e.Y < Height / 2 ? 1 : -1);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!Focused && !Edit.Focused) { base.OnMouseWheel(e); return; }
            Step(Math.Sign(e.Delta));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;
            int cx = Width - 16;
            var top = new Rectangle(Width - 26, 4, 22, Height / 2 - 4);
            var bottom = new Rectangle(Width - 26, Height / 2, 22, Height / 2 - 4);
            Icons.Draw(g, Icons.ArrowUp, new Rectangle(cx - 6, top.Y + 3, 12, 12), p.TextMuted, 1.7f);
            Icons.Draw(g, Icons.ArrowDown, new Rectangle(cx - 6, bottom.Y + 2, 12, 12), p.TextMuted, 1.7f);
            using (var pen = new Pen(ThemeManager.Alpha(p.BorderStrong, 150)))
                g.DrawLine(pen, Width - 30, 8, Width - 30, Height - 8);
        }
    }

    /// <summary>Painted checkbox with a label. The native one cannot follow the palette.</summary>
    internal sealed class FieldCheck : Control
    {
        private bool _checked;
        private bool _hover;

        public FieldCheck()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            Height = 30;
            Cursor = Cursors.Hand;
            BackColor = ThemeManager.Current.Bg;
        }

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                var h = CheckedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        protected override void OnClick(EventArgs e)
        {
            Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;
            var box = new Rectangle(0, (Height - 20) / 2, 20, 20);
            if (_checked)
            {
                Draw.FillRound(g, box, 6, p.Accent);
                Icons.Draw(g, Icons.Check, new Rectangle(box.X + 3, box.Y + 3, 14, 14), Color.White, 2.2f);
            }
            else
            {
                Draw.FillRound(g, box, 6, _hover ? p.SurfaceHover : p.Surface);
                Draw.StrokeRound(g, box, 6, _hover ? p.Accent : p.BorderStrong);
            }
            Draw.TextEllipsis(g, Text, UiFont.Body, p.Text, new Rectangle(30, 0, Math.Max(10, Width - 34), Height));
        }
    }

    /// <summary>
    /// Rounded select whose list is drawn by us. The list is a modeless popup on purpose: a
    /// modal one disables every other window of the thread, so a click outside the list did
    /// nothing at all and the whole window looked frozen. This version closes on the first
    /// outside click and lets that click through to whatever the user aimed at.
    /// </summary>
    internal sealed class FieldSelect : Control
    {
        private readonly List<string> _items = new List<string>();
        private int _selected = -1;
        private bool _hover;
        private FieldSelectPopup _popup;
        private int _suppressReopenUntil;

        public FieldSelect()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
            Height = FieldMetrics.Height;
            Cursor = Cursors.Hand;
            TabStop = true;
            BackColor = ThemeManager.Current.Bg;
        }

        public event EventHandler SelectedIndexChanged;

        public IList<string> Items { get { return _items; } }

        /// <summary>True while the list is on screen; also used by the UI regression probe.</summary>
        public bool IsOpen { get { return _popup != null; } }

        public void CloseDropDown()
        {
            if (_popup != null) _popup.Dismiss();
        }

        public int SelectedIndex
        {
            get { return _selected; }
            set
            {
                int next = _items.Count == 0 ? -1 : Math.Max(0, Math.Min(_items.Count - 1, value));
                if (next == _selected) return;
                _selected = next;
                Invalidate();
                var h = SelectedIndexChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        public string SelectedItem
        {
            get { return _selected >= 0 && _selected < _items.Count ? _items[_selected] : null; }
        }

        public override string Text
        {
            get { return SelectedItem ?? ""; }
            set
            {
                int index = _items.IndexOf(value ?? "");
                if (index >= 0) SelectedIndex = index;
            }
        }

        public void AddRange(params string[] items)
        {
            _items.AddRange(items);
            if (_selected < 0 && _items.Count > 0) _selected = 0;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            Toggle();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                Toggle();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Escape && IsOpen)
            {
                CloseDropDown();
                e.Handled = true;
            }
        }

        private void Toggle()
        {
            if (_popup != null)
            {
                _popup.Dismiss();
                return;
            }
            if (WithinReopenGuard()) return;
            DropDown();
        }

        /// <summary>
        /// True right after the list was dismissed by a click on this field. Without the guard
        /// the MouseDown that follows the dismissal would open the list again immediately.
        /// </summary>
        private bool WithinReopenGuard()
        {
            if (_suppressReopenUntil == 0) return false;
            return unchecked(Environment.TickCount - _suppressReopenUntil) < 0;
        }

        private void DropDown()
        {
            if (_items.Count == 0) return;

            var popup = new FieldSelectPopup(_items, _selected, Width);
            var anchor = RectangleToScreen(new Rectangle(0, 0, Width, Height));
            var working = Screen.FromControl(this).WorkingArea;

            int height = popup.Height;
            int y = anchor.Bottom + 2;
            if (y + height > working.Bottom) y = anchor.Top - height - 2;
            if (y < working.Top) y = working.Top;
            int x = Math.Max(working.Left, Math.Min(anchor.Left, working.Right - popup.Width));
            popup.Location = new Point(x, y);

            _popup = popup;
            popup.FormClosed += OnPopupClosed;
            try
            {
                var owner = FindForm();
                if (owner != null && owner.IsHandleCreated) popup.Show(owner);
                else popup.Show();
            }
            catch
            {
                popup.FormClosed -= OnPopupClosed;
                _popup = null;
                popup.Dispose();
                throw;
            }
            Invalidate();
        }

        private void OnPopupClosed(object sender, FormClosedEventArgs e)
        {
            var popup = (FieldSelectPopup)sender;
            popup.FormClosed -= OnPopupClosed;
            if (ReferenceEquals(_popup, popup)) _popup = null;
            if (IsDisposed || Disposing) return;

            if (popup.Result >= 0)
            {
                SelectedIndex = popup.Result;
            }
            else if (popup.OutsideClickHandle == Handle)
            {
                _suppressReopenUntil = unchecked(Environment.TickCount + 250);
            }
            Invalidate();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible) CloseDropDown();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) CloseDropDown();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            bool open = IsOpen;
            Draw.FillRound(g, r, FieldMetrics.Radius, _hover ? p.SurfaceHover : p.Surface);
            Draw.StrokeRound(g, r, FieldMetrics.Radius,
                open || Focused ? ThemeManager.Alpha(p.Accent, 190) : p.BorderStrong, open || Focused ? 1.6f : 1f);
            Draw.TextEllipsis(g, SelectedItem ?? "", UiFont.Body, p.Text,
                new Rectangle(12, 0, Width - 42, Height));
            Icons.Draw(g, Icons.ChevronDown, new Rectangle(Width - 26, (Height - 14) / 2, 14, 14),
                _hover ? p.Text : p.TextMuted, 1.8f);
        }
    }

    /// <summary>
    /// The list itself: a borderless modeless window. It closes on the first click outside it
    /// (that click still reaches its target), on deactivate and on Escape, and scrolls when there
    /// are more entries than fit.
    /// </summary>
    internal sealed class FieldSelectPopup : Form
    {
        private const int RowHeight = 32;
        private const int PadY = 5;
        private const int MaxRows = 9;

        private readonly List<string> _items;
        private readonly DismissFilter _filter;
        private readonly int _selected;
        private int _hover;
        private int _scroll;
        private bool _dismissed;

        public FieldSelectPopup(IList<string> items, int selected, int width)
        {
            _items = new List<string>(items);
            _selected = Math.Max(0, Math.Min(Math.Max(0, _items.Count - 1), selected));
            _hover = _selected;
            Result = -1;
            OutsideClickHandle = IntPtr.Zero;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = ThemeManager.Current.Surface;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            ClientSize = new Size(Math.Max(160, width),
                Math.Min(_items.Count, MaxRows) * RowHeight + PadY * 2);
            try { Region = new Region(Draw.Round(new Rectangle(0, 0, Width, Height), 10)); }
            catch { }

            _filter = new DismissFilter(this);
            Application.AddMessageFilter(_filter);
        }

        /// <summary>Chosen index, or -1 when the list was dismissed without a choice.</summary>
        public int Result { get; private set; }

        /// <summary>Window that received the click which dismissed the list, if any.</summary>
        public IntPtr OutsideClickHandle { get; private set; }

        public void Dismiss()
        {
            Dismiss(IntPtr.Zero);
        }

        internal void DismissFromClick(IntPtr target)
        {
            Dismiss(target);
        }

        private void Dismiss(IntPtr clickTarget)
        {
            if (_dismissed) return;
            _dismissed = true;
            if (clickTarget != IntPtr.Zero) OutsideClickHandle = clickTarget;
            if (!IsDisposed) Close();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            EnsureVisible(_hover);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Dismiss();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Application.RemoveMessageFilter(_filter);
            base.OnFormClosed(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int index = IndexAt(e.Y);
            if (index != _hover) { _hover = index; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int index = IndexAt(e.Y);
            if (index < 0) return;
            Result = index;
            _dismissed = true;
            Close();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (MaxScroll <= 0) return;
            ScrollTo(_scroll - Math.Sign(e.Delta) * RowHeight);
            int index = IndexAt(e.Y);
            if (index >= 0) _hover = index;
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            switch (e.KeyCode)
            {
                case Keys.Escape:
                    Dismiss();
                    e.Handled = true;
                    break;
                case Keys.Enter:
                    if (_hover >= 0)
                    {
                        Result = _hover;
                        _dismissed = true;
                        Close();
                    }
                    e.Handled = true;
                    break;
                case Keys.Down: MoveHover(1); e.Handled = true; break;
                case Keys.Up: MoveHover(-1); e.Handled = true; break;
                case Keys.PageDown: MoveHover(MaxRows); e.Handled = true; break;
                case Keys.PageUp: MoveHover(-MaxRows); e.Handled = true; break;
                case Keys.Home: MoveHover(-_items.Count); e.Handled = true; break;
                case Keys.End: MoveHover(_items.Count); e.Handled = true; break;
            }
        }

        private void MoveHover(int delta)
        {
            if (_items.Count == 0) return;
            _hover = Math.Max(0, Math.Min(_items.Count - 1, _hover + delta));
            EnsureVisible(_hover);
            Invalidate();
        }

        private int MaxScroll
        {
            get { return Math.Max(0, _items.Count * RowHeight - (Height - PadY * 2)); }
        }

        private void ScrollTo(int offset)
        {
            _scroll = Math.Max(0, Math.Min(MaxScroll, offset));
        }

        private void EnsureVisible(int index)
        {
            if (index < 0) return;
            int top = index * RowHeight;
            int view = Height - PadY * 2;
            if (top < _scroll) ScrollTo(top);
            else if (top + RowHeight > _scroll + view) ScrollTo(top + RowHeight - view);
        }

        private int IndexAt(int y)
        {
            int index = (y - PadY + _scroll) / RowHeight;
            return index >= 0 && index < _items.Count ? index : -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;
            using (var bg = new SolidBrush(p.Surface)) g.FillRectangle(bg, ClientRectangle);
            Draw.StrokeRound(g, new Rectangle(0, 0, Width - 1, Height - 1), 10, p.BorderStrong);

            int view = Height - PadY * 2;
            for (int i = 0; i < _items.Count; i++)
            {
                int y = PadY + i * RowHeight - _scroll;
                if (y < -RowHeight) continue;
                if (y > view + PadY) break;
                var row = new Rectangle(4, y, Width - 8, RowHeight - 2);
                if (i == _hover) Draw.FillRound(g, row, 7, p.SurfaceHover);
                int textWidth = row.Width - (i == _selected ? 34 : 22);
                Draw.TextEllipsis(g, _items[i], UiFont.Body, p.Text,
                    new Rectangle(row.X + 10, row.Y, Math.Max(20, textWidth), row.Height));
                if (i == _selected) Icons.Draw(g, Icons.Check, new Rectangle(row.Right - 24, row.Y + 9, 14, 14), p.Accent, 2f);
            }

            if (MaxScroll > 0)
            {
                int track = view - 8;
                int thumb = Math.Max(28, (int)(track * view / (double)(_items.Count * RowHeight)));
                int travel = Math.Max(0, track - thumb);
                int y = PadY + 4 + (int)(travel * (_scroll / (double)MaxScroll));
                Draw.FillRound(g, new Rectangle(Width - 6, y, 3, thumb), 2, ThemeManager.Alpha(p.TextDim, 110));
            }
        }

        /// <summary>
        /// Closes the list on the first mouse-down outside it. The message is deliberately not
        /// swallowed: the click goes where the user aimed, so one click both dismisses the list
        /// and presses the thing underneath.
        /// </summary>
        private sealed class DismissFilter : IMessageFilter
        {
            private const int WmLeftButtonDown = 0x0201;
            private const int WmRightButtonDown = 0x0204;
            private const int WmMiddleButtonDown = 0x0207;

            private readonly FieldSelectPopup _popup;

            public DismissFilter(FieldSelectPopup popup)
            {
                _popup = popup;
            }

            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != WmLeftButtonDown && m.Msg != WmRightButtonDown && m.Msg != WmMiddleButtonDown)
                    return false;
                if (_popup.IsDisposed || _popup.Disposing) return false;
                if (_popup.IsHandleCreated && m.HWnd == _popup.Handle) return false;
                _popup.DismissFromClick(m.HWnd);
                return false;
            }
        }
    }

    /// <summary>One selectable row of a picker list.</summary>
    internal sealed class PickerItem
    {
        public readonly string Id;
        public readonly string Name;

        public PickerItem(string id, string name)
        {
            Id = id;
            Name = string.IsNullOrEmpty(name) ? id : name;
        }

        public override string ToString()
        {
            return Name + "  (" + Id + ")";
        }
    }

    /// <summary>Multi-select list with painted checkboxes, used for the rule/scene targets.</summary>
    internal sealed class TargetPicker : Control
    {
        private readonly List<PickerItem> _items = new List<PickerItem>();
        private readonly HashSet<string> _checkedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int _hover = -1;
        private int _scroll;
        private const int RowHeight = 32;

        public TargetPicker()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.Selectable, true);
            Height = 150;
            Cursor = Cursors.Hand;
            TabStop = true;
            BackColor = ThemeManager.Current.Bg;
        }

        public event EventHandler CheckedChanged;

        public void SetItems(IEnumerable<PickerItem> items, IEnumerable<string> checkedIds)
        {
            _items.Clear();
            _items.AddRange(items);
            _checkedIds.Clear();
            if (checkedIds != null)
                foreach (var id in checkedIds) _checkedIds.Add(id);
            _scroll = 0;
            Invalidate();
        }

        public List<PickerItem> CheckedItems
        {
            get
            {
                var list = new List<PickerItem>();
                foreach (var item in _items)
                    if (_checkedIds.Contains(item.Id)) list.Add(item);
                return list;
            }
        }

        public int CheckedCount { get { return _checkedIds.Count; } }

        public int TotalCount { get { return _items.Count; } }

        public void SetItemChecked(int index, bool value)
        {
            if (index < 0 || index >= _items.Count) return;
            if (value) _checkedIds.Add(_items[index].Id);
            else _checkedIds.Remove(_items[index].Id);
            Invalidate();
        }

        private int MaxScroll
        {
            get { return Math.Max(0, _items.Count * RowHeight + 10 - Height); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int index = IndexAt(e.Y);
            if (index != _hover) { _hover = index; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int index = IndexAt(e.Y);
            if (index < 0) return;
            var item = _items[index];
            if (_checkedIds.Contains(item.Id)) _checkedIds.Remove(item.Id);
            else _checkedIds.Add(item.Id);
            Invalidate();
            var h = CheckedChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            _scroll = Math.Max(0, Math.Min(MaxScroll, _scroll - Math.Sign(e.Delta) * RowHeight * 2));
            Invalidate();
            base.OnMouseWheel(e);
        }

        private int IndexAt(int y)
        {
            int index = (y - 5 + _scroll) / RowHeight;
            return index >= 0 && index < _items.Count ? index : -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Draw.FillRound(g, r, FieldMetrics.Radius, p.Surface);
            Draw.StrokeRound(g, r, FieldMetrics.Radius, p.BorderStrong);

            for (int i = 0; i < _items.Count; i++)
            {
                int y = 5 + i * RowHeight - _scroll;
                if (y + RowHeight < 0) continue;
                if (y > Height) break;
                var row = new Rectangle(4, y, Width - 8, RowHeight - 2);
                bool on = _checkedIds.Contains(_items[i].Id);

                if (i == _hover) Draw.FillRound(g, row, 7, on ? p.SurfaceSelected : p.SurfaceHover);
                var box = new Rectangle(row.X + 8, row.Y + (row.Height - 18) / 2, 18, 18);
                if (on)
                {
                    Draw.FillRound(g, box, 5, p.Accent);
                    Icons.Draw(g, Icons.Check, new Rectangle(box.X + 3, box.Y + 3, 12, 12), Color.White, 2.1f);
                }
                else
                {
                    Draw.FillRound(g, box, 5, p.Dark ? p.SurfaceHover : p.Bg);
                    Draw.StrokeRound(g, box, 5, p.BorderStrong);
                }

                int textX = box.Right + 10;
                Draw.TextEllipsis(g, _items[i].Name, UiFont.Body, on ? p.Text : p.TextMuted,
                    new Rectangle(textX, row.Y, Math.Max(20, row.Right - textX - 8), row.Height));
            }

            if (MaxScroll > 0)
            {
                int thumbH = Math.Max(24, (int)(Height * (Height / (double)(_items.Count * RowHeight + 10))));
                int y = (int)((Height - thumbH) * (_scroll / (double)MaxScroll));
                Draw.FillRound(g, new Rectangle(Width - 5, y, 3, thumbH), 2, ThemeManager.Alpha(p.TextDim, 90));
            }
        }
    }
}
