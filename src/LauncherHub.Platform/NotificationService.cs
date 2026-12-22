namespace LauncherHub.Platform;

/// <summary>Shows a short user-visible notification without blocking the caller.</summary>
public interface INotificationService
{
    bool IsSupported { get; }

    void Show(string title, string message);
}
