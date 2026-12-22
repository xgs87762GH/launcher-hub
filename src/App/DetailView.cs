using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.App
{
    /// <summary>
    /// Right-hand pane: identity, verbs, a facts card and a live log card. Everything on
    /// this pane is drawn on the page layer; only the log body and the verbs are real
    /// controls, so the visual hierarchy stays in one place instead of in many borders.
    /// </summary>
    internal sealed class DetailView : Panel
    {
        private AppRow _row;

        private readonly ActionButton _btnStart = new ActionButton();
        private readonly ActionButton _btnStop = new ActionButton();
        private readonly ActionButton _btnRestart = new ActionButton();
        private readonly ActionButton _btnEdit = new ActionButton();
        private readonly ActionButton _btnOpen = new ActionButton();
        private readonly ActionButton _btnLogDir = new ActionButton();
        private readonly ActionButton _btnReveal = new ActionButton();
        private readonly ActionButton _btnDeep = new ActionButton();
        private readonly ActionButton _btnLint = new ActionButton();
        private readonly ActionButton _btnRemove = new ActionButton();

        private readonly RichTextBox _log = new RichTextBox();
        private readonly ToggleSwitch _autoScroll = new ToggleSwitch();
        private readonly GlyphButton _btnClear = new GlyphButton();
        private readonly GlyphButton _btnOpenLog = new GlyphButton();

        private string _logPath;

        private Rectangle _factsRect;
        private Rectangle _logCard;
        private int _logHeaderY;
        private int _chipY;

        public event Action<string> CommandRequested;
        public event Action EditRequested;
        public event Action OpenHomeRequested;
        public event Action OpenLogDirRequested;
        public event Action RevealScriptRequested;
        public event Action DeepCheckRequested;
        public event Action LintRequested;
        public event Action RemoveRequested;

        public DetailView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = ThemeManager.Current.Bg;

            Primary(_btnStart, "启动", Icons.Play, "start");
            Primary(_btnStop, "停止", Icons.Stop, "stop");
            Primary(_btnRestart, "重启", Icons.Restart, "restart");
            _btnStart.Kind = ButtonKind.Primary;
            _btnStop.Kind = ButtonKind.Danger;
            _btnRestart.Kind = ButtonKind.Secondary;

            Secondary(_btnEdit, "编辑", Icons.Edit, "edit");
            Secondary(_btnOpen, "入口", Icons.External, "open");
            Secondary(_btnLogDir, "日志目录", Icons.Folder, "logdir");
            Secondary(_btnReveal, "定位脚本", Icons.Target, "reveal");
            Secondary(_btnDeep, "状态检测", Icons.Pulse, "deep");
            Secondary(_btnLint, "规范", Icons.CheckCircle, "lint");
            Secondary(_btnRemove, "移除", Icons.Trash, "remove");

            _log.BorderStyle = BorderStyle.None;
            _log.BackColor = ThemeManager.Current.LogBg;
            _log.ForeColor = ThemeManager.Current.LogText;
            _log.Font = UiFont.Mono;
            ModernForm.ThemeScrollbars(_log);
            _log.ReadOnly = true;
            _log.WordWrap = true;
            _log.DetectUrls = false;
            _log.ScrollBars = RichTextBoxScrollBars.Vertical;
            _log.ShortcutsEnabled = true;

            _autoScroll.Checked = true;

            _btnClear.Icon = Icons.Trash;
            _btnClear.Tip = "清空显示";
            _btnClear.Backdrop = SurfaceLayer.Page;
            _btnClear.Click += (s, e) => ClearLog();

            _btnOpenLog.Icon = Icons.Folder;
            _btnOpenLog.Tip = "打开日志目录";
            _btnOpenLog.Backdrop = SurfaceLayer.Page;
            _btnOpenLog.Click += (s, e) =>
            {
                var h = OpenLogDirRequested;
                if (h != null) h();
            };

            Controls.Add(_btnStart);
            Controls.Add(_btnStop);
            Controls.Add(_btnRestart);
            Controls.Add(_btnEdit);
            Controls.Add(_btnOpen);
            Controls.Add(_btnLogDir);
            Controls.Add(_btnReveal);
            Controls.Add(_btnDeep);
            Controls.Add(_btnLint);
            Controls.Add(_btnRemove);
            Controls.Add(_log);
            Controls.Add(_autoScroll);
            Controls.Add(_btnClear);
            Controls.Add(_btnOpenLog);

            Visible = false;
        }

        private void Primary(ActionButton b, string text, string icon, string command)
        {
            b.Text = text;
            b.Icon = icon;
            b.Height = 36;
            b.Backdrop = SurfaceLayer.Page;
            b.Click += (s, e) => Dispatch(command);
        }

        private void Secondary(ActionButton b, string text, string icon, string command)
        {
            b.Text = text;
            b.Icon = icon;
            b.Small = true;
            b.Kind = ButtonKind.Ghost;
            b.Backdrop = SurfaceLayer.Page;
            b.Click += (s, e) => Dispatch(command);
        }

        private void Dispatch(string command)
        {
            switch (command)
            {
                case "edit":
                    var eh = EditRequested;
                    if (eh != null) eh();
                    break;
                case "open":
                    var oh = OpenHomeRequested;
                    if (oh != null) oh();
                    break;
                case "logdir":
                    var lh = OpenLogDirRequested;
                    if (lh != null) lh();
                    break;
                case "reveal":
                    var rh = RevealScriptRequested;
                    if (rh != null) rh();
                    break;
                case "deep":
                    var dh = DeepCheckRequested;
                    if (dh != null) dh();
                    break;
                case "lint":
                    var lintHandler = LintRequested;
                    if (lintHandler != null) lintHandler();
                    break;
                case "remove":
                    var removeHandler = RemoveRequested;
                    if (removeHandler != null) removeHandler();
                    break;
                default:
                    var ch = CommandRequested;
                    if (ch != null) ch(command);
                    break;
            }
        }

        public bool AutoScrollLog { get { return _autoScroll.Checked; } }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            var handle = _log.Handle; // force creation before theming
            ModernForm.ThemeScrollbars(_log);
        }

        public void Bind(AppRow row, bool resetLog = true)
        {
            _row = row;
            Visible = row != null;
            if (resetLog)
            {
                _logPath = null;
                ClearLog();
            }
            if (row == null) return;

            var app = row.App;
            bool ready = app != null && (row.Load == null || !row.Load.Fatal);
            _btnStart.Enabled = ready && app != null && !string.IsNullOrEmpty(app.Run.Start);
            _btnStop.Enabled = ready && CanStop(app);
            _btnRestart.Enabled = ready && app != null &&
                (!string.IsNullOrEmpty(app.Run.Restart) || !string.IsNullOrEmpty(app.Run.Stop));
            _btnEdit.Enabled = app != null;
            _btnOpen.Enabled = app != null && !string.IsNullOrEmpty(app.HomeUrl);
            _btnLogDir.Enabled = app != null && !string.IsNullOrEmpty(app.Run.Log);
            _btnReveal.Enabled = ready && app != null;
            _btnDeep.Enabled = ready && app != null && !string.IsNullOrEmpty(app.Run.Status);
            _btnLint.Enabled = app != null;
            _btnRemove.Enabled = ready && app != null;

            PerformLayout();
            Invalidate();
        }

        public void UpdateState()
        {
            if (_row == null) return;
            var app = _row.App;
            bool busy = _row.Busy;
            var fatal = _row.Load != null && _row.Load.Fatal;
            if (!fatal)
            {
                _btnStart.Enabled = !busy && app != null && !string.IsNullOrEmpty(app.Run.Start);
                _btnStop.Enabled = !busy && CanStop(app);
                _btnRestart.Enabled = !busy && app != null &&
                    (!string.IsNullOrEmpty(app.Run.Restart) || !string.IsNullOrEmpty(app.Run.Stop));
                _btnDeep.Enabled = !busy && app != null && !string.IsNullOrEmpty(app.Run.Status);
            }
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            PerformLayout();
        }

        // ------------------------------------------------------------------ layout

        private const int Pad = 26;

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            if (Width <= 40 || Height <= 40) return;

            int pad = Pad;
            int available = Math.Max(120, Width - pad * 2);

            // verbs: three primary actions, then a row of small secondary actions
            int y = 84;
            int x = pad;
            // Keep the three primary verbs inside a narrow detail pane: shrink them
            // together rather than letting the last one run under the pane edge.
            int startW = 104, stopW = 96, restartW = 104;
            if (startW + stopW + restartW + 20 > available)
            {
                int each = Math.Max(48, (available - 20) / 3);
                startW = stopW = restartW = each;
            }
            _btnStart.SetBounds(x, y, startW, 36); x += startW + 10;
            _btnStop.SetBounds(x, y, stopW, 36); x += stopW + 10;
            _btnRestart.SetBounds(x, y, Math.Min(restartW, Math.Max(48, Width - pad - x)), 36);

            y += 46;
            int sx = pad;
            var secondary = new[] { _btnEdit, _btnOpen, _btnLogDir, _btnReveal, _btnDeep, _btnLint, _btnRemove };
            foreach (var b in secondary)
            {
                int w = b.PreferredWidth;
                if (sx > pad && sx + w > pad + available)
                {
                    sx = pad;
                    y += 32;
                }
                b.SetBounds(sx, y, w, 28);
                sx += w + 4;
            }

            int factsTop = y + 28 + 20;
            int chipLines = Math.Max(1, PaintChips(null, 0, 0, available - 34));
            int factsHeight = 16 + 18 + 10 + chipLines * ChipHeight + (chipLines - 1) * ChipLineGap + 16;

            _factsRect = new Rectangle(pad, factsTop, available, factsHeight);
            _chipY = _factsRect.Y + 16 + 18 + 10;

            int logTop = _factsRect.Bottom + 18;
            int logHeight = Height - logTop - pad;
            if (logHeight < 96) logHeight = Math.Max(96, Height - logTop - 8);
            _logCard = new Rectangle(pad, logTop, available, logHeight);
            _logHeaderY = _logCard.Y + 10;

            var body = new Rectangle(_logCard.X + 8, _logCard.Y + 38, _logCard.Width - 16, _logCard.Height - 46);
            _log.SetBounds(body.X + 8, body.Y + 8, Math.Max(40, body.Width - 16), Math.Max(30, body.Height - 16));

            int rightEdge = _logCard.Right - 12;
            _btnOpenLog.SetBounds(rightEdge - 28, _logHeaderY + 1, 28, 28);
            _btnClear.SetBounds(rightEdge - 60, _logHeaderY + 1, 28, 28);
            _autoScroll.SetBounds(rightEdge - 108, _logHeaderY + 3, 42, 24);

            Invalidate();
        }

        // ------------------------------------------------------------------- paint

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;
            g.Clear(p.Bg);

            if (_row == null || _row.App == null)
            {
                PaintEmpty(g, p);
                return;
            }

            var app = _row.App;
            PaintIdentity(g, p, app);
            PaintFactsCard(g, p);
            PaintLogCard(g, p);
        }

        private void PaintEmpty(Graphics g, Palette p)
        {
            int cy = Math.Max(80, Height / 3);
            Draw.FillRound(g, new Rectangle(Width / 2 - 28, cy - 28, 56, 56), 18, p.ChipBg);
            Icons.Draw(g, Icons.Apps, new Rectangle(Width / 2 - 12, cy - 12, 24, 24), p.TextDim, 1.6f);
            Draw.TextCenter(g, "选择一个项目", UiFont.BodyStrong, p.TextMuted,
                new Rectangle(20, cy + 40, Width - 40, 22));
            Draw.TextCenter(g, "左侧列表里点一下，这里会显示状态与日志", UiFont.Small, p.TextDim,
                new Rectangle(20, cy + 62, Width - 40, 20));
        }

        private void PaintIdentity(Graphics g, Palette p, AppManifest app)
        {
            int pad = Pad;
            int iconSize = 46;
            var iconRect = new Rectangle(pad, 20, iconSize, iconSize);

            Image img = null;
            if (!string.IsNullOrEmpty(app.Icon))
                img = IconCache.Get(PathUtil.Resolve(app.Icon, app.JsonPath), iconSize);
            if (img != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(img, iconRect);
            }
            else
            {
                g.DrawImage(IconCache.LetterTile(app.DisplayName, iconSize, p.Accent), iconRect);
            }

            var state = _row.State;
            var color = _row.Load != null && _row.Load.Fatal
                ? p.Danger
                : (_row.Busy ? p.Info : ThemeManager.StatusColor(state));
            string label = _row.Busy ? "执行中" : Display.StateLabel(state);
            if (_row.Load != null && _row.Load.Fatal) label = "配置错误";

            int pillWidth = Math.Min(120, Draw.MeasureWidth(label, UiFont.SmallStrong) + 30);
            var pill = new Rectangle(Width - pad - pillWidth, 30, pillWidth, 26);
            Draw.FillRound(g, pill, 13, ThemeManager.Alpha(color, p.Dark ? 32 : 24));
            Draw.StrokeRound(g, pill, 13, ThemeManager.Alpha(color, p.Dark ? 70 : 40));
            if (state == AppState.Running && !_row.Busy)
                Draw.LiveDot(g, pill.X + 14, pill.Y + 13, 7, color, p.Dark ? 70 : 40);
            else
                Draw.Dot(g, pill.X + 14, pill.Y + 13, 7, color);
            Draw.Text(g, label, UiFont.SmallStrong, color,
                new Rectangle(pill.X + 23, pill.Y, pill.Width - 27, pill.Height));

            int nameX = iconRect.Right + 14;
            int nameWidth = Math.Max(60, pill.X - nameX - 16);
            Draw.TextEllipsis(g, app.DisplayName, UiFont.H1, p.Text,
                new Rectangle(nameX, 20, nameWidth, 26));

            var sub = string.IsNullOrEmpty(app.Description) ? app.Group : app.Description;
            if (!string.IsNullOrEmpty(app.Group)) sub = app.Group + "  ·  " + sub;
            Draw.TextEllipsis(g, sub, UiFont.Small, p.TextMuted,
                new Rectangle(nameX, 48, Math.Max(60, Width - nameX - pad), 18));
        }

        private void PaintFactsCard(Graphics g, Palette p)
        {
            if (_factsRect.Height <= 0) return;
            Draw.FillRound(g, _factsRect, 14, p.Surface);
            Draw.StrokeRound(g, _factsRect, 14, p.Border);

            Draw.Text(g, "运行信息", UiFont.SmallStrong, p.TextDim,
                new Rectangle(_factsRect.X + 16, _factsRect.Y + 14, 200, 18));

            PaintChips(g, _factsRect.X + 16, _chipY, _factsRect.Width - 32);
        }

        private void PaintLogCard(Graphics g, Palette p)
        {
            if (_logCard.Height <= 0) return;
            Draw.FillRound(g, _logCard, 14, p.Surface);
            Draw.StrokeRound(g, _logCard, 14, p.Border);

            var titleRect = new Rectangle(_logCard.X + 14, _logHeaderY, Math.Max(60, _logCard.Width - 200), 28);
            var title = string.IsNullOrEmpty(_logPath) ? "实时日志" : "实时日志  ·  " + Shorten(_logPath);
            Draw.TextEllipsis(g, title, UiFont.SmallStrong, p.TextMuted, titleRect);

            Draw.TextEnd(g, "跟随", UiFont.Tiny, p.TextDim,
                new Rectangle(_autoScroll.Left - 34, _logHeaderY, 32, 28));

            // the log body sits inset inside the card so its square corners never show
            var body = new Rectangle(_logCard.X + 8, _logCard.Y + 38, _logCard.Width - 16, _logCard.Height - 46);
            Draw.FillRound(g, body, 10, p.LogBg);
            Draw.StrokeRound(g, body, 10, ThemeManager.Alpha(p.Border, p.Dark ? 200 : 255));
        }

        private const int ChipHeight = 26;
        private const int ChipGap = 8;
        private const int ChipLineGap = 6;

        /// <summary>One at-a-glance fact: a dim key and a value that may be colour coded.</summary>
        private sealed class ChipInfo
        {
            public string Key;
            public string Value;
            public Color? Color;
        }

        private List<ChipInfo> BuildChips()
        {
            var p = ThemeManager.Current;
            var app = _row != null ? _row.App : null;
            var chips = new List<ChipInfo>();
            if (app == null) return chips;

            if (_row.Probe != null)
            {
                var ports = new List<string>();
                foreach (var port in app.AllPorts()) ports.Add(port.ToString());
                if (ports.Count > 0) chips.Add(new ChipInfo { Key = "端口", Value = string.Join(",", ports.ToArray()) });
                if (_row.Probe.Pid.HasValue)
                    chips.Add(new ChipInfo { Key = "PID", Value = _row.Probe.Pid.Value.ToString() });
                if (!string.IsNullOrEmpty(_row.Probe.ProcessName))
                    chips.Add(new ChipInfo { Key = "进程", Value = _row.Probe.ProcessName });
                chips.Add(new ChipInfo { Key = "耗时", Value = (int)_row.Probe.ElapsedMs + " ms" });
            }
            if (!string.IsNullOrEmpty(_row.LastRunText))
            {
                chips.Add(new ChipInfo
                {
                    Key = "上次",
                    Value = _row.LastRunText,
                    Color = _row.LastRunFailed ? p.Danger : p.Success
                });
            }
            if (app.DependsOn.Count > 0)
                chips.Add(new ChipInfo { Key = "依赖", Value = app.DependsOnText, Color = p.Info });

            chips.Add(new ChipInfo { Key = "类型", Value = ProfileLabel(app.EffectiveProfile) });
            var lintText = _row.LintErrors > 0 ? _row.LintErrors + " 错误"
                         : _row.LintWarns > 0 ? _row.LintWarns + " 提示" : "通过";
            chips.Add(new ChipInfo
            {
                Key = "规范",
                Value = lintText,
                Color = _row.LintErrors > 0 ? p.Danger
                      : _row.LintWarns > 0 ? ThemeManager.StatusColor(AppState.Degraded) : p.Success
            });
            return chips;
        }

        private static int ChipWidth(ChipInfo chip)
        {
            return Draw.MeasureWidth(chip.Key, UiFont.Tiny) + Draw.MeasureWidth(chip.Value, UiFont.SmallStrong) + 24;
        }

        /// <summary>
        /// Flows the chips into as many lines as the pane needs and returns the line count.
        /// Passing a null surface measures only, which is how the log card stays below them.
        /// </summary>
        private int PaintChips(Graphics g, int x0, int y0, int maxWidth)
        {
            var chips = BuildChips();
            if (chips.Count == 0) return 0;
            if (maxWidth < 80) maxWidth = 80;

            var p = ThemeManager.Current;
            int x = x0, y = y0, lines = 1;
            foreach (var chip in chips)
            {
                int w = ChipWidth(chip);
                if (x > x0 && x + w > x0 + maxWidth)
                {
                    x = x0;
                    y += ChipHeight + ChipLineGap;
                    lines++;
                }
                if (g != null)
                {
                    var r = new Rectangle(x, y, w, ChipHeight);
                    Draw.FillRound(g, r, 8, p.ChipBg);
                    Draw.StrokeRound(g, r, 8, ThemeManager.Alpha(p.BorderStrong, p.Dark ? 70 : 120));
                    int keyWidth = Draw.MeasureWidth(chip.Key, UiFont.Tiny);
                    Draw.Text(g, chip.Key, UiFont.Tiny, p.TextDim,
                        new Rectangle(r.X + 10, r.Y, keyWidth + 2, r.Height));
                    Draw.Text(g, chip.Value, UiFont.SmallStrong, chip.Color ?? p.TextMuted,
                        new Rectangle(r.X + 12 + keyWidth, r.Y, r.Width - 14 - keyWidth, r.Height));
                }
                x += w + ChipGap;
            }
            return lines;
        }

        private static bool CanStop(AppManifest app)
        {
            if (app == null) return false;
            if (!string.IsNullOrEmpty(app.Run.Stop)) return true;
            // process profile: ProcessRunner stops it by name + workingDirectory
            return app.EffectiveProfile == AppManifest.ProfileProcess && app.ExpectProcess.Count > 0;
        }

        private static string ProfileLabel(string profile)
        {
            if (profile == AppManifest.ProfileService) return "服务";
            if (profile == AppManifest.ProfileProcess) return "进程";
            return "动作";
        }

        private static string Shorten(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            if (path.Length <= 60) return path;
            return "…" + path.Substring(path.Length - 56);
        }

        // ------------------------------------------------------------- log API

        public void SetLogPath(string path)
        {
            if (string.Equals(_logPath, path, StringComparison.OrdinalIgnoreCase)) return;
            _logPath = path;
            Invalidate();
        }

        private const int MaxLogChars = 300000;
        private const int TrimLogChars = 150000;

        private void AppendRaw(string text, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            _log.SelectionStart = _log.TextLength;
            _log.SelectionLength = 0;
            _log.SelectionColor = color;
            _log.AppendText(text);
        }

        private void AppendLine(string line, bool forceError)
        {
            var p = ThemeManager.Current;
            var kind = forceError ? LogLineKind.Error : LogText.Classify(line);
            Color color;
            switch (kind)
            {
                case LogLineKind.Error: color = p.Danger; break;
                case LogLineKind.Warn: color = p.Warn; break;
                case LogLineKind.Success: color = p.Success; break;
                case LogLineKind.Muted: color = p.TextDim; break;
                default: color = p.LogText; break;
            }

            var urls = LogText.FindUrls(line);
            if (urls.Count == 0)
            {
                AppendRaw(line, color);
                return;
            }

            int pos = 0;
            for (int i = 0; i < urls.Count; i++)
            {
                var span = urls[i];
                if (span.Start > pos) AppendRaw(line.Substring(pos, span.Start - pos), color);
                AppendRaw(line.Substring(span.Start, span.Length), p.Accent);
                pos = span.Start + span.Length;
            }
            if (pos < line.Length) AppendRaw(line.Substring(pos), color);
        }

        private void AppendStyled(string text, bool forceError)
        {
            if (string.IsNullOrEmpty(text)) return;
            int start = 0;
            while (start < text.Length)
            {
                int nl = text.IndexOf('\n', start);
                bool hasNl = nl >= 0;
                int end = hasNl ? nl : text.Length;
                string line = text.Substring(start, end - start);
                if (line.EndsWith("\r", StringComparison.Ordinal)) line = line.Substring(0, line.Length - 1);
                AppendLine(line, forceError);
                if (hasNl) AppendRaw("\n", ThemeManager.Current.LogText);
                start = hasNl ? nl + 1 : text.Length;
            }
        }

        public void AppendLog(string text, bool highlight)
        {
            if (string.IsNullOrEmpty(text)) return;
            AppendStyled(text, highlight);

            if (_log.TextLength > MaxLogChars)
            {
                // Removing the head through the selection API keeps the colours of the
                // remaining text; replacing .Text would reset every run to one colour.
                int cut = _log.TextLength - TrimLogChars;
                _log.Select(0, cut);
                _log.SelectedText = string.Empty;
            }
            if (_autoScroll.Checked)
            {
                _log.SelectionStart = _log.TextLength;
                _log.ScrollToCaret();
            }
        }

        public void ClearLog()
        {
            _log.Clear();
        }

        public void RefreshTheme()
        {
            var p = ThemeManager.Current;
            BackColor = p.Bg;
            _log.BackColor = p.LogBg;
            _log.ForeColor = p.LogText;
            _log.Font = UiFont.Mono;
            ModernForm.ThemeScrollbars(_log);
            if (_log.TextLength > 0)
            {
                var plain = _log.Text;
                _log.Clear();
                AppendStyled(plain, false);
                if (_autoScroll.Checked)
                {
                    _log.SelectionStart = _log.TextLength;
                    _log.ScrollToCaret();
                }
            }
            foreach (Control c in Controls)
            {
                if (c is ActionButton) ((ActionButton)c).Font = UiFont.Button;
            }
            Invalidate(true);
            foreach (Control c in Controls) c.Invalidate();
        }
    }
}
