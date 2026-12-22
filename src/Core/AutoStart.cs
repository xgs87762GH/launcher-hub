using System;
using System.IO;
using Microsoft.Win32;

namespace LauncherHub.Core
{
    /// <summary>
    /// "Start with Windows" via HKCU\...\Run (per-user, no admin, visible in Task Manager).
    /// The registry is the source of truth: the settings file only remembers the intent,
    /// and the UI always shows what the registry actually contains.
    /// </summary>
    public static class AutoStart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "LauncherHub";

        public static string ExecutablePath
        {
            get
            {
                var exe = System.Reflection.Assembly.GetEntryAssembly();
                if (exe != null && !string.IsNullOrEmpty(exe.Location))
                {
                    // The CLI and the GUI share one autostart entry: always point at hub.exe.
                    var dir = Path.GetDirectoryName(exe.Location);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        var gui = Path.Combine(dir, "hub.exe");
                        if (File.Exists(gui)) return gui;
                    }
                    return exe.Location;
                }
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hub.exe");
            }
        }

        public static string BuildCommand(string exePath, int delaySeconds)
        {
            var exe = exePath;
            if (string.IsNullOrEmpty(exe)) exe = ExecutablePath;
            var args = " --autostart";
            if (delaySeconds > 0) args += " --delay " + delaySeconds;
            return "\"" + exe + "\"" + args;
        }

        // The status bar asks whether autostart is registered on every refresh tick.
        // A short TTL keeps that free without hiding changes made by Enable/Disable
        // (they invalidate immediately) or by an external process (visible within 3s).
        private static readonly object CommandGate = new object();
        private static string _commandCache;
        private static bool _commandKnown;
        private static DateTime _commandAt = DateTime.MinValue;

        public static string CurrentCommand()
        {
            lock (CommandGate)
            {
                if (_commandKnown && (DateTime.UtcNow - _commandAt).TotalSeconds < 3)
                    return _commandCache;
            }

            var value = ReadCommand();
            lock (CommandGate)
            {
                _commandCache = value;
                _commandKnown = true;
                _commandAt = DateTime.UtcNow;
            }
            return value;
        }

        public static void InvalidateCommand()
        {
            lock (CommandGate) _commandKnown = false;
        }

        private static string ReadCommand()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    if (key == null) return null;
                    return key.GetValue(ValueName, null) as string;
                }
            }
            catch
            {
                return null;
            }
        }

        public static bool IsEnabled()
        {
            return !string.IsNullOrEmpty(CurrentCommand());
        }

        /// <summary>True when the stored command points at this exe (not a stale/old path).</summary>
        public static bool IsEnabledForCurrentExe()
        {
            var cmd = CurrentCommand();
            if (string.IsNullOrEmpty(cmd)) return false;
            var exe = ExecutablePath;
            return cmd.IndexOf("\"" + exe + "\"", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   cmd.IndexOf(exe, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static void Enable(string exePath, int delaySeconds)
        {
            var cmd = BuildCommand(exePath, delaySeconds);
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (key == null) throw new InvalidOperationException("无法写入注册表: HKCU\\" + RunKey);
                key.SetValue(ValueName, cmd, RegistryValueKind.String);
            }
            InvalidateCommand();
            var readBack = CurrentCommand();
            if (!string.Equals(readBack, cmd, StringComparison.Ordinal))
                throw new InvalidOperationException("注册表写入后回读不一致");
            HubLog.Info("autostart enable: " + cmd);
        }

        public static void Disable()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (key != null && key.GetValue(ValueName, null) != null)
                    key.DeleteValue(ValueName, false);
            }
            InvalidateCommand();
            HubLog.Info("autostart disable");
        }

        public static void Apply(bool enabled, bool wasEnabled, int delaySeconds)
        {
            if (enabled)
            {
                if (!IsEnabledForCurrentExe()) Enable(ExecutablePath, delaySeconds);
            }
            else if (wasEnabled || IsEnabled())
            {
                Disable();
            }
        }
    }
}
