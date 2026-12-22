using System.Runtime.InteropServices;

namespace LauncherHub.Platform.Desktop;

public sealed class DesktopPlatformInfo : IPlatformInfo
{
    public string OperatingSystem
    {
        get
        {
            if (IsWindows) return "Windows";
            if (IsMacOS) return "macOS";
            if (IsLinux) return "Linux";
            return RuntimeInformation.OSDescription;
        }
    }

    public bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    public bool IsMacOS => RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

    public bool IsLinux => RuntimeInformation.IsOSPlatform(OSPlatform.Linux);

    public bool SupportsNativeAutoStart => IsWindows || IsMacOS || IsLinux;
}
