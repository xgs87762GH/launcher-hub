using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using LauncherHub.Core;
using Microsoft.Win32;

namespace LauncherHub.Setup
{
    /// <summary>Everything the wizard, the silent install and the uninstaller need, parsed once.</summary>
    internal sealed class SetupOptions
    {
        public bool Silent;
        public bool Uninstall;
        public string Directory;
        public bool DirectoryExplicit;
        public bool Desktop = true;
        public bool StartMenu = true;
        public bool Autostart;
        public bool AutostartExplicit;
        public bool Launch = true;
        public bool Migrate = true;
        public bool Force;
        public bool Purge;
        public string AppId = "LauncherHub";
        public int StartPage = -1;

        public bool IsTestApp
        {
            get { return !string.Equals(AppId, "LauncherHub", StringComparison.OrdinalIgnoreCase); }
        }

        public string DisplayName
        {
            get { return IsTestApp ? "Launcher Hub Test" : "Launcher Hub"; }
        }

        public static SetupOptions Parse(string[] args)
        {
            var options = new SetupOptions();
            foreach (var raw in args ?? new string[0])
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var arg = raw.Trim();
                var key = arg;
                var value = string.Empty;
                int eq = arg.IndexOf('=');
                if (eq > 0)
                {
                    key = arg.Substring(0, eq);
                    value = arg.Substring(eq + 1).Trim().Trim('"');
                }
                switch (key.ToLowerInvariant())
                {
                    case "/s":
                    case "--silent":
                        options.Silent = true;
                        options.Launch = false;
                        break;
                    case "/uninstall":
                    case "--uninstall":
                        options.Uninstall = true;
                        break;
                    case "/d":
                    case "--dir":
                        options.Directory = value;
                        options.DirectoryExplicit = value.Length > 0;
                        break;
                    case "/desktop":
                        options.Desktop = Flag(value, true);
                        break;
                    case "/startmenu":
                        options.StartMenu = Flag(value, true);
                        break;
                    case "/autostart":
                        options.Autostart = Flag(value, false);
                        options.AutostartExplicit = true;
                        break;
                    case "/launch":
                        options.Launch = Flag(value, true);
                        break;
                    case "/migrate":
                        options.Migrate = Flag(value, true);
                        break;
                    case "/force":
                        options.Force = true;
                        break;
                    case "/purge":
                        options.Purge = true;
                        break;
                    case "/keep":
                        options.Purge = false;
                        break;
                    case "/appid":
                        if (value.Length > 0) options.AppId = value;
                        break;
                    case "/page":
                        int page;
                        if (int.TryParse(value, out page)) options.StartPage = page;
                        break;
                }
            }
            return options;
        }

