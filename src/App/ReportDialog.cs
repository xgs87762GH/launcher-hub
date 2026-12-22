using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace LauncherHub.App
{
    /// <summary>One footer button of a <see cref="ReportDialog"/>.</summary>
    internal sealed class ReportAction
    {
        public string Text;
        public ButtonKind Kind = ButtonKind.Secondary;
        public Action Click;
        public bool Enabled = true;
        /// <summary>Close the window after the click handler returns.</summary>
        public bool ClosesDialog;
    }

    /// <summary>
    /// Read-only report window: a title, one line of context, a scrolling monospace body on a
    /// rounded card, and a row of footer actions. Lint findings, scan results and the new-project
    /// help all use it, so they stay one visual family instead of three hand-built forms.
    /// </summary>
    internal sealed class ReportDialog : ModernForm
    {
        private const int Pad = 20;
        private const int HeaderHeight = 74;
        private const int FooterHeight = 64;

        private readonly RichTextBox _box = new RichTextBox();
        private readonly List<ActionButton> _buttons = new List<ActionButton>();
        private readonly List<ReportAction> _actions;
        private readonly string _title;
        private readonly string _subtitle;
        private readonly string _footerNote;

        public ReportDialog(string title, string subtitle, string body, params ReportAction[] actions)
        {
            _title = title ?? "";
            _subtitle = subtitle ?? "";
            _actions = new List<ReportAction>(actions ?? new ReportAction[0]);
            _footerNote = null;

            Text = _title;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            var fitted = ThemeManager.FitWindow(720, 520);
            ClientSize = fitted;
            MinimumSize = new Size(Math.Min(520, fitted.Width), Math.Min(360, fitted.Height));
            BackColor = ThemeManager.Current.Bg;

            _box.ReadOnly = true;
            _box.BorderStyle = BorderStyle.None;
            _box.BackColor = ThemeManager.Current.Surface;
            _box.ForeColor = ThemeManager.Current.Text;
            _box.Font = UiFont.Mono;
            _box.DetectUrls = false;
            _box.WordWrap = true;
            _box.ScrollBars = RichTextBoxScrollBars.Vertical;
            _box.Text = body ?? "";
            Controls.Add(_box);

            BuildFooter();
            LayoutChildren();
        }

        public RichTextBox Body { get { return _box; } }

        public void SetBody(string text)
        {
            _box.Text = text ?? "";
            _box.Select(0, 0);
            _box.SelectionLength = 0;
            _box.ScrollToCaret();
        }

        private void BuildFooter()
        {
            // Right-aligned like every other dialog; the default action sits closest to the
            // corner so the pointer travels the same direction it does in the rule editor.
            for (int i = _actions.Count - 1; i >= 0; i--)
            {
                var spec = _actions[i];
                var button = new ActionButton
                {
                    Text = spec.Text,
                    Kind = spec.Kind,
                    Height = 34,
                    Width = Math.Max(84, 0)
                };
                button.Width = button.PreferredWidth;
                button.Enabled = spec.Enabled;
                var click = spec.Click;
                bool closes = spec.ClosesDialog;
                button.Click += (s, e) =>
                {
                    if (click != null) click();
                    if (closes) Close();
                };
                Controls.Add(button);
                _buttons.Add(button);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutChildren();
        }

        private void LayoutChildren()
        {
            int w = ClientSize.Width;
            int h = ClientSize.Height;
            _box.SetBounds(Pad + 14, HeaderHeight + 14, Math.Max(40, w - Pad * 2 - 28), Math.Max(40, h - HeaderHeight - FooterHeight - 28));

            int x = w - Pad;
            for (int i = 0; i < _buttons.Count; i++)
            {
                var b = _buttons[i];
                x -= b.Width;
                b.SetBounds(x, h - FooterHeight + (FooterHeight - b.Height) / 2, b.Width, b.Height);
                x -= 8;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;
            using (var bg = new SolidBrush(p.Bg)) g.FillRectangle(bg, ClientRectangle);

            Draw.Text(g, _title, UiFont.Display, p.Text, new Rectangle(Pad, 14, ClientSize.Width - Pad * 2, 38));
            if (!string.IsNullOrEmpty(_subtitle))
                Draw.Text(g, _subtitle, UiFont.Small, p.TextMuted, new Rectangle(Pad, 44, ClientSize.Width - Pad * 2, 18));

            // Card behind the text box: the RichTextBox cannot draw rounded corners itself, so it
            // is inset by 14px inside a surface-coloured card and both use the same colour.
            var card = new Rectangle(Pad, HeaderHeight, Math.Max(40, ClientSize.Width - Pad * 2), Math.Max(40, ClientSize.Height - HeaderHeight - FooterHeight));
            Draw.FillRound(g, card, 14, p.Surface);
            Draw.StrokeRound(g, card, 14, p.Border);

            using (var pen = new Pen(ThemeManager.Alpha(p.Border, p.Dark ? 200 : 255)))
                g.DrawLine(pen, 0, ClientSize.Height - FooterHeight, ClientSize.Width, ClientSize.Height - FooterHeight);

            if (!string.IsNullOrEmpty(_footerNote))
                Draw.Text(g, _footerNote, UiFont.Small, p.TextDim, new Rectangle(Pad, ClientSize.Height - FooterHeight, 260, FooterHeight));
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyChrome();
            ModernForm.DarkScrollbars(_box);
            _box.Select(0, 0);
            _box.SelectionLength = 0;
            _box.ScrollToCaret();
        }
    }
}
