using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using LauncherHub.Core.IO;

namespace LauncherHub.Core.Manifests;

/// <summary>
/// Saves edited manifests back to JSON while preserving unknown properties written by the user.
/// Validation uses the same rules as loading so an edit cannot produce a manifest the app will
/// silently reject on the next start.
/// </summary>
public static class ManifestEditor
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static IReadOnlyList<ManifestIssue> Validate(AppManifest manifest, string path)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        return ManifestRepository.ValidateManifest(manifest, path);
    }

    /// <summary>
    /// Writes <paramref name="manifest"/> to <paramref name="targetPath"/> (or its current path when
    /// omitted). When the id changed, pass the old path as <paramref name="previousPath"/> so the
    /// old file is removed after the new one has been written.
    /// </summary>
    public static void Save(AppManifest manifest, string? targetPath = null, string? previousPath = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        string path = Path.GetFullPath(targetPath ?? manifest.ManifestPath);
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("清单路径必须是 .json 文件。");

        IReadOnlyList<ManifestIssue> issues = Validate(manifest, path);
        string errors = string.Join("；", issues
            .Where(issue => issue.Level == ManifestIssueLevel.Error)
            .Select(issue => issue.Message));
        if (errors.Length > 0)
            throw new InvalidDataException("清单校验失败：" + errors);

        JsonObject root = LoadObject(path);
        Apply(root, manifest);
        string json = root.ToJsonString(WriteOptions) + Environment.NewLine;
        AtomicFile.WriteAllText(path, json);

        if (!string.IsNullOrEmpty(previousPath))
        {
            string old = Path.GetFullPath(previousPath);
            if (!string.Equals(old, path, StringComparison.OrdinalIgnoreCase) && File.Exists(old))
                File.Delete(old);
        }
    }

    private static JsonObject LoadObject(string path)
    {
        if (!File.Exists(path)) return new JsonObject();
        try
        {
            JsonNode? node = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            return node as JsonObject ?? new JsonObject();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("无法解析现有清单: " + ex.Message, ex);
        }
    }

    private static void Apply(JsonObject root, AppManifest manifest)
    {
        root["schema"] = manifest.Schema;
        root["id"] = manifest.Id;
        root["name"] = manifest.Name;
        SetString(root, "description", manifest.Description);
        root["group"] = string.IsNullOrWhiteSpace(manifest.Group) ? "未分组" : manifest.Group;
        root["order"] = manifest.Order;
        SetString(root, "icon", manifest.Icon);
        SetString(root, "workingDirectory", manifest.WorkingDirectory);
        SetString(root, "homeUrl", manifest.HomeUrl);
        SetString(root, "profile", manifest.Profile);
        if (manifest.Elevated) root["elevated"] = true; else root.Remove("elevated");
        if (manifest.Singleton) root.Remove("singleton"); else root["singleton"] = false;

        SetIntArray(root, "ports", manifest.Ports);
        SetStringArray(root, "expectProcess", manifest.ExpectProcess);
        SetStringArray(root, "expectCommandLine", manifest.ExpectCommandLine);
        SetStringArray(root, "expectPath", manifest.ExpectPath);
        SetStringArray(root, "dependsOn", manifest.DependsOn);

        JsonObject run = GetOrCreate(root, "run");
        run["shell"] = manifest.Run.Shell.ToString().ToLowerInvariant();
        SetString(run, "start", manifest.Run.Start);
        SetString(run, "stop", manifest.Run.Stop);
        SetString(run, "restart", manifest.Run.Restart);
        SetString(run, "status", manifest.Run.Status);
        SetString(run, "log", manifest.Run.Log);
        if (manifest.Run.StatusJson) run["statusJson"] = true; else run.Remove("statusJson");
        if (manifest.Run.TimeoutSeconds != 120) run["timeoutSeconds"] = manifest.Run.TimeoutSeconds; else run.Remove("timeoutSeconds");
        WriteEnv(run, manifest.Run.Env);

        if (manifest.Health.Kind == ProbeSpec.KindNone &&
            string.IsNullOrWhiteSpace(manifest.Health.Url) &&
            string.IsNullOrWhiteSpace(manifest.Health.Host) &&
            manifest.Health.Port <= 0 &&
            manifest.Health.Ports.Count == 0)
        {
            root.Remove("health");
        }
        else
        {
            JsonObject health = GetOrCreate(root, "health");
            health["kind"] = manifest.Health.Kind;
            SetString(health, "url", manifest.Health.Url);
            SetString(health, "host", manifest.Health.Host);
            if (manifest.Health.Port > 0) health["port"] = manifest.Health.Port; else health.Remove("port");
            SetIntArray(health, "ports", manifest.Health.Ports);
            if (manifest.Health.TimeoutMs != ProbeSpec.DefaultTimeoutMs)
                health["timeoutMs"] = manifest.Health.TimeoutMs;
            else
                health.Remove("timeoutMs");
            if (manifest.Health.ExpectStatus > 0) health["expectStatus"] = manifest.Health.ExpectStatus;
            else health.Remove("expectStatus");
        }

        JsonObject automation = GetOrCreate(root, "automation");
        automation["allowAutoStart"] = manifest.Automation.AllowAutoStart;
        automation["allowAutoStop"] = manifest.Automation.AllowAutoStop;
        automation["graceSeconds"] = manifest.Automation.GraceSeconds;
        automation["confirmSeconds"] = manifest.Automation.ConfirmSeconds;

        if (manifest.Source is { } source && (!string.IsNullOrWhiteSpace(source.Kind) || !string.IsNullOrWhiteSpace(source.Path)))
        {
            JsonObject sourceObject = GetOrCreate(root, "source");
            SetString(sourceObject, "kind", source.Kind);
            SetString(sourceObject, "path", source.Path);
        }
    }

    private static JsonObject GetOrCreate(JsonObject parent, string name)
    {
        if (parent[name] is JsonObject existing) return existing;
        JsonObject created = new();
        parent[name] = created;
        return created;
    }

    private static void SetString(JsonObject parent, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) parent.Remove(name);
        else parent[name] = value;
    }

    private static void SetStringArray(JsonObject parent, string name, IEnumerable<string> values)
    {
        List<string> list = values.Where(value => !string.IsNullOrWhiteSpace(value)).ToList();
        if (list.Count == 0)
        {
            parent.Remove(name);
            return;
        }

        JsonArray array = new();
        foreach (string value in list) array.Add(value);
        parent[name] = array;
    }

    private static void SetIntArray(JsonObject parent, string name, IEnumerable<int> values)
    {
        List<int> list = values.Distinct().ToList();
        if (list.Count == 0)
        {
            parent.Remove(name);
            return;
        }

        JsonArray array = new();
        foreach (int value in list) array.Add(value);
        parent[name] = array;
    }

    private static void WriteEnv(JsonObject run, Dictionary<string, string> env)
    {
        if (env.Count == 0)
        {
            run.Remove("env");
            return;
        }

        JsonObject map = new();
        foreach (KeyValuePair<string, string> pair in env)
            map[pair.Key] = pair.Value;
        run["env"] = map;
    }
}
