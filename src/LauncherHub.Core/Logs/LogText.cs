using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace LauncherHub.Core.Logs;

public enum LogLineKind
{
    Normal,
    Muted,
    Success,
    Warn,
    Error,
}

public readonly record struct LogUrlSpan(int Start, int Length);

/// <summary>Classifies log lines for readable colouring without altering the text.</summary>
public static class LogText
{
    private static readonly Regex ErrorPattern = new(
        @"(\b\w*(?:error|exception)\b|\b(?:fatal|panic|traceback|failed|failure|unhandled)\b|exit(?:\s+code)?\s*[=:]?\s*[1-9]\d*\b|错误|失败|异常|无法|拒绝访问)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex WarnPattern = new(
        @"(\b\w*warn(?:ing)?\b|\bdeprecated\b|警告|已弃用)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex MutedPattern = new(
        @"^\s*(#|at\s|\(?file://|File\s+"")",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SuccessPattern = new(
        @"(\bok\b|\bsuccess(?:ful(?:ly)?)?\b|\bcompleted?\b|\bstarted\b|\bready\b|\blistening\b|\brunning\b|exit\s*[=:]?\s*0\b|已启动|已停止|启动成功|运行中|成功)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex UrlPattern = new(
        @"https?://[^\s""'<>]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const string TrailingPunctuation = ".,;:!?)]}>\"'";

    public static LogLineKind Classify(string? line)
    {
        if (string.IsNullOrEmpty(line)) return LogLineKind.Normal;
        if (ErrorPattern.IsMatch(line)) return LogLineKind.Error;
        if (WarnPattern.IsMatch(line)) return LogLineKind.Warn;
        if (MutedPattern.IsMatch(line)) return LogLineKind.Muted;
        return SuccessPattern.IsMatch(line) ? LogLineKind.Success : LogLineKind.Normal;
    }

    public static IReadOnlyList<LogUrlSpan> FindUrls(string? line)
    {
        List<LogUrlSpan> spans = new();
        if (string.IsNullOrEmpty(line)) return spans;
        foreach (Match match in UrlPattern.Matches(line))
        {
            int length = match.Length;
            while (length > 0 && TrailingPunctuation.Contains(line[match.Index + length - 1])) length--;
            if (length > 0) spans.Add(new LogUrlSpan(match.Index, length));
        }
        return spans;
    }
}
