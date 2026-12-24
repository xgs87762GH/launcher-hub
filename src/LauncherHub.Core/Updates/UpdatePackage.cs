using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace LauncherHub.Core.Updates;

/// <summary>A failure while preparing or launching an in-place self-update.</summary>
public sealed class SelfUpdateException : Exception
{
    public SelfUpdateException()
    {
    }

    public SelfUpdateException(string message) : base(message)
    {
    }

    public SelfUpdateException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

public enum SelfUpdateStage
{
    Preparing,
    DownloadingChecksums,
    DownloadingPackage,
    Verifying,
    Extracting,
    Staged,
}

public sealed record SelfUpdateProgress(SelfUpdateStage Stage, double Fraction, string Message);

public sealed record SelfUpdateDownloadOptions(
    string RuntimeIdentifier,
    string StagingDirectory,
    string? Token = null,
    int TimeoutSeconds = 30,
    long MaxPackageBytes = 512L * 1024 * 1024,
    int MaxEntries = 20000,
    long MaxExtractedBytes = 1024L * 1024 * 1024,
    string? Proxy = null,
    IReadOnlyList<DownloadMirror>? Mirrors = null);

public sealed record StagedUpdate(
    string Version,
    string StagingDirectory,
    string PackagePath,
    string RuntimeIdentifier,
    string Sha256);

/// <summary>Downloads and verifies an update package into an isolated staging directory.</summary>
public interface IUpdatePackageDownloader
{
    Task<StagedUpdate> DownloadAndStageAsync(
        UpdateCheckResult release,
        SelfUpdateDownloadOptions options,
        IProgress<SelfUpdateProgress>? progress,
        CancellationToken cancellationToken);
}

/// <summary>Maps between the feed metadata and the files we publish in a release.</summary>
public static class UpdateAssetSelector
{
    public const string ChecksumsFileName = "SHA256SUMS.txt";

    public static string ExpectedPackageName(string? version, string runtimeIdentifier)
    {
        if (string.IsNullOrWhiteSpace(runtimeIdentifier))
            throw new ArgumentException("A runtime identifier is required.", nameof(runtimeIdentifier));
        return "launcher-hub-" + VersionComparer.Normalize(version) + "-avalonia-" +
               runtimeIdentifier.Trim().ToLowerInvariant() + ".zip";
    }

    public static UpdateAsset SelectPackage(UpdateCheckResult release, string runtimeIdentifier)
    {
        ArgumentNullException.ThrowIfNull(release);
        string expected = ExpectedPackageName(release.LatestVersion, runtimeIdentifier);
        UpdateAsset? match = release.Assets.FirstOrDefault(asset =>
            string.Equals(asset.Name, expected, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            string available = release.Assets.Count == 0
                ? "（更新源未返回任何文件列表）"
                : "（可用文件: " + string.Join(", ", release.Assets.Select(static asset => asset.Name)) + "）";
            throw new SelfUpdateException("更新源缺少当前平台的安装包 " + expected + available);
        }
        if (!Uri.TryCreate(match.Url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new SelfUpdateException("更新包地址无效: " + match.Url);
        }
        return match;
    }

    public static UpdateAsset? FindChecksumsAsset(IReadOnlyList<UpdateAsset> assets) =>
        assets.FirstOrDefault(static asset =>
            string.Equals(asset.Name, ChecksumsFileName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(asset.Name, "SHA256SUMS", StringComparison.OrdinalIgnoreCase));

    public static string? ChecksumsUrl(UpdateCheckResult release) =>
        !string.IsNullOrWhiteSpace(release.ChecksumsUrl)
            ? release.ChecksumsUrl
            : FindChecksumsAsset(release.Assets)?.Url;
}

public static class UpdateChecksumManifest
{
    public static IReadOnlyDictionary<string, string> Parse(string text)
    {
        Dictionary<string, string> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in (text ?? string.Empty).Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            string hash = parts[0];
            string name = parts[^1].TrimStart('*');
            if (hash.Length != 64 || !IsHex(hash) || name.Length == 0) continue;
            result[name] = hash.ToLowerInvariant();
        }
        if (result.Count == 0)
            throw new SelfUpdateException("SHA256SUMS.txt 为空或格式不正确");
        return result;
    }

    private static bool IsHex(string value)
    {
        foreach (char c in value)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }
}

/// <summary>Platform naming rules shared by update staging, layout detection and the updater script.</summary>
public static class SelfUpdatePlatform
{
    public static string DetectRuntimeIdentifier()
    {
        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : OperatingSystem.IsLinux() ? "linux" : "unknown";
        string arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            _ => "unknown",
        };
        return os + "-" + arch;
    }

    public static bool IsWindowsRuntime(string runtimeIdentifier) =>
        runtimeIdentifier.StartsWith("win-", StringComparison.OrdinalIgnoreCase);

    public static string AppExecutableName(string runtimeIdentifier) =>
        IsWindowsRuntime(runtimeIdentifier) ? "LauncherHub.exe" : "LauncherHub";

    public static string CliExecutableName(string runtimeIdentifier) =>
        IsWindowsRuntime(runtimeIdentifier) ? "launcher-hub.exe" : "launcher-hub";
}

/// <summary>An installed layout has app\ and cli\ siblings; dev/portable single-folder runs are not replaceable.</summary>
public sealed record SelfUpdateInstallLayout(
    string RootDirectory,
    string AppDirectory,
    string CliDirectory,
    string AppExecutableRelativePath,
    string CliExecutableRelativePath);

public static class SelfUpdateInstallLayoutDetector
{
    public static SelfUpdateInstallLayout? Detect(string baseDirectory, string runtimeIdentifier)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory) || string.IsNullOrWhiteSpace(runtimeIdentifier)) return null;
        string appDirectory;
        try
        {
            appDirectory = Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
        if (!string.Equals(Path.GetFileName(appDirectory), "app", StringComparison.OrdinalIgnoreCase)) return null;
        string? root = Path.GetDirectoryName(appDirectory);
        if (string.IsNullOrWhiteSpace(root)) return null;
        string cliDirectory = Path.Combine(root, "cli");
        string appExe = Path.Combine(appDirectory, SelfUpdatePlatform.AppExecutableName(runtimeIdentifier));
        string cliExe = Path.Combine(cliDirectory, SelfUpdatePlatform.CliExecutableName(runtimeIdentifier));
        if (!File.Exists(appExe) || !File.Exists(cliExe)) return null;
        return new SelfUpdateInstallLayout(
            root,
            appDirectory,
            cliDirectory,
            Path.Combine("app", SelfUpdatePlatform.AppExecutableName(runtimeIdentifier)),
            Path.Combine("cli", SelfUpdatePlatform.CliExecutableName(runtimeIdentifier)));
    }
}
