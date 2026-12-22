using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.Setup
{
    /// <summary>
    /// The wizard window: brand rail on the left, one page at a time on the right, two footer actions.
    /// Borderless and fully drawn so the installer matches the app instead of looking like a 2006 setup.
    /// </summary>
    internal sealed class SetupForm : Form
    {
        private const int WmNclButtonDown = 0xA1;
        private const int HtCaption = 0x2;

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private readonly SetupOptions _options;
        private readonly SetupLog _log;
        private readonly InstallerEngine _engine;
        private readonly InstallRecord _existing;

        private readonly RailSteps _rail;
        private readonly UiButton _primary;
        private readonly UiButton _secondary;
        private readonly CloseButton _close;

        private LocationPage _location;
        private OptionsPage _optionsPage;
        private ProgressPage _progress;
        private ResultPage _result;
        private UninstallPage _uninstall;
        private WizardPage[] _pages;
        private int _page;
        private bool _busy;
        private string _target;
        private string _footerHint = string.Empty;
        private string _uninstallTarget = string.Empty;
        private bool _uninstallPurge;
        private bool _uninstallDone;

        public SetupForm(SetupOptions options, SetupLog log)
        {
            _options = options;
            _log = log;
            _engine = new InstallerEngine(options, log);
            _existing = _engine.DetectExisting();
            _target = _engine.ResolveTargetDirectory();
            if (!_options.AutostartExplicit && InstallerEngine.IsRunValuePresent(_options.AppId))
                _options.Autostart = true;

            Text = options.Uninstall ? "卸载 Launcher Hub" : "安装 Launcher Hub";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(SetupTheme.S(820), SetupTheme.S(556));
            BackColor = SetupTheme.P.Bg;
            ForeColor = SetupTheme.P.Text;
            DoubleBuffered = true;
            KeyPreview = true;
            Font = SetupTheme.Get(10f);

            _rail = new RailSteps { BackColor = SetupTheme.P.RailTop };
            _rail.MouseDown += (s, e) => BeginDrag();
            _close = new CloseButton();
            _close.Click += (s, e) => RequestClose();
            _primary = new UiButton { Kind = UiButtonKind.Primary, TabStop = true };
            _primary.Click += (s, e) => OnPrimary();
            _secondary = new UiButton { Kind = UiButtonKind.Secondary, TabStop = true };
            _secondary.Click += (s, e) => OnSecondary();

            Controls.Add(_rail);
            Controls.Add(_close);
            Controls.Add(_secondary);
            Controls.Add(_primary);

            BuildPages();
        }

        public SetupOptions Options
        {
            get { return _options; }
        }

        public SetupLog Log
        {
            get { return _log; }
        }

        public InstallerEngine Engine
        {
            get { return _engine; }
        }

        public InstallRecord Existing
        {
            get { return _existing; }
        }

        public string TargetDirectory
        {
            get { return _target; }
        }

        public bool Busy
        {
            get { return _busy; }
        }

        public void SetTargetDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return;
            _target = InstallPaths.Normalize(directory);
            _options.Directory = _target;
            _options.DirectoryExplicit = true;
        }

        public void BeginDrag()
        {
            if (WindowState == FormWindowState.Normal)
            {
                ReleaseCapture();
                SendMessage(Handle, WmNclButtonDown, (IntPtr)HtCaption, IntPtr.Zero);
            }
        }

        private void BuildPages()
        {
            if (_options.Uninstall)
            {
                var record = _existing;
                _uninstall = new UninstallPage(this, record);
                _progress = new ProgressPage(this);
                _result = new ResultPage(this);
                _pages = new WizardPage[] { _uninstall, _progress, _result };
                _rail.SetItems(new[] { "确认卸载", "移除程序", "完成" });
            }
            else
            {
                _location = new LocationPage(this);
                _optionsPage = new OptionsPage(this);
                _progress = new ProgressPage(this);
                _result = new ResultPage(this);
                _pages = new WizardPage[] { _location, _optionsPage, _progress, _result };
                _rail.SetItems(new[] { "安装位置", "安装选项", "写入文件", "完成" });
            }
            foreach (var page in _pages)
            {
                page.Visible = false;
                Controls.Add(page);
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplyChrome();
            LayoutAll();
            _log.Written += OnLogLine;
            foreach (var line in _log.Lines) _progress.Log(line);
            if (_options.Uninstall)
            {
                ShowPage(0);
            }
            else
            {
                var start = _options.StartPage;
                if (start > 0 && start < _pages.Length - 1) ShowPage(start);
                else ShowPage(0);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_busy && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                _progress.SetBusyHint("安装正在进行，请等待完成。");
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutAll();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (_uninstallDone) InstallerEngine.ScheduleSelfDelete(_uninstallTarget, _uninstallPurge);
        }

        private void LayoutAll()
        {
            if (_rail == null) return;
            int railWidth = SetupTheme.S(232);
            int footerTop = ClientSize.Height - SetupTheme.S(76);
            _rail.SetBounds(SetupTheme.S(26), SetupTheme.S(176), railWidth - SetupTheme.S(52),
                Math.Max(SetupTheme.S(120), footerTop - SetupTheme.S(176) - SetupTheme.S(30)));

            _close.SetBounds(ClientSize.Width - SetupTheme.S(46), SetupTheme.S(16),
                SetupTheme.S(30), SetupTheme.S(30));

            var content = new Rectangle(railWidth + SetupTheme.S(40), SetupTheme.S(40),
                Math.Max(SetupTheme.S(420), ClientSize.Width - railWidth - SetupTheme.S(40) - SetupTheme.S(48)),
                Math.Max(SetupTheme.S(300), footerTop - SetupTheme.S(40) - SetupTheme.S(12)));
            if (_pages != null)
            {
                foreach (var page in _pages)
                {
                    page.Bounds = content;
                    page.Arranged();
                }
            }

            int buttonTop = footerTop + SetupTheme.S(19);
            _primary.SetBounds(ClientSize.Width - SetupTheme.S(40) - SetupTheme.S(112), buttonTop,
                SetupTheme.S(112), SetupTheme.S(38));
            _secondary.SetBounds(_primary.Left - SetupTheme.S(10) - SetupTheme.S(96), buttonTop,
                SetupTheme.S(96), SetupTheme.S(38));
            Invalidate();
        }

        private void ShowPage(int index)
        {
            _page = Math.Max(0, Math.Min(_pages.Length - 1, index));
            for (int i = 0; i < _pages.Length; i++)
            {
                bool visible = i == _page;
                if (_pages[i].Visible != visible) _pages[i].Visible = visible;
            }
            if (_options.Uninstall)
            {
                _rail.ActiveIndex = _page == 0 ? 0 : _page == 1 ? 1 : 2;
                if (_page == 0)
                {
                    if (_existing == null && !File.Exists(Path.Combine(_target, "bin", "hub.exe")))
                    {
                        _footerHint = "没有找到可卸载的安装。";
                        ConfigureFooter(true, "查看日志", "关闭", UiButtonKind.Primary);
                    }
                    else
                    {
                        _footerHint = "只移除程序，应用数据默认保留。";
                        ConfigureFooter(true, "取消", "卸载", UiButtonKind.Danger);
                    }
                }
                else if (_page == 1)
                {
                    _footerHint = "正在卸载，请不要关闭窗口。";
                    ConfigureFooter(false, null, null, UiButtonKind.Primary);
                }
                else
                {
                    _footerHint = "卸载完成。";
                    ConfigureFooter(true, "查看日志", "关闭", UiButtonKind.Primary);
                }
            }
            else
            {
                _rail.ActiveIndex = _page;
                switch (_page)
                {
                    case 0:
                        _footerHint = "安装到当前用户目录。";
                        ConfigureFooter(true, "取消", "下一步", UiButtonKind.Primary);
                        break;
                    case 1:
                        _footerHint = "确认后开始写入。";
                        ConfigureFooter(true, "上一步", "安装", UiButtonKind.Primary);
                        break;
                    case 2:
                        _footerHint = "正在写入文件，请不要关闭窗口。";
                        ConfigureFooter(false, null, null, UiButtonKind.Primary);
                        break;
                    default:
                        _footerHint = "安装完成。";
                        ConfigureFooter(true, "打开安装目录", "完成", UiButtonKind.Primary);
                        break;
                }
            }
            _pages[_page].Arranged();
            _pages[_page].Invalidate();
            Invalidate();
        }

        private void ConfigureFooter(bool visible, string secondaryText, string primaryText, UiButtonKind kind)
        {
            _secondary.Visible = visible && !string.IsNullOrEmpty(secondaryText);
            _primary.Visible = visible && !string.IsNullOrEmpty(primaryText);
            if (_secondary.Visible) _secondary.Text = secondaryText;
            if (_primary.Visible)
            {
                _primary.Text = primaryText;
                _primary.Kind = kind;
            }
        }

        private void OnPrimary()
        {
            if (_busy) return;
            if (_options.Uninstall)
            {
                if (_page == 0)
                {
                    if (_existing == null && !File.Exists(Path.Combine(_target, "bin", "hub.exe"))) Close();
                    else StartUninstall(((UninstallPage)_pages[0]).Purge);
                }
                else if (_page == 2) Close();
                return;
            }
            switch (_page)
            {
                case 0:
                    var location = (LocationPage)_pages[0];
                    var error = location.Validate();
                    if (error != null)
                    {
                        location.ShowError(error);
                        return;
                    }
                    SetTargetDirectory(location.Directory);
                    location.ShowError(null);
                    ShowPage(1);
                    break;
                case 1:
                    var options = (OptionsPage)_pages[1];
                    _options.Desktop = options.DesktopShortcut;
                    _options.StartMenu = options.StartMenuShortcut;
                    _options.Autostart = options.Autostart;
                    _options.Migrate = options.Migrate;
                    _options.Launch = options.LaunchAfter;
                    StartInstall();
                    break;
                case 2:
                    break;
                default:
                    Close();
                    break;
            }
        }

        private void OnSecondary()
        {
            if (_busy) return;
            if (_options.Uninstall)
            {
                if (_page == 0) Close();
                else if (_page == 2) OpenLog();
                return;
            }
            if (_page == 0) Close();
            else if (_page == 1) ShowPage(0);
            else if (_page == 3) OpenDirectory();
        }

        private void StartInstall()
        {
            _busy = true;
            var steps = new[]
            {
                new WizardStep("检查安装位置", string.Empty),
                new WizardStep("关闭正在运行的实例", string.Empty),
                new WizardStep("写入程序文件", string.Empty),
                new WizardStep("迁移现有数据", string.Empty),
                new WizardStep("创建快捷方式", string.Empty),
                new WizardStep("注册卸载信息", string.Empty),
                new WizardStep("设置开机自启", string.Empty),
                new WizardStep("完成", string.Empty)
            };
            _progress.Reset("正在安装 Launcher Hub", "文件很小，通常几秒内完成。", steps);
            ShowPage(2);
            _engine.StepStarted += OnStepStarted;
            Task.Run(() =>
            {
                var result = _engine.Install();
                BeginInvoke(new Action(() => OnInstallDone(result)));
            });
        }

        private void StartUninstall(bool purge)
        {
            _busy = true;
            var steps = new[]
            {
                new WizardStep("关闭正在运行的实例", string.Empty),
                new WizardStep("删除快捷方式", string.Empty),
                new WizardStep("移除注册信息", string.Empty),
                new WizardStep("删除程序文件", string.Empty),
                new WizardStep(purge ? "清除应用与自动化数据" : "保留应用与自动化数据", string.Empty),
                new WizardStep("完成", string.Empty)
            };
            _progress.Reset("正在卸载 Launcher Hub", "程序文件会被删除，卸载完成后窗口自动关闭。", steps);
            ShowPage(1);
            _engine.StepStarted += OnStepStarted;
            Task.Run(() =>
            {
                var record = _existing ?? InstallPaths.ReadRecord(_target);
                var result = _engine.Uninstall(record, purge);
                BeginInvoke(new Action(() => OnUninstallDone(result, purge)));
            });
        }

        private void OnStepStarted(int index, int total, string detail)
        {
            if (!_busy) return;
            _progress.Step(index, total, detail);
        }

        private void OnLogLine(string line)
        {
            if (IsDisposed) return;
            try
            {
                if (InvokeRequired) BeginInvoke(new Action<string>(OnLogLine), line);
                else _progress.Log(line);
            }
            catch (InvalidOperationException)
            {
                // The window is closing; the file log still has everything.
            }
        }

        private void OnInstallDone(SetupResult result)
        {
            _busy = false;
            if (result.Ok)
            {
                _progress.CompleteAll();
                _result.SetInstalled(result.InstallDir, _options);
                ShowPage(3);
                _rail.ActiveIndex = 3;
                _footerHint = "安装完成，可以从桌面或开始菜单启动。";
            }
            else
            {
                _log.Write("安装未完成: " + result.Message);
                _result.SetError("安装未完成", result.Message);
                ShowPage(3);
                _rail.ActiveIndex = 3;
                _footerHint = "安装未完成，详细信息在日志里。";
                ConfigureFooter(true, "查看日志", "关闭", UiButtonKind.Primary);
            }
            Invalidate();
        }

        private void OnUninstallDone(SetupResult result, bool purge)
        {
            _busy = false;
            if (result.Ok)
            {
                _progress.CompleteAll();
                _result.SetUninstalled(result.InstallDir, purge);
                _uninstallTarget = result.InstallDir;
                _uninstallPurge = purge;
                _uninstallDone = true;
                ShowPage(2);
            }
            else
            {
                _result.SetError("卸载未完成", result.Message);
                ShowPage(2);
                ConfigureFooter(true, "查看日志", "关闭", UiButtonKind.Primary);
                _footerHint = "卸载未完成，详细信息在日志里。";
            }
            Invalidate();
        }

        private void OpenDirectory()
        {
            try
            {
                var dir = _result.InstallDirectory;
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch
            {
                // Explorer is best effort.
            }
        }

        private void OpenLog()
        {
            try
            {
                if (_log.Path.Length > 0) System.Diagnostics.Process.Start("notepad.exe", "\"" + _log.Path + "\"");
            }
            catch
            {
                // Notepad may be unavailable.
            }
        }

        private void RequestClose()
        {
            if (_busy) return;
            Close();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (!_busy) Close();
                return true;
            }
            if (keyData == Keys.Enter)
            {
                var active = ActiveControl;
                if (active is TextBox || active is UiField || active is UiButton) return base.ProcessCmdKey(ref msg, keyData);
                if (_primary.Visible && !_busy)
                {
                    OnPrimary();
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var p = SetupTheme.P;
            using (var brush = new SolidBrush(p.Bg))
                g.FillRectangle(brush, ClientRectangle);

            int railWidth = SetupTheme.S(232);
            using (var brush = new SolidBrush(p.RailTop))
                g.FillRectangle(brush, 0, 0, railWidth, ClientSize.Height);

            // Brand mark: the product's power glyph on a soft accent plate.
            int pad = SetupTheme.S(28);
            var plate = new Rectangle(pad, pad, SetupTheme.S(44), SetupTheme.S(44));
            Art.FillRound(g, plate, SetupTheme.S(12), SetupTheme.Alpha(p.Accent, 34));
            Art.StrokeRound(g, plate, SetupTheme.S(12), SetupTheme.Alpha(p.Accent, 90));
            Art.Power(g, new Rectangle(plate.Left + SetupTheme.S(10), plate.Top + SetupTheme.S(10),
                SetupTheme.S(24), SetupTheme.S(24)), p.Accent);

            Art.Text(g, "Launcher Hub", SetupTheme.Get(12.5f, FontStyle.Bold), p.RailText,
                new Rectangle(pad, SetupTheme.S(84), railWidth - pad * 2, SetupTheme.S(24)));
            Art.Text(g, "安装程序 " + HubInfo.Version, SetupTheme.Get(8.5f), p.RailMuted,
                new Rectangle(pad, SetupTheme.S(108), railWidth - pad * 2, SetupTheme.S(18)));

            Art.Text(g, "按用户安装", SetupTheme.Get(8.5f, FontStyle.Bold), SetupTheme.Mix(p.RailText, p.RailMuted, 0.35),
                new Rectangle(pad, ClientSize.Height - SetupTheme.S(74), railWidth - pad * 2, SetupTheme.S(18)));
            Art.Text(g, "不需要管理员权限", SetupTheme.Get(8.5f), p.RailMuted,
                new Rectangle(pad, ClientSize.Height - SetupTheme.S(54), railWidth - pad * 2, SetupTheme.S(18)));

            using (var pen = new Pen(SetupTheme.Alpha(p.Border, 120)))
                g.DrawLine(pen, railWidth, 0, railWidth, ClientSize.Height);

            int footerTop = ClientSize.Height - SetupTheme.S(76);
            using (var pen = new Pen(p.Border))
                g.DrawLine(pen, railWidth + SetupTheme.S(1), footerTop, ClientSize.Width, footerTop);
            if (_footerHint.Length > 0)
            {
                int hintLeft = railWidth + SetupTheme.S(40);
                int hintRight = _secondary.Visible ? _secondary.Left : _primary.Left;
                Art.Ellipsis(g, _footerHint, SetupTheme.Get(8.5f), p.TextDim,
                    new Rectangle(hintLeft, footerTop + SetupTheme.S(19),
                        Math.Max(SetupTheme.S(100), hintRight - hintLeft - SetupTheme.S(12)), SetupTheme.S(38)));
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyChrome();
        }

        private void ApplyChrome()
        {
            if (!IsHandleCreated) return;
            try
            {
                int preference = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(Handle, 33, ref preference, sizeof(int));
            }
            catch
            {
                // Rounded corners are cosmetic; square corners are fine on older Windows.
            }
        }

        /// <summary>Close affordance drawn like the app's title bar; hovering tints it red.</summary>
        private sealed class CloseButton : UiControl
        {
            private bool _hover;

            public CloseButton()
            {
                Size = new Size(SetupTheme.S(30), SetupTheme.S(30));
                Cursor = Cursors.Hand;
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

            protected override void OnPaint(PaintEventArgs e)
            {
                Prepare(e.Graphics);
                var p = SetupTheme.P;
                var rect = new Rectangle(0, 0, Width, Height);
                if (_hover) Art.FillRound(e.Graphics, rect, SetupTheme.S(8), p.Danger);
                Art.Cross(e.Graphics, new Rectangle(SetupTheme.S(9), SetupTheme.S(9),
                    Width - SetupTheme.S(18), Height - SetupTheme.S(18)), _hover ? Color.White : p.TextMuted, 1.7f);
            }
        }
    }

    /// <summary>Vista folder picker, with the legacy dialog as a fallback on stripped-down systems.</summary>
    internal static class FolderPicker
    {
        public static string Pick(IWin32Window owner, string initial)
        {
            try
            {
                var dialog = (IFileOpenDialog)Activator.CreateInstance(
                    Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")));
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | 0x20 | 0x40 | 0x800 | 0x8);
                dialog.SetTitle("选择安装位置");
                dialog.SetOkButtonLabel("选择此文件夹");
                if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial))
                {
                    IShellItem folder;
                    var iid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(initial, IntPtr.Zero, ref iid, out folder) == 0)
                        dialog.SetFolder(folder);
                }
                if (dialog.Show(owner.Handle) != 0) return null;
                IShellItem item;
                dialog.GetResult(out item);
                IntPtr buffer;
                item.GetDisplayName(0x80058000, out buffer);
                var path = Marshal.PtrToStringUni(buffer);
                if (buffer != IntPtr.Zero) Marshal.FreeCoTaskMem(buffer);
                return path;
            }
            catch
            {
                using (var fallback = new FolderBrowserDialog())
                {
                    fallback.Description = "选择安装位置";
                    fallback.ShowNewFolderButton = true;
                    if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial))
                        fallback.SelectedPath = initial;
                    return fallback.ShowDialog(owner) == DialogResult.OK ? fallback.SelectedPath : null;
                }
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext,
            ref Guid riid, out IShellItem item);

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig]
            int Show(IntPtr parent);
            void SetFileTypes(uint count, IntPtr filter);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
            void AddPlace(IShellItem item, int alignment);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
            void GetResults(out IntPtr items);
            void GetSelectedItems(out IntPtr items);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid riid, out IntPtr value);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint format, out IntPtr name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem item, uint hint, out int order);
        }
    }
}
