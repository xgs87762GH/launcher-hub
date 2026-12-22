using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LauncherHub.Core.Manifests;

public static partial class IdRules
{
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{1,48}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidId();

    public static bool IsValid(string? id) => !string.IsNullOrEmpty(id) && ValidId().IsMatch(id);

    public static string Slug(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "app";
        var builder = new System.Text.StringBuilder();
        foreach (char c in text.Trim().ToLowerInvariant())
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9') builder.Append(c);
            else if (c == ' ' || c == '_' || c == '.' || c == '-') builder.Append('-');
        }
        string slug = builder.ToString().Trim('-');
        while (slug.Contains("--", StringComparison.Ordinal)) slug = slug.Replace("--", "-", StringComparison.Ordinal);
        if (slug.Length == 0) slug = "app";
        if (slug.Length > 40) slug = slug[..40].Trim('-');
        if (!char.IsLetterOrDigit(slug[0])) slug = "app-" + slug;
        return slug;
    }
}

/// <summary>
/// Loads every top-level app manifest from a directory. An application is returned when it has
/// no error-level issue; every problem is reported with the manifest path that caused it.
/// </summary>
public sealed class ManifestRepository : IAppCatalog
{
    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public ManifestRepository(string appsDirectory)
    {
        if (string.IsNullOrWhiteSpace(appsDirectory))
            throw new ArgumentException("An apps directory is required.", nameof(appsDirectory));

        AppsDirectory = Path.GetFullPath(appsDirectory);
    }

    public string AppsDirectory { get; }

    public AppCatalogSnapshot Load()
    {
        if (!Directory.Exists(AppsDirectory))
            return AppCatalogSnapshot.Empty(AppsDirectory);

        List<AppManifest> apps = new();
        List<ManifestIssue> issues = new();
        HashSet<string> seenIds = new(StringComparer.OrdinalIgnoreCase);

        IEnumerable<string> files = Directory.EnumerateFiles(AppsDirectory, "*.json", SearchOption.TopDirectoryOnly)
            .Where(file => !Path.GetFileName(file).StartsWith('_'))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase);

        foreach (string file in files)
        {
            List<ManifestIssue> fileIssues = new();
            AppManifest? manifest = ParseFile(file, fileIssues);
            if (manifest is null)
            {
                issues.AddRange(fileIssues);
                continue;
            }

            Validate(manifest, file, fileIssues);
            if (fileIssues.Any(issue => issue.Level == ManifestIssueLevel.Error))
            {
                issues.AddRange(fileIssues);
                continue;
            }

            if (!seenIds.Add(manifest.Id))
            {
                fileIssues.Add(new ManifestIssue(
                    ManifestIssueLevel.Error,
                    "id 重复: '" + manifest.Id + "'",
                    file));
                issues.AddRange(fileIssues);
                continue;
            }

            issues.AddRange(fileIssues);
            apps.Add(manifest);
        }

        apps.Sort(static (left, right) =>
        {
            int order = left.Order.CompareTo(right.Order);
            if (order != 0) return order;
            return string.Compare(left.DisplayName, right.DisplayName, StringComparison.OrdinalIgnoreCase);
        });

