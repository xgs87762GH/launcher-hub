namespace LauncherHub.Platform;

/// <summary>
/// Registers Launcher Hub to start when the user signs in. Platforms without a supported native
/// mechanism return <see cref="IsSupported"/> = false and leave <see cref="IsEnabled"/> false.
/// </summary>
public interface IAutoStartService
{
    bool IsSupported { get; }

    bool IsEnabled { get; }

    /// <summary>Updates the per-user autostart entry. Throws <see cref="NotSupportedException"/> if unsupported.</summary>
    void SetEnabled(bool enabled);
}
