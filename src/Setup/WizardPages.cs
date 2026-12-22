using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.Setup
{
    /// <summary>Shared page chrome: one title, one subtitle, then whatever the page draws.</summary>
    internal abstract class WizardPage : Panel
    {
        protected readonly SetupForm Host;
        protected string PageTitle;
        protected string PageSubtitle;

        protected WizardPage(SetupForm host, string title, string subtitle)
        {
            Host = host;
            PageTitle = title;
            PageSubtitle = subtitle;
            BackColor = SetupTheme.P.Bg;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public virtual void Arranged()
        {
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            int titleHeight = SetupTheme.LineHeight(17f, FontStyle.Bold);
            Art.Text(g, PageTitle, SetupTheme.Get(17f, FontStyle.Bold), SetupTheme.P.Text,
                new Rectangle(0, 0, Width, titleHeight));
            if (PageSubtitle.Length > 0)
            {
                int subtitleTop = titleHeight + SetupTheme.S(2);
                Art.Ellipsis(g, PageSubtitle, SetupTheme.Get(9.5f), SetupTheme.P.TextMuted,
                    new Rectangle(0, subtitleTop, Width, SetupTheme.LineHeight(9.5f)));
            }
            DrawContent(g);
        }

        protected virtual void DrawContent(Graphics g)
        {
        }

        protected void Card(Graphics g, Rectangle rect, bool alt = false)
        {
            var p = SetupTheme.P;
            Art.FillRound(g, rect, SetupTheme.S(12), alt ? p.SurfaceAlt : p.Surface);
            Art.StrokeRound(g, rect, SetupTheme.S(12), p.Border);
        }
    }

    /// <summary>Where to install: a path field, a picker, and a detected-install notice.</summary>
    internal sealed class LocationPage : WizardPage
    {
        private readonly UiField _dir;
        private readonly UiButton _browse;
        private string _error;

        public LocationPage(SetupForm host)
            : base(host, "安装位置", "程序放在当前用户目录，应用与状态数据跟着它走。")
        {
            _dir = new UiField { Placeholder = "例如 C:\\Users\\你\\AppData\\Local\\Programs\\LauncherHub" };
            _dir.Text = host.TargetDirectory;
            _dir.TextChanged += (s, e) => ShowError(null);
            _browse = new UiButton { Kind = UiButtonKind.Secondary, Text = "浏览", IconName = "folder" };
            _browse.Click += (s, e) => Browse();
            Controls.Add(_dir);
            Controls.Add(_browse);
        }

        public string Directory
        {
            get { return _dir.Text.Trim(); }
        }

        public void ShowError(string message)
        {
            _error = message;
            Invalidate();
        }

        public string Validate()
        {
            var directory = Directory;
            if (directory.Length == 0) return "请选择安装位置。";
            try
            {
                InstallPaths.GuardWritableTarget(directory);
            }
            catch (SetupException ex)
            {
                return ex.Message;
            }
            try
            {
                var exe = System.Reflection.Assembly.GetEntryAssembly() != null
                    ? System.Reflection.Assembly.GetEntryAssembly().Location
                    : string.Empty;
                if (exe.Length > 0 && InstallPaths.IsUnder(exe, directory))
                    return "安装包不能放在安装目录内，请移到别处再运行。";
            }
            catch
            {
                // Validation falls through to the engine, which repeats it.
            }
            if (File.Exists(directory))
                return "安装位置是一个文件，不是文件夹。";
            return null;
        }

        private void Browse()
        {
            var picked = FolderPicker.Pick(FindForm(), Directory);
            if (!string.IsNullOrEmpty(picked))
            {
                _dir.Text = InstallPaths.Normalize(picked);
                _dir.FocusInput();
            }
        }

        public override void Arranged()
        {
            int fieldTop = SetupTheme.S(88);
            int browseWidth = SetupTheme.S(92);
            _dir.SetBounds(0, fieldTop, Width - browseWidth - SetupTheme.S(10), SetupTheme.S(40));
            _browse.SetBounds(Width - browseWidth, fieldTop, browseWidth, SetupTheme.S(40));
        }

        protected override void DrawContent(Graphics g)
        {
            var p = SetupTheme.P;
            Art.Text(g, "程序目录", SetupTheme.Get(9.5f, FontStyle.Bold), p.Text,
                new Rectangle(0, SetupTheme.S(64), Width, SetupTheme.LineHeight(9.5f, FontStyle.Bold)));
            Art.Ellipsis(g, "apps 与 state 会生成在这里，升级时保留。",
                SetupTheme.Get(8.8f), p.TextDim,
                new Rectangle(0, SetupTheme.S(136), Width - SetupTheme.S(4), SetupTheme.LineHeight(8.8f)));
            if (_error != null)
            {
                Art.Ellipsis(g, _error, SetupTheme.Get(9f), p.Danger,
                    new Rectangle(0, SetupTheme.S(156), Width - SetupTheme.S(4), SetupTheme.LineHeight(9f)));
            }

            var existing = Host.Existing;
            if (existing == null) return;
            int titleHeight = SetupTheme.LineHeight(10f, FontStyle.Bold);
            int subHeight = SetupTheme.LineHeight(8.8f);
            int pathHeight = SetupTheme.LineHeight(8.2f);
            int cardHeight = Math.Max(SetupTheme.S(76), SetupTheme.S(16) + titleHeight + subHeight + pathHeight + SetupTheme.S(8));
            var card = new Rectangle(0, SetupTheme.S(188), Width, cardHeight);
            Card(g, card, true);
            var plate = new Rectangle(card.Left + SetupTheme.S(16), card.Top + (cardHeight - SetupTheme.S(40)) / 2,
                SetupTheme.S(40), SetupTheme.S(40));
            Art.FillRound(g, plate, SetupTheme.S(10), SetupTheme.P.AccentSoft);
            Art.Info(g, new Rectangle(plate.Left + SetupTheme.S(10), plate.Top + SetupTheme.S(10),
                SetupTheme.S(20), SetupTheme.S(20)), p.Accent);

            bool same = string.Equals(InstallPaths.Normalize(existing.InstallDir), Directory,
                StringComparison.OrdinalIgnoreCase);
            int textTop = card.Top + (cardHeight - titleHeight - subHeight - pathHeight) / 2;
            int textLeft = card.Left + SetupTheme.S(68);
            int textWidth = card.Width - SetupTheme.S(84);
            Art.Text(g, same ? "将升级已有安装 " + existing.Version : "检测到另一份安装 " + existing.Version,
                SetupTheme.Get(10f, FontStyle.Bold), p.Text,
                new Rectangle(textLeft, textTop, textWidth, titleHeight));
            Art.Ellipsis(g, same ? "原位更新程序文件，apps 与 state 原样保留。" : "旧位置的数据可以迁过来，旧目录不会被删除。",
                SetupTheme.Get(8.8f), p.TextMuted,
                new Rectangle(textLeft, textTop + titleHeight, textWidth, subHeight));
            Art.Ellipsis(g, existing.InstallDir, SetupTheme.Mono(8.2f), p.TextDim,
                new Rectangle(textLeft, textTop + titleHeight + subHeight, textWidth, pathHeight));
        }
    }

    /// <summary>Shortcuts, autostart and what to do with the data of an older install.</summary>
    internal sealed class OptionsPage : WizardPage
    {
        private readonly UiToggle _desktop;
        private readonly UiToggle _startMenu;
        private readonly UiToggle _autostart;
        private readonly UiCheck _migrate;
        private readonly UiCheck _launch;

        public OptionsPage(SetupForm host)
            : base(host, "安装选项", "快捷方式和自启都可以稍后在设置里修改。")
        {
            _desktop = new UiToggle();
            _startMenu = new UiToggle();
            _autostart = new UiToggle();
            _migrate = new UiCheck
            {
                Text = "迁移旧版本数据",
                SubText = host.Existing != null && !SameDirectory(host)
                    ? "从 " + host.Existing.InstallDir + " 复制 apps 与 state"
                    : "旧版本与当前目录相同，不需要迁移",
                Checked = true
            };
            _launch = new UiCheck
            {
                Text = "安装完成后启动 Launcher Hub",
                SubText = "打开主窗口，立即接管本机服务",
                Checked = true
            };
            _desktop.SetSilently(true);
            _startMenu.SetSilently(true);
            Controls.Add(_desktop);
            Controls.Add(_startMenu);
            Controls.Add(_autostart);
            Controls.Add(_migrate);
            Controls.Add(_launch);
        }

        private static bool SameDirectory(SetupForm host)
        {
            return host.Existing != null && string.Equals(InstallPaths.Normalize(host.Existing.InstallDir),
                host.TargetDirectory, StringComparison.OrdinalIgnoreCase);
        }

        public bool DesktopShortcut
        {
            get { return _desktop.Checked; }
        }

        public bool StartMenuShortcut
        {
            get { return _startMenu.Checked; }
        }

        public bool Autostart
        {
            get { return _autostart.Checked; }
        }

        public bool Migrate
        {
            get { return Host.Existing != null && !SameDirectory(Host) && _migrate.Checked; }
        }

        public bool LaunchAfter
        {
            get { return _launch.Checked; }
        }

        private int RowHeight
        {
            get
            {
                int content = SetupTheme.LineHeight(10f, FontStyle.Bold) + SetupTheme.LineHeight(8.8f);
                return Math.Max(SetupTheme.S(62), content + SetupTheme.S(16));
            }
        }

        private int MigrateHeight
        {
            get { return ShowMigrate ? _migrate.PreferredHeight + SetupTheme.S(4) : 0; }
        }

        private int LaunchHeight
        {
            get { return _launch.PreferredHeight + SetupTheme.S(4); }
        }

        private int SecondCardTop
        {
            get { return SetupTheme.S(76) + RowHeight * 3 + SetupTheme.S(18); }
        }

        public override void Arranged()
        {
            int cardTop = SetupTheme.S(76);
            int rowHeight = RowHeight;
            int toggleX = Width - SetupTheme.S(24) - SetupTheme.S(44);
            int toggleTop = (rowHeight - SetupTheme.S(24)) / 2;
            _desktop.SetBounds(toggleX, cardTop + SetupTheme.S(4) + toggleTop, SetupTheme.S(44), SetupTheme.S(24));
            _startMenu.SetBounds(toggleX, cardTop + SetupTheme.S(4) + rowHeight + toggleTop, SetupTheme.S(44), SetupTheme.S(24));
            _autostart.SetBounds(toggleX, cardTop + SetupTheme.S(4) + rowHeight * 2 + toggleTop, SetupTheme.S(44), SetupTheme.S(24));

            int y = SecondCardTop + SetupTheme.S(8);
            if (ShowMigrate)
            {
                _migrate.SetBounds(SetupTheme.S(10), y, Width - SetupTheme.S(20), _migrate.PreferredHeight);
                y += MigrateHeight;
            }
            _launch.SetBounds(SetupTheme.S(10), y, Width - SetupTheme.S(20), _launch.PreferredHeight);
        }

        private bool ShowMigrate
        {
            get { return Host.Existing != null && !SameDirectory(Host); }
        }

        protected override void DrawContent(Graphics g)
        {
            var p = SetupTheme.P;
            int cardTop = SetupTheme.S(76);
            int rowHeight = RowHeight;
            var card = new Rectangle(0, cardTop, Width, rowHeight * 3 + SetupTheme.S(8));
            Card(g, card);
            string[] titles = { "桌面快捷方式", "开始菜单快捷方式", "开机自启" };
            string[] subs =
            {
                "在桌面放一个启动入口",
                "在开始菜单建立 Launcher Hub 文件夹",
                "登录 Windows 后自动启动，可在设置中关闭"
            };
            int titleHeight = SetupTheme.LineHeight(10f, FontStyle.Bold);
            int subHeight = SetupTheme.LineHeight(8.8f);
            for (int i = 0; i < titles.Length; i++)
            {
                int rowY = cardTop + SetupTheme.S(4) + rowHeight * i;
                if (i > 0)
                {
                    using (var pen = new Pen(p.Border))
                        g.DrawLine(pen, SetupTheme.S(20), rowY, Width - SetupTheme.S(20), rowY);
                }
                int textTop = rowY + Math.Max(0, (rowHeight - titleHeight - subHeight) / 2);
                Art.Text(g, titles[i], SetupTheme.Get(10f, FontStyle.Bold), p.Text,
                    new Rectangle(SetupTheme.S(20), textTop, Width - SetupTheme.S(90), titleHeight));
                Art.Text(g, subs[i], SetupTheme.Get(8.8f), p.TextMuted,
                    new Rectangle(SetupTheme.S(20), textTop + titleHeight, Width - SetupTheme.S(90), subHeight),
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            int secondTop = SecondCardTop;
            int secondHeight = SetupTheme.S(16) + (ShowMigrate ? MigrateHeight : 0) + LaunchHeight;
            Card(g, new Rectangle(0, secondTop, Width, secondHeight));
            if (ShowMigrate)
            {
                using (var pen = new Pen(p.Border))
                    g.DrawLine(pen, SetupTheme.S(20), secondTop + SetupTheme.S(8) + MigrateHeight,
                        Width - SetupTheme.S(20), secondTop + SetupTheme.S(8) + MigrateHeight);
            }
        }
    }

    /// <summary>Install/uninstall progress: the step list, one bar and the live log tail.</summary>
    internal sealed class ProgressPage : WizardPage
    {
        private readonly ProgressSteps _steps;
        private readonly UiProgress _bar;
        private readonly UiLog _log;
        private string _hint = string.Empty;
        private string _detail = string.Empty;

        public ProgressPage(SetupForm host)
            : base(host, "正在安装", string.Empty)
        {
            _steps = new ProgressSteps();
            _bar = new UiProgress();
            _log = new UiLog();
            Controls.Add(_steps);
            Controls.Add(_bar);
            Controls.Add(_log);
        }

        public void Reset(string title, string subtitle, WizardStep[] steps)
        {
            PageTitle = title;
            PageSubtitle = subtitle;
            _steps.Reset(steps);
            _bar.Value = 0;
            _detail = string.Empty;
            Invalidate();
        }

        public void Step(int index, int total, string detail)
        {
            if (index <= 0)
            {
                _steps.SetState(0, StepState.Active, detail);
            }
            else
            {
                for (int i = 0; i < index && i < _steps.Steps.Count; i++)
                    _steps.SetState(i, StepState.Done);
                _steps.SetState(Math.Min(index, _steps.Steps.Count - 1),
                    index >= _steps.Steps.Count ? StepState.Done : StepState.Active, detail);
            }
            _bar.Value = total <= 0 ? 1 : (double)index / total;
            _detail = detail ?? string.Empty;
            if (_detail.Length == 0)
            {
                var current = _steps.Steps.FirstOrDefault(s => s.State == StepState.Active);
                if (current != null) _detail = current.Title;
            }
            Invalidate();
        }

        public void CompleteAll()
        {
            for (int i = 0; i < _steps.Steps.Count; i++) _steps.SetState(i, StepState.Done);
            _bar.Value = 1;
            Invalidate();
        }

        public void SetBusyHint(string hint)
        {
            _hint = hint ?? string.Empty;
            Invalidate();
        }

        public void Log(string line)
        {
            _log.Append(line);
        }

        public override void Arranged()
        {
            int stepsHeight = SetupTheme.S(30) * Math.Max(1, _steps.Steps.Count);
            _steps.SetBounds(0, SetupTheme.S(64), Width, stepsHeight);
            int barTop = SetupTheme.S(64) + stepsHeight + SetupTheme.S(14);
            _bar.SetBounds(0, barTop, Width, SetupTheme.S(8));
            int logTop = barTop + SetupTheme.S(54);
            _log.SetBounds(0, logTop, Width, Math.Max(SetupTheme.S(56), Height - logTop));
        }

        protected override void DrawContent(Graphics g)
        {
            var p = SetupTheme.P;
            int stepsHeight = SetupTheme.S(30) * Math.Max(1, _steps.Steps.Count);
            int barTop = SetupTheme.S(64) + stepsHeight + SetupTheme.S(14);
            if (_detail.Length > 0)
            {
                Art.Text(g, _detail, SetupTheme.Get(9f), p.TextMuted,
                    new Rectangle(0, barTop + SetupTheme.S(10), Width, SetupTheme.S(20)),
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            if (_hint.Length > 0)
            {
                Art.Text(g, _hint, SetupTheme.Get(9f), p.Danger,
                    new Rectangle(0, barTop + SetupTheme.S(30), Width, SetupTheme.S(20)),
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }
    }

    /// <summary>Final screen for both install and uninstall, including failures.</summary>
    internal sealed class ResultPage : WizardPage
    {
        private bool _ok = true;
        private string _heading = string.Empty;
        private string _message = string.Empty;
        private string _path = string.Empty;
        private string _note = string.Empty;
        private bool _showPath;

        public ResultPage(SetupForm host)
            : base(host, string.Empty, string.Empty)
        {
        }

        public string InstallDirectory
        {
            get { return _path; }
        }

        public void SetInstalled(string directory, SetupOptions options)
        {
            _ok = true;
            _heading = "安装完成";
            _message = "Launcher Hub " + HubInfo.Version + " 已安装，可以开始管理本机服务。";
            _path = directory;
            _showPath = true;
            var autostart = options.Autostart ? "已启用" : "未启用";
            var shortcuts = options.Desktop || options.StartMenu ? "桌面与开始菜单快捷方式已创建。" : "未创建快捷方式。";
            _note = shortcuts + "开机自启：" + autostart + "。\r\n卸载可在「设置 → 应用」或开始菜单里执行。";
        }

        public void SetUninstalled(string directory, bool purge)
        {
            _ok = true;
            _heading = "已卸载";
            _message = purge
                ? "程序文件、快捷方式与应用数据均已删除。"
                : "程序文件与快捷方式已移除，应用数据仍然保留。";
            _path = directory;
            _showPath = !purge && directory.Length > 0;
            _note = purge
                ? "如果不再需要，可以直接删除残留的空文件夹。"
                : "apps 与 state 留在安装目录里，重新安装到同一位置后会继续使用。";
        }

        public void SetError(string heading, string message)
        {
            _ok = false;
            _heading = heading;
            _message = message;
            _path = string.Empty;
            _showPath = false;
            _note = "详细步骤与错误已写入安装日志，可点击左下角「查看日志」。";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);

            var p = SetupTheme.P;
            var plate = new Rectangle(0, SetupTheme.S(24), SetupTheme.S(56), SetupTheme.S(56));
            Color accent = _ok ? p.Success : p.Danger;
            Art.FillRound(g, plate, SetupTheme.S(16), SetupTheme.Alpha(accent, 30));
            var glyph = new Rectangle(plate.Left + SetupTheme.S(14), plate.Top + SetupTheme.S(14),
                SetupTheme.S(28), SetupTheme.S(28));
            if (_ok) Art.Check(g, glyph, accent, 3f);
            else Art.Cross(g, glyph, accent, 2.4f);

            int headingHeight = SetupTheme.LineHeight(20f, FontStyle.Bold);
            int messageHeight = SetupTheme.LineHeight(10f);
            Art.Text(g, _heading, SetupTheme.Get(20f, FontStyle.Bold), p.Text,
                new Rectangle(SetupTheme.S(76), SetupTheme.S(20), Width - SetupTheme.S(76), headingHeight));
            Art.Ellipsis(g, _message, SetupTheme.Get(10f), p.TextMuted,
                new Rectangle(SetupTheme.S(76), SetupTheme.S(20) + headingHeight + SetupTheme.S(2),
                    Width - SetupTheme.S(80), messageHeight));

            int cardTop = Math.Max(SetupTheme.S(104),
                SetupTheme.S(20) + headingHeight + SetupTheme.S(2) + messageHeight + SetupTheme.S(12));
            int y = cardTop;
            if (_showPath)
            {
                int labelHeight = SetupTheme.LineHeight(8.5f, FontStyle.Bold);
                int valueHeight = SetupTheme.LineHeight(8.6f);
                int cardHeight = SetupTheme.S(16) + labelHeight + valueHeight + SetupTheme.S(8);
                var card = new Rectangle(0, y, Width, cardHeight);
                Card(g, card, true);
                Art.Text(g, "安装位置", SetupTheme.Get(8.5f, FontStyle.Bold), p.TextDim,
                    new Rectangle(card.Left + SetupTheme.S(16), card.Top + SetupTheme.S(8),
                        card.Width - SetupTheme.S(32), labelHeight));
                Art.Ellipsis(g, _path, SetupTheme.Mono(8.6f), p.Text,
                    new Rectangle(card.Left + SetupTheme.S(16), card.Top + SetupTheme.S(8) + labelHeight,
                        card.Width - SetupTheme.S(32), valueHeight));
                y += cardHeight + SetupTheme.S(12);
            }

            if (_note.Length > 0)
            {
                int noteHeight = SetupTheme.WrappedHeight(_note, 9f, Width);
                Art.Text(g, _note, SetupTheme.Get(9f), p.TextMuted,
                    new Rectangle(0, y, Width, noteHeight),
                    TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
            }
        }
    }

    /// <summary>Uninstall confirmation: what disappears, what stays, and the purge switch.</summary>
    internal sealed class UninstallPage : WizardPage
    {
        private readonly UiCheck _purge;
        private readonly InstallRecord _record;

        public UninstallPage(SetupForm host, InstallRecord record)
            : base(host, "卸载 Launcher Hub",
                record == null ? "没有找到安装记录。" : "移除程序文件与快捷方式，应用数据默认保留。")
        {
            _record = record;
            _purge = new UiCheck
            {
                Text = "同时删除应用配置与自动化数据",
                SubText = "apps 与 state 会被永久删除，无法恢复",
                Danger = true
            };
            Controls.Add(_purge);
            if (record == null) _purge.Enabled = false;
        }

        public bool Purge
        {
            get { return _purge.Checked; }
        }

        private string Description
        {
            get
            {
                return _record == null
                    ? "目录里没有 install.json，也可能已经被手动清理。"
                    : "Launcher Hub 正在运行时会被先关闭，然后删除安装目录里的程序文件与快捷方式。";
            }
        }

        private int WarningHeight
        {
            get
            {
                int title = SetupTheme.LineHeight(10f, FontStyle.Bold);
                int desc = SetupTheme.WrappedHeight(Description, 8.8f, Math.Max(100, Width - SetupTheme.S(74)));
                return Math.Max(SetupTheme.S(88), title + desc + SetupTheme.S(28));
            }
        }

        private int PathTop
        {
            get { return SetupTheme.S(64) + WarningHeight + SetupTheme.S(8); }
        }

        private int PathHeight
        {
            get
            {
                return SetupTheme.S(16) + SetupTheme.LineHeight(8.5f, FontStyle.Bold) + SetupTheme.LineHeight(8.6f) + SetupTheme.S(8);
            }
        }

        private int PurgeTop
        {
            get { return PathTop + PathHeight + SetupTheme.S(12); }
        }

        public override void Arranged()
        {
            _purge.SetBounds(0, PurgeTop, Width, _purge.PreferredHeight);
        }

        protected override void DrawContent(Graphics g)
        {
            var p = SetupTheme.P;
            var warning = new Rectangle(0, SetupTheme.S(64), Width, WarningHeight);
            Art.FillRound(g, warning, SetupTheme.S(12), SetupTheme.Alpha(p.Danger, 18));
            Art.StrokeRound(g, warning, SetupTheme.S(12), SetupTheme.Alpha(p.Danger, 70));
            Art.Trash(g, new Rectangle(warning.Left + SetupTheme.S(16), warning.Top + SetupTheme.S(24),
                SetupTheme.S(28), SetupTheme.S(28)), p.Danger, 1.5f);
            int titleHeight = SetupTheme.LineHeight(10f, FontStyle.Bold);
            int descHeight = SetupTheme.WrappedHeight(Description, 8.8f, Math.Max(100, Width - SetupTheme.S(74)));
            Art.Text(g, _record == null ? "未检测到安装记录" : "卸载会移除程序文件与快捷方式",
                SetupTheme.Get(10f, FontStyle.Bold), p.Text,
                new Rectangle(warning.Left + SetupTheme.S(58), warning.Top + SetupTheme.S(12),
                    warning.Width - SetupTheme.S(74), titleHeight));
            Art.Text(g, Description, SetupTheme.Get(8.8f), p.TextMuted,
                new Rectangle(warning.Left + SetupTheme.S(58), warning.Top + SetupTheme.S(12) + titleHeight,
                    warning.Width - SetupTheme.S(74), descHeight),
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);

            var pathCard = new Rectangle(0, PathTop, Width, PathHeight);
            Card(g, pathCard, true);
            int labelHeight = SetupTheme.LineHeight(8.5f, FontStyle.Bold);
            int valueHeight = SetupTheme.LineHeight(8.6f);
            Art.Text(g, "安装位置", SetupTheme.Get(8.5f, FontStyle.Bold), p.TextDim,
                new Rectangle(pathCard.Left + SetupTheme.S(16), pathCard.Top + SetupTheme.S(8),
                    pathCard.Width - SetupTheme.S(32), labelHeight));
            Art.Ellipsis(g, _record != null ? _record.InstallDir : Host.TargetDirectory, SetupTheme.Mono(8.6f), p.Text,
                new Rectangle(pathCard.Left + SetupTheme.S(16), pathCard.Top + SetupTheme.S(8) + labelHeight,
                    pathCard.Width - SetupTheme.S(32), valueHeight));

            int noteTop = PurgeTop + _purge.PreferredHeight + SetupTheme.S(8);
            Art.Text(g, "保留数据时，重装到同一位置会沿用现有配置。",
                SetupTheme.Get(8.8f), p.TextDim, new Rectangle(0, noteTop, Width, SetupTheme.LineHeight(8.8f)),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }
}
