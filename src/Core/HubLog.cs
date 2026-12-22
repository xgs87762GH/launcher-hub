using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LauncherHub.Core
{
    /// <summary>One parsed line of the hub journal, as read back for the dashboard.</summary>
    public sealed class HubLogLine
    {
        public DateTime At;
        public string Level = "";      // info, warn, error, or "appId/command" for run records
        public string AppId = "";
        public string Command = "";
        public string Text = "";
        public bool Failed;
    }

    /// <summary>Execution journal for the hub itself (not for the managed services).</summary>
    public static class HubLog
    {
        private const long MaxBytes = 2 * 1024 * 1024;
        private const int TailBytes = 256 * 1024;
        private static readonly object Gate = new object();

        public static string DirectoryPath
        {
            get
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LauncherHub");
                if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string FilePath { get { return Path.Combine(DirectoryPath, "hub.log"); } }

        public static void Info(string message)
        {
            Written(DateTime.Now.ToString("HH:mm:ss") + " [info]  " + message);
        }

        public static void Warn(string message)
        {
            Written(DateTime.Now.ToString("HH:mm:ss") + " [warn]  " + message);
        }

        public static void Error(string message)
        {
            Written(DateTime.Now.ToString("HH:mm:ss") + " [error] " + message);
        }

        public static void WriteRun(RunResult r)
        {
            if (r == null) return;
            var sb = new StringBuilder();
            sb.AppendLine(string.Format("{0} [{1}/{2}] {3} exit={4} {5}ms{6}",
                DateTime.Now.ToString("HH:mm:ss"),
                r.AppId ?? "?", r.CommandKey ?? "?",
                r.Started ? (r.TimedOut ? "TIMEOUT" : (r.ExitCode == 0 ? "ok" : "fail")) : "not-started",
                r.ExitCode, (int)r.DurationMs, r.Error != null ? " error=" + r.Error : ""));
            sb.AppendLine("           cwd: " + r.WorkingDirectory);
            sb.AppendLine("           cmd: " + r.CommandText);
            if (r.ExitCode != 0 && !string.IsNullOrEmpty(r.StdErr))
            {
                var tail = TailLines(r.StdErr, 15);
                foreach (var line in tail) sb.AppendLine("           err| " + line);
            }
            Written(sb.ToString().TrimEnd());
        }

        private static string[] TailLines(string text, int n)
        {
            if (string.IsNullOrEmpty(text)) return new string[0];
            var lines = text.Replace("\r\n", "\n").Split('\n');
            int start = Math.Max(0, lines.Length - n);
            var result = new string[lines.Length - start];
            Array.Copy(lines, start, result, 0, result.Length);
            return result;
        }

        /// <summary>
        /// Reads the last <paramref name="maxBytes"/> of a log without loading the whole file.
        /// A tail that starts mid-line drops that fragment; null means unreadable.
        /// </summary>
        public static string TailText(string path, int maxBytes)
        {
            if (string.IsNullOrEmpty(path) || maxBytes <= 0) return null;
            try
            {
                if (!File.Exists(path)) return null;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long length = stream.Length;
                    int take = (int)Math.Min(length, maxBytes);
                    stream.Seek(-take, SeekOrigin.End);
                    var buffer = new byte[take];
                    int read = stream.Read(buffer, 0, take);
                    var text = Encoding.UTF8.GetString(buffer, 0, read);
                    // A tail read usually starts in the middle of a line; drop that fragment
                    // unless the read covered the whole file.
                    if (take < length)
                    {
                        int newline = text.IndexOf('\n');
                        if (newline >= 0) text = text.Substring(newline + 1);
                    }
                    return text;
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Reads the newest journal lines without loading the whole file. Only the tail is
        /// parsed, so a 2 MB journal costs one bounded read.
        /// </summary>
        public static List<HubLogLine> Recent(int maxLines)
        {
            var result = new List<HubLogLine>();
            if (maxLines <= 0) return result;
            try
            {
                var text = TailText(FilePath, TailBytes);
                if (text != null) result = Parse(text, DateTime.Now);
            }
            catch
            {
                // Reading the journal must never break the UI.
            }
            if (result.Count > maxLines)
                result = result.GetRange(result.Count - maxLines, maxLines);
            return result;
        }

        /// <summary>Parses journal text into records, oldest first. Pure: no file access.</summary>
        public static List<HubLogLine> Parse(string text, DateTime now)
        {
            var result = new List<HubLogLine>();
            if (string.IsNullOrEmpty(text)) return result;

            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            foreach (var raw in lines)
            {
                // "HH:mm:ss [level]  message"
                if (raw.Length < 12 || raw[2] != ':' || raw[5] != ':' || raw[8] != ' ' || raw[9] != '[')
                    continue;
                int close = raw.IndexOf(']', 10);
                if (close < 0) continue;

                int hour, minute, second;
                if (!int.TryParse(raw.Substring(0, 2), out hour) ||
                    !int.TryParse(raw.Substring(3, 2), out minute) ||
                    !int.TryParse(raw.Substring(6, 2), out second))
                    continue;

                var line = new HubLogLine();
                line.Level = raw.Substring(10, close - 10).Trim();
                line.Text = raw.Substring(close + 1).Trim();

                if (line.Level.Contains("/"))
                {
                    int slash = line.Level.IndexOf('/');
                    line.AppId = line.Level.Substring(0, slash).Trim();
                    line.Command = line.Level.Substring(slash + 1).Trim();
                }
                line.Failed = line.Text.StartsWith("fail", StringComparison.OrdinalIgnoreCase) ||
                              line.Text.StartsWith("TIMEOUT", StringComparison.Ordinal) ||
                              line.Text.StartsWith("not-started", StringComparison.Ordinal) ||
                              line.Text.IndexOf(" error=", StringComparison.Ordinal) >= 0;

                try { line.At = new DateTime(now.Year, now.Month, now.Day, hour, minute, second); }
                catch { continue; }
                // The journal has no date. A clock just after midnight still holds lines from
                // "yesterday"; anything in the future belongs to the previous day.
                if (line.At > now.AddMinutes(2)) line.At = line.At.AddDays(-1);
                result.Add(line);
            }
            return result;
        }

        private static void Written(string line)
        {
            try
            {
                // GUI, daemon and CLI may log from different threads in one process. The OS
                // still arbitrates across processes; this only keeps rotation+append coherent.
                lock (Gate)
                {
                    var path = FilePath;
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        var bak = path + ".1";
                        if (File.Exists(bak)) File.Delete(bak);
                        File.Move(path, bak);
                    }
                    File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(true));
                }
            }
            catch
            {
                // Logging must never break the caller.
            }
        }
    }
}
