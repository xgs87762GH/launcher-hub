namespace LauncherHub.Platform;

/// <summary>
/// Describes an installed layout whose app and cli directories can be replaced after the App exits.
/// All paths are absolute except the executable relative paths, which use forward slashes.
/// </summary>
public sealed record SelfUpdateLaunchRequest(
    string Version,
    string InstallRoot,
    string StagingDirectory,
    string AppExecutableRelativePath,
    string CliExecutableRelativePath,
    string LogPath);

/// <summary>Starts an external helper that swaps the installed directories and restarts the App.</summary>
public interface ISelfUpdateLauncher
{
    bool IsSupported { get; }

    void Start(SelfUpdateLaunchRequest request);
}
