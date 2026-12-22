// Log viewer regression: exercises LogTailer rotation/append semantics and the pure
// log-line classification used by the detail pane. Build and run with tests\log.ps1.
using System;
using System.IO;
using LauncherHub.App;
using LauncherHub.Core;

namespace LauncherHub.UiProbe
{
    internal static class ProbeProgram
    {
        private static int _passed;
        private static int _failed;

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                _passed++;
                Console.WriteLine("PASS  " + name);
            }
            else
            {
                _failed++;
                Console.WriteLine("FAIL  " + name + (string.IsNullOrEmpty(detail) ? "" : "  (" + detail + ")"));
            }
        }

        private static int Main()
        {
            Console.WriteLine("log probe");
            var dir = Path.Combine(Path.GetTempPath(), "lh-log-probe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var path = Path.Combine(dir, "web.log");
                File.WriteAllText(path, "line1\nline2\n");
                var tailer = new LogTailer(path);
                var initial = tailer.Tail(10);
                Check("tail reads existing lines",
                    initial.Count == 2 && initial[0] == "line1" && initial[1] == "line2",
                    "count=" + initial.Count);

                File.AppendAllText(path, "line3\n");
                var appended = tailer.ReadNew(10);
                Check("append is incremental",
                    appended.Count == 1 && appended[0] == "line3" && !tailer.LastReadReset,
                    "count=" + appended.Count + " reset=" + tailer.LastReadReset);

                // Same path, new larger file: the old offset is smaller than the new length,
                // so only the file identity can reveal the replacement.
                File.Move(path, path + ".prev");
                string filler = "filler line\n";
                for (int i = 0; i < 200; i++) filler += "filler " + i + "\n";
                File.WriteAllText(path, "new-token-url\n" + filler);
                var rotated = tailer.ReadNew(5);
                Check("replaced larger file resets to the head",
                    tailer.LastReadReset && rotated.Count > 200 && rotated[0] == "new-token-url",
                    "count=" + rotated.Count + " reset=" + tailer.LastReadReset + " first=" + (rotated.Count > 0 ? rotated[0] : "<none>"));

                File.AppendAllText(path, "after\n");
                var after = tailer.ReadNew(10);
                Check("append after rotation stays incremental",
                    !tailer.LastReadReset && after.Count == 1 && after[0] == "after",
                    "count=" + after.Count + " reset=" + tailer.LastReadReset);

                File.WriteAllText(path, "shorter\n");
                var truncated = tailer.ReadNew(10);
                Check("truncation resets",
                    tailer.LastReadReset && truncated.Count > 0 && truncated[0] == "shorter",
                    "count=" + truncated.Count + " reset=" + tailer.LastReadReset);

                var logdir = Path.Combine(dir, "logs");
                Directory.CreateDirectory(logdir);
                string error;
                var none = LogTailer.Resolve(logdir, dir, out error);
                Check("empty log directory reports no path",
                    none == null && !string.IsNullOrEmpty(error), "error=" + error);
                var web = Path.Combine(logdir, "web.log");
                File.WriteAllText(web, "x\n");
                var resolved = LogTailer.Resolve(logdir, dir, out error);
                Check("new log in a directory resolves after creation",
                    string.Equals(resolved, web, StringComparison.OrdinalIgnoreCase), "resolved=" + resolved);

                Check("error line classified",
                    LogText.Classify("2026-01-01 ERROR failed to bind") == LogLineKind.Error);
                Check("warning line classified",
                    LogText.Classify("(node:1) ExperimentalWarning: experiment") == LogLineKind.Warn);
                Check("success line classified",
                    LogText.Classify("[web/start] ok exit=0 20ms") == LogLineKind.Success);
                Check("comment line muted",
                    LogText.Classify("# dsh web start 2026-01-01") == LogLineKind.Muted);
                Check("stack frame muted",
                    LogText.Classify("    at startInspector (x.js:1)") == LogLineKind.Muted);
                Check("plain line normal",
                    LogText.Classify("dsh web: http://127.0.0.1:3080/?token=abc") == LogLineKind.Normal);

                const string line = "dsh web: http://127.0.0.1:3080/?token=abc, done";
                var urls = LogText.FindUrls(line);
                bool urlOk = urls.Count == 1 && urls[0].Start == 9 &&
                    line.Substring(urls[0].Start, urls[0].Length) == "http://127.0.0.1:3080/?token=abc";
                Check("url span excludes trailing punctuation", urlOk,
                    urls.Count > 0 ? line.Substring(urls[0].Start, urls[0].Length) : "none");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }

            Console.WriteLine("RESULT " + (_failed == 0 ? "ok" : "failed") + " (" + _passed + " passed, " + _failed + " failed)");
            return _failed == 0 ? 0 : 1;
        }
    }
}