        private static bool Flag(string value, bool fallback)
        {
            if (value.Length == 0) return true;
            if (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("yes", StringComparison.OrdinalIgnoreCase)) return true;
            if (value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("no", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }
    }

    /// <summary>What an existing installation tells us about itself; also the uninstaller's only input.</summary>
    internal sealed class InstallRecord
    {
        public string AppId = "LauncherHub";
        public string DisplayName = "Launcher Hub";
        public string Version = string.Empty;
        public string InstallDir = string.Empty;
        public string InstalledAt = string.Empty;
        public bool Desktop = true;
        public bool StartMenu = true;
        public bool Autostart;

        public static InstallRecord Read(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var map = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path, Encoding.UTF8)) as Dictionary<string, object>;
                if (map == null) return null;
                var record = new InstallRecord
                {
                    AppId = Str(map, "appId", "LauncherHub"),
                    DisplayName = Str(map, "displayName", "Launcher Hub"),
                    Version = Str(map, "version", string.Empty),
                    InstallDir = Str(map, "installDir", string.Empty),
                    InstalledAt = Str(map, "installedAt", string.Empty),
                    Desktop = Bool(map, "desktop", true),
                    StartMenu = Bool(map, "startMenu", true),
                    Autostart = Bool(map, "autostart", false)
                };
                if (string.IsNullOrWhiteSpace(record.InstallDir))
                {
                    try { record.InstallDir = InstallPaths.Normalize(Path.GetDirectoryName(path)); }
                    catch { record.InstallDir = string.Empty; }
                }
                return record;
            }
            catch
            {
                return null;
            }
        }

        public void Write(string path)
        {
            var map = new Dictionary<string, object>
            {
                { "schema", "launcher-hub/install/v1" },
                { "appId", AppId },
                { "displayName", DisplayName },
                { "version", Version },
                { "installDir", InstallDir },
                { "installedAt", InstalledAt },
                { "desktop", Desktop },
                { "startMenu", StartMenu },
                { "autostart", Autostart }
            };
            var json = new JavaScriptSerializer().Serialize(map);
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }

        private static string Str(Dictionary<string, object> map, string key, string fallback)
        {
            object value;
            return map.TryGetValue(key, out value) && value != null ? Convert.ToString(value) : fallback;
        }

        private static bool Bool(Dictionary<string, object> map, string key, bool fallback)
        {
            object value;
            if (!map.TryGetValue(key, out value) || value == null) return fallback;
            try { return Convert.ToBoolean(value); }
            catch { return fallback; }
        }
    }

    internal sealed class SetupResult
    {
        public bool Ok;
        public int Code;
        public string Message = string.Empty;
        public string InstallDir = string.Empty;

        public static SetupResult Success(string dir)
        {
            return new SetupResult { Ok = true, Code = 0, InstallDir = dir };
        }

        public static SetupResult Failure(int code, string message)
        {
            return new SetupResult { Ok = false, Code = code, Message = message };
        }
    }

    /// <summary>User-facing failure carrying the process exit code.</summary>
    internal sealed class SetupException : Exception
    {
        public int Code;

        public SetupException(int code, string message) : base(message)
        {
            Code = code;
        }
    }

    /// <summary>One append-only log shared by the UI, the silent path and install.log in the target.</summary>
    internal sealed class SetupLog
    {
        private readonly object _gate = new object();
        private readonly string _path;
        private readonly List<string> _lines = new List<string>();

        public event Action<string> Written;

        public SetupLog()
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            _path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "launcher-hub-setup-" + stamp + ".log");
            try
            {
                File.WriteAllText(_path, "Launcher Hub setup " + HubInfo.Version + " / " +
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + Environment.NewLine,
                    new UTF8Encoding(false));
            }
            catch
            {
                _path = string.Empty;
            }
            Write("安装程序启动: " + ApplicationPath());
        }

        public string Path
        {
            get { return _path; }
        }

        public IList<string> Lines
        {
            get { lock (_gate) return _lines.ToList(); }
        }

        public void Write(string message)
        {
            var line = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + message;
            lock (_gate)
            {
                _lines.Add(line);
                if (_lines.Count > 3000) _lines.RemoveRange(0, 1500);
                if (_path.Length > 0)
                {
                    try { File.AppendAllText(_path, line + Environment.NewLine, new UTF8Encoding(false)); }
                    catch { }
                }
            }
            var handler = Written;
            if (handler != null) handler(line);
        }

        public void AppendTo(string directory)
        {
            if (_path.Length == 0) return;
            try
            {
                File.AppendAllText(System.IO.Path.Combine(directory, "install.log"),
                    "=== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " ===\r\n" +
                    File.ReadAllText(_path, Encoding.UTF8) + Environment.NewLine, new UTF8Encoding(false));
            }
            catch
            {
                // install.log is a convenience, never a failure.
            }
        }

        private static string ApplicationPath()
        {
            try { return Assembly.GetEntryAssembly() != null ? Assembly.GetEntryAssembly().Location : string.Empty; }
            catch { return string.Empty; }
        }
    }

    internal static class InstallPaths
    {
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
        public const string AppPathsKey = @"Software\Microsoft\Windows\CurrentVersion\App Paths\hub.exe";
        public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static string DefaultDirectory
        {
            get
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(local, "Programs", "LauncherHub");
            }
        }

        public static string DesktopDirectory
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); }
        }

        public static string ProgramsDirectory
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.Programs); }
        }

        public static string Normalize(string path)
        {
            var full = Path.GetFullPath(path.Trim().Trim('"'));
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>Directories the installer must never write into, even if the caller insists.</summary>
        public static void GuardWritableTarget(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir))
                throw new SetupException(2, "安装位置不能为空。");
            string full;
            try { full = Normalize(dir); }
            catch (Exception ex) { throw new SetupException(2, "安装位置无效: " + ex.Message); }

            var root = Path.GetPathRoot(full);
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                throw new SetupException(2, "不能把程序安装到磁盘根目录。");

            var protectedDirs = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                DesktopDirectory,
                ProgramsDirectory
            };
            foreach (var candidate in protectedDirs)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                if (full.Equals(Normalize(candidate), StringComparison.OrdinalIgnoreCase))
                    throw new SetupException(2, "不能直接安装到系统或用户目录: " + full);
            }
        }

        public static bool IsUnder(string path, string directory)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directory)) return false;
            try
            {
                var full = Path.GetFullPath(path);
                var dir = Normalize(directory) + Path.DirectorySeparatorChar;
                return full.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsEmptyDirectory(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return true;
                return !Directory.EnumerateFileSystemEntries(dir).Any();
            }
            catch
            {
                return false;
            }
        }

        public static void EnsureWritable(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var probe = Path.Combine(dir, ".launcher-hub-write-test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
            }
            catch (Exception ex)
            {
                throw new SetupException(2, "安装位置不可写: " + dir + " (" + ex.Message + ")");
            }
        }

        public static string KnownInstallDirectory(string appId)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey + appId))
                {
                    var location = key != null ? key.GetValue("InstallLocation") as string : null;
                    if (!string.IsNullOrEmpty(location) && Directory.Exists(location)) return Normalize(location);
                }
            }
            catch
            {
                // fall through to the default location
            }
            foreach (var candidate in new[] { DefaultDirectory, Path.Combine(DefaultDirectory, "Launcher Hub") })
            {
                if (File.Exists(Path.Combine(candidate, "bin", "hub.exe"))) return Normalize(candidate);
            }
            return string.Empty;
        }

        public static InstallRecord ReadRecord(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return null;
            var record = InstallRecord.Read(Path.Combine(directory, "install.json"));
            if (record == null && File.Exists(Path.Combine(directory, "bin", "hub.exe")))
            {
                record = new InstallRecord
                {
                    InstallDir = Normalize(directory),
                    Version = FileVersion(Path.Combine(directory, "bin", "hub.exe"))
                };
            }
            return record;
        }

        public static string FileVersion(string path)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                return info.FileVersion ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }
    }

    /// <summary>
    /// The whole install/uninstall transaction. UI and silent mode drive the same code so a tested
    /// silent run really exercises what a click run does.
    /// </summary>
    internal sealed class InstallerEngine
    {
        private static readonly string[] PayloadProgramDirs = { "app", "cli", "bin", "docs", "schema", "src", "tests", "tools", "assets" };
        private static readonly string[] PayloadProgramFiles = { "build.ps1", "README.md", "hub-cli.cmd", ".gitignore" };

        private readonly SetupOptions _options;
        private readonly SetupLog _log;

        public InstallerEngine(SetupOptions options, SetupLog log)
        {
            _options = options;
            _log = log;
        }

        public event Action<int, int, string> StepStarted;
        public event Action<int> PercentChanged;

        public SetupOptions Options
        {
            get { return _options; }
        }

        public SetupLog Log
        {
            get { return _log; }
        }

        public InstallRecord DetectExisting()
        {
            if (_options.DirectoryExplicit)
            {
                var explicitRecord = InstallPaths.ReadRecord(_options.Directory);
                if (explicitRecord != null) return explicitRecord;
            }
            var known = InstallPaths.KnownInstallDirectory(_options.AppId);
            return InstallPaths.ReadRecord(known);
        }

        public string ResolveTargetDirectory()
        {
            if (_options.DirectoryExplicit) return InstallPaths.Normalize(_options.Directory);
            var known = InstallPaths.KnownInstallDirectory(_options.AppId);
            if (known.Length > 0) return known;
            return InstallPaths.DefaultDirectory;
        }

        // ---------------------------------------------------------------- install

        public SetupResult Install()
        {
            var total = 8;
            var step = 0;
            var target = ResolveTargetDirectory();
            try
            {
                GuardNotRunningFromTarget(target);

                Report(step, total, "检查安装位置", target);
                InstallPaths.GuardWritableTarget(target);
                InstallPaths.EnsureWritable(target);
                var existing = DetectExisting();
                var upgrade = existing != null && !string.IsNullOrEmpty(existing.InstallDir) &&
                              string.Equals(InstallPaths.Normalize(existing.InstallDir), target,
                                  StringComparison.OrdinalIgnoreCase);
                if (!upgrade && !_options.Force && !InstallPaths.IsEmptyDirectory(target))
                {
                    throw new SetupException(4, "目标目录不是空的，且没有检测到已有的 Launcher Hub 安装。\n" +
                        "换一个位置，或加 /FORCE 确认覆盖。");
                }
                _log.Write("目标目录: " + target + (upgrade ? "（升级）" : "（全新安装）"));
                if (!_options.AutostartExplicit && IsRunValuePresent(_options.AppId))
                {
                    _options.Autostart = true;
                    _log.Write("未指定 /AUTOSTART，保留现有开机自启设置：已启用");
                }
                step++;

                Report(step, total, "关闭正在运行的实例", string.Empty);
                var stopped = StopRunningInstances(target);
                if (stopped > 0) _log.Write("已关闭 " + stopped + " 个运行中的进程。");
                step++;

                Report(step, total, "写入程序文件", string.Empty);
                RemoveProgramFiles(target);
                DeleteStaleUpdateDirs(target);
                var files = ExtractPayload(target);
                if (HasAvaloniaPayload())
                {
                    var avaloniaFiles = ExtractResource(target, "avalonia.zip", "Avalonia");
                    files += avaloniaFiles;
                    _log.Write("解包 Avalonia 界面 " + avaloniaFiles + " 个文件");
                }
                _log.Write("解包 " + files + " 个文件到 " + target);
                step++;

                Report(step, total, "迁移现有数据", string.Empty);
                var migrated = 0;
                if (_options.Migrate && existing != null &&
                    !string.Equals(InstallPaths.Normalize(existing.InstallDir), target, StringComparison.OrdinalIgnoreCase))
                {
                    migrated = MigrateData(existing.InstallDir, target);
                    _log.Write("从 " + existing.InstallDir + " 迁移 " + migrated + " 个数据文件。");
                }
                step++;

                Report(step, total, "创建快捷方式", string.Empty);
                var desktop = _options.Desktop;
                var startMenu = _options.StartMenu;
                if (desktop) CreateDesktopShortcut(target);
                if (startMenu) CreateStartMenuShortcuts(target);
                step++;

                Report(step, total, "注册卸载信息", string.Empty);
                WriteInstallRecord(target);
                WriteUninstallRegistry(target);
                step++;

                Report(step, total, "设置开机自启", _options.Autostart ? "启用" : "关闭");
                ApplyAutostart(target, _options.Autostart);
                step++;

                Report(step, total, "完成", string.Empty);
                _log.AppendTo(target);
                if (_options.Launch) Launch(target);
                return SetupResult.Success(target);
            }
            catch (SetupException ex)
            {
                _log.Write("安装失败: " + ex.Message);
                return SetupResult.Failure(ex.Code, ex.Message);
            }
            catch (Exception ex)
            {
                _log.Write("安装异常: " + ex);
                return SetupResult.Failure(3, ex.Message);
            }
        }

        // ---------------------------------------------------------------- uninstall

        public SetupResult Uninstall(InstallRecord record, bool purge)
        {
            var total = 6;
            var step = 0;
            var target = record != null && !string.IsNullOrWhiteSpace(record.InstallDir)
                ? InstallPaths.Normalize(record.InstallDir)
                : string.Empty;
            try
            {
                if (target.Length == 0) throw new SetupException(2, "找不到安装目录。");
                var appId = record.AppId;
                var displayName = record.DisplayName;
                _log.Write("卸载 " + displayName + " " + record.Version + " 于 " + target + (purge ? "（清除数据）" : "（保留数据）"));

                Report(step, total, "关闭正在运行的实例", string.Empty);
                var stopped = StopRunningInstances(target);
                if (stopped > 0) _log.Write("已关闭 " + stopped + " 个运行中的进程。");
                step++;

                Report(step, total, "删除快捷方式", string.Empty);
                RemoveShortcuts(target, displayName);
                step++;

                Report(step, total, "移除注册信息", string.Empty);
                RemoveRegistry(appId);
                step++;

                Report(step, total, "删除程序文件", string.Empty);
                DeleteStaleUpdateDirs(target);
                var removed = RemoveProgramFiles(target, Assembly.GetEntryAssembly() != null
                    ? Assembly.GetEntryAssembly().Location : null);
                _log.Write("删除 " + removed + " 个程序文件。");
                step++;

                if (purge)
                {
                    Report(step, total, "清除应用与自动化数据", string.Empty);
                    DeleteDirectory(Path.Combine(target, "apps"));
                    DeleteDirectory(Path.Combine(target, "state"));
                    _log.Write("已删除 apps 与 state。");
                }
                else
                {
                    Report(step, total, "保留应用与自动化数据", string.Empty);
                    _log.Write("保留 " + Path.Combine(target, "apps") + " 与 " + Path.Combine(target, "state"));
                }
                step++;

                Report(step, total, "完成", string.Empty);
                _log.AppendTo(target);
                TryDeleteInstallDirectory(target);
                return SetupResult.Success(target);
            }
            catch (SetupException ex)
            {
                _log.Write("卸载失败: " + ex.Message);
                return SetupResult.Failure(ex.Code, ex.Message);
            }
            catch (Exception ex)
            {
                _log.Write("卸载异常: " + ex);
                return SetupResult.Failure(3, ex.Message);
            }
        }

        // ---------------------------------------------------------------- steps

        private void Report(int index, int total, string title, string detail)
        {
            var started = StepStarted;
            if (started != null) started(index, total, detail ?? string.Empty);
            var percent = PercentChanged;
            if (percent != null) percent(total <= 0 ? 100 : (int)Math.Round(index * 100.0 / total));
            _log.Write("[" + index + "/" + total + "] " + title + (string.IsNullOrEmpty(detail) ? string.Empty : ": " + detail));
        }

        // ---------------------------------------------------------------- files

        private static bool HasAvaloniaPayload()
        {
            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("avalonia.zip"))
                return resource != null;
        }

        private static string PrimaryExecutable(string target)
        {
            var avalonia = Path.Combine(target, "app", "LauncherHub.exe");
            return File.Exists(avalonia) ? avalonia : Path.Combine(target, "bin", "hub.exe");
        }

        private static int ExtractPayload(string target)
        {
            return ExtractResource(target, "payload.zip", "payload");
        }

        private static int ExtractResource(string target, string resourceName, string label)
        {
            var assembly = Assembly.GetExecutingAssembly();
            using (var resource = assembly.GetManifestResourceStream(resourceName))
            {
                if (resource == null) throw new SetupException(3, "安装包缺少 " + label + " 资源。");
                using (var archive = new ZipArchive(resource, ZipArchiveMode.Read))
                {
                    int count = 0;
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith("/")) continue;
                        var relative = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        if (relative.Contains("..") || Path.IsPathRooted(relative))
                            throw new SetupException(3, "安装包包含非法路径: " + entry.FullName);
                        var destination = Path.Combine(target, relative);
                        var parent = Path.GetDirectoryName(destination);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        if (entry.Name.Length == 0)
                        {
                            Directory.CreateDirectory(destination);
                            continue;
                        }
                        try
                        {
                            File.Delete(destination);
                        }
                        catch
                        {
                            // A leftover read-only file is still overwritten below.
                        }
                        using (var input = entry.Open())
                        using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                            input.CopyTo(output);
                        count++;
                    }
                    return count;
                }
            }
        }

        private void DeleteStaleUpdateDirs(string target)
        {
            var removed = 0;
            foreach (var pattern in new[] { "app.bak-*", "cli.bak-*", ".launcher-hub-update-backup-*", ".launcher-hub-update" })
            {
                string[] dirs;
                try { dirs = Directory.GetDirectories(target, pattern); }
                catch { continue; }
                foreach (var dir in dirs)
                {
                    try
                    {
                        Directory.Delete(dir, true);
                        removed++;
                    }
                    catch (Exception ex)
                    {
                        _log.Write("无法清理旧备份 " + dir + ": " + ex.Message);
                    }
                }
            }
            if (removed > 0) _log.Write("已清理 " + removed + " 个旧的更新备份。");
        }

        private static int RemoveProgramFiles(string target, string keepFile = null)
        {
            int removed = 0;
            // An uninstaller launched through an 8.3 alias reports a different spelling of its own
            // path than install.json recorded. Match the containing folder by name as well, so the
            // running uninstall.exe is never deleted through the full-directory branch.
            var keepName = keepFile == null ? null : Path.GetFileName(keepFile);
            var keepFolder = keepFile == null ? null : Path.GetFileName(Path.GetDirectoryName(keepFile));
            foreach (var dir in PayloadProgramDirs)
            {
                var path = Path.Combine(target, dir);
                if (!Directory.Exists(path)) continue;
                try
                {
                    var holdsKeepFile = keepFile != null &&
                        (InstallPaths.IsUnder(keepFile, path) ||
                         string.Equals(Path.GetFileName(path), keepFolder, StringComparison.OrdinalIgnoreCase));
                    if (holdsKeepFile)
                    {
                        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).ToList())
                        {
                            if (keepName != null &&
                                string.Equals(Path.GetFileName(file), keepName, StringComparison.OrdinalIgnoreCase)) continue;
                            File.Delete(file);
                            removed++;
                        }
                        foreach (var sub in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories)
                                     .OrderByDescending(d => d.Length).ToList())
                        {
                            if (InstallPaths.IsUnder(keepFile, sub)) continue;
                            try { if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub); }
                            catch { }
                        }
                        continue;
                    }
                    removed += Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Count();
                    Directory.Delete(path, true);
                }
                catch (Exception ex)
                {
                    throw new SetupException(3, "无法替换 " + path + ": " + ex.Message);
                }
            }
            foreach (var file in PayloadProgramFiles)
            {
                var path = Path.Combine(target, file);
                if (!File.Exists(path)) continue;
                try
                {
                    File.Delete(path);
                    removed++;
                }
                catch (Exception ex)
                {
                    throw new SetupException(3, "无法替换 " + path + ": " + ex.Message);
                }
            }
            return removed;
        }

        private int MigrateData(string source, string target)
        {
            int count = 0;
            var sourceApps = Path.Combine(source, "apps");
            var targetApps = Path.Combine(target, "apps");
            if (Directory.Exists(sourceApps))
            {
                Directory.CreateDirectory(targetApps);
                foreach (var file in Directory.EnumerateFiles(sourceApps, "*.json"))
                {
                    if (string.Equals(Path.GetFileName(file), "_template.json", StringComparison.OrdinalIgnoreCase)) continue;
                    var destination = Path.Combine(targetApps, Path.GetFileName(file));
                    if (File.Exists(destination)) continue;
                    File.Copy(file, destination);
                    count++;
                }
            }
            var sourceState = Path.Combine(source, "state");
            var targetState = Path.Combine(target, "state");
            if (Directory.Exists(sourceState))
            {
                Directory.CreateDirectory(targetState);
                foreach (var name in new[] { "settings.json", "automation.json" })
                {
                    var from = Path.Combine(sourceState, name);
                    var to = Path.Combine(targetState, name);
                    if (!File.Exists(from) || File.Exists(to)) continue;
                    File.Copy(from, to);
                    count++;
                }
            }
            return count;
        }

        private static void DeleteDirectory(string path)
        {
            if (!Directory.Exists(path)) return;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    Directory.Delete(path, true);
                    return;
                }
                catch
                {
                    System.Threading.Thread.Sleep(180);
                }
            }
        }

        private static void TryDeleteInstallDirectory(string target)
        {
            try
            {
                if (Directory.Exists(target) && InstallPaths.IsEmptyDirectory(target))
                    Directory.Delete(target);
            }
            catch
            {
                // Non-empty or busy: leaving the folder behind is harmless.
            }
        }

        public static void ScheduleSelfDelete(string target, bool purge)
        {
            try
            {
                var exe = Assembly.GetEntryAssembly() != null ? Assembly.GetEntryAssembly().Location : string.Empty;
                if (exe.Length == 0 || !Path.GetFileName(exe).StartsWith("uninstall", StringComparison.OrdinalIgnoreCase))
                    return;
                var bin = Path.GetDirectoryName(exe);
                var command = "/c ping -n 3 127.0.0.1 >nul & del /f /q \"" + exe + "\" & rmdir /q \"" + bin + "\"";
                if (purge) command += " & rmdir /s /q \"" + target + "\"";
                var info = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = command,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(info);
            }
            catch
            {
                // The file can be removed manually if the delayed delete cannot start.
            }
        }

        // ---------------------------------------------------------------- processes

        private int StopRunningInstances(string target)
        {
            var victims = new List<Process>();
            foreach (var name in new[] { "hub", "hub-cli", "LauncherHub", "launcher-hub", "LauncherHub.Cli" })
            {
                Process[] all;
                try { all = Process.GetProcessesByName(name); }
                catch { continue; }
                foreach (var process in all)
                {
                    try
                    {
                        var path = process.MainModule != null ? process.MainModule.FileName : string.Empty;
                        if (InstallPaths.IsUnder(path, target)) victims.Add(process);
                        else process.Dispose();
                    }
                    catch
                    {
                        process.Dispose();
                    }
                }
            }
            if (victims.Count == 0) return 0;
            foreach (var process in victims)
            {
                try { process.CloseMainWindow(); }
                catch { }
            }
            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline && victims.Any(p => !SafeExited(p)))
                System.Threading.Thread.Sleep(150);
            int stopped = 0;
            foreach (var process in victims)
            {
                try
                {
                    if (!SafeExited(process)) process.Kill();
                    process.WaitForExit(3000);
                    stopped++;
                }
                catch
                {
                    // Already gone.
                }
                finally
                {
                    process.Dispose();
                }
            }
            return stopped;
        }

        private static bool SafeExited(Process process)
        {
            try { return process.HasExited; }
            catch { return true; }
        }

        private void Launch(string target)
        {
            try
            {
                var exe = PrimaryExecutable(target);
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    WorkingDirectory = Path.GetDirectoryName(exe),
                    UseShellExecute = true
                });
                _log.Write("已启动 " + exe);
            }
            catch (Exception ex)
            {
                _log.Write("启动失败（可手动打开）: " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- registry

        private void WriteInstallRecord(string target)
        {
            var record = new InstallRecord
            {
                AppId = _options.AppId,
                DisplayName = _options.DisplayName,
                Version = HubInfo.Version,
                InstallDir = target,
                InstalledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                Desktop = _options.Desktop,
                StartMenu = _options.StartMenu,
                Autostart = _options.Autostart
            };
            record.Write(Path.Combine(target, "install.json"));
        }

        private void WriteUninstallRegistry(string target)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(InstallPaths.UninstallKey + _options.AppId))
                {
                    if (key == null) throw new SetupException(3, "无法写入卸载注册表项。");
                    var size = 0L;
                    try
                    {
                        size = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories)
                            .Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
                    }
                    catch { }
                    key.SetValue("DisplayName", _options.DisplayName);
                    key.SetValue("DisplayVersion", HubInfo.Version);
                    key.SetValue("Publisher", "Launcher Hub");
                    key.SetValue("InstallLocation", target);
                    key.SetValue("DisplayIcon", PrimaryExecutable(target) + ",0");
                    key.SetValue("UninstallString", "\"" + Path.Combine(target, "bin", "uninstall.exe") + "\"");
                    key.SetValue("QuietUninstallString", "\"" + Path.Combine(target, "bin", "uninstall.exe") + "\" /S");
                    key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
                    key.SetValue("EstimatedSize", (int)Math.Max(1, size / 1024), RegistryValueKind.DWord);
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
                if (!_options.IsTestApp)
                {
                    using (var appPath = Registry.CurrentUser.CreateSubKey(InstallPaths.AppPathsKey))
                    {
                        if (appPath != null)
                        {
                            var exe = Path.Combine(target, "bin", "hub.exe");
                            appPath.SetValue(string.Empty, exe);
                            appPath.SetValue("Path", Path.Combine(target, "bin"));
                        }
                    }
                }
                _log.Write("已写入 HKCU 卸载信息: " + _options.AppId);
            }
            catch (SetupException) { throw; }
            catch (Exception ex)
            {
                throw new SetupException(3, "无法写入注册表: " + ex.Message);
            }
        }

        private void RemoveRegistry(string appId)
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(InstallPaths.UninstallKey + appId, false);
                if (!string.Equals(appId, "LauncherHub", StringComparison.OrdinalIgnoreCase))
                {
                    // Test installs never touch shared machine-wide entries.
                }
                else
                {
                    Registry.CurrentUser.DeleteSubKeyTree(InstallPaths.AppPathsKey, false);
                }
                DeleteRunValue(appId);
                _log.Write("已移除 HKCU 注册信息。");
            }
            catch (Exception ex)
            {
                _log.Write("移除注册信息时出现问题: " + ex.Message);
            }
        }

        /// <summary>True when the current user already has an autostart value for this app id.</summary>
        public static bool IsRunValuePresent(string appId)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(InstallPaths.RunKey))
                    return key != null && key.GetValue(appId) != null;
            }
            catch
            {
                return false;
            }
        }

        private void ApplyAutostart(string target, bool enabled)
        {
            if (_options.IsTestApp || HasAvaloniaPayload())
            {
                if (enabled) WriteRunValue(_options.AppId, PrimaryExecutable(target), 5);
                else DeleteRunValue(_options.AppId);
                return;
            }
            var cli = Path.Combine(target, "bin", "hub-cli.exe");
            if (!File.Exists(cli))
            {
                if (enabled) WriteRunValue(_options.AppId, Path.Combine(target, "bin", "hub.exe"), 5);
                return;
            }
            var info = new ProcessStartInfo
            {
                FileName = cli,
                Arguments = "--apps \"" + Path.Combine(target, "apps") + "\" config set startup.autostart " +
                            (enabled ? "true" : "false"),
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.Combine(target, "bin")
            };
            try
            {
                using (var process = Process.Start(info))
                {
                    if (process == null) throw new InvalidOperationException("无法启动 hub-cli.exe");
                    var stdout = process.StandardOutput.ReadToEnd();
                    var stderr = process.StandardError.ReadToEnd();
                    if (!process.WaitForExit(20000))
                    {
                        try { process.Kill(); } catch { }
                        throw new SetupException(3, "设置开机自启超时。");
                    }
                    if (process.ExitCode != 0)
                    {
                        _log.Write("hub-cli 返回 " + process.ExitCode + ": " + (stderr + stdout).Trim());
                        throw new SetupException(3, "写入开机自启设置失败。");
                    }
                    _log.Write("开机自启已" + (enabled ? "启用" : "关闭") + "（settings.json 与 Run 键已同步）");
                }
            }
            catch (SetupException) { throw; }
            catch (Exception ex)
            {
                throw new SetupException(3, "设置开机自启失败: " + ex.Message);
            }
        }

        private static void WriteRunValue(string appId, string exe, int delay)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(InstallPaths.RunKey))
            {
                if (key == null) return;
                key.SetValue(appId, "\"" + exe + "\" --autostart --delay " + delay.ToString(CultureInfo.InvariantCulture));
            }
        }

        private static void DeleteRunValue(string appId)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(InstallPaths.RunKey, true))
                {
                    if (key != null && key.GetValue(appId) != null) key.DeleteValue(appId, false);
                }
            }
            catch
            {
                // Nothing to remove.
            }
        }

        // ---------------------------------------------------------------- shortcuts

        private string DesktopShortcutPath(string displayName)
        {
            return Path.Combine(InstallPaths.DesktopDirectory, displayName + ".lnk");
        }

        private string StartMenuFolder(string displayName)
        {
            return Path.Combine(InstallPaths.ProgramsDirectory, displayName);
        }

        private void CreateDesktopShortcut(string target)
        {
            var primary = PrimaryExecutable(target);
            var link = DesktopShortcutPath(_options.DisplayName);
            Shortcut.Create(link, primary, string.Empty,
                Path.GetDirectoryName(primary), primary + ",0",
                _options.DisplayName + " · 本地服务启动台");
            if (HasAvaloniaPayload())
            {
                var classic = DesktopShortcutPath(_options.DisplayName + " (经典版)");
                var classicExe = Path.Combine(target, "bin", "hub.exe");
                Shortcut.Create(classic, classicExe, string.Empty, Path.Combine(target, "bin"),
                    classicExe + ",0", _options.DisplayName + " 经典版");
            }
            _log.Write("桌面快捷方式: " + link);
        }

        private void CreateStartMenuShortcuts(string target)
        {
            var folder = StartMenuFolder(_options.DisplayName);
            Directory.CreateDirectory(folder);
            var primary = PrimaryExecutable(target);
            Shortcut.Create(Path.Combine(folder, _options.DisplayName + ".lnk"),
                primary, string.Empty, Path.GetDirectoryName(primary),
                primary + ",0", _options.DisplayName + " · 本地服务启动台");
            if (HasAvaloniaPayload())
            {
                var classicExe = Path.Combine(target, "bin", "hub.exe");
                Shortcut.Create(Path.Combine(folder, _options.DisplayName + " (经典版).lnk"),
                    classicExe, string.Empty, Path.Combine(target, "bin"),
                    classicExe + ",0", _options.DisplayName + " 经典版");
            }
            var avaloniaCli = Path.Combine(target, "cli", "launcher-hub.exe");
            if (File.Exists(avaloniaCli))
            {
                Shortcut.Create(Path.Combine(folder, _options.DisplayName + " 命令行.lnk"),
                    "cmd.exe", "/k \"\"" + avaloniaCli + "\" --help\"", Path.GetDirectoryName(avaloniaCli),
                    avaloniaCli + ",0", "Launcher Hub 命令行");
            }
            else
            {
                Shortcut.Create(Path.Combine(folder, _options.DisplayName + " 命令行.lnk"),
                    "cmd.exe", "/k \"" + Path.Combine(target, "hub-cli.cmd") + "\"", target,
                    Path.Combine(target, "bin", "hub-cli.exe") + ",0", "Launcher Hub 命令行");
            }
            Shortcut.Create(Path.Combine(folder, "卸载 " + _options.DisplayName + ".lnk"),
                Path.Combine(target, "bin", "uninstall.exe"), string.Empty, Path.Combine(target, "bin"),
                primary + ",0", "卸载 " + _options.DisplayName);
            _log.Write("开始菜单: " + folder);
        }

        private void RemoveShortcuts(string target, string displayName)
        {
            try
            {
                var desktop = DesktopShortcutPath(displayName);
                if (File.Exists(desktop)) File.Delete(desktop);
                var classic = DesktopShortcutPath(displayName + " (经典版)");
                if (File.Exists(classic)) File.Delete(classic);
            }
            catch (Exception ex)
            {
                _log.Write("删除桌面快捷方式失败: " + ex.Message);
            }
            try
            {
                var folder = StartMenuFolder(displayName);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
            catch (Exception ex)
            {
                _log.Write("删除开始菜单失败: " + ex.Message);
            }
        }

        private void GuardNotRunningFromTarget(string target)
        {
            string exe;
            try { exe = Assembly.GetEntryAssembly() != null ? Assembly.GetEntryAssembly().Location : string.Empty; }
            catch { exe = string.Empty; }
            if (exe.Length > 0 && InstallPaths.IsUnder(exe, target))
                throw new SetupException(2, "请先把安装包移到安装目录之外再运行。");
        }
    }

    /// <summary>Creates shortcuts with the Unicode IShellLinkW COM interface (locale independent).</summary>
    internal static class Shortcut
    {
        private const string ShellLinkClsid = "00021401-0000-0000-C000-000000000046";

        [ComImport]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            void Resolve(IntPtr hwnd, int fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport]
        [Guid("0000010b-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
        }

        public static void Create(string linkPath, string targetPath, string arguments, string workingDirectory,
            string iconLocation, string description)
        {
            object com = null;
            try
            {
                var type = Type.GetTypeFromCLSID(new Guid(ShellLinkClsid));
                if (type == null) throw new InvalidOperationException("系统快捷方式组件不可用");
                com = Activator.CreateInstance(type);
                if (com == null) throw new InvalidOperationException("系统快捷方式组件不可用");
                var link = (IShellLinkW)com;
                link.SetPath(targetPath);
                link.SetArguments(arguments ?? string.Empty);
                link.SetWorkingDirectory(workingDirectory ?? string.Empty);
                link.SetDescription(description ?? string.Empty);
                if (!string.IsNullOrEmpty(iconLocation))
                {
                    var iconPath = iconLocation;
                    var iconIndex = 0;
                    var comma = iconLocation.LastIndexOf(',');
                    if (comma > 0)
                    {
                        int parsed;
                        if (int.TryParse(iconLocation.Substring(comma + 1), NumberStyles.Integer,
                                CultureInfo.InvariantCulture, out parsed))
                        {
                            iconIndex = parsed;
                            iconPath = iconLocation.Substring(0, comma);
                        }
                    }
                    link.SetIconLocation(iconPath, iconIndex);
                }
                var parent = Path.GetDirectoryName(linkPath);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                ((IPersistFile)com).Save(linkPath, true);
            }
            catch (Exception ex)
            {
                throw new SetupException(3, "创建快捷方式失败: " + linkPath + " (" + ex.Message + ")");
            }
            finally
            {
                if (com != null && Marshal.IsComObject(com))
                {
                    try { Marshal.FinalReleaseComObject(com); } catch { }
                }
            }
        }
    }
}
