using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LauncherHub.Core.Manifests;
using Microsoft.Win32.SafeHandles;

namespace LauncherHub.Core.Logs;

/// <summary>
/// Incrementally follows one log file without holding it open, so rotated or recreated files are
/// picked up the next time it is polled. Bounded pending text and read sizes keep a runaway
/// single-line log from exhausting memory.
/// </summary>
public sealed class LogTailer
{
    private const int MaxReadBytes = 512 * 1024;
    private const int MaxTailBytes = 1024 * 1024;
    private const int MaxPendingChars = 64 * 1024;

    private long _offset;
    private string _pending = string.Empty;
    private string _fingerprint = string.Empty;
    private bool _initialized;

    public LogTailer(string path)
    {
        FilePath = path;
    }

    public string FilePath { get; }

    /// <summary>True when the last read had to restart because the file was truncated or replaced.</summary>
    public bool LastReadReset { get; private set; }

    /// <summary>Resolves a manifest's log path. Directories pick the newest log file.</summary>
    public static string? Resolve(string? spec, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        string expanded;
        try
        {
            expanded = Environment.ExpandEnvironmentVariables(spec.Trim().Trim('"'));
        }
        catch (ArgumentException)
        {
            expanded = spec.Trim().Trim('"');
        }
        string full;
        try
        {
            full = Path.IsPathRooted(expanded)
                ? Path.GetFullPath(expanded)
                : Path.GetFullPath(Path.Combine(baseDirectory, expanded));
        }
        catch (Exception)
        {
            return null;
        }

        if (File.Exists(full)) return full;
        if (!Directory.Exists(full)) return null;

        foreach (string pattern in new[] { "*.log", "*.txt" })
        {
            string? newest = null;
            DateTime newestTime = DateTime.MinValue;
            try
            {
                foreach (string candidate in Directory.EnumerateFiles(full, pattern, SearchOption.TopDirectoryOnly))
                {
                    DateTime written = File.GetLastWriteTimeUtc(candidate);
                    if (newest == null || written > newestTime)
                    {
                        newest = candidate;
                        newestTime = written;
                    }
                }
            }
            catch (Exception)
            {
                continue;
            }
            if (newest != null) return newest;
        }
        return null;
    }

    public static LogTailer? For(AppManifest app)
    {
        string? path = Resolve(app.Run.Log, app.EffectiveDirectory);
        return path == null ? null : new LogTailer(path);
    }

    /// <summary>Returns the whole tail on a fresh tailer, or only newly appended lines after that.</summary>
    public List<string> ReadNew(int maxLines = 200)
    {
        LastReadReset = false;
        List<string> lines = new();
        if (maxLines < 1 || !File.Exists(FilePath)) return lines;

        try
        {
            using FileStream stream = new(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            string fingerprint = Fingerprint(stream);
            bool reset = !_initialized || length < _offset ||
                         (!string.IsNullOrEmpty(_fingerprint) && !string.Equals(_fingerprint, fingerprint, StringComparison.Ordinal));

            if (reset)
            {
                _offset = Math.Max(0, length - MaxReadBytes);
                _pending = string.Empty;
                LastReadReset = _initialized;
                _initialized = true;
            }
            if (_offset >= length)
            {
                _fingerprint = fingerprint;
                return lines;
            }

            stream.Seek(_offset, SeekOrigin.Begin);
            int want = (int)Math.Min(MaxReadBytes, length - _offset);
            byte[] buffer = new byte[want];
            int read = stream.Read(buffer, 0, want);
            _offset += read;
            _fingerprint = fingerprint;

            string chunk = Encoding.UTF8.GetString(buffer, 0, read);
            string combined = _pending + chunk;
            _pending = string.Empty;
            int lastBreak = combined.LastIndexOf('\n');
            if (lastBreak < 0)
            {
                if (combined.Length > MaxPendingChars)
                    combined = combined.Substring(combined.Length - MaxPendingChars);
                _pending = combined;
                return lines;
            }

            string complete = combined.Substring(0, lastBreak + 1);
            string rest = combined.Substring(lastBreak + 1);
            if (rest.Length > 0) _pending = rest.Length > MaxPendingChars ? rest.Substring(rest.Length - MaxPendingChars) : rest;

            complete = complete.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] parts = complete.Split('\n');
            int count = parts.Length;
            while (count > 0 && parts[count - 1].Length == 0) count--;

            int start = reset ? Math.Max(0, count - maxLines) : Math.Max(0, count - maxLines);
            for (int i = start; i < count; i++) lines.Add(parts[i]);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return lines;
    }

    /// <summary>Reads the last <paramref name="lines"/> lines and positions the tailer at EOF.</summary>
    public List<string> Tail(int lines = 100)
    {
        LastReadReset = false;
        List<string> result = new();
        if (lines < 1 || !File.Exists(FilePath)) return result;

        try
        {
            using FileStream stream = new(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            int take = (int)Math.Min(MaxTailBytes, length);
            stream.Seek(length - take, SeekOrigin.Begin);
            byte[] buffer = new byte[take];
            int read = 0;
            while (read < take)
            {
                int n = stream.Read(buffer, read, take - read);
                if (n <= 0) break;
                read += n;
            }

            _offset = length;
            _pending = string.Empty;
            _fingerprint = Fingerprint(stream, resetPosition: true);
            _initialized = true;

            if (read <= 0) return result;
            string text = Encoding.UTF8.GetString(buffer, 0, read).Replace("\r\n", "\n").Replace('\r', '\n');
            if (take < length)
            {
                int firstBreak = text.IndexOf('\n');
                text = firstBreak >= 0 ? text.Substring(firstBreak + 1) : string.Empty;
            }
            string[] parts = text.Split('\n');
            int count = parts.Length;
            while (count > 0 && parts[count - 1].Length == 0) count--;
            int start = Math.Max(0, count - lines);
            for (int i = start; i < count; i++) result.Add(parts[i]);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        return result;
    }

    private static string Fingerprint(FileStream stream, bool resetPosition = false)
    {
        long position = stream.Position;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (GetFileInformationByHandle(stream.SafeFileHandle, out ByHandleFileInformation info))
                    return info.VolumeSerialNumber.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) + ":" +
                           info.FileIndexHigh.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) + ":" +
                           info.FileIndexLow.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);
            }
            stream.Seek(0, SeekOrigin.Begin);
            byte[] header = new byte[256];
            int read = 0;
            while (read < header.Length)
            {
                int n = stream.Read(header, read, header.Length - read);
                if (n <= 0) break;
                read += n;
            }
            return Convert.ToHexString(SHA256.HashData(header.AsSpan(0, read)));
        }
        finally
        {
            if (!resetPosition && stream.CanSeek) stream.Seek(position, SeekOrigin.Begin);
        }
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

    [DllImport("Kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle fileHandle, out ByHandleFileInformation info);
}
