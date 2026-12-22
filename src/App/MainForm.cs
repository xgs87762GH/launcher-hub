using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.App
{
    /// <summary>
    /// Application shell: navigation, the card list, the detail/log pane and the settings
    /// page. All process work stays in Core; this class only orchestrates and paints.
    /// </summary>
    internal sealed class MainForm : ModernForm
    {
        private readonly string _appsArg;
        private readonly string _settingsPath;
        private HubSettings _settings;

        private ManifestStore _store;
        private List<AppRow> _allRows = new List<AppRow>();
        private readonly Dictionary<string, LogTailer> _tailers =
            new Dictionary<string, LogTailer>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AppState> _prevStates =
            new Dictionary<string, AppState>(StringComparer.OrdinalIgnoreCase);

        private Sidebar _sidebar;
        private StatusBar _status;
        private Panel _content;
        private Panel _pageDashboard;
        private Panel _pageApps;
        private Panel _pageSettings;
        private Panel _pageAutomation;
        private DashboardPage _dashboard;
        private readonly List<DashboardActivity> _activity = new List<DashboardActivity>();
        private AutomationPage _automationPage;
        private AutomationHost _automationHost;
        private Panel _toolbar;
        private Panel _listHost;
        private AppList _list;
        private DetailView _detail;
        private SettingsView _settingsView;
        private SearchBox _search;
        private Segmented _filter;
        private ActionButton _btnAllStart;
        private ActionButton _btnAllStop;
        private ActionButton _btnAdd;
        private GlyphButton _btnMore;
        private string _filterMode = "all";
        private string _headerSub = "";
        private int _toolbarActionsLeft;

        private readonly Timer _statusTimer = new Timer();
        private readonly Timer _logTimer = new Timer();
        private readonly Timer _updateTimer = new Timer();
        private string _updateCachePath;
        private UpdateCheckResult _updateResult;
        private bool _updateChecking;
        private Microsoft.Win32.UserPreferenceChangedEventHandler _systemThemeHandler;
        private NotifyIcon _tray;
        private bool _refreshing;
        private bool _reallyExit;
        private bool _trayHintShown;
        private string _lastLogPath;
        private int _logMissingTicks;
        private string _selectAfterReload;
        private bool _dropping;
        private LintReport _lint;

        public MainForm(string[] args, HubSettings settings, string settingsPath)
        {
            _appsArg = ParseAppsArg(args);
            _settings = settings;
            _settingsPath = settingsPath;
            _updateCachePath = UpdateStore.PathFor(settingsPath);
            _updateResult = UpdateService.FromState(UpdateStore.Load(_updateCachePath), true);

            ThemeManager.Apply(_settings);
            BuildUi();
            EnableFileDrop();
            LoadApps();
            WatchSystemTheme();

            var pageArg = Arg(args, "--page");
            if (string.Equals(pageArg, "apps", StringComparison.OrdinalIgnoreCase)) ShowPage(1);
            else if (string.Equals(pageArg, "automation", StringComparison.OrdinalIgnoreCase)) ShowPage(2);
            else if (string.Equals(pageArg, "settings", StringComparison.OrdinalIgnoreCase)) ShowPage(3);
            else if (string.Equals(pageArg, "dashboard", StringComparison.OrdinalIgnoreCase)) ShowPage(0);

            // test hook: lets tools/capture.ps1 screenshot lower parts of the settings page
            if (Arg(args, "--scroll") != null)
            {
                int offset;
                if (int.TryParse(Arg(args, "--scroll"), out offset) && _settingsView != null)
                    _settingsView.SetScrollOffset(offset);
            }

            // test hooks: select an app and open one of the dialogs, for unattended screenshots
            var selectId = Arg(args, "--select");
            if (!string.IsNullOrEmpty(selectId))
            {
                ShowPage(1);
                for (int i = 0; i < _list.Rows.Count; i++)
                {
                    var app = _list.Rows[i].App;
                    if (app != null && string.Equals(app.Id, selectId, StringComparison.OrdinalIgnoreCase))
                    {
                        _list.SelectIndex(i);
                        break;
                    }
                }
            }

            var dialog = Arg(args, "--dialog");
            if (!string.IsNullOrEmpty(dialog))
            {
                var timer = new Timer { Interval = 900 };
                timer.Tick += (s, e) =>
                {
                    timer.Stop();
                    timer.Dispose();
                    if (string.Equals(dialog, "lint", StringComparison.OrdinalIgnoreCase)) ShowLintDialog();
                    else if (string.Equals(dialog, "edit", StringComparison.OrdinalIgnoreCase)) EditSelected();
                    else if (string.Equals(dialog, "help", StringComparison.OrdinalIgnoreCase)) ShowHelp();
                    else if (string.Equals(dialog, "rule", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(dialog, "scene", StringComparison.OrdinalIgnoreCase))
                    {
                        ShowPage(2);
                        if (_automationPage != null) _automationPage.OpenEditor(dialog == "scene");
                    }
                    else if (string.Equals(dialog, "scan", StringComparison.OrdinalIgnoreCase)) { var unused = ScanRegistryAsync(true); }
                    else if (string.Equals(dialog, "add", StringComparison.OrdinalIgnoreCase)) AddFromFiles();
                    else if (string.Equals(dialog, "addmenu", StringComparison.OrdinalIgnoreCase)) ShowAddMenu();
                };
                timer.Start();
            }

            _statusTimer.Interval = Math.Max(1000, _settings.Monitor.RefreshSeconds * 1000);
            _statusTimer.Tick += (s, e) => RefreshStatuses(false);
            _statusTimer.Start();

            _logTimer.Interval = Math.Max(500, _settings.Monitor.LogSeconds * 1000);
            _logTimer.Tick += (s, e) => PollLog();
            _logTimer.Start();

            _updateTimer.Interval = 6 * 60 * 60 * 1000;
            _updateTimer.Tick += (s, e) =>
            {
                if (_settings.Update.CheckOnStartup) { var unused = CheckForUpdatesAsync(false); }
            };
            _updateTimer.Start();

            Shown += (s, e) =>
            {
                ApplyUpdateUi();
                ModernForm.ThemeScrollbars(_settingsView);
                ApplyChrome();
                if (_settings.Window.StartMinimized || HasArg(args, "--tray")) HideToTray(true);
                RefreshStatuses(true);

                // Script-path scan: the registry stores paths, so verify them on every start.
                if (_settings.Scan.OnStartup && !HasArg(args, "--no-scan"))
                    BeginInvoke(new Action(async () => await ScanRegistryAsync(false)));

                // Network work runs after the first paint; --no-update keeps screenshots/tests offline.
                if (_settings.Update.CheckOnStartup && !HasArg(args, "--no-update"))
                    BeginInvoke(new Action(async () => await CheckForUpdatesAsync(false)));

                // Test hook (and a scripting escape hatch): same code path as a real drop.
                var drop = Arg(args, "--drop");
                if (!string.IsNullOrEmpty(drop))
                {
                    var paths = drop.Split('|').Where(x => x.Length > 0).ToArray();
                    if (paths.Length > 0) BeginInvoke(new Action(async () => await HandleDropAsync(paths)));
                }
            };
        }

        // ---------------------------------------------------------------- setup

        private void BuildUi()
        {
            var p = ThemeManager.Current;
            Text = "Launcher Hub · 启动器控制台";
            BackColor = p.Bg;
            Font = UiFont.Body;
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            // Keep the saved window inside the current work area; small or scaled
            // displays must not hide the footer and title bar below the screen edge.
            var work = Screen.PrimaryScreen != null
                ? Screen.PrimaryScreen.WorkingArea
                : new Rectangle(0, 0, 1280, 800);
            int maxWidth = Math.Max(720, work.Width - 32);
            int maxHeight = Math.Max(420, work.Height - 88);
            MinimumSize = new Size(Math.Min(900, maxWidth), Math.Min(520, maxHeight));
            var size = new Size(
                Math.Max(MinimumSize.Width, Math.Min(_settings.Window.Width, maxWidth)),
                Math.Max(MinimumSize.Height, Math.Min(_settings.Window.Height, maxHeight)));
            ClientSize = size;
            if (_settings.Window.Maximized) WindowState = FormWindowState.Maximized;

            try { Icon = IconCache.LoadIcon(IconCache.HubIconPath, 32); } catch { }

            _status = new StatusBar { Dock = DockStyle.Bottom };
            _sidebar = new Sidebar { Dock = DockStyle.Left };
            _sidebar.NavChanged += idx => ShowPage(idx);
            _sidebar.UpdateClicked += OpenReleasePage;

            _content = new Panel { Dock = DockStyle.Fill, BackColor = p.Bg };

            _pageDashboard = new Panel { Dock = DockStyle.Fill, BackColor = p.Bg };
            _pageApps = new Panel { Dock = DockStyle.Fill, BackColor = p.Bg, Visible = false };
            _pageSettings = new Panel { Dock = DockStyle.Fill, BackColor = p.Bg, Visible = false };
            _pageAutomation = new Panel { Dock = DockStyle.Fill, BackColor = p.Bg, Visible = false };
            _content.Controls.Add(_pageSettings);
            _content.Controls.Add(_pageAutomation);
            _content.Controls.Add(_pageApps);
            _content.Controls.Add(_pageDashboard);

            BuildDashboardPage();
            BuildAppsPage();
            BuildSettingsPage();

            Controls.Add(_content);
            Controls.Add(_sidebar);
            Controls.Add(_status);

            KeyDown += OnKeyDown;
        }

        private void BuildAppsPage()
        {
            var p = ThemeManager.Current;

            _detail = new DetailView { Dock = DockStyle.Fill };
            _detail.CommandRequested += key => RunCommand(key);
            _detail.OpenHomeRequested += OpenHome;
            _detail.OpenLogDirRequested += OpenLogDir;
            _detail.RevealScriptRequested += RevealScript;
            _detail.DeepCheckRequested += DeepCheck;
            _detail.LintRequested += ShowLintDialog;
            _detail.EditRequested += EditSelected;
            _detail.RemoveRequested += RemoveSelected;

            var divider = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = p.Border };
            _listHost = new Panel { Dock = DockStyle.Left, Width = 440, BackColor = p.Bg };

            _list = new AppList { Dock = DockStyle.Fill, Compact = _settings.Appearance.Density == "compact" };
            _list.SelectionChanged += (s, e) => OnSelectionChanged();
            _list.GroupActionRequested += RunGroup;
            _list.ItemActivated += (s, e) =>
            {
                if (_settings.Window.DoubleClick == "start") RunCommand("start");
                else OpenHome();
            };
            _listHost.Controls.Add(_list);

            _toolbar = new Panel { Dock = DockStyle.Top, Height = 104, BackColor = p.Bg };
            _toolbar.Paint += (s, e) => PaintAppsHeader(e.Graphics, _toolbar);

            _search = new SearchBox { Placeholder = "搜索名称、ID 或分组…", Width = 250, Height = 34 };
            _search.TextChanged += (s, e) => Populate();
            _toolbar.Controls.Add(_search);

            _filter = new Segmented();
            _filter.SetOptions("全部", "运行中", "已停止", "异常");
            _filter.SelectionChanged += (s, e) =>
            {
                switch (_filter.SelectedIndex)
                {
                    case 1: _filterMode = "running"; break;
                    case 2: _filterMode = "stopped"; break;
                    case 3: _filterMode = "issue"; break;
                    default: _filterMode = "all"; break;
                }
                Populate();
            };
            _toolbar.Controls.Add(_filter);

            _btnAllStart = new ActionButton
            {
                Text = "全部启动",
                Icon = Icons.Play,
                Kind = ButtonKind.Secondary,
                Height = 36
            };
            _btnAllStop = new ActionButton
            {
                Text = "全部停止",
                Icon = Icons.Stop,
                Kind = ButtonKind.Secondary,
                Height = 36
            };
            _btnAdd = new ActionButton
            {
                Text = "添加",
                Icon = Icons.Plus,
                Kind = ButtonKind.Primary,
                Height = 36
            };
            _btnMore = new GlyphButton { Icon = Icons.Dots, Tip = "更多操作" };

            _btnAllStart.Click += (s, e) => RunAll("start");
            _btnAllStop.Click += (s, e) => RunAll("stop");
            _btnAdd.Click += (s, e) => ShowAddMenu();
            _btnMore.Click += (s, e) => ShowMoreMenu();

            _toolbar.Controls.Add(_btnAdd);
            _toolbar.Controls.Add(_btnAllStart);
            _toolbar.Controls.Add(_btnAllStop);
            _toolbar.Controls.Add(_btnMore);
            _toolbar.Resize += (s, e) => LayoutToolbar();

            _pageApps.Controls.Add(_detail);
            _pageApps.Controls.Add(divider);
            _pageApps.Controls.Add(_listHost);
            _pageApps.Controls.Add(_toolbar);
            _pageApps.Resize += (s, e) => LayoutAppsPage();
        }

        /// <summary>
        /// Shares the page width between the list and the detail pane. The list keeps a
        /// readable width while the detail pane never drops below its action row.
        /// </summary>
        private void LayoutAppsPage()
        {
            if (_pageApps == null || _listHost == null) return;
            int width = _pageApps.ClientSize.Width;
            if (width <= 0) return;
            int target = (int)(width * 0.37f);
            int listWidth = Math.Max(250, Math.Min(440, target));
            listWidth = Math.Min(listWidth, Math.Max(230, width - 360));
            _listHost.Width = Math.Max(200, listWidth);
        }

        /// <summary>Page header: title, live one-line summary and the batch verbs.</summary>
        private void PaintAppsHeader(Graphics g, Control host)
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var p = ThemeManager.Current;
            var title = new Rectangle(26, 10, 140, 36);
            Draw.Text(g, "应用", UiFont.Display, p.Text, title);

            int titleWidth = Draw.MeasureWidth("应用", UiFont.Display);
            int right = _toolbarActionsLeft > 0 ? _toolbarActionsLeft - 14 : host.Width - 26;
            int width = right - (title.X + titleWidth + 12);
            if (width >= 48)
                Draw.TextEllipsis(g, _headerSub, UiFont.Small, p.TextMuted,
                    new Rectangle(title.X + titleWidth + 12, 16, width, 24));
        }

        private void LayoutToolbar()
        {
            int w = _toolbar.Width;

            // right-aligned primary row
            int x = w - 26;
            _btnAdd.Width = Math.Max(96, _btnAdd.PreferredWidth);
            _btnAdd.SetBounds(x - _btnAdd.Width, 14, _btnAdd.Width, 36);
            x -= _btnAdd.Width + 8;
            _btnMore.SetBounds(x - 36, 14, 36, 36);
            x -= 36 + 8;
            _btnAllStop.Width = Math.Max(96, _btnAllStop.PreferredWidth);
            _btnAllStop.SetBounds(x - _btnAllStop.Width, 14, _btnAllStop.Width, 36);
            x -= _btnAllStop.Width + 8;
            _btnAllStart.Width = Math.Max(96, _btnAllStart.PreferredWidth);
            _btnAllStart.SetBounds(x - _btnAllStart.Width, 14, _btnAllStart.Width, 36);
            _toolbarActionsLeft = _btnAllStart.Left;

            // second row: search + state filter
            int searchWidth = Math.Max(170, Math.Min(260, w - 520));
            _search.SetBounds(26, 58, searchWidth, 34);
            _filter.SetBounds(_search.Right + 12, 59, _filter.Width, 32);
        }

        private void ShowMoreMenu()
        {
            var menu = new ThemedMenu();
            menu.Items.Add("扫描本机脚本", null, (s, e) => { var unused = ScanRegistryAsync(true); });
            menu.Items.Add("刷新状态", null, (s, e) => RefreshStatuses(true));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("打开应用目录", null, (s, e) => OpenFolder(_store.AppsDirectory));
            menu.Items.Add("设置", null, (s, e) => ShowPage(3));
            menu.Show(_btnMore, new Point(0, _btnMore.Height + 6));
        }

        private void BuildSettingsPage()
        {
            _settingsView = new SettingsView { Dock = DockStyle.Fill };
            _settingsView.OpenConfigFolderRequested += () => OpenFolder(_store.AppsDirectory);
            _settingsView.ReloadAppsRequested += LoadApps;
            _settingsView.OpenHubLogRequested += () => OpenFolder(Path.GetDirectoryName(HubLog.FilePath));
            _settingsView.ScanRequested += () => { var unused = ScanRegistryAsync(true); };
            _settingsView.CheckUpdateRequested += () => { var unused = CheckForUpdatesAsync(true); };
            _settingsView.OpenReleaseRequested += OpenReleasePage;
            _pageSettings.Controls.Add(_settingsView);
        }

        private void BuildDashboardPage()
        {
            _dashboard = new DashboardPage { Dock = DockStyle.Fill };
            _dashboard.StartAllRequested += (s, e) => RunBatch("start", null);
            _dashboard.RefreshRequested += (s, e) => { RefreshStatuses(true); RefreshDashboard(); };
            _dashboard.SettingsRequested += (s, e) => ShowPage(3);
            _dashboard.AutomationRequested += (s, e) => ShowPage(2);
            _dashboard.LogFolderRequested += (s, e) => OpenFolder(Path.GetDirectoryName(HubLog.FilePath));
            _dashboard.AppsRequested += (s, filter) => OpenAppsPage(filter);
            _dashboard.AddRequested += (s, e) => { ShowPage(1); ShowAddMenu(); };
            _dashboard.AppActivated += (s, id) => OpenApp(id);
            _pageDashboard.Controls.Add(_dashboard);
        }

        private void OpenAppsPage(string filter)
        {
            ShowPage(1);
            if (string.IsNullOrEmpty(filter)) return;

            string mode = filter == "running" ? "running" : filter == "issues" ? "issues" : "all";
            int index = mode == "running" ? 1 : mode == "issues" ? 3 : 0;
            _filterMode = mode;
            _filter.SelectedIndex = index;
            Populate();
        }

        private void OpenApp(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            ShowPage(1);
            for (int i = 0; i < _list.Rows.Count; i++)
            {
                var app = _list.Rows[i].App;
                if (app != null && string.Equals(app.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    _list.SelectIndex(i);
                    return;
                }
            }
        }

        /// <summary>
        /// One custom line for the dashboard feed. The journal already keeps the durable record,
        /// so this list is deliberately short and lossy.
        /// </summary>
        private void PushActivity(string text, bool failed, bool warn)
        {
            if (string.IsNullOrEmpty(text)) return;
            _activity.Insert(0, new DashboardActivity
            {
                At = DateTime.Now,
                Text = text,
                Failed = failed,
                Warn = warn
            });
            while (_activity.Count > 30) _activity.RemoveAt(_activity.Count - 1);
            if (_dashboard != null) _dashboard.Invalidate();
        }

        private string NameOf(string appId)
        {
            var row = _allRows.FirstOrDefault(r => r.App != null &&
                string.Equals(r.App.Id, appId, StringComparison.OrdinalIgnoreCase));
            return row != null && row.App != null ? row.App.DisplayName : appId;
        }

        private static string ActionWord(string key)
        {
            if (key == "start") return "启动";
            if (key == "stop") return "停止";
            if (key == "restart") return "重启";
            return "执行";
        }

        /// <summary>
        /// Turns the hub journal into friendly feed rows. Only the newest slice is read, so
        /// this stays cheap even when the log has been growing for weeks.
        /// </summary>
        private void SeedActivity()
        {
            _activity.Clear();
            List<HubLogLine> lines;
            try { lines = HubLog.Recent(30); }
            catch { lines = new List<HubLogLine>(); }

            for (int i = lines.Count - 1; i >= 0 && _activity.Count < 20; i--)
            {
                var line = lines[i];
                string text;
                bool failed = line.Failed;
                bool warn = string.Equals(line.Level, "warn", StringComparison.OrdinalIgnoreCase);
                string appName = string.IsNullOrEmpty(line.AppId) ? null : NameOf(line.AppId);
                if (appName != null)
                {
                    text = appName + " · " + ActionWord(line.Command) +
                           (line.Failed ? "失败" : "完成");
                }
                else
                {
                    text = line.Text;
                    if (text != null && text.StartsWith("automation: ", StringComparison.OrdinalIgnoreCase))
                        text = text.Substring("automation: ".Length);
                }
                if (string.IsNullOrEmpty(text)) continue;
                _activity.Add(new DashboardActivity { At = line.At, Text = text, Failed = failed, Warn = warn });
            }
        }

        private DashboardAutomation SummarizeAutomation()
        {
            var info = new DashboardAutomation();
            if (_automationHost == null) return info;
            info.Configured = true;
            var config = _automationHost.Config;
            info.Enabled = config.Enabled;
            info.RulesTotal = config.Rules.Count;
            info.RulesOn = config.Rules.Count(r => r.Enabled);
            info.Scenes = config.Scenes.Count;

            AutomationStatus status = null;
            try { status = _automationHost.ReadStatus(30); }
            catch { }
            if (status != null)
            {
                info.EngineRunning = status.EngineRunning;
                if (status.PausedUntil.HasValue && status.PausedUntil.Value > DateTime.Now)
                {
                    info.Paused = true;
                    info.PausedText = RuleSchedule.FormatMoment(status.PausedUntil.Value, DateTime.Now);
                }
            }
            if (config.PausedUntil.HasValue && config.PausedUntil.Value > DateTime.Now)
            {
                info.Paused = true;
                if (info.PausedText.Length == 0)
                    info.PausedText = RuleSchedule.FormatMoment(config.PausedUntil.Value, DateTime.Now);
            }

            DateTime? next;
            string rule;
            NextAutomationMoment(config, DateTime.Now, out next, out rule);
            if (next.HasValue)
            {
                info.NextText = RuleSchedule.FormatMoment(next.Value, DateTime.Now);
                info.NextRule = rule;
            }

            // A few named rules with their own next moment: the card is tall enough to show a
            // short schedule, which is more useful than a single "next" line.
            var now = DateTime.Now;
            var ranked = config.Rules
                .Where(r => r.Enabled && r.When != null)
                .Select(r => new { Rule = r, Next = NextMoment(r, now) })
                .OrderBy(x => x.Next.HasValue ? 0 : 1)
                .ThenBy(x => x.Next.HasValue ? x.Next.Value : DateTime.MaxValue)
                .ThenBy(x => x.Rule.Name, StringComparer.CurrentCultureIgnoreCase)
                .Take(6);
            foreach (var item in ranked)
            {
                info.Rules.Add(new DashboardRule
                {
                    Name = item.Rule.Name,
                    Enabled = true,
                    NextText = item.Next.HasValue ? RuleSchedule.FormatMoment(item.Next.Value, now) : "手动"
                });
            }
            return info;
        }

        /// <summary>Earliest upcoming boundary/clock of every enabled scheduled rule.</summary>
        private static void NextAutomationMoment(AutomationConfig config, DateTime now,
            out DateTime? moment, out string ruleName)
        {
            moment = null;
            ruleName = "";
            if (config == null) return;

            foreach (var rule in config.Rules)
            {
                var candidate = NextMoment(rule, now);
                if (candidate.HasValue && (!moment.HasValue || candidate.Value < moment.Value))
                {
                    moment = candidate;
                    ruleName = rule.Name;
                }
            }
        }

        private static DateTime? NextMoment(AutomationRule rule, DateTime now)
        {
            if (rule == null || !rule.Enabled || rule.When == null) return null;
            if (rule.When.Kind == TriggerKind.Window)
            {
                bool[] days;
                TimeSpan start, end;
                string error;
                if (RuleSchedule.TryWindow(rule.When, out days, out start, out end, out error))
                    return RuleSchedule.NextBoundary(days, start, end, now);
                return null;
            }
            if (rule.When.Kind == TriggerKind.Clock)
            {
                bool[] days;
                string error;
                if (!RuleSchedule.TryParseDays(rule.When.Days, out days, out error)) return null;
                TimeSpan at;
                if (!RuleSchedule.TryParseTime(rule.When.At, out at)) return null;
                return RuleSchedule.NextClock(days, at, now);
            }
            return null;
        }

        private void RefreshDashboard()
        {
            if (_dashboard == null) return;
            var data = new DashboardData();
            data.Apps = _allRows;
            data.Activity = _activity;
            data.Autostart = AutoStart.IsEnabled();
            data.AutostartApps = _settings.Startup.StartApps != null ? _settings.Startup.StartApps.Count : 0;
            data.Automation = SummarizeAutomation();
            data.LintErrors = _lint != null
                ? _lint.Findings.Count(f => f.Level == LintLevel.Error)
                : 0;
            var now = DateTime.Now;
            string[] weekdays = { "日", "一", "二", "三", "四", "五", "六" };
            string head = now.Month + " 月 " + now.Day + " 日 · 星期" + weekdays[(int)now.DayOfWeek];
            int running = _allRows.Count(r => r.State == AppState.Running || r.State == AppState.Degraded);
            data.DateText = string.Format("{0} · {1} 个项目，{2} 个正在运行{3}",
                head, _allRows.Count, running,
                _allRows.Count == 0 ? "" : "。");
            _dashboard.Bind(data);
        }

        private void ShowPage(int page)
        {
            _pageDashboard.Visible = page == 0;
            _pageApps.Visible = page == 1;
            _pageAutomation.Visible = page == 2;
            _pageSettings.Visible = page == 3;
            _sidebar.SelectedIndex = page;

            if (page == 1)
            {
                Populate();
                if (_detail != null) _detail.UpdateState();
            }
            else if (page == 2)
            {
                EnsureAutomationPage();
                _automationPage.RefreshView(true);
            }
            else if (page == 3)
            {
                _settingsView.Bind(_settings, UsableApps(), OnSettingChanged, _updateResult);
            }
            else
            {
                RefreshDashboard();
            }
        }

        private void EnsureAutomationPage()
        {
            if (_automationPage != null) return;
            EnsureAutomationHost();
            _automationPage = new AutomationPage(_automationHost) { Dock = DockStyle.Fill };
            _pageAutomation.Controls.Add(_automationPage);
        }

        private void EnsureAutomationHost()
        {
            if (_automationHost != null || _store == null) return;
            _automationHost = new AutomationHost(_store, _settings, _settingsPath);
            _automationHost.ApplyStartupMigration();
        }

        // -------------------------------------------------------------- loading

        private static string ParseAppsArg(string[] args)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length; i++)
                if (string.Equals(args[i], "--apps", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    return args[i + 1];
            return null;
        }

        private static bool HasArg(string[] args, string name)
        {
            if (args == null) return false;
            foreach (var a in args)
                if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string Arg(string[] args, string name)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    return args[i + 1];
            return null;
        }

        private void LoadApps()
        {
            _store = new ManifestStore(ManifestStore.Locate(_appsArg));
            var loaded = _store.LoadAll();

            _allRows = new List<AppRow>();
            foreach (var result in loaded)
            {
                // A manifest that failed to parse is still shown: hiding it would hide the error.
                if (result.App != null && result.Fatal) { }
                _allRows.Add(new AppRow
                {
                    App = result.App,
                    Load = result,
                    LastRunText = null
                });
            }

            _allRows = _allRows
                .OrderBy(r => r.Load != null && r.Load.Fatal ? 1 : 0)
                .ThenBy(r => r.App != null ? r.App.Order : 9999)
                .ThenBy(r => r.App != null ? r.App.DisplayName : "", StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            _prevStates.Clear();
            RunLintForRows();
            EnsureAutomationHost();
            SeedActivity();
            RefreshDashboard();
            Populate();
            _sidebar.SetStatus(AutoStart.IsEnabled(), HubInfo.Version);
            UpdateStatusBar();
        }

        private List<AppManifest> UsableApps()
        {
            return _allRows
                .Where(r => r.App != null && (r.Load == null || !r.Load.Fatal))
                .Select(r => r.App)
                .ToList();
        }

        private void Populate()
        {
            var filter = _search != null ? _search.Text.Trim() : "";
            var keepId = _list != null && _list.SelectedRow != null && _list.SelectedRow.App != null
                ? _list.SelectedRow.App.Id
                : null;

            var rows = _allRows.Where(r =>
            {
                if (!_settings.Advanced.ShowUnknown && r.App != null &&
                    r.App.ExpectProcess.Count == 0 && !r.App.AllPorts().Any() &&
                    !(r.App.Health != null && r.App.Health.IsHttp))
                    return false;
                if (!MatchesFilter(r)) return false;
                if (filter.Length == 0) return true;
                var name = r.App != null ? r.App.DisplayName : "";
                var id = r.App != null ? r.App.Id : "";
                var group = r.App != null ? r.App.Group : "";
                return name.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0
                       || id.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0
                       || group.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0;
            }).ToList();

            _list.SetRows(rows, _selectAfterReload ?? keepId);
            _selectAfterReload = null;
            UpdateStatusBar();
        }

        /// <summary>State filter from the segmented control above the list.</summary>
        private bool MatchesFilter(AppRow row)
        {
            switch (_filterMode)
            {
                case "running":
                    return row.State == AppState.Running || row.State == AppState.Degraded;
                case "stopped":
                    return row.State == AppState.Stopped;
                case "issue":
                    return row.State == AppState.Degraded || row.State == AppState.Error ||
                           (row.Load != null && row.Load.Fatal) || row.LintErrors > 0;
                default:
                    return true;
            }
        }

        // ------------------------------------------------------------ compliance

        private void RunLintForRows()
        {
            try
            {
                _lint = new ScriptLint().Run(_store, new LintOptions());
            }
            catch (Exception ex)
            {
                _lint = null;
                HubLog.Warn("lint: " + ex.Message);
            }

            foreach (var row in _allRows)
            {
                if (row.App == null) { row.LintErrors = 0; row.LintWarns = 0; continue; }
                int errors = 0, warns = 0;
                if (_lint != null)
                {
                    foreach (var f in _lint.Findings)
                    {
                        if (!string.Equals(f.App, row.App.Id, StringComparison.OrdinalIgnoreCase)) continue;
                        if (f.Level == LintLevel.Error) errors++;
                        else if (f.Level == LintLevel.Warn) warns++;
                    }
                }
                row.LintErrors = errors;
                row.LintWarns = warns;
            }

            if (_list != null) _list.RefreshState();
        }

        // ------------------------------------------------------------ script scan

        private RegistryScanResult _lastScan;

        /// <summary>
        /// Verify every registered script path. At startup the dead ones are quarantined
        /// (when enabled); the toolbar button shows the full picture instead of acting silently.
        /// </summary>
        private async Task ScanRegistryAsync(bool interactive)
        {
            if (_store == null) return;
            var store = _store;
            bool discover = _settings.Scan.DiscoverShortcuts;
            SetStatus("正在扫描脚本路径…");

            RegistryScanResult result;
            try
            {
                result = await Task.Run(() => RegistryScan.Run(store, discover));
            }
            catch (Exception ex)
            {
                HubLog.Warn("scan: " + ex.Message);
                SetStatus("扫描失败：" + ex.Message);
                return;
            }

            _lastScan = result;

            int pruned = 0;
            if (!interactive && _settings.Scan.CleanMissing && result.DeadCount > 0)
            {
                try
                {
                    await Task.Run(() => RegistryScan.Clean(store, result));
                    pruned = result.Pruned.Count;
                }
                catch (Exception ex)
                {
                    HubLog.Warn("scan clean: " + ex.Message);
                }
            }

            if (pruned > 0)
            {
                LoadApps();
                Notify("已清理 " + pruned + " 个失效入口", "脚本已不存在，manifest 已移到 state\\quarantine\\apps（可恢复）。");
                SetStatus("扫描完成：清理 " + pruned + " 个失效条目");
                return;
            }

            if (interactive) ShowScanDialog(result);
            else if (result.DeadCount > 0) SetStatus("扫描：" + result.DeadCount + " 个脚本不存在（点「扫描脚本」处理）");
            else SetStatus("扫描完成：" + result.Checked + " 个项目，脚本齐全");
        }

        private void ShowScanDialog(RegistryScanResult result)
        {
            var lines = new List<string>();
            lines.Add(result.Checked + " 个项目 · " + result.OkCount + " 正常 · " + result.DeadCount + " 失效 · " +
                      result.OfflineCount + " 目录缺失 · " + result.InlineCount + " 内联");
            lines.Add("");
            foreach (var e in result.Entries.OrderBy(x => x.State))
            {
                var id = e.App != null ? e.App.Id : "?";
                var state = e.State == TargetState.Ok ? "OK     "
                          : e.State == TargetState.MissingFile ? "MISSING"
                          : e.State == TargetState.MissingDirectory ? "OFFLINE"
                          : "INLINE ";
                lines.Add("[" + state + "] " + id);
                lines.Add("    " + (e.Target ?? "-"));
                if (e.State != TargetState.Ok) lines.Add("    -> " + e.Detail);
                lines.Add("");
            }

            if (result.Discovered.Count > 0)
            {
                lines.Add("未注册的启动器目录（用 register 注册）：");
                foreach (var d in result.Discovered)
                    lines.Add("    + " + d.Draft.Id + "  " + (d.Shortcut != null ? d.Shortcut.TargetPath : ""));
                lines.Add("");
            }

            int cleanable = result.Entries.Count(e => e.Cleanable);

            using (var dlg = new ReportDialog("扫描脚本",
                result.Checked + " 个项目 · " + result.DeadCount + " 个脚本不存在 · " + result.Discovered.Count + " 个未注册",
                string.Join(Environment.NewLine, lines.ToArray()),
                new ReportAction
                {
                    Text = cleanable > 0 ? "清理 " + cleanable + " 个失效" : "无失效可清理",
                    Kind = ButtonKind.Primary,
                    Enabled = cleanable > 0,
                    ClosesDialog = true,
                    Click = () =>
                    {
                        try
                        {
                            RegistryScan.Clean(_store, result);
                            LoadApps();
                            if (result.Pruned.Count > 0)
                                Notify("已清理 " + result.Pruned.Count + " 个失效入口", "manifest 已移到 state\\quarantine\\apps（可恢复）。");
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show(this, "清理失败：" + ex.Message, "扫描脚本");
                        }
                    }
                },
                new ReportAction { Text = "打开隔离目录", Click = () => OpenFolder(RegistryScan.QuarantineRoot(_store)) },
                new ReportAction { Text = "关闭", ClosesDialog = true }))
            {
                dlg.ClientSize = ThemeManager.FitWindow(780, 540);
                ShowModal(dlg);
            }
        }

        private string ProjectRoot
        {
            get
            {
                if (_store == null || string.IsNullOrEmpty(_store.AppsDirectory)) return Environment.CurrentDirectory;
                var parent = Directory.GetParent(_store.AppsDirectory);
                return parent != null ? parent.FullName : Environment.CurrentDirectory;
            }
        }

        private void OpenDoc(string fileName)
        {
            var path = Path.Combine(ProjectRoot, "docs", fileName);
            if (!File.Exists(path)) { SetStatus("文档不存在: " + path); return; }
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { SetStatus("打开失败: " + ex.Message); }
        }

        /// <summary>Edits the manifest only; a running app is never restarted behind the user.</summary>
        private void EditSelected()
        {
            var row = _list.SelectedRow;
            if (row == null || row.App == null) return;
            if (row.Busy) { SetStatus("正在执行，稍后再编辑"); return; }

            AppManifest edited;
            using (var dlg = new AppEditorDialog(row.App))
            {
                if (ShowModal(dlg) != DialogResult.OK) return;
                edited = dlg.Result;
            }

            try
            {
                _store.SavePreservingUnknown(edited, row.App.JsonPath);
                HubLog.Info("edited " + edited.Id);
                _selectAfterReload = edited.Id;
                LoadApps();
                SetStatus("已保存 " + edited.DisplayName + "（不会自动重启运行中的应用）");
            }
            catch (Exception ex)
            {
                HubLog.Error("edit: " + ex.Message);
                SetStatus("保存失败: " + ex.Message);
            }
        }

        private void ShowLintDialog()
        {
            var row = _list.SelectedRow;
            if (row == null || row.App == null) return;
            var app = row.App;

            var lines = new List<string>();
            if (_lint == null)
            {
                lines.Add("规范检查不可用：lint 执行失败，详见运行日志。");
            }
            else
            {
                var mine = _lint.Findings
                    .Where(f => string.Equals(f.App, app.Id, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f.Level).ThenBy(f => f.Rule).ToList();
                if (mine.Count == 0)
                {
                    lines.Add("没有发现问题。");
                    lines.Add("");
                    lines.Add("profile: " + app.EffectiveProfile);
                    lines.Add("检查文件: " + _lint.FilesChecked + " 个，项目: " + _lint.AppsChecked + " 个");
                }
                else
                {
                    foreach (var f in mine)
                    {
                        lines.Add("[" + LintFinding.LevelOf(f.Level).ToUpperInvariant() + "] " + f.Rule + "  " + ScriptLint.Title(f.Rule));
                        lines.Add("    " + f.Message);
                        if (!string.IsNullOrEmpty(f.Hint)) lines.Add("    → " + f.Hint);
                        if (!string.IsNullOrEmpty(f.File)) lines.Add("    " + f.File + (f.Line > 0 ? ":" + f.Line : ""));
                        lines.Add("");
                    }
                }
            }

            using (var dlg = new ReportDialog("规范检查", app.DisplayName + "  ·  profile " + app.EffectiveProfile,
                string.Join(Environment.NewLine, lines.ToArray()),
                new ReportAction { Text = "规范文档", Click = () => OpenDoc("SCRIPT-SPEC.md") },
                new ReportAction { Text = "适配指南", Click = () => OpenDoc("ONBOARDING.md") },
                new ReportAction
                {
                    Text = "关闭",
                    Kind = ButtonKind.Primary,
                    ClosesDialog = true
                }))
            {
                ShowModal(dlg);
            }
        }

        private void ShowHelp()
        {
            var lines = new[]
            {
                "1. 把启动脚本或快捷方式拖进主窗口，或：",
                "     hub-cli register \"C:\\path\\to\\start.cmd\"",
                "   会推断 id / 图标 / 端口 / 日志目录，生成 apps\\<id>.json。",
                "",
                "2. 选一种 profile（决定状态怎么判）：",
                "     service  有 start/stop/status 的长驻服务（LSC 全套适用）",
                "     process  只有 exe 的 GUI / 托盘程序（状态看进程名）",
                "     action   一次性动作（只看退出码）",
                "",
                "3. 跑门禁：",
                "     hub-cli lint --run",
                "   0 error 即可交付；--fix 自动补 BOM、统一 CRLF。",
                "",
                "要新写脚本而不是包旧脚本：",
                "     hub-cli new my-app --dir D:\\apps\\my-app --port 8080 --start \"python app.py\"",
                "",
                "文档：docs\\ONBOARDING.md（适配指南） · docs\\SCRIPT-SPEC.md（规范）"
            };

            using (var dlg = new ReportDialog("使用帮助", "新增一个项目，三步",
                string.Join(Environment.NewLine, lines),
                new ReportAction { Text = "适配指南", Click = () => OpenDoc("ONBOARDING.md") },
                new ReportAction { Text = "关闭", Kind = ButtonKind.Primary, ClosesDialog = true }))
            {
                dlg.ClientSize = ThemeManager.FitWindow(700, 500);
                ShowModal(dlg);
            }
        }

        /// <summary>
        /// Shows a modal dialog without letting the background status/log timers invalidate the
        /// main window behind it. Those invalidations made the custom-drawn editor feel laggy.
        /// </summary>
        private DialogResult ShowModal(Form dialog)
        {
            bool resume = _statusTimer.Enabled;
            _statusTimer.Stop();
            _logTimer.Stop();
            try
            {
                return dialog.ShowDialog(this);
            }
            finally
            {
                if (resume && !IsDisposed && !Disposing) _statusTimer.Start();
                if (!IsDisposed && !Disposing) _logTimer.Start();
            }
        }

        // --------------------------------------------------------------- status

        private async void RefreshStatuses(bool manual)
        {
            if (_refreshing) return;
            _refreshing = true;
            try
            {
                var rows = _list.Rows.Where(r => r.App != null && (r.Load == null || !r.Load.Fatal)).ToList();
                var probe = new StatusProbe();
                var tasks = rows.Select(r => Task.Run(() => probe.Fast(r.App))).ToArray();
                await Task.WhenAll(tasks);
                if (IsDisposed) return;

                for (int i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    var before = row.Probe != null ? row.Probe.State : AppState.Unknown;
                    row.Probe = tasks[i].Result;
                    TrackStateChange(row, before);
                }

                _list.RefreshState();
                if (_pageApps.Visible) _detail.UpdateState();
                UpdateStatusBar();
            }
            catch (Exception ex)
            {
                HubLog.Error("status refresh: " + ex.Message);
                SetStatus("状态刷新失败: " + ex.Message);
            }
            finally
            {
                _refreshing = false;
            }
        }

        private void TrackStateChange(AppRow row, AppState before)
        {
            if (row.App == null) return;
            var now = row.Probe != null ? row.Probe.State : AppState.Unknown;
            AppState prev;
            bool had = _prevStates.TryGetValue(row.App.Id, out prev);
            _prevStates[row.App.Id] = now;
            if (!had) return;

            if (prev == AppState.Running && now == AppState.Stopped)
            {
                HubLog.Warn(row.App.Id + " 从运行变为停止");
                PushActivity(row.App.DisplayName + " · 已停止", false, true);
                Notify(row.App.DisplayName + " 已停止", "端口与进程都不在了，点「启动」可以拉起来。");
            }
            else if (prev == AppState.Running && now == AppState.Degraded)
            {
                HubLog.Warn(row.App.Id + " 变为异常");
                PushActivity(row.App.DisplayName + " · 状态异常", true, false);
                Notify(row.App.DisplayName + " 状态异常", row.Probe != null ? row.Probe.Detail : "");
            }
            else if (prev != AppState.Running && now == AppState.Running)
            {
                HubLog.Info(row.App.Id + " 已恢复运行");
                PushActivity(row.App.DisplayName + " · 已恢复运行", false, false);
            }
        }

        private void Notify(string title, string text)
        {
            if (!_settings.Monitor.NotifyOnChange || _tray == null) return;
            try { _tray.ShowBalloonTip(3000, title, text, ToolTipIcon.Info); } catch { }
        }

        private void NotifyUpdate(string title, string text)
        {
            if (!_settings.Update.Notify || _tray == null) return;
            try { _tray.ShowBalloonTip(4000, title, text, ToolTipIcon.Info); } catch { }
        }

        private void UpdateStatusBar()
        {
            int running = 0, degraded = 0, stopped = 0, unknown = 0;
            foreach (var r in _list.Rows)
            {
                switch (r.State)
                {
                    case AppState.Running: running++; break;
                    case AppState.Degraded: degraded++; break;
                    case AppState.Stopped: stopped++; break;
                    default: unknown++; break;
                }
            }

            var left = string.Format("{0} 个项目 · {1} 运行 · {2} 异常 · {3} 停止{4}",
                _list.Rows.Count, running, degraded, stopped, unknown > 0 ? " · " + unknown + " 未知" : "");
            if (_lint != null)
            {
                int errors = _lint.Findings.Count(f => f.Level == LintLevel.Error);
                int warns = _lint.Findings.Count(f => f.Level == LintLevel.Warn);
                if (errors > 0) left += " · 规范 " + errors + " 错误";
                else if (warns > 0) left += " · 规范 " + warns + " 提示";
            }
            _status.SetText(left, "刷新 " + DateTime.Now.ToString("HH:mm:ss"));

            // page header summary stays about the whole set, so it does not move when the
            // user types in the search box
            int total = _allRows.Count;
            int totalRunning = _allRows.Count(r => r.State == AppState.Running || r.State == AppState.Degraded);
            _headerSub = total == 0
                ? "还没有项目，点右上角「添加」或把脚本拖进窗口"
                : string.Format("{0} 个项目 · {1} 正在运行", total, totalRunning);
            if (_filterMode != "all") _headerSub += " · 已筛选 " + _list.Rows.Count + " 个";

            int issues = _allRows.Count(r => r.State == AppState.Degraded || r.State == AppState.Error ||
                                            (r.Load != null && r.Load.Fatal));
            if (_pageDashboard != null && _pageDashboard.Visible) RefreshDashboard();
            if (_toolbar != null) _toolbar.Invalidate();
        }

        private void SetStatus(string text)
        {
            _status.SetText(text, DateTime.Now.ToString("HH:mm:ss"));
        }

        // -------------------------------------------------------------- actions

        private void OnSelectionChanged()
        {
            var row = _list.SelectedRow;
            _detail.Bind(row);
            _lastLogPath = null;
            _logMissingTicks = 0;
            if (row == null || row.App == null) return;

            if (string.IsNullOrWhiteSpace(row.App.Run.Log))
            {
                _detail.AppendLog("（该项目没有配置 run.log）" + Environment.NewLine, false);
                return;
            }

            string error;
            var path = LogTailer.Resolve(row.App.Run.Log, row.App.EffectiveDirectory, out error);
            if (path == null)
            {
                // The app may simply not have produced its log yet (or is in the middle of
                // rotating it). PollLog retries the resolution so it appears without reselecting.
                _detail.AppendLog("（日志暂不可用：" + (error ?? "尚未生成") + "）" + Environment.NewLine, false);
                return;
            }
            AttachLog(path, false);
        }

        private void AttachLog(string path, bool switched)
        {
            if (switched && !string.IsNullOrEmpty(_lastLogPath))
                _detail.AppendLog("# 日志文件已切换: " + Path.GetFileName(path) + Environment.NewLine, false);
            _lastLogPath = path;
            _logMissingTicks = 0;
            _detail.SetLogPath(path);
            var tailer = TailerFor(path);
            var tail = tailer.Tail(_settings.Monitor.LogLines);
            if (tail.Count > 0) _detail.AppendLog(string.Join(Environment.NewLine, tail.ToArray()) + Environment.NewLine, false);
        }

        private LogTailer TailerFor(string path)
        {
            LogTailer tailer;
            if (!_tailers.TryGetValue(path, out tailer))
            {
                // Every distinct log path used to stay here for the life of the process.
                if (_tailers.Count >= 64) _tailers.Clear();
                tailer = new LogTailer(path);
                _tailers[path] = tailer;
            }
            return tailer;
        }

        private void PollLog()
        {
            if (_pageApps == null || !_pageApps.Visible) return;
            var row = _list.SelectedRow;
            if (row == null || row.App == null) return;
            var spec = row.App.Run.Log;
            if (string.IsNullOrWhiteSpace(spec)) return;

            if (string.IsNullOrEmpty(_lastLogPath))
            {
                string resolveError;
                var path = LogTailer.Resolve(spec, row.App.EffectiveDirectory, out resolveError);
                if (path != null) AttachLog(path, false);
                return;
            }

            if (!File.Exists(_lastLogPath))
            {
                // DSH moves web.log to web.log.prev and creates a new web.log at the same
                // path. Wait for that path during the short rotation window instead of
                // jumping to an unrelated old log in the directory.
                _logMissingTicks++;
                if (_logMissingTicks >= 6)
                {
                    _logMissingTicks = 0;
                    string resolveError;
                    var path = LogTailer.Resolve(spec, row.App.EffectiveDirectory, out resolveError);
                    if (path != null && !string.Equals(path, _lastLogPath, StringComparison.OrdinalIgnoreCase))
                        AttachLog(path, true);
                }
                return;
            }
            _logMissingTicks = 0;

            LogTailer tailer;
            if (!_tailers.TryGetValue(_lastLogPath, out tailer)) return;
            var lines = tailer.ReadNew(_settings.Monitor.LogLines);
            if (lines.Count == 0) return;
            _detail.AppendLog(string.Join(Environment.NewLine, lines.ToArray()) + Environment.NewLine, false);
        }

        /// <summary>
        /// Forward a stop script's progress lines to the log pane while it runs. A VM
        /// shutdown can legitimately take a minute; an empty pane is what looked like a hang.
        /// </summary>
        private Action<string> LogSink(AppRow row)
        {
            return line =>
            {
                try
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke(new Action(() =>
                    {
                        if (IsDisposed) return;
                        if (_list.SelectedRow == row) _detail.AppendLog(line + Environment.NewLine, false);
                    }));
                }
                catch { }
            };
        }

        private async void RunCommand(string key)
        {
            var row = _list.SelectedRow;
            if (row == null || row.App == null || row.Busy) return;

            if (key == "stop" && _settings.Window.ConfirmStop && row.State == AppState.Running)
            {
                var answer = MessageBox.Show(this,
                    "停止「" + row.App.DisplayName + "」？\n正在跑的服务会被中断。",
                    "确认停止", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
            }

            await ExecuteAsync(row, key);
        }

        private async Task<bool> ExecuteAsync(AppRow row, string key)
        {
            var app = row.App;
            row.Busy = true;
            row.BusyText = key == "start" ? "启动中…" : key == "stop" ? "停止中…" : key == "restart" ? "重启中…" : "执行中…";
            _list.RefreshState();
            _detail.UpdateState();
            SetStatus(row.BusyText + " " + app.DisplayName);

            RunResult result = null;
            try
            {
                var live = LogSink(row);
                result = await Task.Run(() =>
                {
                    var runner = new ProcessRunner();
                    if (key == "restart" && string.IsNullOrWhiteSpace(app.Run.Restart))
                    {
                        var stop = runner.Stop(app, 300, 20, live);
                        HubLog.WriteRun(stop);
                        // Starting on top of a service that refused to stop would either
                        // be skipped as "already running" or produce a second instance.
                        if (!stop.Ok) return stop;
                        return runner.Run(app, "start", null);
                    }
                    // stop is verified: exit 0 alone does not prove the service is gone.
                    if (key == "stop") return runner.Stop(app, null, 20, live);
                    return runner.Run(app, key, null);
                });
            }
            catch (Exception ex)
            {
                HubLog.Error(app.Id + "/" + key + ": " + ex.Message);
                SetStatus("执行失败: " + ex.Message);
            }
            finally
            {
                row.Busy = false;
                row.BusyText = null;
            }

            string failureText = null;
            if (result != null)
            {
                HubLog.WriteRun(result);
                var label = result.PostStopped == false ? "仍在运行" : result.Status;
                row.LastRunText = key + " " + label + " · " + (int)result.DurationMs + "ms";
                row.LastRunFailed = !result.Ok;
                SetStatus(app.DisplayName + " · " + key + " → " + label + " (" + (int)result.DurationMs + "ms)");
                PushActivity(app.DisplayName + " · " + ActionWord(key) + (result.Ok ? "完成" : "失败"),
                    !result.Ok, false);

                if (!result.Ok)
                {
                    var detail = !string.IsNullOrEmpty(result.Error) ? result.Error : result.TailErr(10);
                    if (!string.IsNullOrEmpty(detail))
                        failureText = "[" + key + "] " + label + Environment.NewLine + detail + Environment.NewLine;
                }
            }

            _list.RefreshState();
            _detail.UpdateState();
            RefreshStatuses(false);
            if (_list.SelectedRow == row) _detail.Bind(row, false);
            // Bind(row, false) keeps the live log; append the failure text on top of it so
            // the message that explains a failed stop is visible alongside the log.
            if (failureText != null && _list.SelectedRow == row) _detail.AppendLog(failureText, true);
            // A slow stop (VM guest shutdown) streams progress; keep the tail so the wait
            // leaves evidence instead of disappearing when the action completes.
            else if (key == "stop" && result != null && result.Started && result.DurationMs >= 4000 &&
                     _list.SelectedRow == row)
            {
                var tail = result.TailOut(10);
                if (!string.IsNullOrWhiteSpace(tail))
                    _detail.AppendLog("[停止输出] " + (int)result.DurationMs + " ms · exit " + result.ExitCode +
                        Environment.NewLine + tail + Environment.NewLine, false);
            }
            return result != null && result.Ok;
        }

        private void RunAll(string key)
        {
            RunBatch(key, null);
        }

        private void RunGroup(string group, string key)
        {
            RunBatch(key, group);
        }

        /// <summary>
        /// Starts or stops the visible list, or one group, in dependency order: dependencies
        /// first on start, dependents first on stop. The list itself is grouped and sorted for
        /// reading, so the order has to come from the plan and not from the rows.
        /// </summary>
        private async void RunBatch(string key, string group)
        {
            var scope = string.IsNullOrEmpty(group) ? "全部" : group;
            var visible = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in _list.Rows)
                if (row.App != null && (row.Load == null || !row.Load.Fatal) && !row.Busy) visible.Add(row.App.Id);
            if (visible.Count == 0)
            {
                SetStatus("没有可" + (key == "start" ? "启动" : "停止") + "的项目");
                return;
            }

            var allApps = new List<AppManifest>();
            foreach (var row in _allRows)
                if (row.App != null && (row.Load == null || !row.Load.Fatal)) allApps.Add(row.App);
            var plan = DependencyPlanner.Build(allApps);
            var ordered = key == "start" ? plan.StartOrder : plan.StopOrder;

            var rows = new List<AppRow>();
            int skipped = 0;
            foreach (var app in ordered)
            {
                if (!visible.Contains(app.Id)) continue;
                if (!string.IsNullOrEmpty(group) &&
                    !string.Equals(app.Group, group, StringComparison.CurrentCultureIgnoreCase)) continue;
                var row = _allRows.FirstOrDefault(r => r.App != null && r.App.Id == app.Id);
                if (row == null || row.Busy) continue;
                var state = row.State;
                bool running = state == AppState.Running || state == AppState.Degraded;
                if (key == "start" ? running : !running) { skipped++; continue; }
                rows.Add(row);
            }

            if (rows.Count == 0)
            {
                SetStatus(skipped > 0
                    ? scope + "：都已在目标状态（" + skipped + " 项）"
                    : scope + "：没有可" + (key == "start" ? "启动" : "停止") + "的项目");
                return;
            }

            int done = 0, failed = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var deps = row.App.DependsOn.Count > 0 ? "（依赖 " + row.App.DependsOnText + "）" : "";
                SetStatus((key == "start" ? "启动" : "停止") + " " + scope + " · " + (i + 1) + "/" + rows.Count +
                          " · " + row.App.DisplayName + deps);
                done++;
                if (!await ExecuteAsync(row, key)) failed++;
            }

            // A batch is only "complete" when every item took effect; say so otherwise.
            var head = (key == "start" ? "批量启动 " : "批量停止 ") + scope;
            if (failed == 0)
            {
                SetStatus(head + "完成: " + done + " 项" + (skipped > 0 ? "，跳过 " + skipped + " 项" : "") +
                          (plan.HasIssues ? "（依赖问题 " + plan.Issues.Count + " 个）" : ""));
            }
            else
            {
                SetStatus(head + ": " + done + " 项，其中 " + failed + " 项失败" +
                          (plan.HasIssues ? "（依赖问题 " + plan.Issues.Count + " 个）" : ""));
            }
        }

        private async void DeepCheck()
        {
            var row = _list.SelectedRow;
            if (row == null || row.App == null || row.Busy || string.IsNullOrEmpty(row.App.Run.Status)) return;

            row.Busy = true;
            row.BusyText = "读取详细状态…";
            _list.RefreshState();
            SetStatus("详细状态: " + row.App.DisplayName);

            RunResult result = null;
            try
            {
                result = await Task.Run(() => new ProcessRunner().Run(row.App, "status", 60));
            }
            catch (Exception ex)
            {
                Server_Error(ex);
            }
            finally
            {
                row.Busy = false;
                row.BusyText = null;
            }

            if (result != null)
            {
                HubLog.WriteRun(result);
                var text = result.TailOut(60);
                if (string.IsNullOrEmpty(text)) text = result.TailErr(30);
                _detail.AppendLog("===== 详细状态 (exit " + result.ExitCode + ") =====" + Environment.NewLine
                                  + text + Environment.NewLine, false);
                SetStatus(row.App.Id + " · status exit=" + result.ExitCode);
            }
            _list.RefreshState();
            _detail.UpdateState();
        }

        private void Server_Error(Exception ex)
        {
            HubLog.Error("deep status: " + ex.Message);
            SetStatus("读取失败: " + ex.Message);
        }

        private void OpenHome()
        {
            var row = _list.SelectedRow;
            if (row == null || row.App == null) return;
            if (string.IsNullOrEmpty(row.App.HomeUrl))
            {
                SetStatus("该项目没有配置 homeUrl");
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(row.App.HomeUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                SetStatus("打开失败: " + ex.Message);
            }
        }

        private void OpenLogDir()
        {
            var row = _list.SelectedRow;
            if (row == null || row.App == null || string.IsNullOrEmpty(row.App.Run.Log)) return;
            string error;
            var path = LogTailer.Resolve(row.App.Run.Log, row.App.EffectiveDirectory, out error);
            var target = path != null ? Path.GetDirectoryName(path) : row.App.EffectiveDirectory;
            OpenFolder(target);
        }

        private void OpenFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                SetStatus("打开目录失败: " + ex.Message);
            }
        }

        /// <summary>Explorer with the start script selected; falls back to its folder.</summary>
        private void RevealScript()
        {
            var row = _list.SelectedRow;
            if (row == null || row.App == null) return;

            var target = RegistryScan.ResolvePrimaryTarget(row.App);
            if (!string.IsNullOrEmpty(target) && File.Exists(target))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + target + "\"")
                    {
                        UseShellExecute = true
                    });
                    SetStatus("已定位脚本: " + target);
                }
                catch (Exception ex)
                {
                    SetStatus("定位失败: " + ex.Message);
                }
                return;
            }

            var dir = PathUtil.ResolveDir(row.App.WorkingDirectory, row.App.JsonPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                OpenFolder(dir);
                SetStatus(target == null ? "启动命令是内联脚本，已打开工作目录" : "脚本已不存在，已打开工作目录");
                return;
            }

            SetStatus("找不到这个项目的脚本或工作目录");
        }

        // ------------------------------------------------------------- adding

        /// <summary>
        /// Removes one entry from the list. Only the manifest moves: the project directory,
        /// its scripts and its logs are never touched, and the manifest is backed up first.
        /// </summary>
        private void RemoveSelected()
        {
            var row = _list.SelectedRow;
            if (row == null || row.App == null) return;
            if (row.Busy) { SetStatus("正在执行，稍后再移除"); return; }

            var app = row.App;
            var answer = MessageBox.Show(this,
                "从列表移除「" + app.DisplayName + "」？" + Environment.NewLine + Environment.NewLine +
                "只删除它的清单文件；项目目录、脚本和日志都不会动。" + Environment.NewLine +
                "清单会先备份到 state\\backup\\removed-<时间>\\，需要时拷回 apps\\ 即可恢复。",
                "移除项目", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            try
            {
                var manifest = app.JsonPath;
                if (!string.IsNullOrEmpty(manifest) && File.Exists(manifest))
                {
                    var root = Path.GetDirectoryName(_store.AppsDirectory);
                    var backup = Path.Combine(root ?? _store.AppsDirectory, "state", "backup",
                        "removed-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                    Directory.CreateDirectory(backup);
                    File.Copy(manifest, Path.Combine(backup, Path.GetFileName(manifest)), true);
                }

                string error;
                if (!Registrar.Unregister(_store, app.Id, out error))
                {
                    SetStatus("移除失败: " + error);
                    return;
                }

                HubLog.Info("removed " + app.Id);
                LoadApps();
                SetStatus("已移除 " + app.DisplayName);
            }
            catch (Exception ex)
            {
                HubLog.Error("remove: " + ex.Message);
                SetStatus("移除失败: " + ex.Message);
            }
        }

        private void ShowAddMenu()
        {
            var menu = new ThemedMenu();
            menu.Items.Add("选择脚本或程序…", null, (s, e) => AddFromFiles());
            menu.Items.Add("选择项目文件夹…", null, (s, e) => AddFromFolder());
            menu.Items.Add(new ToolStripSeparator());
            var hint = new ToolStripMenuItem("也可以把文件直接拖进窗口") { Enabled = false };
            menu.Items.Add(hint);
            menu.Show(_btnAdd, new Point(0, _btnAdd.Height + 4));
        }

        private async void AddFromFiles()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "添加到 Launcher Hub";
                dlg.Filter = "启动脚本或程序|*.cmd;*.bat;*.ps1;*.exe;*.lnk|清单文件|*.json|所有文件|*.*";
                dlg.Multiselect = true;
                dlg.CheckFileExists = true;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    await HandleDropAsync(dlg.FileNames);
                }
                catch (Exception ex)
                {
                    HubLog.Error("add: " + ex.Message);
                    SetStatus("添加失败: " + ex.Message);
                }
            }
        }

        private async void AddFromFolder()
        {
            using (var dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择项目文件夹（里面有 start.cmd 之类的启动脚本）";
                dlg.ShowNewFolderButton = false;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    await HandleDropAsync(new[] { dlg.SelectedPath });
                }
                catch (Exception ex)
                {
                    HubLog.Error("add folder: " + ex.Message);
                    SetStatus("添加失败: " + ex.Message);
                }
            }
        }

        // ------------------------------------------------------------ drag&drop

        /// <summary>
        /// Drop anywhere in the window registers the target. WinForms hands the drop to the
        /// control under the cursor, so every child has to opt in — including nested ones.
        /// </summary>
        private void EnableFileDrop()
        {
            EnableDropOn(this);
        }

        private void EnableDropOn(Control control)
        {
            if (control == null) return;
            control.AllowDrop = true;
            control.DragEnter += OnDropDragEnter;
            control.DragOver += OnDropDragEnter;
            control.DragLeave += (s, e) => { if (!_dropping) UpdateStatusBar(); };
            control.DragDrop += OnDropFiles;
            foreach (Control child in control.Controls) EnableDropOn(child);
        }

        private void OnDropDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            if (e.Effect == DragDropEffects.Copy)
                SetStatus("松开即可注册：.lnk / .cmd / .bat / .ps1 / .exe / .json / 文件夹");
        }

        private async void OnDropFiles(object sender, DragEventArgs e)
        {
            if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0) return;
            try { await HandleDropAsync(paths); }
            catch (Exception ex)
            {
                HubLog.Error("drop: " + ex.Message);
                SetStatus("注册失败: " + ex.Message);
            }
        }

        private async Task HandleDropAsync(string[] paths)
        {
            if (_dropping) return;
            _dropping = true;
            try
            {
                SetStatus("正在识别 " + paths.Length + " 项…");
                var store = _store ?? new ManifestStore(ManifestStore.Locate(_appsArg));

                // Always dry-run first: it is cheap, and it gives the confirm dialog and the
                // status line the same numbers the real run will produce.
                var preview = await Task.Run(() => Registrar.RegisterMany(paths, store, new RegisterOptions { DryRun = true }));
                if (preview.Count == 0)
                {
                    SetStatus("没有可识别的内容");
                    return;
                }

                if (_settings.Advanced.DropMode == "confirm" && !ConfirmRegistration(preview))
                {
                    SetStatus("已取消注册");
                    return;
                }

                var results = await Task.Run(() => Registrar.RegisterMany(paths, store, new RegisterOptions()));
                ReportRegistration(results);
            }
            finally
            {
                _dropping = false;
            }
        }

        private void ReportRegistration(List<RegisterResult> results)
        {
            var registered = results.Where(r => r.Registered).ToList();
            var skipped = results.Where(r => r.Skipped).ToList();
            var failed = results.Where(r => r.Fatal).ToList();

            foreach (var r in results)
            {
                var notes = r.Notes.Count > 0 ? "    " + string.Join(" | ", r.Notes.ToArray()) : "";
                HubLog.Info("drop " + r.StatusText + ": " + (string.IsNullOrEmpty(r.Id) ? r.Input : r.Id) + notes);
            }

            if (registered.Count > 0) _selectAfterReload = registered[0].Id;
            LoadApps();

            SetStatus(string.Format("{0} 已注册 {1} · 已存在 {2} · 失败 {3}",
                _settings.Advanced.DropMode == "confirm" ? "已确认：" : "注册：",
                registered.Count, skipped.Count, failed.Count));

            if (failed.Count > 0)
            {
                var text = string.Join(Environment.NewLine, failed
                    .Select(r => "· " + Path.GetFileName(r.Input) + "：" + r.Reason).ToArray());
                MessageBox.Show(this, "这些没有注册成功：" + Environment.NewLine + Environment.NewLine + text,
                    "Launcher Hub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private bool ConfirmRegistration(List<RegisterResult> preview)
        {
            var p = ThemeManager.Current;
            using (var dlg = new ModernForm())
            {
                dlg.Text = "注册到 Launcher Hub";
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.BackColor = p.Bg;
                dlg.ForeColor = p.Text;
                dlg.Font = UiFont.Body;
                dlg.ClientSize = ThemeManager.FitWindow(720, 434);

                dlg.Controls.Add(new Label
                {
                    Text = "识别到 " + preview.Count + " 项",
                    Font = UiFont.Title,
                    ForeColor = p.Text,
                    AutoSize = false,
                    Bounds = new Rectangle(22, 16, 660, 24)
                });
                dlg.Controls.Add(new Label
                {
                    Text = "确认后写入 " + _store.AppsDirectory + "；注册完可以在设置里改分组",
                    Font = UiFont.Small,
                    ForeColor = p.TextDim,
                    AutoSize = false,
                    Bounds = new Rectangle(22, 42, 660, 18)
                });

                var list = new DropPreview { Bounds = new Rectangle(22, 68, 676, 300), Items = preview, IsPreview = true };
                dlg.Controls.Add(list);

                var cancel = new ActionButton
                {
                    Text = "取消",
                    Kind = ButtonKind.Secondary,
                    Bounds = new Rectangle(720 - 22 - 92, 380, 92, 34)
                };
                var ok = new ActionButton
                {
                    Text = "写入 " + preview.Count + " 项",
                    Kind = ButtonKind.Primary,
                    Bounds = new Rectangle(720 - 22 - 92 - 10 - 120, 380, 120, 34)
                };
                cancel.Click += (s, e) => { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };
                ok.Click += (s, e) => { dlg.DialogResult = DialogResult.OK; dlg.Close(); };
                dlg.Controls.Add(cancel);
                dlg.Controls.Add(ok);
                dlg.KeyPreview = true;
                dlg.KeyDown += (s, e) =>
                {
                    if (e.KeyCode != Keys.Escape) return;
                    dlg.DialogResult = DialogResult.Cancel;
                    dlg.Close();
                };

                return dlg.ShowDialog(this) == DialogResult.OK;
            }
        }

        // ------------------------------------------------------------- settings

        private void OnSettingChanged(string key)
        {
            try
            {
                SettingsStore.Save(_settingsPath, _settings);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存设置失败: " + ex.Message, "Launcher Hub",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            switch (key)
            {
                case "appearance.theme":
                case "appearance.accent":
                case "appearance.fontScale":
                    ThemeManager.Apply(_settings);
                    ApplyTheme();
                    break;
                case "appearance.density":
                    _list.Compact = _settings.Appearance.Density == "compact";
                    _list.RefreshState();
                    break;
                case "monitor.refreshSeconds":
                    _statusTimer.Interval = Math.Max(1000, _settings.Monitor.RefreshSeconds * 1000);
                    break;
                case "monitor.logSeconds":
                    _logTimer.Interval = Math.Max(500, _settings.Monitor.LogSeconds * 1000);
                    break;
                case "startup.autostart":
                case "startup.autostartDelaySeconds":
                    ApplyAutoStart();
                    break;
                case "advanced.showUnknown":
                    Populate();
                    break;
                case "update.checkOnStartup":
                    if (_settings.Update.CheckOnStartup) { var unused = CheckForUpdatesAsync(false); }
                    break;
            }
        }

        private async Task CheckForUpdatesAsync(bool manual)
        {
            if (_updateChecking) return;
            _updateChecking = true;
            if (manual)
            {
                _settingsView.SetUpdateState(_updateResult, true);
                SetStatus("正在检查更新…");
            }
            try
            {
                var feed = UpdateService.FeedUrl(_settings);
                var result = await UpdateService.CheckAsync(feed, UpdateService.TokenFor(_updateCachePath), _updateCachePath,
                    manual, UpdateService.DefaultInterval, UpdateService.DefaultTimeoutMs);
                if (IsDisposed || Disposing) return;
                _updateResult = result;
                ApplyUpdateUi();
                if (!manual && result.HasUpdate && _settings.Update.Notify &&
                    !string.Equals(UpdateService.NotifiedVersion(_updateCachePath), result.LatestVersion,
                        StringComparison.OrdinalIgnoreCase))
                {
                    NotifyUpdate("发现新版本 v" + result.LatestVersion,
                        "当前 v" + HubInfo.Version + "，点击侧栏角标或打开设置查看更新。");
                    UpdateService.MarkNotified(_updateCachePath, result.LatestVersion);
                }
                if (manual)
                {
                    if (!result.Ok) SetStatus("检查更新失败: " + result.Error);
                    else if (result.HasUpdate) SetStatus("发现新版本 v" + result.LatestVersion);
                    else SetStatus("当前已是最新版本 v" + HubInfo.Version);
                }
            }
            catch (Exception ex)
            {
                if (manual)
                {
                    SetStatus("检查更新失败: " + ex.Message);
                    if (!IsDisposed) _settingsView.SetUpdateState(_updateResult, false);
                }
            }
            finally
            {
                _updateChecking = false;
            }
        }

        private void ApplyUpdateUi()
        {
            if (_sidebar != null)
                _sidebar.SetUpdate(_updateResult != null && _updateResult.HasUpdate ? _updateResult.LatestVersion : "");
            if (_settingsView != null && _pageSettings != null && _pageSettings.Visible)
                _settingsView.SetUpdateState(_updateResult, false);
        }

        private void OpenReleasePage()
        {
            var url = _updateResult != null ? _updateResult.Url : "";
            if (string.IsNullOrEmpty(url)) url = HubInfo.ReleasesUrl;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                SetStatus("打开更新页面失败: " + ex.Message);
            }
        }

        private void ApplyAutoStart()
        {
            try
            {
                if (_settings.Startup.Autostart)
                    AutoStart.Enable(AutoStart.ExecutablePath, _settings.Startup.AutostartDelaySeconds);
                else
                    AutoStart.Disable();
            }
            catch (Exception ex)
            {
                _settings.Startup.Autostart = false;
                MessageBox.Show(this, "写入开机自启失败: " + ex.Message, "Launcher Hub",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            _sidebar.SetStatus(AutoStart.IsEnabled(), HubInfo.Version);
        }

        private void ApplyTheme()
        {
            var p = ThemeManager.Current;
            BackColor = p.Bg;
            _content.BackColor = p.Bg;
            _pageApps.BackColor = p.Bg;
            _pageSettings.BackColor = p.Bg;
            _pageDashboard.BackColor = p.Bg;
            _dashboard.ApplyTheme();
            _toolbar.BackColor = p.Bg;
            _listHost.BackColor = p.Bg;
            _list.BackColor = p.Bg;
            _settingsView.ApplyTheme();
            _detail.RefreshTheme();
            ApplyChrome();
            Invalidate(true);
            _toolbar.Invalidate();
            _filter.Invalidate();
            _btnMore.Invalidate();
        }

        /// <summary>
        /// "跟随系统" is only honest if switching the Windows app mode is noticed while the
        /// hub is running; without this the option would freeze at whatever it was at launch.
        /// </summary>
        private void WatchSystemTheme()
        {
            try
            {
                _systemThemeHandler = (s, e) =>
                {
                    if (e.Category != Microsoft.Win32.UserPreferenceCategory.General) return;
                    if (!ThemeManager.IsSystemTheme(_settings.Appearance.Theme)) return;
                    if (IsDisposed) return;
                    try
                    {
                        if (IsHandleCreated) BeginInvoke(new Action(RefreshSystemTheme));
                        else RefreshSystemTheme();
                    }
                    catch
                    {
                        // window is tearing down
                    }
                };
                Microsoft.Win32.SystemEvents.UserPreferenceChanged += _systemThemeHandler;
            }
            catch (Exception ex)
            {
                HubLog.Warn("system theme watch: " + ex.Message);
            }
        }

        private void RefreshSystemTheme()
        {
            if (IsDisposed) return;
            ThemeManager.Apply(_settings);
            ApplyTheme();
        }

        // ----------------------------------------------------------------- tray

        public void InstallTray()
        {
            Icon icon = IconCache.LoadIcon(IconCache.HubIconPath, 32);

            var menu = new ThemedMenu();
            menu.Items.Add("显示主窗口", null, (s, e) => ShowMain());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("全部启动", null, (s, e) => RunAll("start"));
            menu.Items.Add("全部停止", null, (s, e) => RunAll("stop"));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("设置", null, (s, e) => { ShowMain(); ShowPage(3); });
            menu.Items.Add("退出", null, (s, e) => { _reallyExit = true; Close(); });

            _tray = new NotifyIcon
            {
                Icon = icon,
                Text = "Launcher Hub",
                Visible = true,
                ContextMenuStrip = menu
            };
            _tray.DoubleClick += (s, e) => ShowMain();
        }

        public void ShowMain()
        {
            if (InvokeRequired) { BeginInvoke(new Action(ShowMain)); return; }
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        private void HideToTray(bool balloon)
        {
            Hide();
            if (balloon && !_trayHintShown && _tray != null)
            {
                _trayHintShown = true;
                try
                {
                    _tray.ShowBalloonTip(2500, "Launcher Hub 还在运行",
                        "关闭窗口不会停掉服务，双击托盘图标可以回来。", ToolTipIcon.Info);
                }
                catch { }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_reallyExit && _settings.Window.CloseToTray)
            {
                e.Cancel = true;
                HideToTray(true);
                return;
            }

            _statusTimer.Stop();
            _logTimer.Stop();
            _updateTimer.Stop();
            _statusTimer.Dispose();
            _logTimer.Dispose();
            _updateTimer.Dispose();
            _tailers.Clear();
            if (_systemThemeHandler != null)
            {
                try { Microsoft.Win32.SystemEvents.UserPreferenceChanged -= _systemThemeHandler; }
                catch { }
                _systemThemeHandler = null;
            }
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }

            try
            {
                _settings.Window.Maximized = WindowState == FormWindowState.Maximized;
                if (WindowState == FormWindowState.Normal)
                {
                    _settings.Window.Width = Width;
                    _settings.Window.Height = Height;
                }
                SettingsStore.Save(_settingsPath, _settings);
            }
            catch { }

            base.OnFormClosing(e);
        }

        // ------------------------------------------------------------- keyboard

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F5) { RefreshStatuses(true); e.Handled = true; return; }
            if (e.KeyCode == Keys.F1) { ShowHelp(); e.Handled = true; return; }

            if (e.Control && e.KeyCode == Keys.F) { _search.FocusInput(); e.Handled = true; return; }

            if (e.KeyCode == Keys.Up && !_search.Focused) { _list.MoveSelection(-1); e.Handled = true; return; }
            if (e.KeyCode == Keys.Down && !_search.Focused) { _list.MoveSelection(1); e.Handled = true; return; }

            if (e.KeyCode == Keys.Enter && !_search.Focused)
            {
                if (e.Control) RunCommand("stop");
                else RunCommand("start");
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------ autostart

        /// <summary>Called once after the window is up when launched with --autostart.</summary>
        public async void StartStartupApps()
        {
            EnsureAutomationHost();
            if (_automationHost != null && _automationHost.Config.Enabled)
            {
                string daemonError = null;
                bool daemonReady = await Task.Run(() =>
                {
                    string error;
                    bool ok = _automationHost.EnsureDaemon(out error);
                    daemonError = error;
                    return ok;
                });
                if (daemonReady)
                {
                    SetStatus("开机自启 · 已交给自动化引擎");
                    HubLog.Info("autostart: 自动化引擎接管开机启动");
                    return;
                }
                HubLog.Warn("autostart: 自动化引擎未启动，回退到直接启动: " + daemonError);
            }

            // Boot order matters as much as a batch: the VM has to be up before the containers
            // that talk to it, so the startup list goes through the same dependency planner.
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in _settings.Startup.StartApps)
            {
                var row = _allRows.FirstOrDefault(r => r.App != null &&
                    string.Equals(r.App.Id, id, StringComparison.OrdinalIgnoreCase));
                if (row == null) { HubLog.Warn("autostart: 找不到项目 " + id); continue; }
                wanted.Add(row.App.Id);
            }
            if (wanted.Count == 0) return;

            var allApps = new List<AppManifest>();
            foreach (var row in _allRows)
                if (row.App != null && (row.Load == null || !row.Load.Fatal)) allApps.Add(row.App);
            var plan = DependencyPlanner.Build(allApps);
            foreach (var app in plan.StartOrder)
            {
                if (!wanted.Contains(app.Id)) continue;
                var row = _allRows.FirstOrDefault(r => r.App != null && r.App.Id == app.Id);
                if (row == null) continue;
                if (row.State == AppState.Running || row.State == AppState.Degraded) continue;
                SetStatus("开机自启 · 启动 " + row.App.DisplayName);
                await ExecuteAsync(row, "start");
            }
        }
    }

    /// <summary>Owner-drawn list of what a drop would register. Same look as the main list.</summary>
    internal sealed class DropPreview : Control
    {
        public List<RegisterResult> Items = new List<RegisterResult>();

        /// <summary>True when the list shows what a drop *would* do instead of what it did.</summary>
        public bool IsPreview;

        public DropPreview()
        {
            DoubleBuffered = true;
            BackColor = ThemeManager.Current.Bg;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = ThemeManager.Current;
            var g = e.Graphics;
            var frame = new Rectangle(0, 0, Width - 1, Height - 1);
            Draw.FillRound(g, frame, 8, p.LogBg);
            Draw.StrokeRound(g, frame, 8, p.Border);

            int rowHeight = 54;
            int y = 6;
            foreach (var item in Items)
            {
                if (y + rowHeight > Height - 4) break;

                var color = item.Registered ? p.Success : (item.Skipped ? p.Warn : p.Danger);
                using (var brush = new SolidBrush(color))
                    g.FillEllipse(brush, 16, y + 10, 8, 8);

                Draw.Text(g, string.IsNullOrEmpty(item.Name) ? Path.GetFileName(item.Input) : item.Name,
                    UiFont.BodyStrong, p.Text, new Rectangle(34, y + 2, 300, 20));

                var sub = item.KindLabel + (string.IsNullOrEmpty(item.Reason) ? "" : " · " + item.Reason);
                Draw.Text(g, Display2(sub), UiFont.Small, p.TextDim, new Rectangle(34, y + 24, 300, 18));

                var command = item.Manifest != null ? item.Manifest.Run.Start : null;
                if (!string.IsNullOrEmpty(command))
                {
                    if (command.Length > 30) command = command.Substring(0, 30) + "…";
                    Draw.Text(g, command, UiFont.Mono, p.TextMuted, new Rectangle(344, y + 24, 210, 18));
                }

                var status = item.Registered ? (IsPreview ? "将注册" : "已注册")
                    : (item.Skipped ? "已存在" : "无法注册");
                Draw.TextEnd(g, status, UiFont.SmallStrong, color, new Rectangle(Width - 120, y + 2, 100, 20));

                y += rowHeight;
            }
        }

        private static string Display2(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Length <= 34 ? text : text.Substring(0, 34) + "…";
        }
    }
}
