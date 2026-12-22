namespace LauncherHub.Platform;

/// <summary>Identifies the host operating system and the capabilities the UI may expose.</summary>
public interface IPlatformInfo
{
    string OperatingSystem { get; }

    bool IsWindows { get; }

    bool IsMacOS { get; }

    bool IsLinux { get; }

    bool SupportsNativeAutoStart { get; }
}
