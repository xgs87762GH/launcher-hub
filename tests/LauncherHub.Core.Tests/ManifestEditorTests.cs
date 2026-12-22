using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using LauncherHub.Core.Manifests;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class ManifestEditorTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "launcher-hub-editor-tests-" + Guid.NewGuid().ToString("N"));

    public ManifestEditorTests()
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
    public void Save_PreservesUnknownPropertiesAndRoundTrips()
    {
        string path = Path.Combine(_root, "demo.json");
        File.WriteAllText(path, """
        {
          "schema": "launcher-hub/v1",
          "id": "demo",
          "name": "Demo",
          "workingDirectory": ".",
          "x-custom": { "keep": true },
          "run": { "start": "old.cmd", "x-extra": "keep" }
        }
        """);

        ManifestRepository repository = new(_root);
        AppManifest app = Assert.Single(repository.Load().Apps);
        app.Name = "Renamed";
        app.Ports.AddRange([8181, 8181, 8182]);
        app.Health.Kind = ProbeSpec.KindHttp;
        app.Health.Url = "http://127.0.0.1:8181/health";
        app.Run.Start = "new.cmd";
        app.Run.Stop = "stop.cmd";

        ManifestEditor.Save(app);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        Assert.True(root.GetProperty("x-custom").GetProperty("keep").GetBoolean());
        Assert.Equal("keep", root.GetProperty("run").GetProperty("x-extra").GetString());
        Assert.Equal("Renamed", root.GetProperty("name").GetString());
        Assert.Equal("new.cmd", root.GetProperty("run").GetProperty("start").GetString());
        Assert.Equal("stop.cmd", root.GetProperty("run").GetProperty("stop").GetString());
        Assert.Equal(2, root.GetProperty("ports").GetArrayLength());

        AppManifest reloaded = Assert.Single(repository.Load().Apps);
        Assert.Equal("Renamed", reloaded.Name);
        Assert.Equal([8181, 8182], reloaded.Ports);
        Assert.Equal(ProbeSpec.KindHttp, reloaded.Health.Kind);
    }

    [Fact]
    public void Save_RejectsInvalidManifestWithoutTouchingTheFile()
    {
        string path = Path.Combine(_root, "demo.json");
        const string original = """
        {"schema":"launcher-hub/v1","id":"demo","name":"Demo","workingDirectory":".","run":{"start":"start.cmd"}}
        """;
        File.WriteAllText(path, original);
        AppManifest app = Assert.Single(new ManifestRepository(_root).Load().Apps);
        app.Id = "Invalid Id!";

        Assert.Throws<InvalidDataException>(() => ManifestEditor.Save(app));
        Assert.Equal(original, File.ReadAllText(path));
    }

    [Fact]
    public void Save_RenamingIdWritesNewFileAndRemovesOld()
    {
        string oldPath = Path.Combine(_root, "demo.json");
        string newPath = Path.Combine(_root, "demo-renamed.json");
        File.WriteAllText(oldPath, """
        {"schema":"launcher-hub/v1","id":"demo","name":"Demo","workingDirectory":".","run":{"start":"start.cmd"}}
        """);
        AppManifest app = Assert.Single(new ManifestRepository(_root).Load().Apps);
        app.Id = "demo-renamed";

        ManifestEditor.Save(app, newPath, oldPath);

        Assert.False(File.Exists(oldPath));
        AppManifest reloaded = Assert.Single(new ManifestRepository(_root).Load().Apps);
        Assert.Equal("demo-renamed", reloaded.Id);
        Assert.Equal(newPath, reloaded.ManifestPath);
    }

    [Fact]
    public void Save_RemovesOptionalFieldsWhenCleared()
    {
        string path = Path.Combine(_root, "demo.json");
        File.WriteAllText(path, """
        {
          "schema": "launcher-hub/v1", "id": "demo", "name": "Demo", "workingDirectory": ".",
          "description": "old", "homeUrl": "http://127.0.0.1:8080",
          "run": { "start": "start.cmd", "stop": "stop.cmd", "log": "run.log" },
          "automation": { "allowAutoStop": true }
        }
        """);
        AppManifest app = Assert.Single(new ManifestRepository(_root).Load().Apps);
        app.Description = null;
        app.HomeUrl = null;
        app.Run.Stop = null;
        app.Run.Log = null;
        app.Automation.AllowAutoStop = false;

        ManifestEditor.Save(app);

        JsonObject root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.False(root.ContainsKey("description"));
        Assert.False(root.ContainsKey("homeUrl"));
        Assert.Equal("start.cmd", root["run"]!["start"]!.GetValue<string>());
        Assert.False(root["run"]!.AsObject().ContainsKey("stop"));
        Assert.False(root["run"]!.AsObject().ContainsKey("log"));
        Assert.False(root["automation"]!["allowAutoStop"]!.GetValue<bool>());
    }
}
