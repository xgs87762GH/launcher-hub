using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace LauncherHub.Core.IO;

/// <summary>
/// Small, dependency-free application log. Writes are serialized, never throw into callers and
/// rotate a single backup file so a long-running desktop process cannot grow the log forever.
/// </summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static string? _path;
    private static long _maxBytes = 1_048_576;

    public static string? CurrentFilePath
    {
        get
        {
            lock (Gate)
            {
                return _path;
            }
        }
    }

    public static void Initialize(string? directory, string fileName = "launcher.log", long maxBytes = 1_048_576)
    {
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(fileName))
        {
            Reset();
            return;
        }

        lock (Gate)
        {
            try
            {
                string fullDirectory = Path.GetFullPath(directory);
                Directory.CreateDirectory(fullDirectory);
                _path = Path.Combine(fullDirectory, fileName);
                _maxBytes = Math.Max(4096, maxBytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _path = null;
            }
        }
    }

    public static void Reset()
    {
        lock (Gate)
        {
            _path = null;
        }
    }

    public static void Info(string message) => Write("INFO", message, null);

    public static void Warn(string message) => Write("WARN", message, null);

    public static void Error(string message, Exception? exception = null) => Write("ERROR", message, exception);

    private static void Write(string level, string message, Exception? exception)
    {
        lock (Gate)
        {
            string? path = _path;
            if (path is null) return;
            try
            {
                FileInfo info = new(path);
                if (info.Exists && info.Length >= _maxBytes) Rotate(path);

                StringBuilder line = new(160);
                line.Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture));
                line.Append(" [").Append(level).Append("] ").Append(message);
                if (exception is not null)
                    line.Append(" :: ").Append(exception.GetType().Name).Append(": ").Append(exception.Message);
                line.AppendLine();
                File.AppendAllText(path, line.ToString(), Utf8NoBom);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // Logging must never mask or replace the real application error.
            }
        }
    }

    private static void Rotate(string path)
    {
        try
        {
            File.Move(path, path + ".1", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
