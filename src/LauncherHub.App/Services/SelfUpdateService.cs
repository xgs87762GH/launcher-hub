using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LauncherHub.Core.Updates;
using LauncherHub.Platform;

namespace LauncherHub.App.Services;

/// <summary>Whether this process runs from a replaceable installed layout.</summary>
public sealed record SelfUpdateSupport(bool Supported, string Reason, SelfUpdateInstallLayout? Layout);

/// <summary>
/// Coordinates downloading a verified update package and starting the platform helper that
/// swaps the installed directories after the App exits.
/// </summary>
public sealed class SelfUpdateService : IDisposable
{
    private const string UpdateDirectoryName = ".launcher-hub-update";
    private const string StagingDirectoryName = "staging";
    private readonly ISelfUpdateLauncher _launcher;
    private readonly IUpdatePackageDownloader _downloader;
    private readonly string _logDirectory;
    private readonly string _baseDirectory;
    private readonly string _runtimeIdentifier;

    public SelfUpdateService(
        ISelfUpdateLauncher launcher,
        string logDirectory,
        string? baseDirectory = null,
        string? runtimeIdentifier = null,
        IUpdatePackageDownloader? downloader = null)
    {
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _logDirectory = logDirectory ?? throw new ArgumentNullException(nameof(logDirectory));
        _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        _runtimeIdentifier = string.IsNullOrWhiteSpace(runtimeIdentifier)
            ? SelfUpdatePlatform.DetectRuntimeIdentifier()
            : runtimeIdentifier;
        _downloader = downloader ?? new SelfUpdateDownloader();
    }

    public string RuntimeIdentifier => _runtimeIdentifier;

    public SelfUpdateSupport CheckSupport()
    {
        if (!_launcher.IsSupported)
            return new SelfUpdateSupport(false, "当前平台暂不支持自动更新，请使用发布包手动覆盖安装。", null);
        SelfUpdateInstallLayout? layout = SelfUpdateInstallLayoutDetector.Detect(_baseDirectory, _runtimeIdentifier);
        if (layout is null)
            return new SelfUpdateSupport(false, "当前运行方式不支持自动替换安装目录；请使用发布包覆盖安装。", null);
        return new SelfUpdateSupport(
            true,
            "将下载适用于当前平台的更新包，校验 SHA-256 后替换 app 与 cli 目录并自动重启。",
            layout);
    }

    /// <summary>Cleans update helpers, staging directories and old backups left by previous attempts.</summary>
    public void CleanupStale(DateTime cutoffUtc)
    {
        SelfUpdateSupport support = CheckSupport();
        if (!support.Supported || support.Layout is null) return;
        string root = support.Layout.RootDirectory;
        string updateRoot = Path.Combine(root, UpdateDirectoryName);

        // Old versions and manual zip overwrites left app.bak-*/cli.bak-* directories behind.
        // They are never needed to run the current installation, so remove them on startup.
        try
        {
            foreach (string directory in Directory.EnumerateDirectories(root))
            {
                string name = Path.GetFileName(directory);
                if (!name.StartsWith("app.bak-", StringComparison.OrdinalIgnoreCase) &&
                    !name.StartsWith("cli.bak-", StringComparison.OrdinalIgnoreCase) &&
                    !name.StartsWith(".launcher-hub-update-backup-", StringComparison.OrdinalIgnoreCase))
                    continue;
                try { Directory.Delete(directory, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        if (!Directory.Exists(updateRoot)) return;
        try
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(updateRoot))
            {
                try
                {
                    if (File.Exists(entry))
                    {
                        if (File.GetLastWriteTimeUtc(entry) < cutoffUtc) File.Delete(entry);
                        continue;
                    }
                    if (!Directory.Exists(entry)) continue;
                    string name = Path.GetFileName(entry);
                    if (string.Equals(name, StagingDirectoryName, StringComparison.Ordinal))
                    {
                        foreach (string staging in Directory.EnumerateDirectories(entry))
                        {
                            if (Directory.GetLastWriteTimeUtc(staging) < cutoffUtc)
                                Directory.Delete(staging, recursive: true);
                        }
                    }
                    else if (Directory.GetLastWriteTimeUtc(entry) < cutoffUtc)
                    {
                        Directory.Delete(entry, recursive: true);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public async Task<StagedUpdate> PrepareAsync(
        UpdateCheckResult release,
        string? token,
        IProgress<SelfUpdateProgress>? progress,
        CancellationToken cancellationToken,
        string? proxy = null,
        IReadOnlyList<DownloadMirror>? mirrors = null)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (!release.HasUpdate || string.IsNullOrWhiteSpace(release.LatestVersion))
            throw new SelfUpdateException("当前没有可用更新");
        SelfUpdateSupport support = CheckSupport();
        if (!support.Supported || support.Layout is null)
            throw new SelfUpdateException(support.Reason);

        string updateRoot = Path.Combine(support.Layout.RootDirectory, UpdateDirectoryName);
        string stagingRoot = Path.Combine(updateRoot, StagingDirectoryName);
        Directory.CreateDirectory(stagingRoot);
        string staging = Path.Combine(
            stagingRoot,
            VersionComparer.Normalize(release.LatestVersion) + "-" + Guid.NewGuid().ToString("N"));
        SelfUpdateDownloadOptions options = new(
            RuntimeIdentifier: _runtimeIdentifier,
            StagingDirectory: staging,
            Token: string.IsNullOrWhiteSpace(token) ? null : token,
            TimeoutSeconds: 60,
            Proxy: string.IsNullOrWhiteSpace(proxy) ? null : proxy.Trim(),
            Mirrors: mirrors);
        return await _downloader.DownloadAndStageAsync(release, options, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Starts the platform helper; the caller must then exit the App so files can be replaced.</summary>
    public void Apply(StagedUpdate staged)
    {
        ArgumentNullException.ThrowIfNull(staged);
        if (!string.Equals(staged.RuntimeIdentifier, _runtimeIdentifier, StringComparison.OrdinalIgnoreCase))
            throw new SelfUpdateException("更新包平台与当前运行环境不匹配");
        SelfUpdateSupport support = CheckSupport();
        if (!support.Supported || support.Layout is null)
            throw new SelfUpdateException(support.Reason);
        string fullStaging = Path.GetFullPath(staged.StagingDirectory);
        string fullRoot = Path.GetFullPath(support.Layout.RootDirectory);
        string rootPrefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!fullStaging.StartsWith(rootPrefix, comparison))
            throw new SelfUpdateException("更新暂存目录不在安装目录内");
        if (!Directory.Exists(fullStaging))
            throw new SelfUpdateException("更新暂存目录不存在");

        Directory.CreateDirectory(_logDirectory);
        SelfUpdateLaunchRequest request = new(
            staged.Version,
            fullRoot,
            fullStaging,
            support.Layout.AppExecutableRelativePath,
            support.Layout.CliExecutableRelativePath,
            Path.Combine(_logDirectory, "update.log"));
        _launcher.Start(request);
    }

    public void Dispose()
    {
        (_downloader as IDisposable)?.Dispose();
    }
}
