using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LauncherHub.Setup
{
    /// <summary>Base for every drawn setup control: double buffered, no native chrome, theme aware.</summary>
    internal abstract class UiControl : Control
    {
        protected UiControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = SetupTheme.Get(10f);
            ForeColor = SetupTheme.P.Text;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Invalidate();
        }

        protected void FillBackground(Graphics g)
        {
            var color = BackColor;
            if (color.A == 0) color = SetupTheme.P.Bg;
            using (var brush = new SolidBrush(color))
                g.FillRectangle(brush, ClientRectangle);
        }

        protected static void Prepare(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        }
    }

    internal enum UiButtonKind
    {
        Primary,
        Secondary,
        Ghost,
        Danger
    }

    /// <summary>Footer/raised button drawn by the wizard, so no native button colors leak into the theme.</summary>
    internal sealed class UiButton : UiControl
    {
        private bool _hover;
        private bool _pressed;
        private UiButtonKind _kind = UiButtonKind.Secondary;
        private string _text = string.Empty;
        private string _icon = string.Empty;

        public UiButton()
        {
            Height = SetupTheme.S(38);
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        public UiButtonKind Kind
        {
            get { return _kind; }
            set { _kind = value; Invalidate(); }
        }

        public string IconName
        {
            get { return _icon; }
            set { _icon = value ?? string.Empty; Invalidate(); }
        }

        public override string Text
        {
            get { return _text; }
            set { _text = value ?? string.Empty; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            _pressed = false;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _pressed = true;
                Focus();
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _pressed = false;
            base.OnMouseUp(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            base.OnEnabledChanged(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            return keyData == Keys.Space || keyData == Keys.Enter || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                OnClick(EventArgs.Empty);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Prepare(e.Graphics);
            var g = e.Graphics;
            var p = SetupTheme.P;
            var rect = new Rectangle(0, 0, Width, Height);
            int radius = SetupTheme.S(9);

            Color back;
            Color ink;
            Color border = Color.Empty;
            switch (_kind)
            {
                case UiButtonKind.Primary:
                    back = p.Accent;
                    ink = p.AccentInk;
                    break;
                case UiButtonKind.Danger:
                    back = p.Danger;
                    ink = SetupTheme.IsLight(p.Danger) ? SetupTheme.Hex("#1A1010") : Color.White;
                    break;
                case UiButtonKind.Ghost:
                    back = _hover ? p.SurfaceHover : ParentBack();
                    ink = _hover ? p.Text : p.TextMuted;
                    break;
                default:
                    back = _hover ? p.SurfaceHover : p.Surface;
                    ink = p.Text;
                    border = p.BorderStrong;
                    break;
            }

            if (!Enabled)
            {
                back = _kind == UiButtonKind.Ghost ? ParentBack() : p.SurfaceAlt;
                ink = p.TextDim;
                border = p.Border;
            }
            else if (_pressed && _kind != UiButtonKind.Ghost)
            {
                back = SetupTheme.Mix(back, p.Dark ? Color.Black : Color.White, 0.18);
            }

            if (back.A > 0) Art.FillRound(g, rect, radius, back);
            if (border != Color.Empty) Art.StrokeRound(g, rect, radius, border);

            var font = SetupTheme.Get(10f, FontStyle.Regular);
            int iconSize = SetupTheme.S(16);
            int gap = _icon.Length > 0 ? SetupTheme.S(8) : 0;
            var textSize = TextRenderer.MeasureText(_text, font);
            int total = textSize.Width + (_icon.Length > 0 ? iconSize + gap : 0);
            int left = rect.Left + Math.Max(SetupTheme.S(12), (rect.Width - total) / 2);
            if (_icon.Length > 0)
            {
                var box = new Rectangle(left, rect.Top + (rect.Height - iconSize) / 2, iconSize, iconSize);
                ArtIcons.Draw(g, _icon, box, ink);
                left += iconSize + gap;
            }
            Art.Text(g, _text, font, ink,
                new Rectangle(left, rect.Top, rect.Right - left, rect.Height),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            if (Focused && Enabled)
            {
                var ring = new Rectangle(rect.Left + 1, rect.Top + 1, rect.Width - 2, rect.Height - 2);
                Art.StrokeRound(g, ring, radius - 1, SetupTheme.Alpha(p.Accent, 170), 2f);
            }
        }

        private Color ParentBack()
        {
            return Parent != null ? Parent.BackColor : SetupTheme.P.Bg;
        }
    }

    /// <summary>Switch with the same short slide as the hub's own toggle.</summary>
    internal sealed class UiToggle : UiControl
    {
        private bool _checked;
        private double _pos;
        private readonly Timer _timer;
        private bool _hover;

        public UiToggle()
        {
            Size = new Size(SetupTheme.S(44), SetupTheme.S(24));
            Cursor = Cursors.Hand;
            _pos = 0;
            _timer = new Timer { Interval = 15 };
            _timer.Tick += (s, e) => Animate();
        }

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                _timer.Start();
                Invalidate();
                var handler = CheckedChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        /// <summary>Sets the state without animating or raising the event (initial binding).</summary>
        public void SetSilently(bool value)
        {
            _checked = value;
            _pos = value ? 1 : 0;
            Invalidate();
        }

        private void Animate()
        {
            double target = _checked ? 1 : 0;
            _pos += (target - _pos) * 0.42;
            if (Math.Abs(target - _pos) < 0.02)
            {
                _pos = target;
                _timer.Stop();
            }
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            base.OnMouseLeave(e);
        }

        protected override void OnClick(EventArgs e)
        {
            if (!Enabled) return;
            Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Prepare(e.Graphics);
            FillBackground(e.Graphics);
            var p = SetupTheme.P;
            var track = new Rectangle(0, 0, Width, Height);
            Color off = p.Dark ? SetupTheme.Hex("#2A3140") : SetupTheme.Hex("#D5DBE6");
            Color back = SetupTheme.Mix(off, p.Accent, _pos);
            if (!Enabled) back = SetupTheme.Mix(off, p.Border, 0.5);
            Art.FillRound(e.Graphics, track, Height / 2, back);
            if (_hover && Enabled)
                Art.StrokeRound(e.Graphics, track, Height / 2, SetupTheme.Alpha(p.Accent, 120));

            int knob = Height - SetupTheme.S(6);
            int x = SetupTheme.S(3) + (int)((Width - knob - SetupTheme.S(6)) * _pos);
            var ball = new Rectangle(x, SetupTheme.S(3), knob, knob);
            using (var shadow = new SolidBrush(SetupTheme.Alpha(Color.Black, p.Dark ? 80 : 40)))
                e.Graphics.FillEllipse(shadow, ball.Left + 1, ball.Top + 2, ball.Width, ball.Height);
            using (var brush = new SolidBrush(Color.White))
                e.Graphics.FillEllipse(brush, ball);
        }
    }

    /// <summary>Row checkbox with a title and an optional second line; the whole row is the hit target.</summary>
    internal sealed class UiCheck : UiControl
    {
        private bool _checked;
        private string _text = string.Empty;
        private string _sub = string.Empty;
        private bool _hover;
        private bool _danger;

        public UiCheck()
        {
            Height = SetupTheme.S(46);
            Cursor = Cursors.Hand;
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
                var handler = CheckedChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        public override string Text
        {
            get { return _text; }
            set { _text = value ?? string.Empty; Invalidate(); }
        }

        public string SubText
        {
            get { return _sub; }
            set { _sub = value ?? string.Empty; Invalidate(); }
        }

        public bool Danger
        {
            get { return _danger; }
            set { _danger = value; Invalidate(); }
        }

        /// <summary>Row height that keeps both text lines visible at the current scale.</summary>
        public int PreferredHeight
        {
            get
            {
                int title = SetupTheme.LineHeight(10f, FontStyle.Bold);
                int sub = _sub.Length > 0 ? SetupTheme.LineHeight(9f) : 0;
                return Math.Max(SetupTheme.S(32), title + sub + SetupTheme.S(10));
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            base.OnMouseLeave(e);
        }

        protected override void OnClick(EventArgs e)
        {
            Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Prepare(e.Graphics);
            FillBackground(e.Graphics);
            var p = SetupTheme.P;
            int size = SetupTheme.S(18);
            int top = (Height - size) / 2;
            var box = new Rectangle(SetupTheme.S(2), top, size, size);
            Color accent = _danger ? p.Danger : p.Accent;
            if (_checked) Art.FillRound(e.Graphics, box, SetupTheme.S(5), accent);
            else Art.StrokeRound(e.Graphics, box, SetupTheme.S(5), _hover ? p.BorderStrong : p.Border);
            if (_checked)
            {
                var mark = new Rectangle(box.Left + SetupTheme.S(3), box.Top + SetupTheme.S(3),
                    box.Width - SetupTheme.S(6), box.Height - SetupTheme.S(6));
                Color ink = SetupTheme.IsLight(accent) ? SetupTheme.Hex("#161019") : Color.White;
                Art.Check(e.Graphics, mark, ink, 2f);
            }

            int textLeft = box.Right + SetupTheme.S(11);
            int textWidth = Math.Max(20, Width - textLeft);
            int titleHeight = SetupTheme.LineHeight(10f, FontStyle.Bold);
            int subHeight = _sub.Length > 0 ? SetupTheme.LineHeight(9f) : 0;
            // Lay the two lines out from their measured heights and centre the pair on the
            // checkbox, rather than assuming a fixed 20px line box that clips at 125%+ DPI.
            int contentTop = Math.Max(0, (Height - titleHeight - subHeight) / 2);
            Art.Text(e.Graphics, _text, SetupTheme.Get(10f, FontStyle.Bold), p.Text,
                new Rectangle(textLeft, contentTop, textWidth, titleHeight));
            if (_sub.Length > 0)
            {
                Art.Text(e.Graphics, _sub, SetupTheme.Get(9f), p.TextMuted,
                    new Rectangle(textLeft, contentTop + titleHeight, textWidth, subHeight));
            }
        }
    }

    /// <summary>Rounded text input that owns a borderless TextBox, so focus and theme stay under our control.</summary>
    internal sealed class UiField : UiControl
    {
        private const int EmSetCueBanner = 0x1501;
        private readonly TextBox _edit;
        private string _placeholder = string.Empty;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        public UiField()
        {
            Height = SetupTheme.S(40);
            var edit = new TextBox
            {
                BorderStyle = BorderStyle.None,
                Font = SetupTheme.Get(10f),
                BackColor = SetupTheme.P.Surface,
                ForeColor = SetupTheme.P.Text
            };
            _edit = edit;
            Controls.Add(edit);
            edit.TextChanged += (s, e) => OnTextChanged(EventArgs.Empty);
            edit.GotFocus += (s, e) => Invalidate();
            edit.LostFocus += (s, e) => Invalidate();
            edit.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                var handler = Submitted;
                if (handler != null) handler(this, EventArgs.Empty);
            };
            Cursor = Cursors.IBeam;
        }

        public event EventHandler Submitted;

        public string Placeholder
        {
            get { return _placeholder; }
            set
            {
                _placeholder = value ?? string.Empty;
                ApplyCue();
            }
        }

        public override string Text
        {
            get { return _edit.Text; }
            set { _edit.Text = value ?? string.Empty; }
        }

        public void FocusInput()
        {
            _edit.Focus();
            _edit.SelectAll();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyCue();
        }

        protected override void OnBackColorChanged(EventArgs e)
        {
            base.OnBackColorChanged(e);
            if (_edit != null && BackColor.A > 0) _edit.BackColor = BackColor;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_edit == null) return;
            int pad = SetupTheme.S(13);
            int height = _edit.PreferredHeight;
            _edit.SetBounds(pad, (Height - height) / 2, Math.Max(10, Width - pad * 2), height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Prepare(e.Graphics);
            FillBackground(e.Graphics);
            var p = SetupTheme.P;
            var rect = new Rectangle(0, 0, Width, Height);
            bool focused = _edit.Focused || Focused;
            Art.FillRound(e.Graphics, rect, SetupTheme.S(9), p.Surface);
            Art.StrokeRound(e.Graphics, rect, SetupTheme.S(9), focused ? p.Accent : p.BorderStrong,
                focused ? 1.6f : 1f);
        }

        private void ApplyCue()
        {
            if (!_edit.IsHandleCreated) return;
            SendMessage(_edit.Handle, EmSetCueBanner, (IntPtr)1, _placeholder);
        }
    }

    /// <summary>Determinate progress bar: a quiet track plus one accent fill.</summary>
    internal sealed class UiProgress : UiControl
    {
        private double _value;

        public UiProgress()
        {
            Height = SetupTheme.S(8);
        }

        public double Value
        {
            get { return _value; }
            set
            {
                var next = Math.Max(0, Math.Min(1, value));
                if (Math.Abs(next - _value) < 0.0001) return;
                _value = next;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Prepare(e.Graphics);
            FillBackground(e.Graphics);
            var p = SetupTheme.P;
            var track = new Rectangle(0, 0, Width, Height);
            Art.FillRound(e.Graphics, track, Height / 2, p.Dark ? SetupTheme.Hex("#1C2330") : SetupTheme.Hex("#E3E8F1"));
            int filled = (int)Math.Round(Width * _value);
            if (filled <= 0) return;
            var bar = new Rectangle(0, 0, Math.Max(Height, filled), Height);
            using (var brush = new LinearGradientBrush(bar, p.Accent, SetupTheme.Mix(p.Accent, p.Success, 0.35), LinearGradientMode.Horizontal))
            {
                using (var path = Art.Round(bar, Height / 2))
                    e.Graphics.FillPath(brush, path);
            }
        }
    }

    internal enum StepState
    {
        Pending,
        Active,
        Done,
        Failed
    }

    internal sealed class WizardStep
    {
        public string Title;
        public string Detail;
        public StepState State;

        public WizardStep(string title, string detail)
        {
            Title = title;
            Detail = detail ?? string.Empty;
            State = StepState.Pending;
        }
    }

    /// <summary>Vertical step rail drawn on the brand panel.</summary>
    internal sealed class RailSteps : UiControl
    {
        private readonly List<string> _items = new List<string>();
        private int _active = -1;

        public RailSteps()
        {
            Width = SetupTheme.S(190);
        }

        public void SetItems(IEnumerable<string> items)
        {
            _items.Clear();
            _items.AddRange(items);
            Invalidate();
        }

        public int ActiveIndex
        {
            get { return _active; }
            set { _active = value; Invalidate(); }
        }

        public int ItemHeight
        {
            get { return SetupTheme.S(36); }
        }

        public int ContentHeight
        {
            get { return _items.Count * ItemHeight; }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Prepare(e.Graphics);
            var p = SetupTheme.P;
            int y = 0;
            int x = 0;
            int r = SetupTheme.S(18);
            using (var brush = new SolidBrush(SetupTheme.Alpha(p.RailMuted, 60)))
            {
                if (_items.Count > 1)
                    e.Graphics.FillRectangle(brush, x + r / 2 - SetupTheme.S(1), y + r,
                        SetupTheme.S(2), (ItemHeight * (_items.Count - 1)) - r);
            }
            for (int i = 0; i < _items.Count; i++)
            {
                bool done = i < _active;
                bool active = i == _active;
                var circle = new Rectangle(x, y + (ItemHeight - r) / 2, r, r);
                Color ring = done ? p.Success : active ? p.Accent : SetupTheme.Alpha(p.RailMuted, 110);
                using (var brush = new SolidBrush(done || active ? ring : Color.Transparent))
                    e.Graphics.FillEllipse(brush, circle);
                if (!done && !active)
                {
                    using (var pen = new Pen(ring, 1.4f))
                        e.Graphics.DrawEllipse(pen, circle);
                }

                var mark = new Rectangle(circle.Left + SetupTheme.S(4), circle.Top + SetupTheme.S(4),
                    circle.Width - SetupTheme.S(8), circle.Height - SetupTheme.S(8));
                if (done) Art.Check(e.Graphics, mark, SetupTheme.Hex("#08140F"), 2f);
                else
                {
                    var number = (i + 1).ToString();
                    var font = SetupTheme.Get(8.5f, FontStyle.Bold);
                    Color ink = active ? p.AccentInk : p.RailMuted;
                    Art.Text(e.Graphics, number, font, ink,
                        new Rectangle(circle.Left, circle.Top, circle.Width, circle.Height),
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }

                Color title = active ? p.RailText : done ? SetupTheme.Mix(p.RailText, p.RailMuted, 0.45) : p.RailMuted;
                Art.Text(e.Graphics, _items[i], SetupTheme.Get(9.5f, active ? FontStyle.Bold : FontStyle.Regular), title,
                    new Rectangle(circle.Right + SetupTheme.S(11), y, Width - circle.Right - SetupTheme.S(11), ItemHeight),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                y += ItemHeight;
            }
        }
    }

    /// <summary>Detailed step list used by the progress page: state glyph, title and trailing detail.</summary>
    internal sealed class ProgressSteps : UiControl
    {
        private readonly List<WizardStep> _steps = new List<WizardStep>();

        public ProgressSteps()
        {
            Width = SetupTheme.S(480);
        }

        public IList<WizardStep> Steps
        {
            get { return _steps; }
        }

        public void Reset(IEnumerable<WizardStep> steps)
        {
            _steps.Clear();
            _steps.AddRange(steps);
            Invalidate();
        }

        public void SetState(int index, StepState state)
        {
            if (index < 0 || index >= _steps.Count) return;
            _steps[index].State = state;
            Invalidate();
        }

        public void SetState(int index, StepState state, string detail)
        {
            if (index < 0 || index >= _steps.Count) return;
            _steps[index].State = state;
            _steps[index].Detail = detail ?? string.Empty;
            Invalidate();
        }

        public int ContentHeight
        {
            get { return _steps.Count * SetupTheme.S(34); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Prepare(e.Graphics);
            var p = SetupTheme.P;
            int y = 0;
            int h = SetupTheme.S(34);
            for (int i = 0; i < _steps.Count; i++)
            {
                var step = _steps[i];
                var circle = new Rectangle(0, y + (h - SetupTheme.S(18)) / 2, SetupTheme.S(18), SetupTheme.S(18));
                if (step.State == StepState.Done)
                {
                    Art.FillRound(e.Graphics, circle, SetupTheme.S(9), p.Success);
                    Art.Check(e.Graphics, new Rectangle(circle.Left + SetupTheme.S(4), circle.Top + SetupTheme.S(4),
                        circle.Width - SetupTheme.S(8), circle.Height - SetupTheme.S(8)), SetupTheme.Hex("#08140F"), 1.8f);
                }
                else if (step.State == StepState.Failed)
                {
                    Art.FillRound(e.Graphics, circle, SetupTheme.S(9), p.Danger);
                    Art.Cross(e.Graphics, new Rectangle(circle.Left + SetupTheme.S(5), circle.Top + SetupTheme.S(5),
                        circle.Width - SetupTheme.S(10), circle.Height - SetupTheme.S(10)), Color.White, 1.8f);
                }
                else if (step.State == StepState.Active)
                {
                    Art.FillRound(e.Graphics, circle, SetupTheme.S(9), SetupTheme.Alpha(p.Accent, 40));
                    using (var pen = new Pen(p.Accent, 2f))
                        e.Graphics.DrawEllipse(pen, circle);
                    using (var brush = new SolidBrush(p.Accent))
                        e.Graphics.FillEllipse(brush, circle.Left + SetupTheme.S(6), circle.Top + SetupTheme.S(6),
                            SetupTheme.S(6), SetupTheme.S(6));
                }
                else
                {
                    Art.StrokeRound(e.Graphics, circle, SetupTheme.S(9), p.Border);
                    using (var brush = new SolidBrush(SetupTheme.Alpha(p.TextDim, 90)))
                        e.Graphics.FillEllipse(brush, circle.Left + SetupTheme.S(7), circle.Top + SetupTheme.S(7),
                            SetupTheme.S(4), SetupTheme.S(4));
                }

                Color title = step.State == StepState.Pending ? p.TextDim : p.Text;
                var font = SetupTheme.Get(9.5f, step.State == StepState.Active ? FontStyle.Bold : FontStyle.Regular);
                int textLeft = circle.Right + SetupTheme.S(12);
                int detailWidth = SetupTheme.S(150);
                Art.Text(e.Graphics, step.Title, font, title,
                    new Rectangle(textLeft, y, Width - textLeft - detailWidth - SetupTheme.S(8), h),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (step.Detail.Length > 0)
                {
                    Color detailColor = step.State == StepState.Failed ? p.Danger : p.TextDim;
                    Art.TextEnd(e.Graphics, step.Detail, SetupTheme.Get(8.5f), detailColor,
                        new Rectangle(Width - detailWidth, y, detailWidth, h));
                }
                y += h;
            }
        }
    }

    /// <summary>Read-mostly log panel: keeps the tail visible, no editing, theme consistent.</summary>
    internal sealed class UiLog : UiControl
    {
        private readonly List<string> _lines = new List<string>();

        public UiLog()
        {
            Height = SetupTheme.S(96);
        }

        public void Clear()
        {
            _lines.Clear();
            Invalidate();
        }

        public void Append(string line)
        {
            _lines.Add(line ?? string.Empty);
            if (_lines.Count > 400) _lines.RemoveRange(0, _lines.Count - 400);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Prepare(e.Graphics);
            var p = SetupTheme.P;
            var rect = new Rectangle(0, 0, Width, Height);
            Art.FillRound(e.Graphics, rect, SetupTheme.S(10), p.LogBg);
            Art.StrokeRound(e.Graphics, rect, SetupTheme.S(10), p.Border);
            var font = SetupTheme.Mono(8.2f);
            int lineHeight = SetupTheme.S(17);
            int pad = SetupTheme.S(11);
            int max = Math.Max(1, (Height - pad * 2) / lineHeight);
            int start = Math.Max(0, _lines.Count - max);
            int y = pad;
            var clip = e.Graphics.Clip;
            e.Graphics.SetClip(new Rectangle(rect.Left + pad, rect.Top + pad, rect.Width - pad * 2, rect.Height - pad * 2));
            for (int i = start; i < _lines.Count; i++)
            {
                Art.Text(e.Graphics, _lines[i], font, p.LogText,
                    new Rectangle(rect.Left + pad, y, rect.Width - pad * 2, lineHeight),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                    TextFormatFlags.PathEllipsis);
                y += lineHeight;
            }
            e.Graphics.Clip = clip;
        }
    }

    /// <summary>A small vector set for the wizard; the names match the icon vocabulary used by buttons.</summary>
    internal static class ArtIcons
    {
        public static void Draw(Graphics g, string name, Rectangle box, Color color)
        {
            switch ((name ?? string.Empty).ToLowerInvariant())
            {
                case "folder":
                    Art.Folder(g, box, color, 1.6f);
                    break;
                case "play":
                    Art.Play(g, box, color);
                    break;
                case "trash":
                    Art.Trash(g, box, color, 1.6f);
                    break;
                case "check":
                    Art.Check(g, box, color, 2f);
                    break;
                case "close":
                    Art.Cross(g, box, color, 1.8f);
                    break;
                case "chevron":
                    Art.Chevron(g, box, color, true, 1.8f);
                    break;
            }
        }
    }
}
