using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LauncherHub.Core.Manifests;

namespace LauncherHub.Core.Registration;

/// <summary>Describes a file shortcut (.lnk) or a path discovered by a platform shortcut provider.</summary>
public sealed class ShortcutInfo
{
    public string LinkPath { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string TargetPath { get; set; } = string.Empty;

    public string WorkingDirectory { get; set; } = string.Empty;

    public string IconLocation { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;
}

/// <summary>A manifest draft inferred from a shortcut, script, executable or launcher folder.</summary>
public sealed class ScanCandidate
{
    public string Kind { get; set; } = string.Empty;

    public ShortcutInfo Shortcut { get; set; } = new();

    public AppManifest Draft { get; set; } = new();

    public List<string> Notes { get; } = new();
}

/// <summary>Platform service that reads .lnk or equivalent shortcut files.</summary>
public interface IShortcutReader
{
    ShortcutInfo? ReadLink(string path);
}

/// <summary>
/// Pure inference rules that turn a dropped item into an application manifest draft. Platform
/// specific shortcut parsing stays behind <see cref="IShortcutReader"/>; this class is reusable on
/// every platform and never touches COM or the registry.
/// </summary>
public static class ShortcutScanner
{
    public static ScanCandidate Draft(ShortcutInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        string target = CleanPath(info.TargetPath);
        if (string.IsNullOrEmpty(target))
            throw new InvalidOperationException("快捷方式没有目标路径");

        string? folder = FindLauncherDirectory(target, info.WorkingDirectory);
        string workDir = folder ?? (Directory.Exists(target) ? target : Path.GetDirectoryName(target) ?? string.Empty);
        if (string.IsNullOrWhiteSpace(workDir))
            workDir = Path.GetDirectoryName(CleanPath(info.LinkPath)) ?? string.Empty;
        if (!string.IsNullOrEmpty(workDir)) workDir = Path.GetFullPath(workDir);

        string name = FirstNonEmpty(info.Name, Path.GetFileNameWithoutExtension(info.LinkPath),
            Path.GetFileNameWithoutExtension(target), "应用");
        AppManifest manifest = new()
        {
            Name = name,
            WorkingDirectory = workDir,
            Profile = "process",
        };

        List<string> notes = new();
        LauncherHints? hints = folder is null ? null : ReadLauncherJson(folder);
        if (hints is not null)
        {
            if (!string.IsNullOrWhiteSpace(hints.Name)) manifest.Name = hints.Name!;
            manifest.Description = hints.Description;
            manifest.Icon = hints.Icon;
            manifest.Group = string.IsNullOrWhiteSpace(hints.Group) ? manifest.Group : hints.Group!;
            manifest.Id = string.IsNullOrWhiteSpace(hints.Id) ? string.Empty : hints.Id!;
            if (!string.IsNullOrWhiteSpace(hints.WorkingDirectory)) manifest.WorkingDirectory = hints.WorkingDirectory;
            if (hints.Ports.Count > 0) manifest.Ports.AddRange(hints.Ports);
            if (hints.Port is > 0 && hints.Port is <= 65535 && !manifest.Ports.Contains(hints.Port.Value))
                manifest.Ports.Add(hints.Port.Value);
            if (!string.IsNullOrWhiteSpace(hints.Host)) manifest.Health.Host = hints.Host;
            if (!string.IsNullOrWhiteSpace(hints.ProcessName)) manifest.ExpectProcess.Add(hints.ProcessName!);
            if (!string.IsNullOrWhiteSpace(hints.Url)) manifest.HomeUrl = hints.Url;
            if (hints.TimeoutSeconds is >= 10 and <= 900) manifest.Run.TimeoutSeconds = hints.TimeoutSeconds.Value;
            notes.Add("已读取 launcher.json");
        }

        string ext = Path.GetExtension(target).ToLowerInvariant();
        bool targetIsExe = ext is ".exe" or ".com";
        bool targetIsCmd = ext is ".cmd" or ".bat";
        bool targetIsPs1 = ext == ".ps1";

        if (Directory.Exists(target))
        {
            // Folder selected directly: look for a start script inside it.
            string? start = FindCommand(target, "start");
            if (start is null)
                throw new InvalidOperationException("目录中没有 launcher.json、start.cmd 或 start.ps1");
            target = start;
            ext = Path.GetExtension(target).ToLowerInvariant();
            targetIsCmd = ext is ".cmd" or ".bat";
            targetIsPs1 = ext == ".ps1";
            targetIsExe = false;
            folder ??= target;
        }

        string? startCommand = hints?.StartCommand;
        if (!string.IsNullOrWhiteSpace(startCommand))
        {
            manifest.Run.Start = startCommand;
            manifest.Run.Shell = DetectShell(startCommand, targetIsCmd ? ShellKind.Cmd : targetIsPs1 ? ShellKind.PowerShell : ShellKind.Direct);
        }
        else if (targetIsCmd)
        {
            manifest.Run.Shell = ShellKind.Cmd;
            manifest.Run.Start = CommandForScript(workDir, target, ShellKind.Cmd);
        }
        else if (targetIsPs1)
        {
            manifest.Run.Shell = ShellKind.PowerShell;
            manifest.Run.Start = CommandForScript(workDir, target, ShellKind.PowerShell);
        }
        else if (targetIsExe || ext is ".jar" or ".py" or ".js")
        {
            manifest.Run.Shell = ShellKind.Direct;
            manifest.Run.Start = Quote(RelativeOrFull(workDir, target));
            if (targetIsExe)
            {
                if (!manifest.ExpectProcess.Contains(Path.GetFileName(target), StringComparer.OrdinalIgnoreCase))
                    manifest.ExpectProcess.Add(Path.GetFileName(target));
            }
            else
            {
                manifest.Run.Shell = Path.GetExtension(target).Equals(".py", StringComparison.OrdinalIgnoreCase)
                    ? ShellKind.Direct : ShellKind.Direct;
            }
        }
        else
        {
            throw new InvalidOperationException("暂不支持该文件类型: " + Path.GetFileName(target));
        }

        if (!string.IsNullOrWhiteSpace(hints?.StopCommand)) manifest.Run.Stop = hints.StopCommand;
        else manifest.Run.Stop = FindSiblingCommand(workDir, "stop");

        if (!string.IsNullOrWhiteSpace(hints?.RestartCommand)) manifest.Run.Restart = hints.RestartCommand;
        else manifest.Run.Restart = FindSiblingCommand(workDir, "restart");

        if (!string.IsNullOrWhiteSpace(hints?.StatusCommand)) manifest.Run.Status = hints.StatusCommand;
        else manifest.Run.Status = FindSiblingCommand(workDir, "status");

        string logDir = Path.Combine(workDir, "logs");
        if (Directory.Exists(logDir)) manifest.Run.Log = "logs";
        else if (!string.IsNullOrWhiteSpace(hints?.Log)) manifest.Run.Log = hints.Log;

        bool serviceLike = manifest.Ports.Count > 0 || (hints?.Port ?? 0) > 0 ||
            !string.IsNullOrWhiteSpace(manifest.HomeUrl);
        if (serviceLike)
        {
            manifest.Profile = "service";
            if (string.IsNullOrWhiteSpace(manifest.Run.Status) && string.IsNullOrWhiteSpace(manifest.Health.Kind))
                notes.Add("检测到端口/地址，但未找到 status 脚本或 health 配置");
        }
        else if (manifest.ExpectProcess.Count > 0)
        {
            manifest.Profile = "process";
        }
        else
        {
            manifest.Profile = "process";
        }

        if (manifest.Ports.Count > 0 && !string.IsNullOrWhiteSpace(manifest.Health.Host) &&
            manifest.Health.Port <= 0)
        {
            manifest.Health.Kind = ProbeSpec.KindPort;
            manifest.Health.Port = manifest.Ports[0];
            if (string.IsNullOrWhiteSpace(manifest.HomeUrl))
                manifest.HomeUrl = "http://" + (manifest.Health.Host ?? "127.0.0.1") + ":" + manifest.Ports[0].ToString(System.Globalization.CultureInfo.InvariantCulture) + "/";
        }
        else if (manifest.Ports.Count > 0 && string.IsNullOrEmpty(manifest.HomeUrl) && hints is not null)
        {
            manifest.Health.Kind = ProbeSpec.KindPort;
            manifest.Health.Port = manifest.Ports[0];
        }

        if (string.IsNullOrWhiteSpace(manifest.Id) || !IdRules.IsValid(manifest.Id))
            manifest.Id = IdRules.Slug(manifest.Name);
        if (string.IsNullOrWhiteSpace(manifest.Group)) manifest.Group = "未分组";
        manifest.Source = new SourceInfo { Kind = folder is not null ? "folder" : "shortcut", Path = CleanPath(info.LinkPath) };
        notes.Add("自动识别已生成草稿，请确认命令与端口");

        ScanCandidate candidate = new()
        {
            Kind = folder is not null ? "launcher-dir" : "app-shortcut",
            Shortcut = info,
            Draft = manifest,
        };
        candidate.Notes.AddRange(notes);
        return candidate;
    }

    public static string? FindLauncherDirectory(string targetPath, string workingDirectory)
    {
        string? dir = Directory.Exists(targetPath)
            ? targetPath
            : Path.GetDirectoryName(CleanPath(targetPath));
        if (string.IsNullOrWhiteSpace(workingDirectory) is false && Directory.Exists(workingDirectory))
            dir ??= workingDirectory;

        string? current = string.IsNullOrWhiteSpace(dir) ? null : Path.GetFullPath(dir);
        for (int depth = 0; depth < 3 && current is not null; depth++)
        {
            if (File.Exists(Path.Combine(current, "launcher.json")) ||
                File.Exists(Path.Combine(current, "start.cmd")) ||
                Directory.Exists(Path.Combine(current, "scripts")))
                return current;
            string? parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) break;
            current = parent;
        }
        return null;
    }

    public static string? FindSiblingCommand(string workDir, string keyword)
    {
        if (string.IsNullOrWhiteSpace(workDir)) return null;
        string? path = FindCommand(workDir, keyword);
        if (path is null) return null;
        ShellKind shell = DetectShellByExtension(path);
        return CommandForScript(workDir, path, shell);
    }

    public static string? FindCommand(string workDir, string keyword)
    {
        if (string.IsNullOrWhiteSpace(workDir) || !Directory.Exists(workDir)) return null;
        string[] dirs = { workDir, Path.Combine(workDir, "scripts") };
        foreach (string dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            string[] exact = { keyword + ".cmd", keyword + ".bat", keyword + ".ps1", keyword + ".exe" };
            foreach (string name in exact)
            {
                string path = Path.Combine(dir, name);
                if (File.Exists(path)) return path;
            }
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (string file in files)
            {
                string stem = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                if (stem.StartsWith(keyword + "-", StringComparison.Ordinal) ||
                    stem.StartsWith(keyword + "_", StringComparison.Ordinal) ||
                    stem.EndsWith("-" + keyword, StringComparison.Ordinal) ||
                    stem.EndsWith("_" + keyword, StringComparison.Ordinal))
                    return file;
            }
            foreach (string file in files)
            {
                if (Path.GetFileNameWithoutExtension(file).Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    return file;
            }
        }
        return null;
    }

    public static ShellKind DetectShellByExtension(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".cmd" or ".bat" => ShellKind.Cmd,
            ".ps1" => ShellKind.PowerShell,
            _ => ShellKind.Direct,
        };

    public static ShellKind DetectShell(string command, ShellKind fallback)
    {
        if (string.IsNullOrWhiteSpace(command)) return fallback;
        if (command.Contains(".cmd", StringComparison.OrdinalIgnoreCase) ||
            command.Contains(".bat", StringComparison.OrdinalIgnoreCase))
            return ShellKind.Cmd;
        if (command.Contains(".ps1", StringComparison.OrdinalIgnoreCase) ||
            command.TrimStart().StartsWith('&'))
            return ShellKind.PowerShell;
        return fallback;
    }

    public static string CommandForScript(string workDir, string scriptPath, ShellKind shell)
    {
        string relative = RelativeOrFull(workDir, scriptPath);
        if (shell == ShellKind.PowerShell)
            return "& '.\\" + relative.Replace('/', '\\') + "'";
        return Quote(relative);
    }

    public static string RelativeOrFull(string workDir, string path)
    {
        string full = Path.GetFullPath(path);
        if (!string.IsNullOrWhiteSpace(workDir))
        {
            try
            {
                string root = Path.GetFullPath(workDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    return full[root.Length..];
            }
            catch (ArgumentException)
            {
            }
        }
        return full;
    }

    private static string Quote(string path) => path.Any(char.IsWhiteSpace) ? "\"" + path + "\"" : path;

    private static string CleanPath(string? path) => (path ?? string.Empty).Trim().Trim('"');

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? "应用";

    private sealed class LauncherHints
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public string? Group { get; set; }
        public string? Icon { get; set; }
        public string? WorkingDirectory { get; set; }
        public string? Host { get; set; }
        public int? Port { get; set; }
        public List<int> Ports { get; } = new();
        public string? Url { get; set; }
        public string? StartCommand { get; set; }
        public string? StopCommand { get; set; }
        public string? RestartCommand { get; set; }
        public string? StatusCommand { get; set; }
        public string? ProcessName { get; set; }
        public int? TimeoutSeconds { get; set; }
        public string? Log { get; set; }
    }

    private static LauncherHints? ReadLauncherJson(string folder)
    {
        string file = Path.Combine(folder, "launcher.json");
        if (!File.Exists(file)) return null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            LauncherHints hints = new();
            hints.Id = Str(root, "id");
            hints.Name = Str(root, "name") ?? Str(root, "displayName");
            hints.Description = Str(root, "description");
            hints.Group = Str(root, "group");
            hints.Icon = Str(root, "icon");
            hints.WorkingDirectory = Str(root, "workingDirectory");
            hints.Host = Str(root, "host");
            hints.Url = Str(root, "url");
            hints.StartCommand = Str(root, "startCommand");
            hints.StopCommand = Str(root, "stopCommand");
            hints.RestartCommand = Str(root, "restartCommand");
            hints.StatusCommand = Str(root, "statusCommand");
            hints.ProcessName = Str(root, "processName");
            hints.Log = Str(root, "log");
            hints.Port = Int(root, "port");
            if (Int(root, "timeoutSeconds") is int timeout) hints.TimeoutSeconds = timeout;
            if (root.TryGetProperty("ports", out JsonElement ports) && ports.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in ports.EnumerateArray())
                    if (item.TryGetInt32(out int port) && port is > 0 and <= 65535) hints.Ports.Add(port);
            }
            return hints;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static int? Int(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)
            ? number : null;
}
