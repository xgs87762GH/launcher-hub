using LauncherHub.Core.Logs;

namespace LauncherHub.App.ViewModels;

public sealed class LogLineViewModel
{
    public LogLineViewModel(string text, LogLineKind kind)
    {
        Text = text;
        Kind = kind;
    }

    public string Text { get; }

    public LogLineKind Kind { get; }

    public bool IsError => Kind == LogLineKind.Error;

    public bool IsWarn => Kind == LogLineKind.Warn;

    public bool IsSuccess => Kind == LogLineKind.Success;

    public bool IsMuted => Kind == LogLineKind.Muted;
}