        return new AppCatalogSnapshot(AppsDirectory, apps, issues);
    }

    /// <summary>Validates an edited manifest against the same rules used when loading from disk.</summary>
    public static IReadOnlyList<ManifestIssue> ValidateManifest(AppManifest manifest, string file)
    {
        List<ManifestIssue> issues = new();
        Validate(manifest, file, issues);
        return issues;
    }

    private static AppManifest? ParseFile(string file, List<ManifestIssue> issues)
    {
        string text;
        try
        {
            text = File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Add(new ManifestIssue(ManifestIssueLevel.Error, "无法读取清单: " + ex.Message, file));
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text, ParseOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new ManifestFormatException("根节点必须是 JSON 对象");

            return ParseManifest(document.RootElement, file);
        }
        catch (JsonException ex)
        {
            issues.Add(new ManifestIssue(ManifestIssueLevel.Error, "JSON 解析失败: " + ex.Message, file));
            return null;
        }
        catch (ManifestFormatException ex)
        {
            issues.Add(new ManifestIssue(ManifestIssueLevel.Error, ex.Message, file));
            return null;
        }
    }

    private static AppManifest ParseManifest(JsonElement root, string file)
    {
        AppManifest manifest = new()
        {
            ManifestPath = file,
            Schema = ReadString(root, "schema") ?? AppManifest.CurrentSchema,
            Id = ReadString(root, "id") ?? string.Empty,
            Name = ReadString(root, "name") ?? string.Empty,
            Description = ReadString(root, "description"),
            Group = ReadString(root, "group") ?? "未分组",
            Order = ReadInt(root, "order", 100),
            Icon = ReadString(root, "icon"),
            WorkingDirectory = ReadString(root, "workingDirectory"),
            HomeUrl = ReadString(root, "homeUrl"),
            Profile = ReadString(root, "profile"),
            Elevated = ReadBool(root, "elevated"),
            Singleton = ReadBool(root, "singleton", true),
        };

        manifest.Ports.AddRange(ReadIntList(root, "ports"));
        manifest.ExpectProcess.AddRange(ReadStringList(root, "expectProcess"));
        manifest.ExpectCommandLine.AddRange(ReadStringList(root, "expectCommandLine"));
        manifest.ExpectPath.AddRange(ReadStringList(root, "expectPath"));
        manifest.DependsOn.AddRange(ReadStringList(root, "dependsOn"));

        if (TryGetObject(root, "run", out JsonElement run))
        {
            manifest.Run.Shell = ParseShell(ReadString(run, "shell"));
            manifest.Run.Start = ReadString(run, "start");
            manifest.Run.Stop = ReadString(run, "stop");
            manifest.Run.Restart = ReadString(run, "restart");
            manifest.Run.Status = ReadString(run, "status");
            manifest.Run.Log = ReadString(run, "log");
            manifest.Run.StatusJson = ReadBool(run, "statusJson");
            manifest.Run.TimeoutSeconds = ReadInt(run, "timeoutSeconds", 120);
            foreach (KeyValuePair<string, string> pair in ReadStringMap(run, "env"))
                manifest.Run.Env[pair.Key] = pair.Value;
        }

        if (TryGetObject(root, "health", out JsonElement health))
        {
            manifest.Health.Kind = (ReadString(health, "kind") ?? ProbeSpec.KindNone).ToLowerInvariant();
            manifest.Health.Url = ReadString(health, "url");
            manifest.Health.Host = ReadString(health, "host");
            manifest.Health.Port = ReadInt(health, "port", 0);
            manifest.Health.Ports.AddRange(ReadIntList(health, "ports"));
            manifest.Health.TimeoutMs = ReadInt(health, "timeoutMs", 3000);
            manifest.Health.ExpectStatus = ReadInt(health, "expectStatus", 0);
        }

        if (TryGetObject(root, "automation", out JsonElement automation))
        {
            manifest.Automation.AllowAutoStart = ReadBool(automation, "allowAutoStart", true);
            manifest.Automation.AllowAutoStop = ReadBool(automation, "allowAutoStop");
            manifest.Automation.GraceSeconds = ReadInt(automation, "graceSeconds", 30);
            manifest.Automation.ConfirmSeconds = ReadInt(automation, "confirmSeconds", 60);
        }

        if (TryGetObject(root, "source", out JsonElement source))
        {
            manifest.Source = new SourceInfo
            {
                Kind = ReadString(source, "kind"),
                Path = ReadString(source, "path"),
            };
        }

        return manifest;
    }

    private static void Validate(AppManifest manifest, string file, List<ManifestIssue> issues)
    {
        if (!string.Equals(manifest.Schema, AppManifest.CurrentSchema, StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new ManifestIssue(
                ManifestIssueLevel.Error,
                "未知 schema: " + (string.IsNullOrEmpty(manifest.Schema) ? "(空)" : manifest.Schema) +
                "（期望 " + AppManifest.CurrentSchema + "）",
                file));
        }

        if (!IdRules.IsValid(manifest.Id))
        {
            issues.Add(new ManifestIssue(
                ManifestIssueLevel.Error,
                "id 非法: '" + manifest.Id + "'（需匹配 ^[a-z0-9][a-z0-9._-]{1,48}$）",
                file));
        }

        if (string.IsNullOrWhiteSpace(manifest.Name))
            issues.Add(new ManifestIssue(ManifestIssueLevel.Error, "name 为空", file));

        if (string.IsNullOrWhiteSpace(manifest.Run.Start))
            issues.Add(new ManifestIssue(ManifestIssueLevel.Error, "run.start 为空（没有启动命令就没有意义）", file));

        string fileId = Path.GetFileNameWithoutExtension(file);
        if (!string.IsNullOrEmpty(manifest.Id) &&
            !string.Equals(fileId, manifest.Id, StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new ManifestIssue(
                ManifestIssueLevel.Warning,
                "文件名 '" + fileId + ".json' 与 id '" + manifest.Id + "' 不一致",
                file));
        }

        if (string.IsNullOrWhiteSpace(manifest.WorkingDirectory))
        {
            issues.Add(new ManifestIssue(
                ManifestIssueLevel.Warning,
                "未指定 workingDirectory，将使用 manifest 所在目录",
                file));
        }
        else
        {
            string? directory = ManifestPaths.ResolveDirectory(manifest.WorkingDirectory, file);
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            {
                issues.Add(new ManifestIssue(
                    ManifestIssueLevel.Error,
                    "workingDirectory 不存在: " + (directory ?? manifest.WorkingDirectory),
                    file));
            }
        }

        if (!string.IsNullOrWhiteSpace(manifest.Icon))
        {
            string iconFile = manifest.Icon;
            int comma = iconFile.LastIndexOf(',');
            if (comma > 0 && int.TryParse(
                    iconFile.AsSpan(comma + 1).Trim(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out _))
            {
                iconFile = iconFile.Substring(0, comma).Trim();
            }

            string? icon = ManifestPaths.Resolve(iconFile, file);
            if (icon is not null && !File.Exists(icon))
            {
                issues.Add(new ManifestIssue(
                    ManifestIssueLevel.Warning,
                    "icon 不存在: " + icon,
                    file));
            }
        }

        foreach (int port in manifest.Ports.Concat(manifest.Health.Ports))
        {
            if (port is < 1 or > 65535)
            {
                issues.Add(new ManifestIssue(
                    ManifestIssueLevel.Error,
                    "端口越界: " + port.ToString(CultureInfo.InvariantCulture),
                    file));
                break;
            }
        }

        string healthKind = string.IsNullOrEmpty(manifest.Health.Kind) ? ProbeSpec.KindNone : manifest.Health.Kind;
        if (healthKind is not (ProbeSpec.KindNone or ProbeSpec.KindHttp or ProbeSpec.KindPort or ProbeSpec.KindTcp))
        {
            issues.Add(new ManifestIssue(
                ManifestIssueLevel.Warning,
                "health.kind 未知: '" + healthKind + "'，按 none 处理",
                file));
        }
        else if (healthKind == ProbeSpec.KindHttp && string.IsNullOrWhiteSpace(manifest.Health.Url))
        {
            issues.Add(new ManifestIssue(
                ManifestIssueLevel.Error,
                "health.kind=http 但 url 为空",
                file));
        }
        else if (healthKind == ProbeSpec.KindTcp && !manifest.Health.IsTcp)
        {
            issues.Add(new ManifestIssue(
                ManifestIssueLevel.Error,
                "health.kind=tcp 需要 host 和 port",
                file));
        }

        if (!string.IsNullOrWhiteSpace(manifest.Profile))
        {
            string profile = manifest.Profile.Trim().ToLowerInvariant();
            if (profile is not (AppManifest.ProfileService or AppManifest.ProfileProcess or AppManifest.ProfileAction))
            {
                issues.Add(new ManifestIssue(
                    ManifestIssueLevel.Warning,
                    "profile 未知: '" + manifest.Profile + "'（service|process|action），已按结构推断",
                    file));
            }
            else if (profile == AppManifest.ProfileProcess && manifest.ExpectProcess.Count == 0)
            {
                issues.Add(new ManifestIssue(
                    ManifestIssueLevel.Warning,
                    "profile=process 但没有 expectProcess，状态会一直是「未知」",
                    file));
            }
        }
    }

    private static ShellKind ParseShell(string? value)
    {
        return value?.Trim().ToLowerInvariant() switch
        {
            "cmd" => ShellKind.Cmd,
            "direct" => ShellKind.Direct,
            _ => ShellKind.PowerShell,
        };
    }

    private static bool TryGetObject(JsonElement parent, string name, out JsonElement value)
    {
        if (parent.TryGetProperty(name, out value) && value.ValueKind == JsonValueKind.Object)
            return true;

        if (parent.TryGetProperty(name, out value) && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            throw new ManifestFormatException(name + " 必须是对象");

        value = default;
        return false;
    }

    private static string? ReadString(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            return null;

        if (value.ValueKind != JsonValueKind.String)
            throw new ManifestFormatException(name + " 必须是字符串");

        return value.GetString();
    }

    private static int ReadInt(JsonElement parent, string name, int fallback)
    {
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            return fallback;

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
            throw new ManifestFormatException(name + " 必须是整数");

        return number;
    }

    private static bool ReadBool(JsonElement parent, string name, bool fallback = false)
    {
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            return fallback;

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new ManifestFormatException(name + " 必须是布尔值"),
        };
    }

    private static List<string> ReadStringList(JsonElement parent, string name)
    {
        List<string> result = new();
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            return result;

        if (value.ValueKind != JsonValueKind.Array)
            throw new ManifestFormatException(name + " 必须是字符串数组");

        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw new ManifestFormatException(name + " 必须是字符串数组");
            result.Add(item.GetString() ?? string.Empty);
        }

        return result;
    }

    private static List<int> ReadIntList(JsonElement parent, string name)
    {
        List<int> result = new();
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            return result;

        if (value.ValueKind != JsonValueKind.Array)
            throw new ManifestFormatException(name + " 必须是整数数组");

        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int number))
                throw new ManifestFormatException(name + " 必须是整数数组");
            result.Add(number);
        }

        return result;
    }

    private static Dictionary<string, string> ReadStringMap(JsonElement parent, string name)
    {
        Dictionary<string, string> result = new(StringComparer.OrdinalIgnoreCase);
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            return result;

        if (value.ValueKind != JsonValueKind.Object)
            throw new ManifestFormatException(name + " 必须是字符串映射");

        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
                throw new ManifestFormatException(name + "." + property.Name + " 必须是字符串");
            result[property.Name] = property.Value.GetString() ?? string.Empty;
        }

        return result;
    }

    private sealed class ManifestFormatException : Exception
    {
        public ManifestFormatException(string message) : base(message)
        {
        }
    }
}
