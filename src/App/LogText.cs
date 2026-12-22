using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace LauncherHub.App
{
    internal enum LogLineKind
    {
        Normal,
        Muted,
        Success,
        Warn,
        Error
    }

    internal struct LogUrlSpan
    {
        public int Start;
        public int Length;
    }

    /// <summary>
    /// Presentation-only classification and URL extraction for the live log card.
    /// Keeping this pure makes the rules testable without creating a window.
    /// </summary>
    internal static class LogText
    {
        private static readonly Regex ErrorPattern = new Regex(
            @"(?i)(\b\w*(?:error|exception)\b|\b(?:fatal|panic|traceback|failed|failure|unhandled)\b|exit(?:\s+code)?\s*[=:]?\s*[1-9]\d*\b|错误|失败|异常|无法|拒绝访问)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex WarnPattern = new Regex(
            @"(?i)(\b\w*warn(?:ing)?\b|\bdeprecated\b|警告|已弃用)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex SuccessPattern = new Regex(
            @"(?i)(\bok\b|\bsuccess(?:ful(?:ly)?)?\b|\bsucceeded\b|\bcompleted\b|\bstarted\b|\bready\b|\blistening\b|\brunning\b|exit(?:\s+code)?\s*[=:]?\s*0\b|已启动|已停止|已恢复运行|启动成功|停止成功|成功|运行中)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex UrlPattern = new Regex(
            @"https?://[^\s""'<>]+",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private const string TrailingPunctuation = ".,;:!?)]}>\"'";

        public static LogLineKind Classify(string line)
        {
            if (string.IsNullOrEmpty(line)) return LogLineKind.Normal;
            var text = line.TrimEnd('\r');
            var trimmed = text.TrimStart();

            if (ErrorPattern.IsMatch(text)) return LogLineKind.Error;
            if (WarnPattern.IsMatch(text)) return LogLineKind.Warn;
            if (trimmed.StartsWith("#", StringComparison.Ordinal)) return LogLineKind.Muted;
            if (trimmed.StartsWith("at ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("(file://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("File \"", StringComparison.OrdinalIgnoreCase))
                return LogLineKind.Muted;
            if (SuccessPattern.IsMatch(text)) return LogLineKind.Success;
            return LogLineKind.Normal;
        }

        public static List<LogUrlSpan> FindUrls(string line)
        {
            var spans = new List<LogUrlSpan>();
            if (string.IsNullOrEmpty(line)) return spans;
            foreach (Match match in UrlPattern.Matches(line))
            {
                int end = match.Length;
                while (end > 0 && TrailingPunctuation.IndexOf(match.Value[end - 1]) >= 0) end--;
                if (end <= 8) continue;
                spans.Add(new LogUrlSpan { Start = match.Index, Length = end });
            }
            return spans;
        }
    }
}
