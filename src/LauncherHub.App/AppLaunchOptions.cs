using System;
using System.Globalization;

namespace LauncherHub.App;

/// <summary>
/// Command line switches understood by the desktop app. Parameters that do not affect UI startup
/// (for example <c>--page</c>) are kept in <see cref="AppComposition"/>.
/// </summary>
public sealed record AppLaunchOptions(bool AutoStart, int DelaySeconds, bool NoUpdate)
{
    public static AppLaunchOptions Parse(string[] args)
    {
        bool autoStart = false;
        bool noUpdate = false;
        int delay = 0;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals("--autostart", StringComparison.OrdinalIgnoreCase))
            {
                autoStart = true;
            }
            else if (arg.Equals("--no-update", StringComparison.OrdinalIgnoreCase))
            {
                noUpdate = true;
            }
            else if (arg.Equals("--delay", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length &&
                     int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds))
            {
                delay = Math.Clamp(seconds, 0, 120);
                i++;
            }
        }
        return new AppLaunchOptions(autoStart, delay, noUpdate);
    }

    public static AppLaunchOptions Current => Parse(Environment.GetCommandLineArgs());
}
