using System;
using System.Collections.Generic;

namespace LauncherHub.Core.Updates;

/// <summary>
/// A GitHub download accelerator (for example <c>https://gh-proxy.com/</c>) that forwards a
/// request by prefixing the original GitHub URL. The prefix may contain a <c>{url}</c>
/// placeholder for mirrors that expect the target URL in the middle of the address.
/// </summary>
public sealed record DownloadMirror(string Name, string Prefix)
{
    public const string UrlPlaceholder = "{url}";

    /// <summary>Creates a mirror from a prefix or template, deriving a readable name from the host.</summary>
    public static DownloadMirror FromPrefix(string prefix, string? name = null)
    {
        string normalized = NormalizePrefix(prefix);
        string label = string.IsNullOrWhiteSpace(name)
            ? DeriveName(normalized)
            : name!.Trim();
        return new DownloadMirror(label, normalized);
    }

    /// <summary>Builds the forwarded URL for <paramref name="original"/>.</summary>
    public Uri BuildUri(Uri original)
    {
        ArgumentNullException.ThrowIfNull(original);
        string target = original.AbsoluteUri;
        string composed = Prefix.Contains(UrlPlaceholder, StringComparison.Ordinal)
            ? Prefix.Replace(UrlPlaceholder, target, StringComparison.Ordinal)
            : Prefix + target;
        if (!Uri.TryCreate(composed, UriKind.Absolute, out Uri? result) ||
            (result.Scheme != Uri.UriSchemeHttp && result.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("加速镜像地址无效: " + Prefix);
        }
        return result;
    }

    internal static string NormalizePrefix(string prefix)
    {
        string value = (prefix ?? string.Empty).Trim();
        if (value.Length == 0) throw new ArgumentException("加速镜像地址为空", nameof(prefix));
        if (!value.Contains(UrlPlaceholder, StringComparison.Ordinal))
        {
            // "https://gh-proxy.com" and "https://gh-proxy.com/" are the same mirror.
            if (!value.EndsWith('/')) value += "/";
        }
        if (!Uri.TryCreate(value.Replace(UrlPlaceholder, "https://github.com/x/y", StringComparison.Ordinal), UriKind.Absolute, out Uri? probe) ||
            probe.Host.Length == 0 ||
            (probe.Scheme != Uri.UriSchemeHttp && probe.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("加速镜像地址无效，需要 http:// 或 https:// 开头的完整地址", nameof(prefix));
        }
        return value;
    }

    private static string DeriveName(string prefix)
    {
        string probeText = prefix.Replace(UrlPlaceholder, "https://github.com/x/y", StringComparison.Ordinal);
        if (Uri.TryCreate(probeText, UriKind.Absolute, out Uri? uri) && uri.Host.Length > 0)
            return uri.Host;
        return prefix;
    }
}

/// <summary>A concrete URL to try for a download: a mirror first, direct GitHub last.</summary>
public sealed record DownloadCandidate(Uri Url, string Label, bool IsMirror, DownloadMirror? Mirror);

/// <summary>
/// Pure policy for GitHub download accelerators. It decides which URLs are worth mirroring,
/// parses user configuration and produces the ordered candidate chain (mirrors first, direct last).
/// </summary>
public static class DownloadMirrorPolicy
{
    public const string DefaultPrimaryPrefix = "https://gh-proxy.com/";
    public const string DefaultBackupPrefix = "https://ghfast.top/";

    /// <summary>Built-in defaults: gh-proxy.com as primary, ghfast.top as backup.</summary>
    public static IReadOnlyList<DownloadMirror> Defaults { get; } = new[]
    {
        DownloadMirror.FromPrefix(DefaultPrimaryPrefix),
        DownloadMirror.FromPrefix(DefaultBackupPrefix),
    };

    /// <summary>Default configuration text shown in the settings editor.</summary>
    public static string DefaultConfigText => DefaultPrimaryPrefix + Environment.NewLine + DefaultBackupPrefix;

    private static readonly HashSet<string> MirrorableHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "www.github.com",
        "raw.githubusercontent.com",
        "gist.githubusercontent.com",
        "codeload.github.com",
    };

    /// <summary>True when the URL points at GitHub content that a prefix accelerator can serve.</summary>
    public static bool IsMirrorable(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (uri.IsLoopback) return false;
        return MirrorableHosts.Contains(uri.Host);
    }

    /// <summary>
    /// Parses a user configuration. Each non-empty line (or <c>;</c>-separated item) is either a
    /// prefix/template URL or <c>name=url</c>; lines starting with <c>#</c> are comments.
    /// Invalid entries are skipped and optionally reported through <paramref name="invalid"/>.
    /// </summary>
    public static IReadOnlyList<DownloadMirror> Parse(string? text, ICollection<string>? invalid = null)
    {
        List<DownloadMirror> mirrors = new();
        if (string.IsNullOrWhiteSpace(text)) return mirrors;
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        foreach (string rawLine in text!.Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            string? name = null;
            string prefix = line;
            int equals = line.IndexOf('=');
            if (equals > 0)
            {
                string left = line[..equals].Trim();
                string right = line[(equals + 1)..].Trim();
                if (!left.Contains("://", StringComparison.Ordinal) && right.Length > 0)
                {
                    name = left;
                    prefix = right;
                }
            }

            try
            {
                DownloadMirror mirror = DownloadMirror.FromPrefix(prefix, name);
                if (seen.Add(mirror.Prefix)) mirrors.Add(mirror);
            }
            catch (ArgumentException)
            {
                invalid?.Add(line);
            }
        }
        return mirrors;
    }

    /// <summary>
    /// Resolves effective mirrors: disabled yields none; blank configuration yields the built-in
    /// defaults; a configuration with no valid entries also falls back to defaults so a typo
    /// never silently removes acceleration.
    /// </summary>
    public static IReadOnlyList<DownloadMirror> Resolve(string? configText, bool enabled)
    {
        if (!enabled) return Array.Empty<DownloadMirror>();
        if (string.IsNullOrWhiteSpace(configText)) return Defaults;
        IReadOnlyList<DownloadMirror> parsed = Parse(configText);
        return parsed.Count > 0 ? parsed : Defaults;
    }

    /// <summary>Human-readable chain, e.g. <c>gh-proxy.com → ghfast.top → 直连</c>.</summary>
    public static string Describe(IReadOnlyList<DownloadMirror>? mirrors)
    {
        List<string> parts = new();
        if (mirrors is not null)
        {
            foreach (DownloadMirror mirror in mirrors) parts.Add(mirror.Name);
        }
        parts.Add("直连");
        return string.Join(" → ", parts);
    }

    /// <summary>
    /// Ordered candidates for a URL: configured mirrors in order, then the original URL as the
    /// final fallback. Non-GitHub and loopback URLs are never mirrored.
    /// </summary>
    public static IReadOnlyList<DownloadCandidate> BuildCandidates(Uri original, IReadOnlyList<DownloadMirror>? mirrors)
    {
        ArgumentNullException.ThrowIfNull(original);
        List<DownloadCandidate> candidates = new();
        if (mirrors is { Count: > 0 } && IsMirrorable(original))
        {
            foreach (DownloadMirror mirror in mirrors)
            {
                if (!TryRewrite(original, mirror, out Uri? forwarded)) continue;
                candidates.Add(new DownloadCandidate(forwarded!, mirror.Name, IsMirror: true, mirror));
            }
        }
        candidates.Add(new DownloadCandidate(original, "直连", IsMirror: false, null));
        return candidates;
    }

    /// <summary>Rewrites a GitHub URL through a mirror; refuses to double-prefix or mirror other hosts.</summary>
    public static bool TryRewrite(Uri original, DownloadMirror mirror, out Uri? forwarded)
    {
        forwarded = null;
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(mirror);
        if (!IsMirrorable(original)) return false;
        Uri mirrorUri;
        try
        {
            mirrorUri = mirror.BuildUri(new Uri("https://github.com/", UriKind.Absolute));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        if (string.Equals(original.Host, mirrorUri.Host, StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            forwarded = mirror.BuildUri(original);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        return true;
    }
}
