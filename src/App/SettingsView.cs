using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.App
{
    /// <summary>One label + description on the left, one interactive control on the right.</summary>
    internal sealed class SettingRow : Control
    {
        private Control _accessory;
        private bool _last;

        public SettingRow(string title, string desc, Control accessory, bool last)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Title = title;
            Description = desc;
            _last = last;
            _accessory = accessory;
            Height = string.IsNullOrEmpty(desc) ? 50 : 60;
            BackColor = ThemeManager.Current.Surface;
            if (accessory != null) Controls.Add(accessory);
        }

        public string Title { get; set; }
        public string Description { get; set; }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (_accessory != null)
            {
                int h = _accessory.Height;
                _accessory.SetBounds(Width - _accessory.Width - 18, (Height - h) / 2, _accessory.Width, h);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var p = ThemeManager.Current;
            if (BackColor != p.Surface) BackColor = p.Surface;
            using (var bg = new SolidBrush(p.Surface)) g.FillRectangle(bg, ClientRectangle);
            int textWidth = Width - 24 - (_accessory != null ? _accessory.Width + 16 : 0);

            if (string.IsNullOrEmpty(Description))
            {
                Draw.TextEllipsis(g, Title, UiFont.BodyStrong, p.Text, new Rectangle(18, 0, textWidth, Height));
            }
            else
            {
                Draw.TextEllipsis(g, Title, UiFont.BodyStrong, p.Text, new Rectangle(18, 9, textWidth, 20));
                Draw.TextEllipsis(g, Description, UiFont.Small, p.TextDim, new Rectangle(18, 29, textWidth, 18));
            }

            if (!_last)
            {
                using (var pen = new Pen(ThemeManager.Alpha(p.Border, p.Dark ? 200 : 255)))
                    g.DrawLine(pen, 18, Height - 1, Width - 18, Height - 1);
            }
        }
    }

    /// <summary>Page title that scrolls with the settings content.</summary>
    internal sealed class PageHeader : Control
    {
        public PageHeader(string title, string subtitle)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Title = title;
            Subtitle = subtitle;
            Height = 78;
            BackColor = ThemeManager.Current.Bg;
        }

        public string Title { get; set; }
        public string Subtitle { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var p = ThemeManager.Current;
            if (BackColor != p.Bg) BackColor = p.Bg;
            using (var bg = new SolidBrush(p.Bg)) g.FillRectangle(bg, ClientRectangle);
            Draw.Text(g, Title, UiFont.Display, p.Text, new Rectangle(0, 2, Width, 36));
            if (!string.IsNullOrEmpty(Subtitle))
                Draw.Text(g, Subtitle, UiFont.Small, p.TextMuted, new Rectangle(0, 42, Width, 20));
        }
    }

    /// <summary>A titled group of rows on a rounded surface.</summary>
    internal sealed class SectionCard : Control
    {
        private readonly List<SettingRow> _rows = new List<SettingRow>();

        public SectionCard(string title, string subtitle)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Title = title;
            Subtitle = subtitle;
            BackColor = ThemeManager.Current.Bg;
        }

        public string Title { get; set; }
        public string Subtitle { get; set; }

        public void AddRow(SettingRow row)
        {
            _rows.Add(row);
            Controls.Add(row);
            Relayout();
        }

        public void Relayout()
        {
            int y = 58;
            for (int i = 0; i < _rows.Count; i++)
            {
                _rows[i].SetBounds(0, y, Width, _rows[i].Height);
                y += _rows[i].Height;
            }
            Height = y + 10;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Relayout();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;
            if (BackColor != p.Bg) BackColor = p.Bg;
            // Paint the whole rect, not just the rounded surface: the corners outside the radius
            // otherwise keep whatever colour the canvas had when this card was first shown.
            using (var bg = new SolidBrush(p.Bg)) g.FillRectangle(bg, ClientRectangle);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Draw.FillRound(g, r, 14, p.Surface);
            Draw.StrokeRound(g, r, 14, p.Border);

            Draw.Text(g, Title, UiFont.Title, p.Text, new Rectangle(18, 15, Width - 36, 22));
            if (!string.IsNullOrEmpty(Subtitle))
                Draw.Text(g, Subtitle, UiFont.Small, p.TextDim, new Rectangle(18, 34, Width - 36, 18));
        }
    }

    /// <summary>A canvas that paints its background in the same buffered pass as its children.</summary>
    internal sealed class ScrollCanvas : Panel
    {
        public ScrollCanvas()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var bg = new SolidBrush(BackColor)) e.Graphics.FillRectangle(bg, ClientRectangle);
            base.OnPaint(e);
        }
    }

    /// <summary>The settings page. Mutates a HubSettings instance and reports which key changed.</summary>
    internal sealed class SettingsView : Panel
    {
        private readonly Panel _canvas = new ScrollCanvas();
        private int _scroll;
        private double _wheelPixels;
        private HubSettings _settings;
        private List<AppManifest> _apps = new List<AppManifest>();
        private Action<string> _changed;
        private UpdateCheckResult _update;
        private bool _checking;
        private string _boundAppsKey;
        private UpdateCheckResult _boundUpdate;

        public SettingsView()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AutoScroll = false;   // manual scrolling: the native bar cannot be themed reliably
            BackColor = ThemeManager.Current.Bg;
            _canvas.BackColor = ThemeManager.Current.Bg;
            Controls.Add(_canvas);
        }

        public event Action OpenConfigFolderRequested;
        public event Action ReloadAppsRequested;
        public event Action OpenHubLogRequested;
        public event Action ScanRequested;
        public event Action CheckUpdateRequested;
        public event Action OpenReleaseRequested;

        public void Bind(HubSettings settings, List<AppManifest> apps, Action<string> changed,
            UpdateCheckResult update)
        {
            _apps = apps ?? new List<AppManifest>();
            var key = string.Join("|", _apps.Select(a => a.Id));
            // Page switches call Bind every time; rebuilding every custom control for an
            // unchanged settings page makes navigation visibly slow. Rebuild only when the
            // underlying data actually changed.
            bool sameHandler = _changed != null && changed != null &&
                               ReferenceEquals(_changed.Target, changed.Target) &&
                               _changed.Method == changed.Method;
            if (ReferenceEquals(_settings, settings) && sameHandler &&
                _boundAppsKey == key && ReferenceEquals(_boundUpdate, update))
            {
                _update = update;
                return;
            }
            _settings = settings;
            _changed = changed;
            _update = update;
            _boundAppsKey = key;
            _boundUpdate = update;
            _checking = false;
            Build();
        }

        public void SetUpdateState(UpdateCheckResult update, bool checking)
        {
            _update = update;
            _boundUpdate = update;
            _checking = checking;
            if (_settings == null) return;
            int keep = _scroll;
            Build();
            _scroll = keep;
            ClampScroll();
        }

        public void SetScrollOffset(int offset)
        {
            _scroll = offset;
            _wheelPixels = 0;
            ClampScroll();
            Invalidate();
        }

        /// <summary>
        /// Re-applies the palette. The scroll canvas is a plain Panel: its BackColor is captured
        /// once at construction, so after a theme switch it kept painting the old page colour
        /// (dark bands between the white cards on a light page). Invalidating alone cannot fix
        /// that, the colour itself has to be assigned again.
        /// </summary>
        public void ApplyTheme()
        {
            var p = ThemeManager.Current;
            BackColor = p.Bg;
            _canvas.BackColor = p.Bg;
            foreach (Control c in _canvas.Controls) c.BackColor = p.Bg;
            Invalidate(true);
        }

        private void Raise(string key)
        {
            _settings.Normalize();
            var h = _changed;
            if (h != null) h(key);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutCanvas();
        }

        private void LayoutCanvas()
        {
            int width = Math.Max(380, Math.Min(820, ClientSize.Width - 56));
            int y = 20;
            foreach (Control c in _canvas.Controls)
            {
                c.Width = width;
                c.Top = y;
                y += c.Height + 16;
            }
            _canvas.SetBounds(Math.Max(0, (ClientSize.Width - width) / 2), -_scroll, width, y);
            ClampScroll();
        }

        private int MaxScroll
        {
            get { return Math.Max(0, _canvas.Height - ClientSize.Height + 8); }
        }

        private void ClampScroll()
        {
            _scroll = Math.Max(0, Math.Min(_scroll, MaxScroll));
            if (_canvas.Top != -_scroll) _canvas.Top = -_scroll;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            // One notch (120) scrolls 90px. Precision touchpads send fractions of a notch;
            // keep the remainder instead of scrolling 90px for every tiny delta.
            _wheelPixels += e.Delta * 0.75;
            int pixels = (int)_wheelPixels;
            if (pixels == 0) return;
            _wheelPixels -= pixels;
            int next = Math.Max(0, Math.Min(MaxScroll, _scroll - pixels));
            if (next == _scroll)
            {
                _wheelPixels = 0;
                return;
            }
            _scroll = next;
            ClampScroll();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var p = ThemeManager.Current;
            int max = MaxScroll;
            if (max <= 0) return;

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int trackH = Height - 12;
            int thumbH = Math.Max(36, (int)(trackH * (Height / (double)(_canvas.Height + 8))));
            int y = 6 + (int)((trackH - thumbH) * (_scroll / (double)max));
            Draw.FillRound(g, new Rectangle(Width - 8, y, 4, thumbH), 2, ThemeManager.Alpha(p.TextDim, 110));
        }

        private void Build()
        {
            _canvas.SuspendLayout();
            while (_canvas.Controls.Count > 0)
            {
                var old = _canvas.Controls[0];
                _canvas.Controls.RemoveAt(0);
                old.Dispose();
            }
            if (_settings != null) BuildSections();
            _canvas.ResumeLayout();
            LayoutCanvas();
            Invalidate();
        }

        private void BuildSections()
        {
            var p = ThemeManager.Current;

            // The page title scrolls with the content: a fixed strip would be painted over by
            // the canvas that carries the cards, and clipping cards under a floating title
            // reads worse than the title scrolling away.
            _canvas.Controls.Add(new PageHeader("设置", "外观、窗口行为、监控节奏与开机自启"));

            // ---------------------------------------------------------- 外观
            var look = new SectionCard("外观", "立即生效，不需要重启");
            look.AddRow(Row("主题", "浅色适合白天，深色适合长时间盯着看；跟随系统读 Windows 的应用模式",
                Seg(ThemeIndex(_settings.Appearance.Theme), "浅色", "深色", "跟随系统",
                    i =>
                    {
                        _settings.Appearance.Theme = i == 0 ? "light" : i == 1 ? "dark" : "system";
                        Raise("appearance.theme");
                    })));
            look.AddRow(Row("强调色", "按钮、选中项与状态点的主题色",
                Seg(AccentIndex(_settings.Appearance.Accent), "蓝", "紫", "绿", "橙",
                    i => { _settings.Appearance.Accent = AccentName(i); Raise("appearance.accent"); })));
            look.AddRow(Row("列表密度", "紧凑模式一屏能多看 3~4 个项目",
                Seg(_settings.Appearance.Density == "compact" ? 1 : 0, "舒适", "紧凑",
                    i => { _settings.Appearance.Density = i == 1 ? "compact" : "comfortable"; Raise("appearance.density"); })));
            look.AddRow(Row("字号", "远程桌面或高分屏下可以调大",
                Seg(FontScaleIndex(_settings.Appearance.FontScale), "小", "标准", "大",
                    i => { _settings.Appearance.FontScale = FontScaleValue(i); Raise("appearance.fontScale"); }), true));
            _canvas.Controls.Add(look);

            // ---------------------------------------------------------- 窗口
            var win = new SectionCard("窗口与操作", "窗口行为与误触保护");
            win.AddRow(Row("关闭窗口时最小化到托盘", "服务继续跑；从托盘图标恢复窗口",
                Toggle(_settings.Window.CloseToTray, v => { _settings.Window.CloseToTray = v; Raise("window.closeToTray"); })));
            win.AddRow(Row("启动时直接进托盘", "适合配合开机自启，不打断登录后的操作",
                Toggle(_settings.Window.StartMinimized, v => { _settings.Window.StartMinimized = v; Raise("window.startMinimized"); })));
            win.AddRow(Row("停止前确认", "停止会中断正在跑的服务，建议保持开启",
                Toggle(_settings.Window.ConfirmStop, v => { _settings.Window.ConfirmStop = v; Raise("window.confirmStop"); })));
            win.AddRow(Row("双击项目", "鼠标双击列表项时的动作",
                Seg(_settings.Window.DoubleClick == "start" ? 1 : 0, "打开入口", "启动",
                    i => { _settings.Window.DoubleClick = i == 1 ? "start" : "open"; Raise("window.doubleClick"); }), true));
            _canvas.Controls.Add(win);

            // ---------------------------------------------------------- 监控
            var mon = new SectionCard("监控", "状态多久刷新一次、日志读多少行");
            mon.AddRow(Row("状态刷新间隔", "太短会持续占用 CPU，3 秒足够",
                Seg(RefreshIndex(_settings.Monitor.RefreshSeconds), "2 秒", "3 秒", "5 秒", "10 秒",
                    i => { _settings.Monitor.RefreshSeconds = RefreshValue(i); Raise("monitor.refreshSeconds"); })));
            mon.AddRow(Row("日志刷新间隔", "只读取新增内容，不会重读整个文件",
                Seg(_settings.Monitor.LogSeconds >= 2 ? 1 : 0, "1 秒", "2 秒",
                    i => { _settings.Monitor.LogSeconds = i == 1 ? 2 : 1; Raise("monitor.logSeconds"); })));
            mon.AddRow(Row("日志行数", "切换项目时回看的行数",
                Seg(LogLinesIndex(_settings.Monitor.LogLines), "200", "300", "500", "1000",
                    i => { _settings.Monitor.LogLines = LogLinesValue(i); Raise("monitor.logLines"); })));
            mon.AddRow(Row("状态变化时通知", "某个项目从运行变成停止时弹托盘气泡",
                Toggle(_settings.Monitor.NotifyOnChange, v => { _settings.Monitor.NotifyOnChange = v; Raise("monitor.notifyOnChange"); }), true));
            _canvas.Controls.Add(mon);

            // ---------------------------------------------------------- 启动
            var startup = new SectionCard("启动", "开机自启写进 HKCU\\...\\Run，可在任务管理器里看到");
            startup.AddRow(Row("开机自动启动 Launcher Hub", "写入当前用户的启动项，不需要管理员权限",
                Toggle(_settings.Startup.Autostart, v => { _settings.Startup.Autostart = v; Raise("startup.autostart"); })));
            startup.AddRow(Row("自启延迟", "开机后等几秒再出现，避免和登录项抢资源",
                Seg(DelayIndex(_settings.Startup.AutostartDelaySeconds), "立即", "5 秒", "15 秒", "30 秒",
                    i => { _settings.Startup.AutostartDelaySeconds = DelayValue(i); Raise("startup.autostartDelaySeconds"); })));

            var note = new SettingRow("开机后自动启动这些项目", "按列表顺序串行启动，失败会记进日志", null, _apps.Count == 0);
            note.Height = 50;
            startup.AddRow(note);
            for (int i = 0; i < _apps.Count; i++)
            {
                var app = _apps[i];
                var id = app.Id;
                bool on = _settings.Startup.StartApps.Contains(id);
                var row = new SettingRow(app.DisplayName,
                    app.Group + "  ·  " + id + (string.IsNullOrEmpty(app.Run.Start) ? "  ·  没有启动命令" : ""),
                    Toggle(on, v =>
                    {
                        if (v) { if (!_settings.Startup.StartApps.Contains(id)) _settings.Startup.StartApps.Add(id); }
                        else _settings.Startup.StartApps.Remove(id);
                        Raise("startup.startApps");
                    }), i == _apps.Count - 1);
                startup.AddRow(row);
            }
            _canvas.Controls.Add(startup);

            // ---------------------------------------------------------- 高级
            var adv = new SectionCard("高级", "一般不需要动");
            adv.AddRow(Row("默认命令超时", "启动/停止命令最多等多久",
                Seg(TimeoutIndex(_settings.Advanced.DefaultTimeoutSeconds), "120 秒", "180 秒", "300 秒",
                    i => { _settings.Advanced.DefaultTimeoutSeconds = TimeoutValue(i); Raise("advanced.defaultTimeoutSeconds"); })));
            adv.AddRow(Row("显示无法判定状态的项目", "没有端口、没有进程名的项目会显示为「未知」",
                Toggle(_settings.Advanced.ShowUnknown, v => { _settings.Advanced.ShowUnknown = v; Raise("advanced.showUnknown"); })));
            adv.AddRow(Row("拖入文件时", "把 .lnk / .cmd / .ps1 / .exe / 文件夹丢进窗口即可注册",
                Seg(_settings.Advanced.DropMode == "confirm" ? 1 : 0, "自动注册", "先确认",
                    i => { _settings.Advanced.DropMode = i == 1 ? "confirm" : "auto"; Raise("advanced.dropMode"); })));
            adv.AddRow(Row("启动时扫描脚本", "打开窗口就校验每个项目的脚本路径；失效项目会标出来",
                Toggle(_settings.Scan.OnStartup, v => { _settings.Scan.OnStartup = v; Raise("scan.onStartup"); })));
            adv.AddRow(Row("自动清理失效入口", "脚本确实不存在时，把 manifest 移到 state\\quarantine\\apps（可恢复）",
                Toggle(_settings.Scan.CleanMissing, v => { _settings.Scan.CleanMissing = v; Raise("scan.cleanMissing"); })));
            adv.AddRow(Row("顺带发现桌面快捷方式", "扫描时把桌面 .lnk 指向的未注册启动器列出来",
                Toggle(_settings.Scan.DiscoverShortcuts, v => { _settings.Scan.DiscoverShortcuts = v; Raise("scan.discoverShortcuts"); })));
            adv.AddRow(Row("立即扫描", "等同于工具栏的「扫描脚本」",
                Button("扫描", Icons.Search, () => { var h = ScanRequested; if (h != null) h(); })));
            adv.AddRow(Row("打开配置目录", "apps\\ 与 state\\ 所在的位置",
                Button("打开", Icons.Folder, () => { var h = OpenConfigFolderRequested; if (h != null) h(); })));
            adv.AddRow(Row("重新加载 apps", "改完 manifest 不用重启程序",
                Button("重新加载", Icons.Restart, () => { var h = ReloadAppsRequested; if (h != null) h(); })));
            adv.AddRow(Row("打开执行日志", "每次都记录命令、退出码和耗时",
                Button("打开", Icons.Doc, () => { var h = OpenHubLogRequested; if (h != null) h(); }), true));
            _canvas.Controls.Add(adv);

            // ---------------------------------------------------------- 更新
            var upd = new SectionCard("更新", "只检查版本并提醒，不会静默下载或安装");
            upd.AddRow(Row("启动时检查更新", "每 12 小时最多访问一次更新源；离线时不影响使用",
                Toggle(_settings.Update.CheckOnStartup, v => { _settings.Update.CheckOnStartup = v; Raise("update.checkOnStartup"); })));
            upd.AddRow(Row("发现新版本时通知", "用托盘气泡提醒一次，侧栏底部也会显示版本角标",
                Toggle(_settings.Update.Notify, v => { _settings.Update.Notify = v; Raise("update.notify"); })));

            var check = Button(_checking ? "检查中…" : "检查更新", Icons.Restart, () =>
            {
                var h = CheckUpdateRequested;
                if (h != null) h();
            });
            check.Enabled = !_checking;
            upd.AddRow(Row("检查更新", UpdateDescription(_update, _checking), check,
                _update == null || !_update.HasUpdate));

            if (_update != null && _update.HasUpdate)
            {
                var notes = FirstLine(_update.Notes);
                if (string.IsNullOrEmpty(notes))
                    notes = "当前 v" + HubInfo.Version + "，打开发布页查看说明并下载安装包";
                upd.AddRow(Row("发现新版本 v" + _update.LatestVersion, notes,
                    Button("查看更新", Icons.External, () =>
                    {
                        var h = OpenReleaseRequested;
                        if (h != null) h();
                    }), true));
            }
            _canvas.Controls.Add(upd);

            // ---------------------------------------------------------- 关于
            var about = new SectionCard("关于", HubInfo.Product + " · v" + HubInfo.Version);
            about.AddRow(Row("配置目录", SettingsStore.DefaultPath(ManifestStore.Locate(null)),
                Button("复制路径", Icons.Copy, () =>
                {
                    try { Clipboard.SetText(SettingsStore.DefaultPath(ManifestStore.Locate(null))); } catch { }
                }), true));
            _canvas.Controls.Add(about);
        }


        private static string UpdateDescription(UpdateCheckResult update, bool checking)
        {
            if (checking) return "正在检查更新源…";
            if (update == null) return "当前 v" + HubInfo.Version + "，还没有检查过";
            if (!string.IsNullOrEmpty(update.Error)) return "检查失败：" + update.Error;
            string text;
            if (update.HasUpdate) text = "发现新版本 v" + update.LatestVersion + "（当前 v" + HubInfo.Version + "）";
            else if (!string.IsNullOrEmpty(update.LatestVersion))
                text = "已是最新版本 v" + HubInfo.Version + "（更新源 v" + update.LatestVersion + "）";
            else text = "当前 v" + HubInfo.Version + "，更新源没有提供稳定版本";
            if (update.CheckedAt != DateTime.MinValue)
                text += " · 上次检查 " + update.CheckedAt.ToLocalTime().ToString("MM-dd HH:mm");
            return text;
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var line = text.Replace("\r\n", "\n").Split('\n')[0].Trim();
            if (line.Length > 100) line = line.Substring(0, 100) + "…";
            return line;
        }

        private SettingRow Row(string title, string desc, Control accessory, bool last = false)
        {
            return new SettingRow(title, desc, accessory, last);
        }

        private static ToggleSwitch Toggle(bool value, Action<bool> onChanged)
        {
            var t = new ToggleSwitch { Checked = value };
            t.CheckedChanged += (s, e) => onChanged(t.Checked);
            return t;
        }

        private static Segmented Seg(int selected, string a, string b, Action<int> onChanged)
        {
            return Seg(selected, new[] { a, b }, onChanged);
        }

        private static Segmented Seg(int selected, string a, string b, string c, Action<int> onChanged)
        {
            return Seg(selected, new[] { a, b, c }, onChanged);
        }

        private static Segmented Seg(int selected, string a, string b, string c, string d, Action<int> onChanged)
        {
            return Seg(selected, new[] { a, b, c, d }, onChanged);
        }

        private static Segmented Seg(int selected, string[] options, Action<int> onChanged)
        {
            var s = new Segmented();
            s.SetOptions(options);
            s.SelectedIndex = selected;
            s.SelectionChanged += (o, e) => onChanged(s.SelectedIndex);
            return s;
        }

        private static ActionButton Button(string text, string icon, Action onClick)
        {
            var b = new ActionButton { Text = text, Icon = icon, Kind = ButtonKind.Secondary };
            b.Width = b.PreferredWidth;
            b.Click += (s, e) => onClick();
            return b;
        }

        private static int ThemeIndex(string theme)
        {
            if (string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase)) return 0;
            if (string.Equals(theme, "system", StringComparison.OrdinalIgnoreCase)) return 2;
            return 1;
        }

        private static int AccentIndex(string accent)
        {
            switch ((accent ?? "").ToLowerInvariant())
            {
                case "violet": return 1;
                case "emerald": return 2;
                case "amber": return 3;
                default: return 0;
            }
        }

        private static string AccentName(int index)
        {
            switch (index)
            {
                case 1: return "violet";
                case 2: return "emerald";
                case 3: return "amber";
                default: return "blue";
            }
        }

        private static int FontScaleIndex(double scale)
        {
            if (scale < 0.98) return 0;
            if (scale > 1.06) return 2;
            return 1;
        }

        private static double FontScaleValue(int index)
        {
            switch (index)
            {
                case 0: return 0.9;
                case 2: return 1.15;
                default: return 1.0;
            }
        }

        private static int RefreshIndex(int seconds)
        {
            if (seconds <= 2) return 0;
            if (seconds <= 3) return 1;
            if (seconds <= 5) return 2;
            return 3;
        }

        private static int RefreshValue(int index)
        {
            switch (index)
            {
                case 0: return 2;
                case 2: return 5;
                case 3: return 10;
                default: return 3;
            }
        }

        private static int LogLinesIndex(int lines)
        {
            if (lines <= 200) return 0;
            if (lines <= 300) return 1;
            if (lines <= 500) return 2;
            return 3;
        }

        private static int LogLinesValue(int index)
        {
            switch (index)
            {
                case 0: return 200;
                case 2: return 500;
                case 3: return 1000;
                default: return 300;
            }
        }

        private static int DelayIndex(int seconds)
        {
            if (seconds <= 0) return 0;
            if (seconds <= 5) return 1;
            if (seconds <= 15) return 2;
            return 3;
        }

        private static int DelayValue(int index)
        {
            switch (index)
            {
                case 0: return 0;
                case 2: return 15;
                case 3: return 30;
                default: return 5;
            }
        }

        private static int TimeoutIndex(int seconds)
        {
            if (seconds <= 120) return 0;
            if (seconds <= 180) return 1;
            return 2;
        }

        private static int TimeoutValue(int index)
        {
            switch (index)
            {
                case 0: return 120;
                case 2: return 300;
                default: return 180;
            }
        }
    }

}
