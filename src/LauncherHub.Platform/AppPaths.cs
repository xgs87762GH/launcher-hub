namespace LauncherHub.Platform;

/// <summary>
/// Well-known Launcher Hub directories for the current user. Implementations must return absolute
/// paths; callers treat them as opaque locations and never construct platform-specific strings.
/// </summary>
public interface IAppPaths
{
    string DataDirectory { get; }

    string AppsDirectory { get; }

    string StateDirectory { get; }

    string LogsDirectory { get; }

    string EnsureDirectory(string path);
}
