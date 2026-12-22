using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LauncherHub.App
{
    /// <summary>Which themed surface a control is painted on top of.</summary>
    internal enum SurfaceLayer { Page, Rail, Card }

    internal static class Surfaces
    {
        public static Color ColorOf(SurfaceLayer layer)
        {
            var p = ThemeManager.Current;
            switch (layer)
            {
                case SurfaceLayer.Rail: return p.Sidebar;
                case SurfaceLayer.Card: return p.Surface;
                default: return p.Bg;
            }
        }
    }

    /// <summary>
    /// Form with a Windows 11 look: dark immersive caption, rounded corners, caption
    /// colour matched to the app background. Everything else stays native, so snap,
    /// resize and the accessibility tree keep working.
    /// </summary>
    internal class ModernForm : Form
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_TEXT_COLOR = 36;

        public ModernForm()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            AutoScaleMode = AutoScaleMode.None;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyChrome();
        }

        public void ApplyChrome()
        {
            if (!IsHandleCreated) return;
            try
            {
                var p = ThemeManager.Current;
                int dark = p.Dark ? 1 : 0;
                DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);

                int round = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);

                int caption = ToColorRef(p.TitleBar);
                DwmSetWindowAttribute(Handle, DWMWA_CAPTION_COLOR, ref caption, 4);

                int text = ToColorRef(p.Text);
                DwmSetWindowAttribute(Handle, DWMWA_TEXT_COLOR, ref text, 4);

                int border = ToColorRef(p.Border);
                DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref border, 4);
            }
            catch
            {
                // Older Windows builds: keep the default chrome.
            }

            // DWM keeps the old caption until the next non-client paint. Right after switching
            // dark -> light the title bar would stay dark while the client is already light,
            // so force the frame out instead of waiting for an activate/resize.
            try
            {
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_FRAMECHANGED | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, RDW_FRAME | RDW_INVALIDATE);
            }
            catch
            {
                // cosmetic only
            }
            Invalidate(true);
        }

        private static int ToColorRef(Color c)
        {
            return c.R | (c.G << 8) | (c.B << 16);
        }

        /// <summary>
        /// Match a child control's native scrollbar to the current palette. Dark mode gets the
        /// uxtheme dark explorer parts; light mode gets the plain parts back, because a control
        /// that was themed dark once kept a black gutter on a white card after a theme switch.
        /// </summary>
        public static void ThemeScrollbars(Control c)
        {
            try
            {
                if (c == null || !c.IsHandleCreated) return;
                SetWindowTheme(c.Handle, ThemeManager.Current.Dark ? "DarkMode_Explorer" : "Explorer", null);
            }
            catch
            {
                // cosmetic only
            }
        }

        /// <summary>Kept for call sites that predate the palette-aware version.</summary>
        public static void DarkScrollbars(Control c)
        {
            ThemeScrollbars(c);
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        private const int SWP_NOSIZE = 0x0001;
        private const int SWP_NOMOVE = 0x0002;
        private const int SWP_NOZORDER = 0x0004;
        private const int SWP_NOACTIVATE = 0x0010;
        private const int SWP_FRAMECHANGED = 0x0020;
        private const int RDW_INVALIDATE = 0x0001;
        private const int RDW_FRAME = 0x0400;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, int flags);

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr rect, IntPtr region, int flags);
    }

    internal enum ButtonKind { Primary, Secondary, Ghost, Danger }

    /// <summary>
    /// Flat rounded button, drawn entirely by us so it can follow the palette and carry a
    /// vector icon. Paints its own backdrop first: these controls live on cards, on the
    /// header and on the rail, and a stale background shows up as grey boxes after a theme
    /// switch otherwise.
    /// </summary>
    internal sealed class ActionButton : Control
    {
        private ButtonKind _kind = ButtonKind.Secondary;
        private bool _hover;
        private bool _pressed;
        private string _glyph;
        private string _icon;
        private bool _small;

        public ActionButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = 34;
            Cursor = Cursors.Hand;
            Font = UiFont.Button;
        }

        public ButtonKind Kind
        {
            get { return _kind; }
            set { _kind = value; Invalidate(); }
        }

        /// <summary>Vector icon name from <see cref="Icons"/>; takes priority over <see cref="Glyph"/>.</summary>
        public string Icon
        {
            get { return _icon; }
            set { _icon = value; Invalidate(); }
        }

        /// <summary>Legacy text glyph, kept for dialogs that pass one explicitly.</summary>
        public string Glyph
        {
            get { return _glyph; }
            set { _glyph = value; Invalidate(); }
        }

        /// <summary>Compact variant: 28px tall, small font, used for inline row actions.</summary>
        public bool Small
        {
            get { return _small; }
            set { _small = value; Font = value ? UiFont.SmallStrong : UiFont.Button; Height = value ? 28 : 34; Invalidate(); }
        }

        public SurfaceLayer Backdrop { get; set; }

        public int PreferredWidth
        {
            get
            {
                var text = TextRenderer.MeasureText(Text ?? "", _small ? UiFont.SmallStrong : Font);
                int w = text.Width + (_small ? 24 : 30);
                if (!string.IsNullOrEmpty(_icon) || !string.IsNullOrEmpty(_glyph)) w += _small ? 18 : 20;
                return Math.Max(_small ? 64 : 84, w);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;

            g.Clear(Surfaces.ColorOf(Backdrop));

            int radius = _small ? 8 : 9;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            bool enabled = Enabled;

            Color fill, border, text;
            bool showBorder = false;
            switch (_kind)
            {
                case ButtonKind.Primary:
                    fill = _hover ? ThemeManager.Mix(p.Accent, p.Dark ? Color.White : Color.Black, 0.08) : p.Accent;
                    border = fill;
                    text = p.AccentInk;
                    break;
                case ButtonKind.Danger:
                    fill = _hover ? ThemeManager.Alpha(p.Danger, p.Dark ? 42 : 26) : p.Surface;
                    border = ThemeManager.Alpha(p.Danger, p.Dark ? 110 : 80);
                    text = p.Danger;
                    showBorder = true;
                    break;
                case ButtonKind.Ghost:
                    fill = _hover ? p.SurfaceHover : Surfaces.ColorOf(Backdrop);
                    border = Color.Transparent;
                    // Full-strength text: a muted ghost reads as disabled next to a bordered
                    // secondary, and the toolbar rows are full of them.
                    text = p.Text;
                    break;
                default:
                    fill = _hover ? p.SurfaceHover : p.Surface;
                    border = _hover ? p.BorderStrong : p.Border;
                    text = p.Text;
                    showBorder = true;
                    break;
            }

            if (_pressed && enabled) fill = ThemeManager.Mix(fill, Color.Black, 0.1);

            // A disabled primary used to keep its full accent fill and read as clickable; the
            // whole shape goes flat instead, so "无失效可清理" cannot be mistaken for a button
            // that will do something.
            if (!enabled)
            {
                fill = p.Dark ? ThemeManager.Alpha(p.Text, 14) : ThemeManager.Alpha(p.TextDim, 20);
                border = ThemeManager.Alpha(p.Border, 150);
                showBorder = true;
            }

            if (_kind != ButtonKind.Ghost || _hover || !enabled) Draw.FillRound(g, r, radius, fill);
            if (showBorder) Draw.StrokeRound(g, r, radius, border);

            if (Focused && enabled) Draw.StrokeRound(g, r, radius, ThemeManager.Alpha(p.Accent, 150));

            var textColor = enabled ? text : ThemeManager.Alpha(p.TextDim, 120);
            int iconSize = _small ? 14 : 16;
            int pad = _small ? 10 : 13;
            int offset = pad;
            bool hasIcon = !string.IsNullOrEmpty(_icon) || !string.IsNullOrEmpty(_glyph);

            if (hasIcon)
            {
                var box = new Rectangle(offset, (Height - iconSize) / 2, iconSize, iconSize);
                if (!string.IsNullOrEmpty(_icon)) Icons.Draw(g, _icon, box, textColor, _small ? 1.5f : 1.7f);
                else Draw.Text(g, _glyph, UiFont.Get(_small ? 9f : 9.5f), textColor,
                    new Rectangle(offset - 2, 0, iconSize + 4, Height));
                offset += iconSize + (_small ? 6 : 7);
            }

            var tb = new Rectangle(offset, 0, Math.Max(0, Width - offset - pad + 2), Height);
            Draw.Text(g, Text, _small ? UiFont.SmallStrong : Font, textColor, tb,
                TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>Square icon-only button (refresh, menu, open, ...).</summary>
    internal sealed class GlyphButton : Control
    {
        private bool _hover;
        private bool _pressed;
        private string _glyph = "?";
        private string _icon = Icons.Dots;
        private int _iconSize = 17;

        public GlyphButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Size = new Size(34, 34);
            Cursor = Cursors.Hand;
        }

        /// <summary>Vector icon; replaces the text glyph entirely when set.</summary>
        public string Icon
        {
            get { return _icon; }
            set { _icon = value; Invalidate(); }
        }

        public string Glyph
        {
            get { return _glyph; }
            set { _glyph = value; _icon = null; Invalidate(); }
        }

        public int IconSize
        {
            get { return _iconSize; }
            set { _iconSize = value; Invalidate(); }
        }

        public SurfaceLayer Backdrop { get; set; }

        public string Tip { get; set; }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;

            g.Clear(Surfaces.ColorOf(Backdrop));
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color fill = _hover ? p.SurfaceHover : Surfaces.ColorOf(Backdrop);
            if (_pressed) fill = ThemeManager.Mix(fill, Color.Black, 0.1);
            Draw.FillRound(g, r, 9, fill);

            if (!string.IsNullOrEmpty(_icon))
            {
                Icons.Draw(g, _icon, new Rectangle((Width - _iconSize) / 2, (Height - _iconSize) / 2, _iconSize, _iconSize),
                    _hover ? p.Text : p.TextMuted);
            }
            else
            {
                Draw.Text(g, _glyph, UiFont.Get(11f), _hover ? p.Text : p.TextMuted,
                    new Rectangle(0, 0, Width, Height), TextFormatFlags.HorizontalCenter);
            }
        }
    }

    /// <summary>iOS-style switch. Click anywhere on it to toggle; the knob slides.</summary>
    internal sealed class ToggleSwitch : Control
    {
        private bool _checked;
        private bool _hover;
        private float _pos;
        private readonly Timer _anim = new Timer();

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Size = new Size(42, 24);
            Cursor = Cursors.Hand;
            _anim.Interval = 16;
            _anim.Tick += (s, e) =>
            {
                float target = _checked ? 1f : 0f;
                float delta = target - _pos;
                if (Math.Abs(delta) < 0.02f) { _pos = target; _anim.Stop(); }
                else _pos += delta * 0.35f;
                Invalidate();
            };
        }

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                StartAnim();
                var h = CheckedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        public SurfaceLayer Backdrop { get; set; }

        private void StartAnim()
        {
            if (!_anim.Enabled) _anim.Start();
            Invalidate();
        }

        protected override void OnClick(EventArgs e)
        {
            Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _pos = _checked ? 1f : 0f;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;

            g.Clear(Surfaces.ColorOf(Backdrop));

            var track = new Rectangle(1, 3, Width - 2, Height - 6);
            var on = ThemeManager.Mix(
                _hover ? p.BorderStrong : ThemeManager.Mix(p.Surface, p.BorderStrong, 0.6),
                _hover ? ThemeManager.Mix(p.Accent, Color.White, 0.1) : p.Accent, _pos);
            var off = _hover ? p.BorderStrong : ThemeManager.Mix(p.Surface, p.BorderStrong, 0.6);
            Draw.FillRound(g, track, track.Height / 2, _pos <= 0.001f ? off : on);

            int knob = track.Height - 4;
            int traveller = Math.Max(0, (track.Width - knob - 4));
            int x = track.X + 2 + (int)Math.Round(traveller * _pos);
            var knobColor = _pos > 0.5f ? Color.White : (p.Dark ? Color.FromArgb(198, 206, 220) : Color.White);
            using (var brush = new SolidBrush(knobColor))
                g.FillEllipse(brush, x, track.Y + 2, knob, knob);
            if (_pos < 0.5f && !p.Dark)
            {
                using (var pen = new Pen(ThemeManager.Mix(off, Color.Black, 0.12)))
                    g.DrawEllipse(pen, x, track.Y + 2, knob - 1, knob - 1);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _anim.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Pill segmented control: a compact replacement for a combo box.</summary>
    internal sealed class Segmented : Control
    {
        private readonly System.Collections.Generic.List<string> _options = new System.Collections.Generic.List<string>();
        private int _selected;
        private int _hover = -1;
        private readonly System.Collections.Generic.List<Rectangle> _bounds = new System.Collections.Generic.List<Rectangle>();

        public Segmented()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = 32;
            Cursor = Cursors.Hand;
        }

        public event EventHandler SelectionChanged;

        public SurfaceLayer Backdrop { get; set; }

        public int SelectedIndex
        {
            get { return _selected; }
            set
            {
                var v = Math.Max(0, Math.Min(_options.Count - 1, value));
                if (v == _selected) return;
                _selected = v;
                Invalidate();
                var h = SelectionChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        public void SetOptions(params string[] options)
        {
            _options.Clear();
            _options.AddRange(options);
            _selected = Math.Min(_selected, Math.Max(0, _options.Count - 1));
            Measure();
            Invalidate();
        }

        private void Measure()
        {
            int total = 10;
            foreach (var o in _options)
            {
                int w = TextRenderer.MeasureText(o, UiFont.SmallStrong).Width + 24;
                total += Math.Max(52, w);
            }
            Width = total;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutSegments();
        }

        private void LayoutSegments()
        {
            _bounds.Clear();
            if (_options.Count == 0) return;
            int gap = 4;
            int pad = 4;
            int available = Width - pad * 2;
            int each = (available - gap * (_options.Count - 1)) / Math.Max(1, _options.Count);
            int x = pad;
            for (int i = 0; i < _options.Count; i++)
            {
                int w = i == _options.Count - 1 ? Width - pad - x : each;
                _bounds.Add(new Rectangle(x, 4, w, Height - 8));
                x += w + gap;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = HitTest(e.Location);
            if (idx != _hover) { _hover = idx; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int idx = HitTest(e.Location);
            if (idx >= 0) SelectedIndex = idx;
        }

        private int HitTest(Point p)
        {
            for (int i = 0; i < _bounds.Count; i++)
                if (_bounds[i].Contains(p)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;

            g.Clear(Surfaces.ColorOf(Backdrop));
            if (_bounds.Count != _options.Count) LayoutSegments();
            Draw.FillRound(g, new Rectangle(0, 0, Width, Height), 10, p.ChipBg);

            for (int i = 0; i < _options.Count; i++)
            {
                var r = _bounds[i];
                bool sel = i == _selected;
                if (sel) Draw.FillRound(g, r, 7, p.Accent);
                else if (i == _hover) Draw.FillRound(g, r, 7, p.SurfaceHover);

                var color = sel ? p.AccentInk : (_hover == i ? p.Text : p.TextMuted);
                Draw.Text(g, _options[i], UiFont.SmallStrong, color, r, TextFormatFlags.HorizontalCenter);
            }
        }
    }

    /// <summary>Search field: rounded surface, hand-drawn magnifier, a real TextBox inside.</summary>
    internal sealed class SearchBox : Control
    {
        private readonly TextBox _edit = new TextBox();
        private bool _focused;
        private bool _overClear;

        public SearchBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = 34;

            _edit.BorderStyle = BorderStyle.None;
            _edit.BackColor = ThemeManager.Current.Surface;
            _edit.ForeColor = ThemeManager.Current.Text;
            _edit.Font = UiFont.Body;
            _edit.AutoSize = false;
            Controls.Add(_edit);
            _edit.TextChanged += (s, e) => { Invalidate(); RaiseTextChanged(); };
            _edit.GotFocus += (s, e) => { _focused = true; Invalidate(); };
            _edit.LostFocus += (s, e) => { _focused = false; Invalidate(); };
        }

        public new event EventHandler TextChanged;

        public SurfaceLayer Backdrop { get; set; }

        private void RaiseTextChanged()
        {
            var h = TextChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        public override string Text
        {
            get { return _edit.Text; }
            set { _edit.Text = value; }
        }

        private string _placeholder;
        public string Placeholder
        {
            get { return _placeholder; }
            set
            {
                _placeholder = value;
                SendMessage(_edit.Handle, 0x1501, (IntPtr)1, value ?? "");
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private Rectangle ClearRect
        {
            get { return new Rectangle(Width - 30, (Height - 22) / 2, 22, 22); }
        }

        private bool HasText { get { return _edit.TextLength > 0; } }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            _edit.SetBounds(38, (Height - _edit.PreferredHeight) / 2 + 1,
                Math.Max(10, Width - (HasText ? 66 : 50)), _edit.PreferredHeight);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool over = HasText && ClearRect.Contains(e.Location);
            if (over != _overClear) { _overClear = over; Cursor = over ? Cursors.Hand : Cursors.IBeam; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (HasText && ClearRect.Contains(e.Location))
            {
                _edit.Text = "";
                _edit.Focus();
                return;
            }
            _edit.Focus();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;

            g.Clear(Surfaces.ColorOf(Backdrop));
            _edit.BackColor = p.Surface;
            _edit.ForeColor = p.Text;

            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Draw.FillRound(g, r, 10, p.Surface);
            Draw.StrokeRound(g, r, 10, _focused ? ThemeManager.Alpha(p.Accent, 170) : p.Border);

            Icons.Draw(g, Icons.Search, new Rectangle(13, (Height - 15) / 2, 15, 15),
                _focused ? p.Accent : p.TextDim, 1.6f);

            if (HasText)
            {
                var c = ClearRect;
                if (_overClear) Draw.FillRound(g, c, 6, p.SurfaceHover);
                Icons.Draw(g, Icons.Close, new Rectangle(c.X + 4, c.Y + 4, 14, 14), p.TextDim, 1.6f);
            }
        }

        public void FocusInput()
        {
            _edit.Focus();
        }
    }

    /// <summary>Loads .ico / .exe / icon-index paths into small cached bitmaps.</summary>
    internal static class IconCache
    {
        private static readonly System.Collections.Generic.Dictionary<string, Image> Cache =
            new System.Collections.Generic.Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

        // A long-lived process can otherwise accumulate one entry per icon path, size and
        // letter tile. The working set is a few dozen icons; 512 is a safety net, not a cache
        // size target.
        private const int MaxEntries = 512;

        /// <summary>Drops decoded icons so a changed/regenerated .ico is picked up again.</summary>
        public static void Clear()
        {
            foreach (var image in Cache.Values)
            {
                try { if (image != null) image.Dispose(); }
                catch { }
            }
            Cache.Clear();
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, uint count);

        public static Image Get(string path, int size)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var key = path + "|" + size;
            Image cached;
            if (Cache.TryGetValue(key, out cached)) return cached;

            Image img = null;
            try
            {
                string file = path;
                int index = -1;
                int comma = path.LastIndexOf(',');
                if (comma > 0)
                {
                    int parsed;
                    if (int.TryParse(path.Substring(comma + 1).Trim(), out parsed))
                    {
                        file = Environment.ExpandEnvironmentVariables(path.Substring(0, comma).Trim());
                        index = parsed;
                    }
                }
                file = Environment.ExpandEnvironmentVariables(file);
                if (!File.Exists(file)) return null;

                if (index >= 0)
                {
                    img = LoadIndexed(file, index, size);
                }
                else if (file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                {
                    img = LoadIco(file, size);
                }
                else
                {
                    using (var ico = Icon.ExtractAssociatedIcon(file))
                    {
                        if (ico != null) img = ico.ToBitmap();
                    }
                }
            }
            catch
            {
                img = null;
            }

            // Do not cache a miss: a file that does not exist yet must become visible after
            // the next reload instead of pinning the fallback for the whole session.
            if (img != null)
            {
                if (Cache.Count >= MaxEntries) Clear();
                Cache[key] = img;
            }
            return img;
        }

        /// <summary>
        /// Icons whose frames are PNG-compressed (what System.Drawing based generators emit)
        /// come out as noise through Icon.ToBitmap on .NET Framework, so the frame is decoded
        /// straight from the ICO directory instead.
        /// </summary>
        private static Image LoadIco(string file, int size)
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); }
            catch { return null; }
            if (bytes.Length < 6) return null;

            int count = BitConverter.ToUInt16(bytes, 4);
            int bestOffset = -1, bestLength = 0;
            int bestDiff = int.MaxValue;
            for (int i = 0; i < count; i++)
            {
                int e = 6 + i * 16;
                if (e + 16 > bytes.Length) break;
                int w = bytes[e];
                if (w == 0) w = 256;
                int len = (int)BitConverter.ToUInt32(bytes, e + 8);
                int off = (int)BitConverter.ToUInt32(bytes, e + 12);
                if (len <= 0 || off < 0 || off + len > bytes.Length) continue;

                // prefer the smallest frame that is at least as large as requested
                int diff = w >= size ? w - size : 1000 + (size - w);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    bestOffset = off;
                    bestLength = len;
                }
            }
            if (bestOffset < 0) return null;

            bool isPng = bytes[bestOffset] == 0x89 && bestOffset + 1 < bytes.Length && bytes[bestOffset + 1] == 0x50;
            if (!isPng)
            {
                try
                {
                    using (var ico = new Icon(file, new Size(size, size)))
                        return ico.ToBitmap();
                }
                catch
                {
                    return null;
                }
            }

            try
            {
                using (var ms = new MemoryStream(bytes, bestOffset, bestLength, false))
                using (var raw = Image.FromStream(ms))
                {
                    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(raw, new Rectangle(0, 0, size, size));
                    }
                    return bmp;
                }
            }
            catch
            {
                return null;
            }
        }

        private static Image LoadIndexed(string file, int index, int size)
        {
            try
            {
                var large = new IntPtr[1];
                var small = new IntPtr[1];
                uint n = ExtractIconEx(file, index, large, small, 1);
                IntPtr h = n > 0 ? (size > 24 ? large[0] : small[0]) : IntPtr.Zero;
                if (h == IntPtr.Zero) h = large[0] != IntPtr.Zero ? large[0] : small[0];
                if (h == IntPtr.Zero) return null;
                using (var ico = Icon.FromHandle(h))
                {
                    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawIcon(ico, new Rectangle(0, 0, size, size));
                    }
                    return bmp;
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Path of the app icon shipped next to the exe (copied by build.ps1).</summary>
        public static string HubIconPath
        {
            get
            {
                var local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hub.ico");
                if (File.Exists(local)) return local;
                var up = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "assets", "hub.ico");
                return File.Exists(up) ? Path.GetFullPath(up) : local;
            }
        }

        /// <summary>Win32 icon handle for the form/tray. Built from the decoded frame because
        /// Icon.ExtractAssociatedIcon mangles PNG-compressed frames on .NET Framework.</summary>
        public static Icon LoadIcon(string path, int size)
        {
            var img = Get(path, size) as Bitmap;
            if (img != null)
            {
                try { return Icon.FromHandle(img.GetHicon()); }
                catch { }
            }
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application; }
            catch { return SystemIcons.Application; }
        }

        /// <summary>Rounded letter tile, used when a manifest has no icon.</summary>
        public static Image LetterTile(string text, int size, Color accent)
        {
            var key = "tile|" + (text ?? "") + "|" + size + "|" + accent.ToArgb();
            Image cached;
            if (Cache.TryGetValue(key, out cached)) return cached;

            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                var r = new Rectangle(0, 0, size - 1, size - 1);
                using (var path = Draw.Round(r, Math.Max(6, size / 4)))
                using (var brush = new LinearGradientBrush(r, ThemeManager.Mix(accent, Color.White, 0.15), accent, 45f))
                    g.FillPath(brush, path);

                var ch = string.IsNullOrEmpty(text) ? "?" : text.Substring(0, 1).ToUpperInvariant();
                using (var f = new Font(UiFont.FamilyName, size * 0.42f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(ch, f, Brushes.White, new RectangleF(0, 0, size, size), sf);
            }
            if (Cache.Count >= MaxEntries) Clear();
            Cache[key] = bmp;
            return bmp;
        }
    }
}
