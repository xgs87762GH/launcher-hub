using System;
using System.Threading;
using System.Windows.Forms;
using LauncherHub.Core;

namespace LauncherHub.App
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => ReportCrash(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => ReportCrash(e.ExceptionObject as Exception);

            if (HasArg(args, "--automation-daemon"))
            {
                // Hidden entry point: the GUI is the single binary, so the scheduler
                // runs as a headless child of itself.
                var daemonStore = new ManifestStore(ManifestStore.Locate(Arg(args, "--apps")));
                Environment.ExitCode = AutomationDaemon.Run(daemonStore, false);
                return;
            }

            bool autostart = HasArg(args, "--autostart");
            int delay = IntArg(args, "--delay", 0);
            if (delay < 0) delay = 0;
            if (delay > 120) delay = 120;

            using (var instance = new SingleInstance())
            {
                if (!instance.IsFirst)
                {
                    // Already running: bring the existing window to the front instead of
                    // opening a second tray icon.
                    SingleInstance.SignalFirstInstance();
                    return;
                }

                var appsDir = ManifestStore.Locate(Arg(args, "--apps"));
                var settingsPath = Arg(args, "--settings") ?? SettingsStore.DefaultPath(appsDir);

                string error;
                var settings = SettingsStore.Load(settingsPath, out error);
                if (!string.IsNullOrEmpty(error)) HubLog.Warn(error);
                if (!HasArg(args, "--no-autostart-sync")) SyncAutoStart(settings);

                if (autostart && delay > 0)
                {
                    // Boot-time delay: let the login storm settle before we spawn anything.
                    Thread.Sleep(delay * 1000);
                }

                var form = new MainForm(args, settings, settingsPath);
                instance.Activated += form.ShowMain;
                form.InstallTray();
                if (autostart) form.Shown += (s, e) => form.StartStartupApps();

                Application.Run(form);
            }
        }

        private static void SyncAutoStart(HubSettings settings)
        {
            try
            {
                if (settings.Startup.Autostart && !AutoStart.IsEnabledForCurrentExe())
                {
                    AutoStart.Enable(AutoStart.ExecutablePath, settings.Startup.AutostartDelaySeconds);
                    HubLog.Info("autostart 自愈: 注册表项缺失，已重新写入");
                }
                else if (!settings.Startup.Autostart && AutoStart.IsEnabled())
                {
                    AutoStart.Disable();
                    HubLog.Info("autostart 自愈: 设置已关闭，移除注册表项");
                }
            }
            catch (Exception ex)
            {
                HubLog.Warn("autostart 同步失败: " + ex.Message);
            }
        }

        private static void ReportCrash(Exception ex)
        {
            if (ex == null) return;
            HubLog.Error("未捕获异常: " + ex);
            try
            {
                MessageBox.Show(
                    "发生了未处理的错误，已经写入日志：\n" + HubLog.FilePath + "\n\n" + ex.Message,
                    "Launcher Hub", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch
            {
                // nothing else we can do
            }
        }

        private static string Arg(string[] args, string name)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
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

        private static int IntArg(string[] args, string name, int fallback)
        {
            var raw = Arg(args, name);
            int value;
            return raw != null && int.TryParse(raw, out value) ? value : fallback;
        }
    }
}
