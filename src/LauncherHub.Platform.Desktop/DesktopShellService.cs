using System;
using System.Diagnostics;
using System.IO;

namespace LauncherHub.Platform.Desktop;

public sealed class DesktopShellService : IShellService
{
    public void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp &&
             uri.Scheme != Uri.UriSchemeHttps &&
             uri.Scheme != Uri.UriSchemeMailto))
        {
            throw new ArgumentException("Only absolute http, https and mailto URLs can be opened.", nameof(url));
        }

        Start(uri.AbsoluteUri);
    }

    public void OpenDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A directory path is required.", nameof(path));

        string full = Path.GetFullPath(path);
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException("Directory not found: " + full);

        Start(full);
    }

    private static void Start(string target)
    {
        using Process? process = Process.Start(new ProcessStartInfo(target)
        {
            UseShellExecute = true,
        });
        if (process is null)
            throw new InvalidOperationException("The operating system could not open: " + target);
    }
}
