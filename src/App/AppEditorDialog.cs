using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.App
{
    /// <summary>
    /// Edits one app manifest without touching its scripts. Unknown JSON fields are preserved
    /// by ManifestStore.SavePreservingUnknown; the dialog works on a copy so Cancel is safe.
    /// </summary>
    internal sealed class AppEditorDialog : ModernForm
    {
        private const int Pad = 20;
        private const int HeaderHeight = 78;
        private const int FooterHeight = 66;

        private readonly AppManifest _original;
        private readonly List<Row> _rows = new List<Row>();
        private readonly Panel _body;
        private ToolTip _tips;

        private FieldText _id;
        private FieldText _name;
        private FieldText _description;
        private FieldText _group;
        private FieldNumber _order;
        private FieldSelect _profile;
        private FieldText _deps;
        private FieldText _expectProcess;

        private FieldText _workDir;
        private FieldSelect _shell;
        private FieldText _start;
        private FieldText _stop;
        private FieldText _restart;
        private FieldText _status;
        private FieldText _log;
        private FieldCheck _statusJson;
        private FieldNumber _timeout;
        private FieldText _env;

        private FieldNumber _port;
        private FieldCheck _syncPorts;
        private FieldText _extraPorts;
        private FieldText _homeUrl;
        private FieldSelect _healthKind;
        private FieldText _healthHost;
        private FieldNumber _healthPort;
        private FieldText _healthPorts;
        private FieldText _healthUrl;
        private FieldNumber _healthTimeout;
        private FieldNumber _healthStatus;

        private FieldCheck _allowAutoStart;
        private FieldCheck _allowAutoStop;

        private bool _binding;
        private int _lastPort;
        private bool _testMode;
        private string _testError;

        public AppEditorDialog(AppManifest app)
        {
            if (app == null) throw new ArgumentNullException("app");
            _original = AppManifest.FromJson(ManifestStore.ToMap(app));
            _original.JsonPath = app.JsonPath;

            Text = "编辑应用";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = ThemeManager.FitWindow(700, 760);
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
            Bind();
            Reflow();
        }

        /// <summary>The edited manifest, valid only when DialogResult is OK.</summary>
        public AppManifest Result { get; private set; }

        // Narrow hooks used by tests\ui\EditorProbe.cs; the dialog itself owns all real editing.
        internal void TestSetPort(int port) { _port.Value = port; }
        internal string TestHomeUrl { get { return _homeUrl.Text; } }
        internal string TestHealthUrl { get { return _healthUrl.Text; } }
        internal int TestHealthPort { get { return (int)_healthPort.Value; } }
        internal string TestWorkDir { get { return _workDir.Text; } set { _workDir.Text = value ?? ""; } }
        internal string TestStart { get { return _start.Text; } set { _start.Text = value ?? ""; } }
        internal string TestName { get { return _name.Text; } set { _name.Text = value ?? ""; } }
        internal string TestError { get { return _testError; } }
        internal AppManifest TestSave()
        {
            _testMode = true;
            _testError = null;
            try { Save(); }
            finally { _testMode = false; }
            return Result;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            var p = ThemeManager.Current;
            Draw.Text(g, Text, UiFont.H1, p.Text, new Rectangle(Pad, 14, ClientSize.Width - Pad * 2, 32));
            Draw.Text(g, "修改脚本、路径、端口与权限；保存只写入清单，不会重启正在运行的应用",
                UiFont.Small, p.TextDim, new Rectangle(Pad, 46, ClientSize.Width - Pad * 2, 18));
            using (var pen = new Pen(p.Border))
                g.DrawLine(pen, 0, HeaderHeight - 1, ClientSize.Width, HeaderHeight - 1);
        }

        private sealed class Row
        {
            public string Label;
            public bool Section;
            public Control Control;
            public int Top;
        }

        private void AddSection(string title)
        {
            _rows.Add(new Row { Label = title, Section = true });
        }

        private void AddRow(string label, Control control, string hint = null)
        {
            _rows.Add(new Row { Label = label, Control = control });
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
                using (var pen = new Pen(ThemeManager.Current.Border))
                    e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
            };
            var cancel = new ActionButton { Text = "取消", Kind = ButtonKind.Secondary, Width = 88, Height = 34 };
            var save = new ActionButton { Text = "保存", Kind = ButtonKind.Primary, Width = 110, Height = 34 };
            cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            save.Click += (s, e) => Save();
            footer.Controls.Add(cancel);
            footer.Controls.Add(save);
            footer.Resize += (s, e) => LayoutFooter(footer, cancel, save);
            LayoutFooter(footer, cancel, save);
            Controls.Add(footer);
        }

        private static void LayoutFooter(Panel footer, Control cancel, Control save)
        {
            save.SetBounds(footer.Width - Pad - save.Width, (FooterHeight - 34) / 2, save.Width, 34);
            cancel.SetBounds(save.Left - 10 - cancel.Width, (FooterHeight - 34) / 2, cancel.Width, 34);
        }

        private void BuildFields()
        {
            _id = new FieldText { ReadOnly = true };
            _name = new FieldText { Placeholder = "显示名称" };
            _description = new FieldText { Placeholder = "一句话说明（可选）" };
            _group = new FieldText { Placeholder = "未分组" };
            _order = new FieldNumber { Minimum = 0, Maximum = 9999 };
            _profile = new FieldSelect();
            _profile.AddRange("自动推断", "service · 长驻服务", "process · 进程", "action · 一次性动作");
            _deps = new FieldText { Placeholder = "依赖的应用 id，逗号分隔" };
            _expectProcess = new FieldText { Placeholder = "进程名，逗号分隔（如 obs64,ffmpeg）" };

            _workDir = new FieldText { Placeholder = "项目根目录；脚本相对路径以此为准" };
            _shell = new FieldSelect();
            _shell.AddRange("PowerShell", "cmd", "直接执行（exe）");
            _start = new FieldText { Placeholder = "启动命令或脚本相对路径" };
            _stop = new FieldText { Placeholder = "停止命令（可选）" };
            _restart = new FieldText { Placeholder = "重启命令（可选；留空为停止 + 启动）" };
            _status = new FieldText { Placeholder = "状态命令（service 必填）" };
            _log = new FieldText { Placeholder = "日志文件或目录（相对 workDir）" };
            _statusJson = new FieldCheck { Text = "status 命令支持输出 JSON", Height = 30 };
            _timeout = new FieldNumber { Minimum = 5, Maximum = 7200 };
            _env = new FieldText { Placeholder = "KEY=VALUE;KEY2=VALUE（可选）" };

            _port = new FieldNumber { Minimum = 0, Maximum = 65535 };
            _syncPorts = new FieldCheck { Text = "修改主端口时，同步本机入口与健康检查地址", Height = 30 };
            _extraPorts = new FieldText { Placeholder = "额外端口，逗号分隔（可选）" };
            _homeUrl = new FieldText { Placeholder = "入口地址（可选，仅本机地址会随端口联动）" };
            _healthKind = new FieldSelect();
            _healthKind.AddRange("不探测", "HTTP", "端口", "TCP（远程主机）");
            _healthHost = new FieldText { Placeholder = "主机（HTTP/端口可留空，TCP 必填）" };
            _healthPort = new FieldNumber { Minimum = 0, Maximum = 65535 };
            _healthPorts = new FieldText { Placeholder = "健康检查端口列表，逗号分隔（可选）" };
            _healthUrl = new FieldText { Placeholder = "HTTP 健康检查地址（可选）" };
            _healthTimeout = new FieldNumber { Minimum = 200, Maximum = 60000 };
            _healthStatus = new FieldNumber { Minimum = 0, Maximum = 599 };

            _allowAutoStart = new FieldCheck { Text = "允许自动化规则启动这个应用", Height = 30 };
            _allowAutoStop = new FieldCheck { Text = "允许自动化规则停止这个应用", Height = 30 };

            var pickDir = new ActionButton { Text = "浏览目录…", Kind = ButtonKind.Ghost, Small = true, Height = 30, Width = 160, Backdrop = SurfaceLayer.Page };
            pickDir.Click += (s, e) => PickDirectory();
            var pickScript = new ActionButton { Text = "从启动脚本识别…", Kind = ButtonKind.Ghost, Small = true, Height = 30, Width = 190, Backdrop = SurfaceLayer.Page };
            pickScript.Click += (s, e) => PickScript();

            _port.TextChanged += (s, e) => OnPortTextChanged();

            AddSection("基本信息");
            AddRow("ID", _id);
            AddRow("名称", _name);
            AddRow("说明", _description);
            AddRow("分组", _group);
            AddRow("排序", _order);
            AddRow("Profile", _profile, "决定规范检查合同；留空按清单内容推断");
            AddRow("依赖项目", _deps, "批量启动/停止时先处理这些 id");
            AddRow("进程名", _expectProcess, "进程型应用的判活依据，可只写部分名称");

            AddSection("脚本与工作目录");
            AddRow("工作目录", _workDir, "所有相对脚本路径的基准；省略时使用清单所在目录并告警");
            AddRow(null, pickDir);
            AddRow("Shell", _shell);
            AddRow("启动", _start);
            AddRow("停止", _stop);
            AddRow("重启", _restart);
            AddRow("状态", _status, "service 必须有 status；process/action 可省略");
            AddRow("日志", _log);
            AddRow(null, _statusJson);
            AddRow("超时（秒）", _timeout, "建议 10..900");
            AddRow("环境变量", _env, "每项 KEY=VALUE，用分号分隔；不会显示在界面上");
            AddRow(null, pickScript);

            AddSection("端口与入口");
            AddRow("主端口", _port, "0 表示不声明；Hub 只改清单，不会改应用真实监听端口");
            AddRow(null, _syncPorts);
            AddRow("其他端口", _extraPorts, "除主端口外的 ports 列表");
            AddRow("入口地址", _homeUrl, "点击“入口”时打开的本机或远程地址");

            AddSection("健康检查");
            AddRow("方式", _healthKind, "HTTP / 端口 / TCP 是快速探针，决定列表状态");
            AddRow("主机", _healthHost, "TCP 远程主机必填；本地可留空");
            AddRow("端口", _healthPort, "0 表示不指定");
            AddRow("端口列表", _healthPorts);
            AddRow("健康地址", _healthUrl, "HTTP 健康检查地址");
            AddRow("超时（毫秒）", _healthTimeout);
            AddRow("期望状态码", _healthStatus, "0 表示任意 2xx/3xx");

            AddSection("自动化权限");
            AddRow(null, _allowAutoStart);
            AddRow(null, _allowAutoStop, "自动停止默认关闭，需要在这里显式允许");
        }

        private void Bind()
        {
            _binding = true;
            var app = _original;
            _id.Text = app.Id;
            _name.Text = app.Name ?? "";
            _description.Text = app.Description ?? "";
            _group.Text = app.Group ?? "";
            _order.Value = Math.Max(0, Math.Min(9999, app.Order));
            _profile.SelectedIndex = ProfileIndex(app.Profile);
            _deps.Text = string.Join(", ", app.DependsOn.ToArray());
            _expectProcess.Text = string.Join(", ", app.ExpectProcess.ToArray());

            _workDir.Text = app.WorkingDirectory ?? "";
            _shell.SelectedIndex = ShellIndex(app.Run.Shell);
            _start.Text = app.Run.Start ?? "";
            _stop.Text = app.Run.Stop ?? "";
            _restart.Text = app.Run.Restart ?? "";
            _status.Text = app.Run.Status ?? "";
            _log.Text = app.Run.Log ?? "";
            _statusJson.Checked = app.Run.StatusJson;
            _timeout.Value = Math.Max(5, Math.Min(7200, app.Run.TimeoutSeconds));
            _env.Text = string.Join(";", app.Run.Env.Select(kv => kv.Key + "=" + kv.Value).ToArray());

            int primary = 0;
            if (app.Ports != null && app.Ports.Count > 0) primary = app.Ports[0];
            else if (app.Health != null && app.Health.Port > 0) primary = app.Health.Port;
            _port.Value = Math.Max(0, Math.Min(65535, primary));
            _lastPort = primary;
            IEnumerable<int> extra = app.Ports != null && app.Ports.Count > 0
                ? app.Ports.Skip(1)
                : Enumerable.Empty<int>();
            _extraPorts.Text = string.Join(", ", extra.Select(p => p.ToString()).ToArray());
            _syncPorts.Checked = true;
            _homeUrl.Text = app.HomeUrl ?? "";

            var health = app.Health ?? new ProbeSpec();
            _healthKind.SelectedIndex = HealthIndex(health.Kind);
            _healthHost.Text = health.Host ?? "";
            _healthPort.Value = Math.Max(0, Math.Min(65535, health.Port));
            _healthPorts.Text = string.Join(", ", (health.Ports ?? new List<int>()).Select(p => p.ToString()).ToArray());
            _healthUrl.Text = health.Url ?? "";
            _healthTimeout.Value = Math.Max(200, Math.Min(60000, health.TimeoutMs));
            _healthStatus.Value = Math.Max(0, Math.Min(599, health.ExpectStatus));

            _allowAutoStart.Checked = app.Automation == null || app.Automation.AllowAutoStart;
            _allowAutoStop.Checked = app.Automation != null && app.Automation.AllowAutoStop;
            _binding = false;
        }

        private static int ProfileIndex(string profile)
        {
            switch ((profile ?? "").Trim().ToLowerInvariant())
            {
                case AppManifest.ProfileService: return 1;
                case AppManifest.ProfileProcess: return 2;
                case AppManifest.ProfileAction: return 3;
                default: return 0;
            }
        }

        private static int ShellIndex(ShellKind shell)
        {
            if (shell == ShellKind.Cmd) return 1;
            if (shell == ShellKind.Direct) return 2;
            return 0;
        }

        private static ShellKind ShellOf(int index)
        {
            if (index == 1) return ShellKind.Cmd;
            if (index == 2) return ShellKind.Direct;
            return ShellKind.PowerShell;
        }

        private static int HealthIndex(string kind)
        {
            switch ((kind ?? "").Trim().ToLowerInvariant())
            {
                case ProbeSpec.KindHttp: return 1;
                case ProbeSpec.KindPort: return 2;
                case ProbeSpec.KindTcp: return 3;
                default: return 0;
            }
        }

        private static string HealthOf(int index)
        {
            switch (index)
            {
                case 1: return ProbeSpec.KindHttp;
                case 2: return ProbeSpec.KindPort;
                case 3: return ProbeSpec.KindTcp;
                default: return ProbeSpec.KindNone;
            }
        }

        private void OnPortTextChanged()
        {
            if (_binding) return;
            int now;
            if (!int.TryParse((_port.Text ?? "").Trim(), out now)) return;
            if (now < 0 || now > 65535) return;
            int old = _lastPort;
            if (old == now) return;

            _binding = true;
            if (_syncPorts.Checked)
            {
                string healthHost = (_healthHost.Text ?? "").Trim();
                bool localHealthHost = AppEditPorts.IsLocalHost(healthHost);
                if (localHealthHost && (int)_healthPort.Value == old) _healthPort.Value = now;
                if (AppEditPorts.IsLocalUrl(_homeUrl.Text))
                    _homeUrl.Text = AppEditPorts.ChangeUrlPort(_homeUrl.Text, old, now);
                if (AppEditPorts.IsLocalUrl(_healthUrl.Text))
                    _healthUrl.Text = AppEditPorts.ChangeUrlPort(_healthUrl.Text, old, now);
            }
            _binding = false;
            _lastPort = now;
        }

        private void PickDirectory()
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择项目根目录";
                dlg.ShowNewFolderButton = false;
                string current = (_workDir.Text ?? "").Trim();
                try
                {
                    string full = PathUtil.ResolveDir(current, _original.JsonPath);
                    if (!string.IsNullOrEmpty(full) && Directory.Exists(full)) dlg.SelectedPath = full;
                }
                catch { }
                if (dlg.ShowDialog(this) == DialogResult.OK) _workDir.Text = dlg.SelectedPath;
            }
        }

        private void PickScript()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "选择启动脚本或程序";
                dlg.Filter = "脚本或程序|*.cmd;*.bat;*.ps1;*.exe;*.com|所有文件|*.*";
                dlg.CheckFileExists = true;
                string current = ResolveWorkDir();
                if (!string.IsNullOrEmpty(current) && Directory.Exists(current)) dlg.InitialDirectory = current;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;

                string file = dlg.FileName;
                string root = AppEditPaths.InferProjectRoot(file) ?? current;
                if (!string.IsNullOrEmpty(root)) _workDir.Text = root;

                var shell = AppEditPaths.DetectShell(file) ?? ShellKind.PowerShell;
                _shell.SelectedIndex = ShellIndex(shell);
                string rel = AppEditPaths.NormalizeScriptPath(file, root);
                _start.Text = AppEditPaths.CommandForScript(rel, shell);

                var siblings = AppEditPaths.FindSiblingCommands(root, shell);
                string value;
                if (string.IsNullOrWhiteSpace(_stop.Text) && siblings.TryGetValue("stop", out value)) _stop.Text = value;
                if (string.IsNullOrWhiteSpace(_restart.Text) && siblings.TryGetValue("restart", out value)) _restart.Text = value;
                if (string.IsNullOrWhiteSpace(_status.Text) && siblings.TryGetValue("status", out value)) _status.Text = value;
            }
        }

        private string ResolveWorkDir()
        {
            string text = (_workDir.Text ?? "").Trim();
            if (text.Length == 0) return _original.EffectiveDirectory;
            try { return PathUtil.ResolveDir(text, _original.JsonPath); }
            catch { return text; }
        }

        private void Reflow()
        {
            if (_body == null || _rows == null || _shell == null) return;
            int width = _body.ClientSize.Width;
            int x = Pad + FieldMetrics.LabelWidth;
            int controlWidth = Math.Max(180, width - x - Pad - SystemInformation.VerticalScrollBarWidth);
            int y = 14;
            bool first = true;
            foreach (var row in _rows)
            {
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
                    if (row.Label == null)
                    {
                        int wide = row.Control is ActionButton
                            ? row.Control.Width
                            : controlWidth + FieldMetrics.LabelWidth;
                        row.Control.SetBounds(Pad, y, wide, row.Control.Height);
                    }
                    else
                        row.Control.SetBounds(x, y, controlWidth, row.Control.Height);
                    y += Math.Max(row.Control.Height, 30) + FieldMetrics.RowGap;
                }
            }
            _body.AutoScrollMinSize = new Size(0, y + 14);
            _body.Invalidate();
        }

        private void PaintBody(Graphics g)
        {
            var p = ThemeManager.Current;
            int width = _body.ClientSize.Width;
            foreach (var row in _rows)
            {
                if (row.Section)
                {
                    if (row.Top > 20)
                    {
                        using (var pen = new Pen(p.Border))
                            g.DrawLine(pen, Pad, row.Top - 12, width - Pad - SystemInformation.VerticalScrollBarWidth, row.Top - 12);
                    }
                    Draw.Text(g, row.Label, UiFont.SmallStrong, p.Accent, new Rectangle(Pad, row.Top, width - Pad * 2, 22));
                }
                else if (!string.IsNullOrEmpty(row.Label) && row.Control != null)
                {
                    int h = row.Control.Height;
                    int labelHeight = 20;
                    int top = row.Top + Math.Max(0, (Math.Min(h, FieldMetrics.Height) - labelHeight) / 2);
                    Draw.Text(g, row.Label, UiFont.Small, p.TextMuted,
                        new Rectangle(Pad, top, FieldMetrics.LabelWidth - 12, labelHeight));
                }
            }
        }

        // -------------------------------------------------------------- save

        private void Save()
        {
            string name = (_name.Text ?? "").Trim();
            if (name.Length == 0) { Warn("请填写显示名称"); _name.FocusInput(); return; }

            var app = AppManifest.FromJson(ManifestStore.ToMap(_original));
            app.JsonPath = _original.JsonPath;
            app.Name = name;
            app.Description = (_description.Text ?? "").Trim();
            app.Group = (_group.Text ?? "").Trim();
            if (app.Group.Length == 0) app.Group = "未分组";
            app.Order = (int)_order.Value;
            app.Profile = _profile.SelectedIndex == 1 ? AppManifest.ProfileService
                : _profile.SelectedIndex == 2 ? AppManifest.ProfileProcess
                : _profile.SelectedIndex == 3 ? AppManifest.ProfileAction
                : null;
            app.DependsOn = SplitIds(_deps.Text);
            app.ExpectProcess = SplitIds(_expectProcess.Text);

            string workDir = (_workDir.Text ?? "").Trim();
            app.WorkingDirectory = workDir.Length == 0 ? null : workDir;
            string root = ResolveWorkDir();
            var shell = ShellOf(_shell.SelectedIndex);
            app.Run.Shell = shell;
            app.Run.Start = NormalizeCommand(_start.Text, root);
            app.Run.Stop = NormalizeCommand(_stop.Text, root);
            app.Run.Restart = NormalizeCommand(_restart.Text, root);
            app.Run.Status = NormalizeCommand(_status.Text, root);
            app.Run.Log = (_log.Text ?? "").Trim();
            if (app.Run.Log.Length == 0) app.Run.Log = null;
            app.Run.StatusJson = _statusJson.Checked;
            app.Run.TimeoutSeconds = (int)_timeout.Value;

            Dictionary<string, string> env;
            string envError;
            if (!ParseEnv(_env.Text, out env, out envError)) { Warn(envError); _env.FocusInput(); return; }
            app.Run.Env = env;

            int primary = (int)_port.Value;
            if (primary < 0 || primary > 65535) { Warn("主端口需在 0..65535 之间"); _port.FocusInput(); return; }
            List<int> extra;
            string portError;
            if (!ParsePorts(_extraPorts.Text, out extra, out portError)) { Warn("其他端口: " + portError); _extraPorts.FocusInput(); return; }
            List<int> healthPorts;
            if (!ParsePorts(_healthPorts.Text, out healthPorts, out portError)) { Warn("健康检查端口: " + portError); _healthPorts.FocusInput(); return; }

            var ports = new List<int>();
            if (primary > 0) ports.Add(primary);
            foreach (var p in extra) if (!ports.Contains(p)) ports.Add(p);
            app.Ports = ports;

            // Keep an existing PORT variable in sync when the main port changed and it matched
            // the old port. Other environment values are left exactly as the user typed them.
            int originalPort = OriginalPrimaryPort();
            if (primary > 0 && primary != originalPort)
            {
                foreach (var key in app.Run.Env.Keys.ToList())
                {
                    if (!string.Equals(key, "PORT", StringComparison.OrdinalIgnoreCase)) continue;
                    int value;
                    if (int.TryParse(app.Run.Env[key], out value) && value == originalPort)
                        app.Run.Env[key] = primary.ToString();
                }
            }

            app.HomeUrl = (_homeUrl.Text ?? "").Trim();
            app.Health.Kind = HealthOf(_healthKind.SelectedIndex);
            app.Health.Host = (_healthHost.Text ?? "").Trim();
            app.Health.Port = (int)_healthPort.Value;
            app.Health.Ports = healthPorts;
            app.Health.Url = (_healthUrl.Text ?? "").Trim();
            app.Health.TimeoutMs = (int)_healthTimeout.Value;
            app.Health.ExpectStatus = (int)_healthStatus.Value;

            app.Automation.AllowAutoStart = _allowAutoStart.Checked;
            app.Automation.AllowAutoStop = _allowAutoStop.Checked;

            var issues = new List<LoadIssue>();
            ManifestStore.Validate(app, app.JsonPath ?? "", issues);
            var fatal = issues.FirstOrDefault(i => i.Fatal);
            if (fatal != null) { Warn(fatal.Message); return; }

            Result = app;
            DialogResult = DialogResult.OK;
            Close();
        }

        private int OriginalPrimaryPort()
        {
            if (_original.Ports != null && _original.Ports.Count > 0) return _original.Ports[0];
            if (_original.Health != null && _original.Health.Port > 0) return _original.Health.Port;
            return 0;
        }

        private static List<string> SplitIds(string text)
        {
            return (text ?? "")
                .Split(new[] { ',', ';', '\n', '\r', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string NormalizeCommand(string text, string root)
        {
            string value = (text ?? "").Trim();
            if (value.Length == 0) return null;
            if (value.IndexOfAny(new[] { '&', '|', '>', '<', '"' }) >= 0) return value;
            try
            {
                string resolved = Path.IsPathRooted(value) ? value : Path.Combine(root ?? "", value);
                resolved = Path.GetFullPath(resolved);
                if (File.Exists(resolved)) return AppEditPaths.NormalizeScriptPath(resolved, root);
            }
            catch { }
            return value;
        }

        private static bool ParsePorts(string text, out List<int> ports, out string error)
        {
            ports = new List<int>();
            error = null;
            foreach (var part in (text ?? "").Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int value;
                if (!int.TryParse(part.Trim(), out value) || value < 1 || value > 65535)
                {
                    error = "端口需为 1..65535 的数字: " + part;
                    return false;
                }
                if (!ports.Contains(value)) ports.Add(value);
            }
            return true;
        }

        private static bool ParseEnv(string text, out Dictionary<string, string> env, out string error)
        {
            env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            error = null;
            foreach (var raw in (text ?? "").Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string item = raw.Trim();
                if (item.Length == 0) continue;
                int pos = item.IndexOf('=');
                if (pos <= 0)
                {
                    error = "环境变量格式应为 KEY=VALUE: " + item;
                    return false;
                }
                string key = item.Substring(0, pos).Trim();
                string value = item.Substring(pos + 1).Trim();
                if (key.Length == 0 || key.IndexOf(' ') >= 0)
                {
                    error = "环境变量名无效: " + key;
                    return false;
                }
                env[key] = value;
            }
            return true;
        }

        private void Warn(string message)
        {
            if (_testMode) { _testError = message; return; }
            MessageBox.Show(this, message, "Launcher Hub", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
