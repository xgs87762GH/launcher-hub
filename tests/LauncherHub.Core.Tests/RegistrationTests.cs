using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Registration;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class RegistrationTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "launcher-hub-registration-tests-" + Guid.NewGuid().ToString("N"));

    public RegistrationTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Scanner_InfersScriptDirectoryAndSiblingCommands()
    {
        string dir = Path.Combine(_root, "My Sync");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "start.cmd"), "@echo off\r\n");
        File.WriteAllText(Path.Combine(dir, "stop.cmd"), "@echo off\r\n");
        File.WriteAllText(Path.Combine(dir, "status.cmd"), "@echo off\r\n");

        ScanCandidate candidate = ShortcutScanner.Draft(new ShortcutInfo
        {
            LinkPath = Path.Combine(dir, "start.cmd"),
            Name = "My Sync",
            TargetPath = Path.Combine(dir, "start.cmd"),
            WorkingDirectory = dir,
        });

        Assert.NotNull(candidate.Draft);
        Assert.Equal("My Sync", candidate.Draft!.Name);
        Assert.Equal(dir, candidate.Draft.WorkingDirectory);
        Assert.Equal("start.cmd", candidate.Draft.Run.Start);
        Assert.Equal("stop.cmd", candidate.Draft.Run.Stop);
        Assert.Equal("status.cmd", candidate.Draft.Run.Status);
        Assert.Equal("process", candidate.Draft.Profile);
    }

    [Fact]
    public void Scanner_ReadsLauncherJsonHints()
    {
        string dir = Path.Combine(_root, "notes");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "launcher.json"), """
        {
          "name": "Remote Notes",
          "port": 18080,
          "url": "http://127.0.0.1:18080/",
          "startCommand": "start.cmd"
        }
        """);
        File.WriteAllText(Path.Combine(dir, "start.cmd"), "@echo off\r\n");

        ScanCandidate candidate = ShortcutScanner.Draft(new ShortcutInfo
        {
            LinkPath = dir,
            Name = "notes",
            TargetPath = dir,
            WorkingDirectory = dir,
        });

        Assert.NotNull(candidate.Draft);
        Assert.Equal("Remote Notes", candidate.Draft!.Name);
        Assert.Equal("service", candidate.Draft.Profile);
        Assert.Contains(18080, candidate.Draft.Ports);
        Assert.Equal("http://127.0.0.1:18080/", candidate.Draft.HomeUrl);
        Assert.Equal("start.cmd", candidate.Draft.Run.Start);
    }

    [Fact]
    public void RegisterMany_DryRunDoesNotWriteAndCommitDoes()
    {
        string project = Path.Combine(_root, "project");
        string apps = Path.Combine(_root, "apps");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(apps);
        File.WriteAllText(Path.Combine(project, "start.ps1"), "Write-Output ok\r\n");
        ManifestRepository repository = new(apps);

        List<RegisterResult> preview = Registrar.RegisterMany(new[] { project }, apps, repository.Load(),
            new RegisterOptions { DryRun = true });
        Assert.Single(preview);
        Assert.True(preview[0].Registered);
        Assert.Empty(Directory.GetFiles(apps));

        List<RegisterResult> commit = Registrar.RegisterMany(new[] { project }, apps, repository.Load());
        Assert.Single(commit);
        Assert.True(commit[0].Registered);
        string saved = Path.Combine(apps, commit[0].Id + ".json");
        Assert.True(File.Exists(saved));
        Assert.Contains("project", File.ReadAllText(saved));
        Assert.DoesNotContain(repository.Load().Issues, issue => issue.Level == ManifestIssueLevel.Error);
    }

    [Fact]
    public void RegisterMany_SkipsDuplicateUnlessOverwrite()
    {
        string project = Path.Combine(_root, "project");
        string apps = Path.Combine(_root, "apps");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(apps);
        File.WriteAllText(Path.Combine(project, "start.cmd"), "@echo off\r\n");
        ManifestRepository repository = new(apps);

        List<RegisterResult> first = Registrar.RegisterMany(new[] { project }, apps, repository.Load());
        Assert.True(first[0].Registered);

        List<RegisterResult> second = Registrar.RegisterMany(new[] { project }, apps, repository.Load());
        Assert.True(second[0].Skipped);
        Assert.Single(Directory.GetFiles(apps));

        List<RegisterResult> overwrite = Registrar.RegisterMany(new[] { project }, apps, repository.Load(),
            new RegisterOptions { Overwrite = true });
        Assert.True(overwrite[0].Registered);
        Assert.Equal(first[0].Id, overwrite[0].Id);
        Assert.Single(Directory.GetFiles(apps));
    }

    [Fact]
    public void RegisterMany_RejectsUnknownExtension()
    {
        string file = Path.Combine(_root, "readme.txt");
        string apps = Path.Combine(_root, "apps");
        Directory.CreateDirectory(apps);
        File.WriteAllText(file, "hello");
        ManifestRepository repository = new(apps);

        List<RegisterResult> result = Registrar.RegisterMany(new[] { file }, apps, repository.Load());
        Assert.Single(result);
        Assert.False(result[0].Registered);
        Assert.Contains("只支持", result[0].Reason);
    }

    private sealed class FakeShortcutReader : IShortcutReader
    {
        private readonly Dictionary<string, ShortcutInfo> _links;

        public FakeShortcutReader(params ShortcutInfo[] links)
        {
            _links = links.ToDictionary(link => link.LinkPath, StringComparer.OrdinalIgnoreCase);
        }

        public ShortcutInfo? ReadLink(string path) => _links.TryGetValue(path, out ShortcutInfo? link) ? link : null;
    }
}
