using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LauncherHub.Core.Manifests;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class ManifestRepositoryTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "launcher-hub-tests-" + Guid.NewGuid().ToString("N"));

    public ManifestRepositoryTests()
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
    public void Load_ReadsManifestAndAppliesDefaults()
    {
        string apps = Path.Combine(_root, "apps");
        Directory.CreateDirectory(apps);
        File.WriteAllText(Path.Combine(apps, "notes.json"), """
        {
          "schema": "launcher-hub/v1",
          "id": "notes",
          "name": "Notes",
          "workingDirectory": ".",
          "run": { "start": "start.sh", "stop": "stop.sh", "status": "status.sh" }
        }
        """);

        AppCatalogSnapshot snapshot = new ManifestRepository(apps).Load();

        AppManifest app = Assert.Single(snapshot.Apps);
        Assert.Equal("notes", app.Id);
        Assert.Equal("Notes", app.Name);
        Assert.Equal("未分组", app.Group);
        Assert.Equal(100, app.Order);
        Assert.True(app.Singleton);
        Assert.True(app.Automation.AllowAutoStart);
        Assert.False(app.Automation.AllowAutoStop);
        Assert.Equal(120, app.Run.TimeoutSeconds);
        Assert.Equal(AppProfile.Service, app.EffectiveProfile);
        Assert.Equal(apps, app.EffectiveDirectory);
        Assert.Equal(Path.Combine(apps, "notes.json"), app.ManifestPath);
        Assert.DoesNotContain(snapshot.Issues, issue => issue.Level == ManifestIssueLevel.Error);
    }

    [Fact]
    public void Load_InfersProfileFromDeclaredProbes()
    {
        string apps = Path.Combine(_root, "apps");
        Directory.CreateDirectory(apps);
        File.WriteAllText(Path.Combine(apps, "http.json"), """
        { "schema": "launcher-hub/v1", "id": "http", "name": "HTTP",
          "health": { "kind": "http", "url": "http://127.0.0.1:8080/health" },
          "run": { "start": "serve" } }
        """);
        File.WriteAllText(Path.Combine(apps, "proc.json"), """
        { "schema": "launcher-hub/v1", "id": "proc", "name": "Process",
          "expectProcess": ["demo.exe"], "run": { "start": "demo.exe" } }
        """);
        File.WriteAllText(Path.Combine(apps, "act.json"), """
        { "schema": "launcher-hub/v1", "id": "act", "name": "Action",
          "profile": "action", "run": { "start": "run.ps1" } }
        """);

        AppCatalogSnapshot snapshot = new ManifestRepository(apps).Load();

        Assert.Equal(3, snapshot.Apps.Count);
        Assert.Equal(AppProfile.Action, snapshot.Apps[0].EffectiveProfile);
        Assert.Equal(AppProfile.Service, snapshot.Apps[1].EffectiveProfile);
        Assert.Equal(AppProfile.Process, snapshot.Apps[2].EffectiveProfile);
    }

    [Fact]
    public void Load_SortsByOrderThenDisplayNameAndIgnoresTemplateFiles()
    {
        string apps = Path.Combine(_root, "apps");
        Directory.CreateDirectory(apps);
        File.WriteAllText(Path.Combine(apps, "_template.json"), "{ not json");
        File.WriteAllText(Path.Combine(apps, "README.txt"), "not a manifest");
        File.WriteAllText(Path.Combine(apps, "b.json"), """
        { "schema": "launcher-hub/v1", "id": "bb", "name": "Zulu", "order": 5, "run": { "start": "x" } }
        """);
        File.WriteAllText(Path.Combine(apps, "a.json"), """
        { "schema": "launcher-hub/v1", "id": "aa", "name": "Alpha", "order": 10, "run": { "start": "x" } }
        """);
        File.WriteAllText(Path.Combine(apps, "c.json"), """
        { "schema": "launcher-hub/v1", "id": "cc", "name": "Bravo", "order": 5, "run": { "start": "x" } }
        """);

        AppCatalogSnapshot snapshot = new ManifestRepository(apps).Load();

        Assert.Equal(new[] { "cc", "bb", "aa" }, snapshot.Apps.Select(app => app.Id).ToArray());
        Assert.DoesNotContain(snapshot.Issues, issue => issue.ManifestPath.EndsWith("_template.json", StringComparison.Ordinal));
    }

    [Fact]
    public void Load_ReportsMalformedJsonAndKeepsOtherManifests()
    {
        string apps = Path.Combine(_root, "apps");
        Directory.CreateDirectory(apps);
        File.WriteAllText(Path.Combine(apps, "good.json"), """
        { "schema": "launcher-hub/v1", "id": "good", "name": "Good", "run": { "start": "x" } }
        """);
        File.WriteAllText(Path.Combine(apps, "broken.json"), """{ "schema": "launcher-hub/v1", "id": """);
        File.WriteAllText(Path.Combine(apps, "wrongtype.json"), """
        { "schema": "launcher-hub/v1", "id": "wrongtype", "name": "Bad", "order": "high", "run": { "start": "x" } }
        """);

        AppCatalogSnapshot snapshot = new ManifestRepository(apps).Load();

        AppManifest good = Assert.Single(snapshot.Apps);
        Assert.Equal("good", good.Id);
        Assert.Contains(snapshot.Issues, issue =>
            issue.Level == ManifestIssueLevel.Error &&
            issue.Message.StartsWith("JSON 解析失败", StringComparison.Ordinal) &&
            issue.ManifestPath.EndsWith("broken.json", StringComparison.Ordinal));
        Assert.Contains(snapshot.Issues, issue =>
            issue.Level == ManifestIssueLevel.Error &&
            issue.Message.Contains("order", StringComparison.Ordinal) &&
            issue.ManifestPath.EndsWith("wrongtype.json", StringComparison.Ordinal));
    }

    [Fact]
    public void Load_ValidatesRequiredFieldsPortsProfileAndHealth()
    {
        string apps = Path.Combine(_root, "apps");
        Directory.CreateDirectory(apps);
        Write(apps, "no-start.json", """
        { "schema": "launcher-hub/v1", "id": "no-start", "name": "NoStart", "run": {} }
        """);
        Write(apps, "bad-id.json", """
        { "schema": "launcher-hub/v1", "id": "Bad Id", "name": "BadId", "run": { "start": "x" } }
        """);
        Write(apps, "bad-port.json", """
        { "schema": "launcher-hub/v1", "id": "bad-port", "name": "BadPort", "ports": [70000], "run": { "start": "x" } }
        """);
        Write(apps, "bad-health.json", """
        { "schema": "launcher-hub/v1", "id": "bad-health", "name": "BadHealth",
          "health": { "kind": "http" }, "run": { "start": "x" } }
        """);
        Write(apps, "bad-profile.json", """
        { "schema": "launcher-hub/v1", "id": "bad-profile", "name": "BadProfile",
          "profile": "process", "run": { "start": "x" } }
        """);

        AppCatalogSnapshot snapshot = new ManifestRepository(apps).Load();

        AppManifest profileWarning = Assert.Single(snapshot.Apps);
        Assert.Equal("bad-profile", profileWarning.Id);
        Assert.Contains(snapshot.Issues, issue => issue.ManifestPath.EndsWith("no-start.json", StringComparison.Ordinal) &&
                                                 issue.Message.Contains("run.start", StringComparison.Ordinal));
        Assert.Contains(snapshot.Issues, issue => issue.ManifestPath.EndsWith("bad-id.json", StringComparison.Ordinal) &&
                                                 issue.Message.Contains("id 非法", StringComparison.Ordinal));
        Assert.Contains(snapshot.Issues, issue => issue.ManifestPath.EndsWith("bad-port.json", StringComparison.Ordinal) &&
                                                 issue.Message.Contains("端口越界", StringComparison.Ordinal));
        Assert.Contains(snapshot.Issues, issue => issue.ManifestPath.EndsWith("bad-health.json", StringComparison.Ordinal) &&
                                                 issue.Message.Contains("health.kind=http", StringComparison.Ordinal));
        Assert.Contains(snapshot.Issues, issue => issue.ManifestPath.EndsWith("bad-profile.json", StringComparison.Ordinal) &&
                                                 issue.Level == ManifestIssueLevel.Warning &&
                                                 issue.Message.Contains("expectProcess", StringComparison.Ordinal));
    }

    [Fact]
    public void Load_ReportsDuplicateIdsOnceAndKeepsFirst()
    {
        string apps = Path.Combine(_root, "apps");
        Directory.CreateDirectory(apps);
        Write(apps, "first.json", """
        { "schema": "launcher-hub/v1", "id": "dup", "name": "First", "run": { "start": "x" } }
        """);
        Write(apps, "second.json", """
        { "schema": "launcher-hub/v1", "id": "dup", "name": "Second", "run": { "start": "x" } }
        """);

        AppCatalogSnapshot snapshot = new ManifestRepository(apps).Load();

        AppManifest first = Assert.Single(snapshot.Apps);
        Assert.Equal("First", first.Name);
        ManifestIssue duplicate = Assert.Single(snapshot.Issues, issue => issue.Message.Contains("重复", StringComparison.Ordinal));
        Assert.Equal(ManifestIssueLevel.Error, duplicate.Level);
        Assert.EndsWith("second.json", duplicate.ManifestPath, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_ReportsMissingDirectoryAsEmpty()
    {
        string apps = Path.Combine(_root, "missing");
        AppCatalogSnapshot snapshot = new ManifestRepository(apps).Load();

        Assert.Empty(snapshot.Apps);
        Assert.Empty(snapshot.Issues);
        Assert.Equal(apps, snapshot.AppsDirectory);
    }

    [Fact]
    public void Load_ResolvesRelativeWorkingDirectoryFromManifestAndReportsMissingDirectory()
    {
        string apps = Path.Combine(_root, "apps");
        Directory.CreateDirectory(Path.Combine(apps, "work"));
        Write(apps, "rel.json", """
        { "schema": "launcher-hub/v1", "id": "rel", "name": "Rel", "workingDirectory": "work", "run": { "start": "x" } }
        """);
        Write(apps, "missing.json", """
        { "schema": "launcher-hub/v1", "id": "missing", "name": "Missing", "workingDirectory": "nope", "run": { "start": "x" } }
        """);

        AppCatalogSnapshot snapshot = new ManifestRepository(apps).Load();

        AppManifest rel = Assert.Single(snapshot.Apps);
        Assert.Equal(Path.Combine(apps, "work"), rel.EffectiveDirectory);
        Assert.Contains(snapshot.Issues, issue =>
            issue.Level == ManifestIssueLevel.Error &&
            issue.Message.Contains("workingDirectory 不存在", StringComparison.Ordinal) &&
            issue.ManifestPath.EndsWith("missing.json", StringComparison.Ordinal));
    }

    [Fact]
    public void Load_ParsesEnvironmentAndFullRunHealthAutomationData()
    {
        string apps = Path.Combine(_root, "apps");
        Directory.CreateDirectory(apps);
        Write(apps, "full.json", """
        {
          "schema": "launcher-hub/v1",
          "id": "full",
          "name": "Full",
          "description": "Everything",
          "group": "Tools",
          "order": 3,
          "ports": [8080],
          "expectProcess": ["full.exe"],
          "expectCommandLine": ["--serve"],
          "expectPath": ["bin/full.exe"],
          "dependsOn": ["notes"],
          "elevated": true,
          "singleton": false,
          "run": {
            "shell": "cmd",
            "start": "start.cmd",
            "stop": "stop.cmd",
            "restart": "restart.cmd",
            "status": "status.cmd",
            "log": "run.log",
            "statusJson": true,
            "timeoutSeconds": 45,
            "env": { "MODE": "test" }
          },
          "health": {
            "kind": "http",
            "url": "http://127.0.0.1:8080/ready",
            "timeoutMs": 1500,
            "expectStatus": 204
          },
          "automation": {
            "allowAutoStart": false,
            "allowAutoStop": true,
            "graceSeconds": 5,
            "confirmSeconds": 10
          },
          "source": { "kind": "manual", "path": "C:/demo" }
        }
        """);

        AppCatalogSnapshot snapshot = new ManifestRepository(apps).Load();

        AppManifest app = Assert.Single(snapshot.Apps);
        Assert.Equal("Tools", app.Group);
        Assert.Equal(3, app.Order);
        Assert.True(app.Elevated);
        Assert.False(app.Singleton);
        Assert.Equal(new[] { "notes" }, app.DependsOn.ToArray());
        Assert.Equal(ShellKind.Cmd, app.Run.Shell);
        Assert.Equal("start.cmd", app.Run.Start);
        Assert.Equal(45, app.Run.TimeoutSeconds);
        Assert.True(app.Run.StatusJson);
        Assert.Equal("test", app.Run.Env["MODE"]);
        Assert.Equal("http", app.Health.Kind);
        Assert.Equal("http://127.0.0.1:8080/ready", app.Health.Url);
        Assert.Equal(204, app.Health.ExpectStatus);
        Assert.False(app.Automation.AllowAutoStart);
        Assert.True(app.Automation.AllowAutoStop);
        Assert.Equal(5, app.Automation.GraceSeconds);
        Assert.Equal(10, app.Automation.ConfirmSeconds);
        Assert.Equal("manual", app.Source?.Kind);
        Assert.Equal("C:/demo", app.Source?.Path);
        Assert.Single(app.AllPorts());
        Assert.Equal(AppProfile.Service, app.EffectiveProfile);
        Assert.Equal("notes", app.DependsOnText);
    }

    [Fact]
    public void ManifestPaths_ExpandsVariablesAndResolvesCrossPlatformRelativePaths()
    {
        const string name = "LAUNCHERHUB_TEST_MANIFEST_HOME";
        string? previous = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, _root);
            Assert.Equal(_root, ManifestPaths.Expand("%" + name + "%"));
            Assert.Equal(_root, ManifestPaths.Expand("${" + name + "}"));
            Assert.Equal("%LAUNCHERHUB_MISSING_12345%", ManifestPaths.Expand("%LAUNCHERHUB_MISSING_12345%"));
            Assert.Equal("${LAUNCHERHUB_MISSING_12345}", ManifestPaths.Expand("${LAUNCHERHUB_MISSING_12345}"));

            string file = Path.Combine(_root, "apps", "demo.json");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            Assert.Equal(Path.Combine(_root, "apps", "scripts", "start.ps1"),
                ManifestPaths.Resolve("scripts\\start.ps1", file));
            Assert.Equal(Path.GetFullPath(_root), ManifestPaths.ResolveDirectory(_root + Path.DirectorySeparatorChar, file));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, previous);
        }
    }

    [Theory]
    [InlineData("demo-1")]
    [InlineData("tool.set_v2")]
    [InlineData("ab")]
    public void IdRules_AcceptsValidIds(string id)
    {
        Assert.True(IdRules.IsValid(id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Bad Id")]
    [InlineData("_hidden")]
    [InlineData("this-id-is-way-too-long-and-exceeds-forty-nine-characters")]
    [InlineData("中文")]
    public void IdRules_RejectsInvalidIds(string id)
    {
        Assert.False(IdRules.IsValid(id));
    }

    [Fact]
    public void RunSpec_HasCommandAndEnvAreCaseInsensitive()
    {
        RunSpec run = new();
        run.Env["mode"] = "a";

        Assert.False(run.HasCommand("start"));
        run.Start = "start.sh";
        Assert.True(run.HasCommand("start"));
        Assert.Equal("a", run.Env["MODE"]);
        Assert.False(run.HasCommand("stop"));
    }

    private static void Write(string directory, string name, string text)
    {
        File.WriteAllText(Path.Combine(directory, name), text);
    }
}
