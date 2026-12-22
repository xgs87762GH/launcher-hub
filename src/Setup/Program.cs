using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace LauncherHub.Setup
{
    /// <summary>Entry point of setup.exe. Per-monitor DPI aware before any control exists.</summary>
    internal static class SetupProgram
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr context);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        [STAThread]
        public static int Main(string[] args)
        {
            return Boot(args, false);
        }

        internal static int Boot(string[] args, bool forceUninstall)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                SetProcessDpiAwarenessContext(new IntPtr(-4)); // PER_MONITOR_AWARE_V2
            }
            catch
            {
                // Older Windows keeps system DPI scaling.
            }
            // GetDpiForSystem is reliable even when WinForms has already created a
            // message-only window and Graphics.FromHwnd(0) still reports 96.
            uint systemDpi = 0;
            try { systemDpi = GetDpiForSystem(); } catch { }
            float dpi;
            if (systemDpi >= 96) dpi = systemDpi / 96f;
            else
            {
                using (var graphics = Graphics.FromHwnd(IntPtr.Zero))
                    dpi = Math.Max(1f, graphics.DpiX / 96f);
            }
            SetupTheme.DpiScale = dpi;
            // The wizard is fixed-size, so cap its scale to the screen work area instead of
            // letting a 150% display push the footer buttons off screen.
            float fit = 1f;
            var work = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : Rectangle.Empty;
            if (work.Width > 0 && work.Height > 0)
                fit = Math.Min((work.Width - 32f) / 820f, (work.Height - 32f) / 556f);
            SetupTheme.Scale = Math.Max(0.55f, Math.Min(dpi, fit));
            SetupTheme.Load();

            var options = SetupOptions.Parse(args);
            if (forceUninstall)
            {
                options.Uninstall = true;
                string installDir;
                var record = UninstallProgram.DetectRecord(out installDir);
                if (!string.IsNullOrEmpty(installDir))
                {
                    options.Directory = installDir;
                    options.DirectoryExplicit = true;
                }
                if (record != null && !string.IsNullOrWhiteSpace(record.AppId)) options.AppId = record.AppId;
            }
            if (HasArg(args, "/?") || HasArg(args, "--help"))
            {
                ShowHelp();
                return 0;
            }

            var log = new SetupLog();
            if (options.Silent)
            {
                return RunSilent(options, log);
            }

            bool created;
            using (var mutex = new Mutex(true, @"Local\LauncherHub.Setup", out created))
            {
                if (!created)
                {
                    MessageBox.Show("安装程序已经在运行。", "Launcher Hub", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 1;
                }
                try
                {
                    using (var form = new SetupForm(options, log))
                        Application.Run(form);
                    return 0;
                }
                catch (Exception ex)
                {
                    log.Write("界面异常: " + ex);
                    MessageBox.Show("安装程序遇到问题：" + Environment.NewLine + ex.Message + Environment.NewLine +
                        Environment.NewLine + "日志: " + log.Path, "Launcher Hub",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 3;
                }
            }
        }

        private static int RunSilent(SetupOptions options, SetupLog log)
        {
            SetupResult result;
            if (options.Uninstall)
            {
                string installDir;
                var record = UninstallProgram.DetectRecord(out installDir);
                if (record == null)
                {
                    log.Write("RESULT fail code=2 没有找到安装记录");
                    return 2;
                }
                options.AppId = record.AppId;
                options.Directory = installDir;
                options.DirectoryExplicit = true;
                result = new InstallerEngine(options, log).Uninstall(record, options.Purge);
                if (result.Ok) InstallerEngine.ScheduleSelfDelete(options.Directory, options.Purge);
            }
            else
            {
                result = new InstallerEngine(options, log).Install();
            }
            if (result.Ok) log.Write("RESULT ok dir=" + result.InstallDir);
            else log.Write("RESULT fail code=" + result.Code + " " + result.Message.Replace("\r", " ").Replace("\n", " "));
            return result.Code;
        }

        private static bool HasArg(string[] args, string name)
        {
            foreach (var arg in args ?? new string[0])
                if (string.Equals(arg, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static void ShowHelp()
        {
            MessageBox.Show(
                "Launcher Hub 安装程序" + Environment.NewLine + Environment.NewLine +
                "setup.exe [/S] [/D=目录] [/DESKTOP=0|1] [/STARTMENU=0|1]" + Environment.NewLine +
                "          [/AUTOSTART=0|1] [/LAUNCH=0|1] [/MIGRATE=0|1] [/FORCE] [/APPID=id]" + Environment.NewLine +
                "uninstall.exe [/S] [/PURGE] [/KEEP]" + Environment.NewLine + Environment.NewLine +
                "/S            静默安装或卸载，结果写入 %TEMP%\\launcher-hub-setup-*.log" + Environment.NewLine +
                "/D=目录       指定安装目录（默认 %LOCALAPPDATA%\\Programs\\LauncherHub）" + Environment.NewLine +
                "/DESKTOP=0    不创建桌面快捷方式" + Environment.NewLine +
                "/STARTMENU=0  不创建开始菜单快捷方式" + Environment.NewLine +
                "/AUTOSTART=1  开机自启（默认关闭）" + Environment.NewLine +
                "/LAUNCH=0     安装完成后不启动 Hub" + Environment.NewLine +
                "/FORCE        目标目录非空且不像已有安装时仍然写入" + Environment.NewLine +
                "/PURGE        卸载时同时删除 apps 与 state" + Environment.NewLine + Environment.NewLine +
                "直接双击运行会打开图形向导。",
                "Launcher Hub 安装程序", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    /// <summary>Entry point of uninstall.exe, which lives in the installed bin directory.</summary>
    internal static class UninstallProgram
    {
        [STAThread]
        public static int Main(string[] args)
        {
            return SetupProgram.Boot(args, true);
        }

        internal static InstallRecord DetectRecord(out string installDir)
        {
            installDir = string.Empty;
            try
            {
                var exe = System.Reflection.Assembly.GetEntryAssembly() != null
                    ? System.Reflection.Assembly.GetEntryAssembly().Location
                    : string.Empty;
                if (exe.Length == 0) return null;
                installDir = Path.GetDirectoryName(Path.GetDirectoryName(exe));
                if (string.IsNullOrEmpty(installDir)) return null;
                var record = InstallRecord.Read(Path.Combine(installDir, "install.json"));
                if (record != null && string.IsNullOrWhiteSpace(record.InstallDir)) record.InstallDir = installDir;
                return record;
            }
            catch
            {
                return null;
            }
        }
    }
}
