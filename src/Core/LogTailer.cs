using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LauncherHub.Core
{
    /// <summary>
    /// Incremental log reader. Never rewrites the file, never holds it exclusively,
    /// and recovers automatically when the writer rotates or truncates it.
    /// </summary>
    public class LogTailer
    {
        private long _offset;
        private string _pending = string.Empty;
        private FileIdentity _identity;
        private bool _hasIdentity;

        // A process that prints a progress bar without newlines can otherwise grow _pending
        // without bound. 64K is far more than one display line needs; the tail is what matters.
        private const int MaxPendingChars = 64 * 1024;

        // Reading at most 512K per poll keeps a burst from blocking the UI thread for a
        // multi-megabyte allocation. The next poll continues from the same offset.
        private const int MaxReadBytes = 512 * 1024;

        public string FilePath { get; private set; }

        /// <summary>True when the last ReadNew() detected a replaced or truncated file.</summary>
        public bool LastReadReset { get; private set; }

        private static readonly Encoding Utf8Lenient = new UTF8Encoding(false, false);
        private static readonly Encoding Gbk = CreateGbk();

        private static Encoding CreateGbk()
        {
            try { return Encoding.GetEncoding(936); }
            catch { return Encoding.UTF8; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleFileInformation
        {
            public uint FileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation info);

        private struct FileIdentity
        {
            public uint Volume;
            public uint IndexHigh;
            public uint IndexLow;

            public bool SameAs(FileIdentity other)
            {
                return Volume == other.Volume && IndexHigh == other.IndexHigh && IndexLow == other.IndexLow;
            }
        }

        /// <summary>
        /// Logs come from launchers that write UTF-8 (our scripts) and from tools that
        /// write the console codepage (node/python on a Chinese Windows). Decode as UTF-8,
        /// and only if that produces replacement characters switch to GBK.
        /// </summary>
        private static string Decode(byte[] buffer, int count)
        {
            var text = Utf8Lenient.GetString(buffer, 0, count);
            int bad = 0;
            for (int i = 0; i < text.Length; i++) if (text[i] == '\uFFFD') bad++;
            if (bad == 0 || bad * 200 < count) return text;
            try { return Gbk.GetString(buffer, 0, count); }
            catch { return text; }
        }

        public LogTailer(string path)
        {
            FilePath = path;
        }

        public static LogTailer For(AppManifest app)
        {
            if (app == null || string.IsNullOrEmpty(app.Run.Log)) return null;
            string error;
            var path = Resolve(app.Run.Log, app.EffectiveDirectory, out error);
            return path == null ? null : new LogTailer(path);
        }

        /// <summary>Accepts a file or a directory (newest *.log wins).</summary>
        public static string Resolve(string spec, string baseDir, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(spec)) return null;

            spec = Environment.ExpandEnvironmentVariables(spec.Trim());
            string full = Path.IsPathRooted(spec)
                ? spec
                : (string.IsNullOrEmpty(baseDir) ? spec : Path.Combine(baseDir, spec));
            try { full = Path.GetFullPath(full); }
            catch (Exception ex) { error = "路径非法: " + ex.Message; return null; }

            if (Directory.Exists(full))
            {
                string[] candidates;
                try { candidates = Directory.GetFiles(full, "*.log"); }
                catch (Exception ex) { error = "无法读取日志目录: " + ex.Message; return null; }

                if (candidates.Length == 0)
                {
                    try { candidates = Directory.GetFiles(full, "*.txt"); }
                    catch { candidates = new string[0]; }
                }
                if (candidates.Length == 0)
                {
                    error = "日志目录里没有 .log 文件: " + full;
                    return null;
                }
                return candidates.OrderByDescending(f => File.GetLastWriteTimeUtc(f)).First();
            }

            if (File.Exists(full)) return full;

            error = "日志不存在: " + full;
            return null;
        }

        /// <summary>
        /// A run that restarts a service can move the old log aside and create a new file at
        /// the same path. Length alone misses that when the new file is already larger than
        /// the old offset, so compare the NTFS file identity as well.
        /// </summary>
        private bool UpdateIdentity(FileStream fs)
        {
            FileIdentity current;
            if (!TryGetIdentity(fs, out current)) return false;
            bool replaced = _hasIdentity && !current.SameAs(_identity);
            _identity = current;
            _hasIdentity = true;
            return replaced;
        }

        private bool TryGetIdentity(FileStream fs, out FileIdentity identity)
        {
            identity = new FileIdentity();
            try
            {
                ByHandleFileInformation info;
                if (GetFileInformationByHandle(fs.SafeFileHandle, out info))
                {
                    identity = new FileIdentity
                    {
                        Volume = info.VolumeSerialNumber,
                        IndexHigh = info.FileIndexHigh,
                        IndexLow = info.FileIndexLow
                    };
                    return true;
                }
            }
            catch
            {
                // fall through to the timestamp fingerprint
            }

            try
            {
                long ticks = File.GetCreationTimeUtc(FilePath).Ticks;
                identity = new FileIdentity
                {
                    Volume = 0,
                    IndexHigh = (uint)(ticks >> 32),
                    IndexLow = (uint)(ticks & 0xffffffff)
                };
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Lines appended since the previous call (at most maxLines, oldest->newest).</summary>
        public List<string> ReadNew(int maxLines)
        {
            LastReadReset = false;
            var result = new List<string>();
            if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath)) return result;
            if (maxLines <= 0) maxLines = 200;

            string chunk = null;
            try
            {
                using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    bool replaced = UpdateIdentity(fs);
                    if (replaced || _offset > fs.Length)
                    {
                        // rotated or truncated: start over
                        _offset = 0;
                        _pending = string.Empty;
                        LastReadReset = true;
                        // For a huge freshly-created file, keep the view on the live tail
                        // instead of slowly catching up from the first byte.
                        if (fs.Length > MaxReadBytes) _offset = fs.Length - MaxReadBytes;
                    }
                    if (_offset == fs.Length) return result;

                    fs.Seek(_offset, SeekOrigin.Begin);
                    long remaining = fs.Length - _offset;
                    if (remaining > MaxReadBytes) remaining = MaxReadBytes; // never swallow a huge burst
                    var buffer = new byte[remaining];
                    int read = 0;
                    while (read < buffer.Length)
                    {
                        int n = fs.Read(buffer, read, buffer.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    _offset = fs.Position;
                    chunk = Decode(buffer, read);
                }
            }
            catch
            {
                return result;
            }

            var text = _pending + chunk;
            if (text.EndsWith("\n", StringComparison.Ordinal))
            {
                _pending = string.Empty;
                // Drop the terminating newline, otherwise Split emits a phantom empty line.
                text = text.Substring(0, text.Length - 1);
            }
            else
            {
                int lastBreak = text.LastIndexOf('\n');
                if (lastBreak < 0)
                {
                    _pending = text.Length > MaxPendingChars
                        ? text.Substring(text.Length - MaxPendingChars)
                        : text;
                    return result;
                }
                _pending = text.Substring(lastBreak + 1);
                if (_pending.Length > MaxPendingChars)
                    _pending = _pending.Substring(_pending.Length - MaxPendingChars);
                text = text.Substring(0, lastBreak);
            }
            if (text.Length == 0) return result;

            var lines = text.Replace("\r\n", "\n").Split('\n');
            // A freshly rotated file is usually small and its first lines carry startup
            // information (for example the local web address and token). Show all of it
            // instead of dropping the head to maxLines.
            int start = LastReadReset ? 0 : Math.Max(0, lines.Length - maxLines);
            for (int i = start; i < lines.Length; i++)
                result.Add(lines[i].TrimEnd('\r'));
            return result;
        }

        /// <summary>Last N lines without disturbing the incremental offset.</summary>
        public List<string> Tail(int lines)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath)) return result;
            if (lines <= 0) lines = 100;

            try
            {
                using (var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    UpdateIdentity(fs);
                    long take = Math.Min(fs.Length, 1024 * 1024);
                    fs.Seek(-take, SeekOrigin.End);
                    var buffer = new byte[take];
                    int read = 0;
                    while (read < buffer.Length)
                    {
                        int n = fs.Read(buffer, read, buffer.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    var text = Decode(buffer, read).Replace("\r\n", "\n");
                    var arr = text.Split('\n');
                    int start = Math.Max(0, arr.Length - lines - (take < fs.Length ? 1 : 0));
                    for (int i = start; i < arr.Length; i++)
                    {
                        if (i == arr.Length - 1 && arr[i].Length == 0) continue;
                        result.Add(arr[i]);
                    }
                    // Tail is what the GUI calls before the first ReadNew. Without moving the
                    // cursor, that first incremental read would append the whole file again.
                    _offset = fs.Position;
                    _pending = string.Empty;
                }
            }
            catch
            {
                // ignore
            }
            return result;
        }
    }
}
