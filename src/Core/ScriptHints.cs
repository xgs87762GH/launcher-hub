using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace LauncherHub.Core
{
    public class PortGuess
    {
        public int Port;
        public int Score;
        public string Evidence;

        public override string ToString()
        {
            return Port + " (score " + Score + ")  " + Evidence;
        }
    }

    /// <summary>
    /// Reads the scripts inside a launcher directory to guess the port it listens on and
    /// which group it belongs to. Everything here is a *guess* and every guess carries the
    /// matching line as evidence, so a wrong answer costs one glance instead of a hunt.
    /// </summary>
    public static class ScriptHints
    {
        private sealed class Rule
        {
            public readonly Regex Pattern;
            public readonly int Weight;

            public Rule(string pattern, int weight)
            {
                Pattern = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
                Weight = weight;
            }
        }

        // Ordered by how strongly the match implies "this is the real listen port".
        private static readonly Rule[] Rules =
        {
            new Rule(@"[-/]port[\s=:]+""?(\d{1,5})", 6),               // -Port 3080 / --port=8080
            new Rule(@"set\s+""?port""?\s*=\s*""?(\d{1,5})", 6),       // set "PORT=3080"
            new Rule(@"\[int\]\$port\s*=\s*(\d{1,5})", 5),             // [int]$Port = 3080
            new Rule(@"\bport\b\s*[:=]\s*""?(\d{1,5})", 4),            // PORT: 3080 / port = 8080
            new Rule(@"(?:localhost|127\.0\.0\.1)[:/](\d{1,5})", 3),   // http://127.0.0.1:7860
            new Rule(@"listen(?:ing)?\s+(?:on\s+)?(?:port\s+)?(\d{1,5})", 2),
            new Rule(@":(\d{4,5})\b", 1)                               // last resort
        };

        private static readonly Regex JsonPort = new Regex(@"""port""\s*:\s*(\d{1,5})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private const int MinPort = 1024;
        private const int MaxPort = 65535;
        private const int MaxFiles = 60;
        private const int MaxBytesPerFile = 400 * 1024;

        /// <summary>Scripts/config files worth scanning in one directory (top level + scripts\).</summary>
        public static List<string> CandidateFiles(string dir)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return list;

            AddByPattern(list, dir, "*.cmd");
            AddByPattern(list, dir, "*.bat");
            AddByPattern(list, dir, "*.ps1");
            AddByPattern(list, dir, "*.json");

            var scripts = Path.Combine(dir, "scripts");
            if (Directory.Exists(scripts))
            {
                AddByPattern(list, scripts, "*.ps1");
                AddByPattern(list, scripts, "*.cmd");
                AddByPattern(list, scripts, "*.bat");
            }

            return list.Take(MaxFiles).ToList();
        }

        private static void AddByPattern(List<string> list, string dir, string pattern)
        {
            string[] files;
            try { files = Directory.GetFiles(dir, pattern); }
            catch { return; }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                if (list.Count >= MaxFiles) return;
                if (list.Contains(f, StringComparer.OrdinalIgnoreCase)) continue;
                list.Add(f);
            }
        }

        /// <summary>Best guess for the port a launcher listens on, or 0 when nothing convincing turned up.</summary>
        public static int BestPort(string dir, out string evidence, out List<PortGuess> all)
        {
            evidence = null;
            all = Ports(CandidateFiles(dir));
            if (all.Count == 0) return 0;
            var top = all[0];
            evidence = top.Evidence;
            return top.Port;
        }

        public static int BestPort(string dir)
        {
            string ignoredEvidence;
            List<PortGuess> ignoredAll;
            return BestPort(dir, out ignoredEvidence, out ignoredAll);
        }

        public static List<PortGuess> Ports(IEnumerable<string> files)
        {
            var scores = new Dictionary<int, PortGuess>();

            foreach (var file in files)
            {
                string text;
                try { text = ReadText(file, MaxBytesPerFile); }
                catch { continue; }
                if (string.IsNullOrEmpty(text)) continue;

                var name = Path.GetFileName(file);
                var lines = text.Split('\n');

                // JSON config files get the strongest possible signal.
                if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var m in JsonPort.Matches(text).Cast<Match>())
                    {
                        Add(scores, m.Groups[1].Value, 8, name + ": " + Expr(LineAt(lines, m.Index)), true);
                    }
                    continue;
                }

                foreach (var rule in Rules)
                {
                    foreach (var m in rule.Pattern.Matches(text).Cast<Match>())
                    {
                        var line = LineAt(lines, m.Index);
                        if (IsCommentedOut(line)) continue;
                        Add(scores, m.Groups[1].Value, rule.Weight, name + ": " + Expr(line), false);
                    }
                }
            }

            return scores.Values
                .OrderByDescending(g => g.Score)
                .ThenByDescending(g => g.Port)
                .ToList();
        }

        private static void Add(Dictionary<int, PortGuess> scores, string digits, int weight, string evidence, bool json)
        {
            int port;
            if (!int.TryParse(digits, out port)) return;
            if (port < MinPort || port > MaxPort) return;
            if (port == 65535) return;

            PortGuess g;
            if (!scores.TryGetValue(port, out g))
            {
                g = new PortGuess { Port = port, Evidence = evidence };
                scores[port] = g;
            }
            g.Score += weight;
            // A JSON "port": N outranks any script text, so keep its evidence.
            if (json) g.Evidence = evidence;
        }

        private static string Expr(string line)
        {
            var t = (line ?? "").Trim();
            return t.Length <= 96 ? t : t.Substring(0, 96) + "…";
        }

        private static int lineOf(string text, int index)
        {
            int n = 0;
            for (int i = 0; i < index && i < text.Length; i++) if (text[i] == '\n') n++;
            return n;
        }

        private static string LineAt(string[] lines, int index)
        {
            int n = 0, at = 0;
            foreach (var l in lines)
            {
                at += l.Length + 1;
                if (at > index) return l;
                n++;
            }
            return null;
        }

        /// <summary>A port mentioned only in a comment is usually an example, not the real one.</summary>
        private static bool IsCommentedOut(string rawLine)
        {
            var line = (rawLine ?? "").Trim();
            if (line.Length == 0) return true;
            if (line.StartsWith("#")) return true;
            // "// http://host:port" but not "C:\\path" (drive letter has no second slash)
            if (line.StartsWith("//")) return true;
            if (line.StartsWith(";")) return true;
            if (line.StartsWith("REM ", StringComparison.OrdinalIgnoreCase)) return true;
            if (line.StartsWith("::")) return true;
            return false;
        }

        /// <summary>UTF-8 first, then GBK: these scripts are hand written on a Chinese Windows box.</summary>
        public static string ReadText(string path, int maxBytes)
        {
            byte[] bytes;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int len = (int)Math.Min(fs.Length, maxBytes);
                bytes = new byte[len];
                int read = 0;
                while (read < len)
                {
                    int n = fs.Read(bytes, read, len - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (read < len) Array.Resize(ref bytes, read);
            }

            try { return new UTF8Encoding(false, true).GetString(bytes); }
            catch
            {
                try { return Encoding.GetEncoding(936).GetString(bytes); }
                catch { return Encoding.ASCII.GetString(bytes); }
            }
        }

        /// <summary>Group name guessed from the project name / path, using the groups already in apps\.</summary>
        public static string GuessGroup(string name, string path)
        {
            // Only the name and the project folder — matching the whole path would tag every
            // launcher that happens to live under a folder called "AI" or "deepseek".
            var hay = ((name ?? "") + " | " + (ProjectName(path) ?? "")).ToLowerInvariant();

            if (Has(hay, "comfy", "vllm", "open-webui", "openwebui", "ollama", "llm", "deepseek", "dsh", "stable-diffusion", "sdxl", "yolo", "whisper", "frame", "抽帧", "lora"))
                return "AI 工具";
            if (Has(hay, "docker", "k8s", "kubernetes", "frigate", "virtualbox", "vbox", "vm-", "server-01", "nginx", "mysql", "redis"))
                return "虚拟机";
            if (Has(hay, "cursor", "pycharm", "intellij", "idea", "vscode", "code", "git", "terminal", "putty", "finalshell", "xshell", "sublime", "python"))
                return "开发工具";
            if (Has(hay, "camera", "record", "capture", "ffmpeg", "obs", "capcut", "剪映", "video", "media", "播放", "壁纸"))
                return "媒体";
            if (Has(hay, "download", "gopeed", "idm", "aria2", "网盘", "下载"))
                return "下载";
            if (Has(hay, "telegram", "wechat", "微信", "qq", "dingtalk", "飞书", "通讯"))
                return "通讯";
            return "未分组";
        }

        /// <summary>
        /// The folder that names the project: ...\vm-server01\launcher\start.cmd → "vm-server01".
        /// Container folders (launcher / scripts / user-scripts) are skipped upwards.
        /// </summary>
        public static string ProjectName(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
                for (int i = 0; i < 3 && !string.IsNullOrEmpty(dir); i++)
                {
                    var leaf = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.IsNullOrEmpty(leaf)) return null;
                    if (!IsContainerFolder(leaf)) return leaf;
                    dir = Path.GetDirectoryName(dir);
                }
                return null;
            }
            catch { return null; }
        }

        private static bool IsContainerFolder(string leaf)
        {
            return leaf.Equals("launcher", StringComparison.OrdinalIgnoreCase)
                   || leaf.Equals("launchers", StringComparison.OrdinalIgnoreCase)
                   || leaf.Equals("scripts", StringComparison.OrdinalIgnoreCase)
                   || leaf.Equals("user-scripts", StringComparison.OrdinalIgnoreCase)
                   || leaf.Equals("bin", StringComparison.OrdinalIgnoreCase)
                   || leaf.Equals("tools", StringComparison.OrdinalIgnoreCase);
        }

        private static bool Has(string hay, params string[] needles)
        {
            foreach (var n in needles)
                if (hay.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }
}
