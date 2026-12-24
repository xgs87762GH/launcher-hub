using System;
using System.Collections.Generic;
using LauncherHub.Core.Updates;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class DownloadMirrorTests
{
    [Fact]
    public void DefaultsUseGhProxyFirstAndGhFastBackup()
    {
        Assert.Equal(2, DownloadMirrorPolicy.Defaults.Count);
        Assert.Equal("gh-proxy.com", DownloadMirrorPolicy.Defaults[0].Name);
        Assert.Equal("https://gh-proxy.com/", DownloadMirrorPolicy.Defaults[0].Prefix);
        Assert.Equal("ghfast.top", DownloadMirrorPolicy.Defaults[1].Name);
        Assert.Equal("https://ghfast.top/", DownloadMirrorPolicy.Defaults[1].Prefix);
        Assert.Equal("gh-proxy.com → ghfast.top → 直连", DownloadMirrorPolicy.Describe(DownloadMirrorPolicy.Defaults));
        Assert.Contains("https://gh-proxy.com/", DownloadMirrorPolicy.DefaultConfigText, StringComparison.Ordinal);
        Assert.Contains("https://ghfast.top/", DownloadMirrorPolicy.DefaultConfigText, StringComparison.Ordinal);
    }

    [Fact]
    public void ParseAcceptsPrefixesNamedEntriesTemplatesAndComments()
    {
        List<string> invalid = new();
        string config = string.Join('\n', new[]
        {
            "# 注释行",
            "https://gh-proxy.com",
            "备用 = https://ghfast.top/",
            "https://gh-proxy.com/",
            "https://mirror.example/fetch?url={url}",
            "not-a-url",
            "ftp://mirror.example/",
        });
        IReadOnlyList<DownloadMirror> mirrors = DownloadMirrorPolicy.Parse(config, invalid);

        Assert.Equal(3, mirrors.Count);
        Assert.Equal("gh-proxy.com", mirrors[0].Name);
        Assert.Equal("https://gh-proxy.com/", mirrors[0].Prefix);
        Assert.Equal("备用", mirrors[1].Name);
        Assert.Equal("https://ghfast.top/", mirrors[1].Prefix);
        Assert.Equal("mirror.example", mirrors[2].Name);
        Assert.Equal("https://mirror.example/fetch?url={url}", mirrors[2].Prefix);
        Assert.Equal(2, invalid.Count);
        Assert.Contains("not-a-url", invalid);
        Assert.Contains("ftp://mirror.example/", invalid);

        Uri original = new("https://github.com/owner/repo/releases/download/v1/app.zip");
        Assert.Equal("https://mirror.example/fetch?url=https://github.com/owner/repo/releases/download/v1/app.zip",
            mirrors[2].BuildUri(original).AbsoluteUri);
    }

    [Fact]
    public void ResolveFallsBackToDefaultsWhenDisabledOrMisconfigured()
    {
        Assert.Empty(DownloadMirrorPolicy.Resolve(DownloadMirrorPolicy.DefaultConfigText, enabled: false));
        Assert.Empty(DownloadMirrorPolicy.Resolve("https://custom.example/", enabled: false));

        IReadOnlyList<DownloadMirror> blank = DownloadMirrorPolicy.Resolve("   ", enabled: true);
        Assert.Equal(DownloadMirrorPolicy.Defaults.Count, blank.Count);

        IReadOnlyList<DownloadMirror> invalidOnly = DownloadMirrorPolicy.Resolve("not-a-url\nftp://bad", enabled: true);
        Assert.Equal(DownloadMirrorPolicy.Defaults.Count, invalidOnly.Count);

        IReadOnlyList<DownloadMirror> custom = DownloadMirrorPolicy.Resolve("https://custom.example/", enabled: true);
        Assert.Single(custom);
        Assert.Equal("custom.example", custom[0].Name);
    }

    [Fact]
    public void BuildCandidatesTriesMirrorsThenDirectAndOnlyRewritesGithub()
    {
        Uri github = new("https://github.com/xgs87762GH/launcher-hub/releases/download/v0.22.0/launcher-hub-0.22.0-avalonia-win-x64.zip");
        IReadOnlyList<DownloadCandidate> candidates = DownloadMirrorPolicy.BuildCandidates(github, DownloadMirrorPolicy.Defaults);

        Assert.Equal(3, candidates.Count);
        Assert.True(candidates[0].IsMirror);
        Assert.Equal("gh-proxy.com", candidates[0].Label);
        Assert.Equal("https://gh-proxy.com/https://github.com/xgs87762GH/launcher-hub/releases/download/v0.22.0/launcher-hub-0.22.0-avalonia-win-x64.zip",
            candidates[0].Url.AbsoluteUri);
        Assert.Equal("ghfast.top", candidates[1].Label);
        Assert.Equal("https://ghfast.top/https://github.com/xgs87762GH/launcher-hub/releases/download/v0.22.0/launcher-hub-0.22.0-avalonia-win-x64.zip",
            candidates[1].Url.AbsoluteUri);
        Assert.False(candidates[2].IsMirror);
        Assert.Equal("直连", candidates[2].Label);
        Assert.Equal(github, candidates[2].Url);

        // Non-GitHub, API, loopback and non-HTTP URLs are never sent through a prefix mirror.
        AssertDirectOnly(new Uri("https://api.github.com/repos/xgs87762GH/launcher-hub/releases/latest"));
        AssertDirectOnly(new Uri("https://example.test/releases/app.zip"));
        AssertDirectOnly(new Uri("http://127.0.0.1:8080/app.zip"));
        AssertDirectOnly(new Uri("https://raw.githubusercontent.com/xgs87762GH/launcher-hub/main/README.md"), expectedCandidates: 3);
    }

    private static void AssertDirectOnly(Uri url, int expectedCandidates = 1)
    {
        IReadOnlyList<DownloadCandidate> candidates = DownloadMirrorPolicy.BuildCandidates(url, DownloadMirrorPolicy.Defaults);
        Assert.Equal(expectedCandidates, candidates.Count);
        Assert.False(candidates[^1].IsMirror);
        Assert.Equal(url, candidates[^1].Url);
    }

    [Fact]
    public void BuildCandidatesWithoutMirrorsIsDirectOnly()
    {
        Uri github = new("https://github.com/xgs87762GH/launcher-hub/releases/download/v1/app.zip");
        IReadOnlyList<DownloadCandidate> candidates = DownloadMirrorPolicy.BuildCandidates(github, Array.Empty<DownloadMirror>());
        Assert.Single(candidates);
        Assert.False(candidates[0].IsMirror);
        Assert.Equal(github, candidates[0].Url);
        Assert.Equal("直连", DownloadMirrorPolicy.Describe(Array.Empty<DownloadMirror>()));
    }

    [Fact]
    public void MirrorPointingAtSameHostIsNotApplied()
    {
        DownloadMirror mirror = DownloadMirror.FromPrefix("https://github.com/proxy/");
        Uri original = new("https://github.com/owner/repo/releases/download/v1/app.zip");
        Assert.False(DownloadMirrorPolicy.TryRewrite(original, mirror, out Uri? forwarded));
        Assert.Null(forwarded);
        IReadOnlyList<DownloadCandidate> candidates = DownloadMirrorPolicy.BuildCandidates(original, new[] { mirror });
        Assert.Single(candidates);
        Assert.False(candidates[0].IsMirror);
    }
}
