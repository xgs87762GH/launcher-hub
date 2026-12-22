namespace LauncherHub.Platform;

/// <summary>Opens external resources with the user's default applications.</summary>
public interface IShellService
{
    void OpenUrl(string url);

    void OpenDirectory(string path);
}
