using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace LauncherHub.Core
{
    public class AppearanceSettings
    {
        public string Theme = "dark";        // dark | light | system
        public string Accent = "blue";       // blue | violet | emerald | amber
        public string Density = "comfortable"; // comfortable | compact
        public double FontScale = 1.0;       // 0.9 .. 1.25

        public bool IsDark { get { return string.Equals(Theme, "light", StringComparison.OrdinalIgnoreCase) == false; } }
    }

    public class WindowSettings
    {
        public bool StartMinimized = false;
        public bool CloseToTray = true;
        public bool ConfirmStop = true;
        public string DoubleClick = "open";  // open | start
        public int Width = 1280;
        public int Height = 800;
        public bool Maximized = false;
    }

    public class MonitorSettings
    {
        public int RefreshSeconds = 3;
        public int LogSeconds = 1;
        public int LogLines = 300;
        public bool NotifyOnChange = true;
    }

    public class StartupSettings
    {
        public bool Autostart = false;
        public int AutostartDelaySeconds = 5;
        public List<string> StartApps = new List<string>();
    }

    public class AdvancedSettings
    {
        public int DefaultTimeoutSeconds = 180;
        public bool ShowUnknown = true;

        /// <summary>"auto" = 拖进窗口直接注册；"confirm" = 先弹一个预览再写。</summary>
        public string DropMode = "auto";
    }

    /// <summary>Script-path scanning: the registry only holds paths, so they must be verified.</summary>
    public class ScanSettings
    {
        /// <summary>Check every registered script path when the window opens.</summary>
        public bool OnStartup = true;

        /// <summary>Quarantine entries whose script disappeared (working directory still exists).</summary>
        public bool CleanMissing = true;

        /// <summary>Also scan desktop shortcuts to discover projects that are not registered yet.</summary>
        public bool DiscoverShortcuts = false;
    }

    /// <summary>
    /// Legacy 0.9.9 automation switch, read only to migrate into AutomationConfig. New code
    /// must use AutomationConfig.Enabled / PausedUntil; this type is never serialized.
    /// </summary>
    public class AutomationSettings
    {
        public bool Enabled = true;
        public DateTime? PausedUntil;
    }

    /// <summary>Version reminder. It only checks a feed and never downloads or installs anything.</summary>
    public class UpdateSettings
    {
        public bool CheckOnStartup = true;
        public bool Notify = true;

        /// <summary>Empty means the GitHub releases feed. Can point at a small JSON manifest.</summary>
        public string Feed = "";
    }

    /// <summary>
    /// User preferences. Everything the settings window can change lives here, so the
    /// CLI, the GUI and the autostart entry all read one file (state/settings.json).
    /// </summary>
    public class HubSettings
    {
        public AppearanceSettings Appearance = new AppearanceSettings();
        public WindowSettings Window = new WindowSettings();
        public MonitorSettings Monitor = new MonitorSettings();
        public StartupSettings Startup = new StartupSettings();
        public AdvancedSettings Advanced = new AdvancedSettings();
        public ScanSettings Scan = new ScanSettings();
        public UpdateSettings Update = new UpdateSettings();
        public AutomationSettings Automation = new AutomationSettings();

        public static HubSettings Default()
        {
            return new HubSettings();
        }

        public void Normalize()
        {
            if (Appearance == null) Appearance = new AppearanceSettings();
            if (Window == null) Window = new WindowSettings();
            if (Monitor == null) Monitor = new MonitorSettings();
            if (Startup == null) Startup = new StartupSettings();
            if (Advanced == null) Advanced = new AdvancedSettings();
            if (Scan == null) Scan = new ScanSettings();
            if (Update == null) Update = new UpdateSettings();
            if (Automation == null) Automation = new AutomationSettings();
            if (Startup.StartApps == null) Startup.StartApps = new List<string>();

            Appearance.Theme = Pick(Appearance.Theme, "dark", "dark", "light", "system");
            Appearance.Accent = Pick(Appearance.Accent, "blue", "blue", "violet", "emerald", "amber");
            Appearance.Density = Pick(Appearance.Density, "comfortable", "comfortable", "compact");
            Appearance.FontScale = Clamp(Appearance.FontScale, 0.85, 1.3, 1.0);

            Window.DoubleClick = Pick(Window.DoubleClick, "open", "open", "start");
            Window.Width = (int)Clamp(Window.Width, 900, 8000, 1280);
            Window.Height = (int)Clamp(Window.Height, 600, 8000, 800);

            Monitor.RefreshSeconds = (int)Clamp(Monitor.RefreshSeconds, 1, 60, 3);
            Monitor.LogSeconds = (int)Clamp(Monitor.LogSeconds, 1, 10, 1);
            Monitor.LogLines = (int)Clamp(Monitor.LogLines, 80, 5000, 300);

            Startup.AutostartDelaySeconds = (int)Clamp(Startup.AutostartDelaySeconds, 0, 120, 5);
            Advanced.DefaultTimeoutSeconds = (int)Clamp(Advanced.DefaultTimeoutSeconds, 10, 3600, 180);
            Advanced.DropMode = Pick(Advanced.DropMode, "auto", "auto", "confirm");
            if (Update.Feed == null) Update.Feed = "";
        }

        private static string Pick(string value, string fallback, params string[] allowed)
        {
            if (!string.IsNullOrEmpty(value))
            {
                foreach (var a in allowed)
                    if (string.Equals(a, value, StringComparison.OrdinalIgnoreCase)) return a;
            }
            return fallback;
        }

        private static double Clamp(double v, double min, double max, double fallback)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return fallback;
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        public static HubSettings FromMap(Dictionary<string, object> d)
        {
            var s = new HubSettings();
            if (d == null) return s;

            var a = Json.Obj(d, "appearance");
            if (a != null)
            {
                s.Appearance.Theme = Json.Str(a, "theme", s.Appearance.Theme);
                s.Appearance.Accent = Json.Str(a, "accent", s.Appearance.Accent);
                s.Appearance.Density = Json.Str(a, "density", s.Appearance.Density);
                s.Appearance.FontScale = Num(a, "fontScale", s.Appearance.FontScale);
            }

            var w = Json.Obj(d, "window");
            if (w != null)
            {
                s.Window.StartMinimized = Json.Bool(w, "startMinimized", s.Window.StartMinimized);
                s.Window.CloseToTray = Json.Bool(w, "closeToTray", s.Window.CloseToTray);
                s.Window.ConfirmStop = Json.Bool(w, "confirmStop", s.Window.ConfirmStop);
                s.Window.DoubleClick = Json.Str(w, "doubleClick", s.Window.DoubleClick);
                s.Window.Width = Json.Int(w, "width", s.Window.Width);
                s.Window.Height = Json.Int(w, "height", s.Window.Height);
                s.Window.Maximized = Json.Bool(w, "maximized", s.Window.Maximized);
            }

            var m = Json.Obj(d, "monitor");
            if (m != null)
            {
                s.Monitor.RefreshSeconds = Json.Int(m, "refreshSeconds", s.Monitor.RefreshSeconds);
                s.Monitor.LogSeconds = Json.Int(m, "logSeconds", s.Monitor.LogSeconds);
                s.Monitor.LogLines = Json.Int(m, "logLines", s.Monitor.LogLines);
                s.Monitor.NotifyOnChange = Json.Bool(m, "notifyOnChange", s.Monitor.NotifyOnChange);
            }

            var st = Json.Obj(d, "startup");
            if (st != null)
            {
                s.Startup.Autostart = Json.Bool(st, "autostart", s.Startup.Autostart);
                s.Startup.AutostartDelaySeconds = Json.Int(st, "autostartDelaySeconds", s.Startup.AutostartDelaySeconds);
                s.Startup.StartApps = Json.StrList(st, "startApps");
            }

            var ad = Json.Obj(d, "advanced");
            if (ad != null)
            {
                s.Advanced.DefaultTimeoutSeconds = Json.Int(ad, "defaultTimeoutSeconds", s.Advanced.DefaultTimeoutSeconds);
                s.Advanced.ShowUnknown = Json.Bool(ad, "showUnknown", s.Advanced.ShowUnknown);
                s.Advanced.DropMode = Json.Str(ad, "dropMode", s.Advanced.DropMode);
            }

            var sc = Json.Obj(d, "scan");
            if (sc != null)
            {
                s.Scan.OnStartup = Json.Bool(sc, "onStartup", s.Scan.OnStartup);
                s.Scan.CleanMissing = Json.Bool(sc, "cleanMissing", s.Scan.CleanMissing);
                s.Scan.DiscoverShortcuts = Json.Bool(sc, "discoverShortcuts", s.Scan.DiscoverShortcuts);
            }

            var up = Json.Obj(d, "update");
            if (up != null)
            {
                s.Update.CheckOnStartup = Json.Bool(up, "checkOnStartup", s.Update.CheckOnStartup);
                s.Update.Notify = Json.Bool(up, "notify", s.Update.Notify);
                s.Update.Feed = Json.Str(up, "feed", s.Update.Feed);
            }

            var auto = Json.Obj(d, "automation");
            if (auto != null)
            {
                s.Automation.Enabled = Json.Bool(auto, "enabled", s.Automation.Enabled);
                var paused = Json.Str(auto, "pausedUntil", null);
                DateTime until;
                if (!string.IsNullOrEmpty(paused) && DateTime.TryParse(paused, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out until))
                    s.Automation.PausedUntil = until;
            }

            s.Normalize();
            return s;
        }

        private static double Num(Dictionary<string, object> d, string key, double fallback)
        {
            var v = Json.Get(d, key);
            if (v == null) return fallback;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public Dictionary<string, object> ToMap()
        {
            var o = new Dictionary<string, object>();
            o["schema"] = SettingsStore.Schema;

            o["appearance"] = new Dictionary<string, object>
            {
                { "theme", Appearance.Theme },
                { "accent", Appearance.Accent },
                { "density", Appearance.Density },
                { "fontScale", Appearance.FontScale }
            };

            o["window"] = new Dictionary<string, object>
            {
                { "startMinimized", Window.StartMinimized },
                { "closeToTray", Window.CloseToTray },
                { "confirmStop", Window.ConfirmStop },
                { "doubleClick", Window.DoubleClick },
                { "width", Window.Width },
                { "height", Window.Height },
                { "maximized", Window.Maximized }
            };

            o["monitor"] = new Dictionary<string, object>
            {
                { "refreshSeconds", Monitor.RefreshSeconds },
                { "logSeconds", Monitor.LogSeconds },
                { "logLines", Monitor.LogLines },
                { "notifyOnChange", Monitor.NotifyOnChange }
            };

            o["startup"] = new Dictionary<string, object>
            {
                { "autostart", Startup.Autostart },
                { "autostartDelaySeconds", Startup.AutostartDelaySeconds },
                { "startApps", new List<string>(Startup.StartApps) }
            };

            o["advanced"] = new Dictionary<string, object>
            {
                { "defaultTimeoutSeconds", Advanced.DefaultTimeoutSeconds },
                { "showUnknown", Advanced.ShowUnknown },
                { "dropMode", Advanced.DropMode }
            };

            o["scan"] = new Dictionary<string, object>
            {
                { "onStartup", Scan.OnStartup },
                { "cleanMissing", Scan.CleanMissing },
                { "discoverShortcuts", Scan.DiscoverShortcuts }
            };

            o["update"] = new Dictionary<string, object>
            {
                { "checkOnStartup", Update.CheckOnStartup },
                { "notify", Update.Notify },
                { "feed", Update.Feed ?? "" }
            };

            // Automation on/off and pause live in state\automation.json. The old settings
            // block is read once for migration (see AutomationContext) and never written
            // again, so the two files cannot disagree about whether the engine is enabled.
            return o;
        }

        public string ToJsonText()
        {
            return JsonWriter.Pretty(ToMap()) + Environment.NewLine;
        }
    }

    /// <summary>Locates, loads and saves state/settings.json. Never throws on read.</summary>
    public static class SettingsStore
    {
        public const string Schema = "launcher-hub/settings/v1";
        public const string EnvVar = "LAUNCHERHUB_STATE";

        public static string DefaultPath(string appsDirectory)
        {
            var env = Environment.GetEnvironmentVariable(EnvVar);
            string dir;
            if (!string.IsNullOrWhiteSpace(env))
            {
                dir = Path.GetFullPath(Environment.ExpandEnvironmentVariables(env.Trim()));
            }
            else if (!string.IsNullOrEmpty(appsDirectory))
            {
                var parent = Directory.GetParent(Path.GetFullPath(appsDirectory));
                dir = parent != null
                    ? Path.Combine(parent.FullName, "state")
                    : Path.Combine(appsDirectory, "state");
            }
            else
            {
                dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LauncherHub", "state");
            }
            return Path.Combine(dir, "settings.json");
        }

        public static HubSettings Load(string path, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return HubSettings.Default();
                var text = File.ReadAllText(path, Encoding.UTF8);
                var s = HubSettings.FromMap(Json.ParseObject(text));
                return s;
            }
            catch (Exception ex)
            {
                error = "读取设置失败: " + ex.Message;
                return HubSettings.Default();
            }
        }

        public static HubSettings Load(string path)
        {
            string ignored;
            return Load(path, out ignored);
        }

        public static void Save(string path, HubSettings settings)
        {
            if (string.IsNullOrEmpty(path)) throw new InvalidOperationException("设置文件路径为空");
            if (settings == null) settings = HubSettings.Default();
            settings.Normalize();

            AtomicFile.WriteAllText(path, settings.ToJsonText(), new UTF8Encoding(false));
        }

        // ---------------------------------------------------------- dotted keys

        public static readonly string[] Keys =
        {
            "appearance.theme", "appearance.accent", "appearance.density", "appearance.fontScale",
            "window.startMinimized", "window.closeToTray", "window.confirmStop", "window.doubleClick",
            "monitor.refreshSeconds", "monitor.logSeconds", "monitor.logLines", "monitor.notifyOnChange",
            "startup.autostart", "startup.autostartDelaySeconds", "startup.startApps",
            "advanced.defaultTimeoutSeconds", "advanced.showUnknown", "advanced.dropMode",
            "scan.onStartup", "scan.cleanMissing", "scan.discoverShortcuts",
            "update.checkOnStartup", "update.notify", "update.feed"
        };

        public static string Get(HubSettings s, string key)
        {
            if (s == null || string.IsNullOrEmpty(key)) return null;
            switch (key.Trim().ToLowerInvariant())
            {
                case "appearance.theme": return s.Appearance.Theme;
                case "appearance.accent": return s.Appearance.Accent;
                case "appearance.density": return s.Appearance.Density;
                case "appearance.fontscale": return s.Appearance.FontScale.ToString("0.##", CultureInfo.InvariantCulture);
                case "window.startminimized": return BoolText(s.Window.StartMinimized);
                case "window.closetotray": return BoolText(s.Window.CloseToTray);
                case "window.confirmstop": return BoolText(s.Window.ConfirmStop);
                case "window.doubleclick": return s.Window.DoubleClick;
                case "monitor.refreshseconds": return s.Monitor.RefreshSeconds.ToString(CultureInfo.InvariantCulture);
                case "monitor.logseconds": return s.Monitor.LogSeconds.ToString(CultureInfo.InvariantCulture);
                case "monitor.loglines": return s.Monitor.LogLines.ToString(CultureInfo.InvariantCulture);
                case "monitor.notifyonchange": return BoolText(s.Monitor.NotifyOnChange);
                case "startup.autostart": return BoolText(s.Startup.Autostart);
                case "startup.autostartdelayseconds": return s.Startup.AutostartDelaySeconds.ToString(CultureInfo.InvariantCulture);
                case "startup.startapps": return string.Join(",", s.Startup.StartApps.ToArray());
                case "advanced.defaulttimeoutseconds": return s.Advanced.DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
                case "advanced.showunknown": return BoolText(s.Advanced.ShowUnknown);
                case "advanced.dropmode": return s.Advanced.DropMode;
                case "scan.onstartup": return BoolText(s.Scan.OnStartup);
                case "scan.cleanmissing": return BoolText(s.Scan.CleanMissing);
                case "scan.discovershortcuts": return BoolText(s.Scan.DiscoverShortcuts);
                case "update.checkonstartup": return BoolText(s.Update.CheckOnStartup);
                case "update.notify": return BoolText(s.Update.Notify);
                case "update.feed": return s.Update.Feed ?? "";
                default: return null;
            }
        }

        public static bool Set(HubSettings s, string key, string value, out string error)
        {
            error = null;
            if (s == null) { error = "设置为空"; return false; }
            var k = (key ?? "").Trim().ToLowerInvariant();
            var v = (value ?? "").Trim();

            switch (k)
            {
                case "appearance.theme": s.Appearance.Theme = v; break;
                case "appearance.accent": s.Appearance.Accent = v; break;
                case "appearance.density": s.Appearance.Density = v; break;
                case "appearance.fontscale": s.Appearance.FontScale = ParseDouble(v, s.Appearance.FontScale, out error); break;
                case "window.startminimized": s.Window.StartMinimized = ParseBool(v, out error); break;
                case "window.closetotray": s.Window.CloseToTray = ParseBool(v, out error); break;
                case "window.confirmstop": s.Window.ConfirmStop = ParseBool(v, out error); break;
                case "window.doubleclick": s.Window.DoubleClick = v; break;
                case "monitor.refreshseconds": s.Monitor.RefreshSeconds = ParseInt(v, s.Monitor.RefreshSeconds, out error); break;
                case "monitor.logseconds": s.Monitor.LogSeconds = ParseInt(v, s.Monitor.LogSeconds, out error); break;
                case "monitor.loglines": s.Monitor.LogLines = ParseInt(v, s.Monitor.LogLines, out error); break;
                case "monitor.notifyonchange": s.Monitor.NotifyOnChange = ParseBool(v, out error); break;
                case "startup.autostart": s.Startup.Autostart = ParseBool(v, out error); break;
                case "startup.autostartdelayseconds": s.Startup.AutostartDelaySeconds = ParseInt(v, s.Startup.AutostartDelaySeconds, out error); break;
                case "startup.startapps":
                {
                    var list = new List<string>();
                    foreach (var part in v.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var id = part.Trim();
                        if (id.Length > 0 && !list.Contains(id)) list.Add(id);
                    }
                    s.Startup.StartApps = list;
                    break;
                }
                case "advanced.defaulttimeoutseconds": s.Advanced.DefaultTimeoutSeconds = ParseInt(v, s.Advanced.DefaultTimeoutSeconds, out error); break;
                case "advanced.showunknown": s.Advanced.ShowUnknown = ParseBool(v, out error); break;
                case "advanced.dropmode": s.Advanced.DropMode = v; break;
                case "scan.onstartup": s.Scan.OnStartup = ParseBool(v, out error); break;
                case "scan.cleanmissing": s.Scan.CleanMissing = ParseBool(v, out error); break;
                case "scan.discovershortcuts": s.Scan.DiscoverShortcuts = ParseBool(v, out error); break;
                case "update.checkonstartup": s.Update.CheckOnStartup = ParseBool(v, out error); break;
                case "update.notify": s.Update.Notify = ParseBool(v, out error); break;
                case "update.feed": s.Update.Feed = v; break;
                default:
                    error = "未知设置项: " + key + "（可用: " + string.Join(", ", Keys) + "）";
                    return false;
            }

            if (error != null) return false;
            s.Normalize();
            return true;
        }

        private static string BoolText(bool b) { return b ? "true" : "false"; }

        private static bool ParseBool(string v, out string error)
        {
            error = null;
            bool b;
            if (bool.TryParse(v, out b)) return b;
            if (v == "1" || string.Equals(v, "on", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v, "yes", StringComparison.OrdinalIgnoreCase)) return true;
            if (v == "0" || string.Equals(v, "off", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v, "no", StringComparison.OrdinalIgnoreCase)) return false;
            error = "不是布尔值: " + v;
            return false;
        }

        private static int ParseInt(string v, int fallback, out string error)
        {
            error = null;
            int n;
            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return n;
            error = "不是整数: " + v;
            return fallback;
        }

        private static double ParseDouble(string v, double fallback, out string error)
        {
            error = null;
            double d;
            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
            error = "不是数字: " + v;
            return fallback;
        }
    }
}
