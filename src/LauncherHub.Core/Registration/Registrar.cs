using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LauncherHub.Core.Manifests;

namespace LauncherHub.Core.Registration;

public enum RegisterKind
{
    LauncherDir,
    ScriptDir,
    AppShortcut,
    Manifest,
    Rejected,
}

public sealed class RegisterOptions
{
    public bool Overwrite { get; set; }

    public bool DryRun { get; set; }

    public string? Group { get; set; }

    public int Order { get; set; }
}

public sealed class RegisterResult
{
    public string Input { get; set; } = string.Empty;

    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public RegisterKind Kind { get; set; }

    public bool Registered { get; set; }

    public bool Skipped { get; set; }

    public string Reason { get; set; } = string.Empty;

    public string SavedPath { get; set; } = string.Empty;

    public AppManifest? Manifest { get; set; }

    public List<string> Notes { get; } = new();

    public bool Fatal => !Registered && !Skipped;

    public string StatusText => Registered ? "已注册" : Skipped ? "已存在" : "失败";

    public string KindLabel => Kind switch
    {
        RegisterKind.LauncherDir => "启动器目录",
        RegisterKind.ScriptDir => "脚本目录",
        RegisterKind.AppShortcut => "程序/快捷方式",
        RegisterKind.Manifest => "清单文件",
        _ => "已拒绝",
    };
}

public static class Registrar
{
    public static List<RegisterResult> RegisterMany(
        IEnumerable<string> paths,
        string appsDirectory,
        AppCatalogSnapshot snapshot,
        RegisterOptions? options = null,
        IShortcutReader? shortcutReader = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentException.ThrowIfNullOrWhiteSpace(appsDirectory);
        ArgumentNullException.ThrowIfNull(snapshot);
        options ??= new RegisterOptions();
        string appsDir = Path.GetFullPath(appsDirectory);
        List<RegisterResult> results = new();
        RegistryIndex index = new(snapshot.Apps, appsDir);
        foreach (string raw in paths)
        {
            string input = (raw ?? string.Empty).Trim().Trim('"');
            if (input.Length == 0) continue;
            string full;
            try { full = Path.GetFullPath(input); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                results.Add(Reject(input, "路径无效: " + ex.Message));
                continue;
            }

            if (Directory.Exists(full)) RegisterDirectory(full, appsDir, index, options, shortcutReader, results);
            else if (File.Exists(full)) RegisterPath(full, appsDir, index, options, shortcutReader, results);
            else results.Add(Reject(full, "路径不存在"));
        }
        return results;
    }

    private static void RegisterDirectory(string dir, string appsDir, RegistryIndex index, RegisterOptions options,
        IShortcutReader? reader, List<RegisterResult> results)
    {
        if (HasLauncherMarker(dir))
        {
            string? start = ShortcutScanner.FindCommand(dir, "start");
            if (start is null && !File.Exists(Path.Combine(dir, "launcher.json")))
            {
                results.Add(Reject(dir, "目录中没有可识别的启动脚本"));
                return;
            }
            ShortcutInfo info = new()
            {
                LinkPath = dir,
                Name = NameForDirectory(dir),
                TargetPath = start ?? dir,
                WorkingDirectory = dir,
            };
            RegisterFromShortcut(info, appsDir, index, options, results, "folder",
                HasLauncherMarker(dir) && File.Exists(Path.Combine(dir, "launcher.json")) ? RegisterKind.LauncherDir : RegisterKind.ScriptDir);
            return;
        }

        string[] links;
        try { links = Directory.GetFiles(dir, "*.lnk", SearchOption.TopDirectoryOnly); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { links = Array.Empty<string>(); }
        if (links.Length > 0)
        {
            foreach (string link in links.OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
                RegisterPath(link, appsDir, index, options, reader, results);
            return;
        }

        List<string> nested = new();
        try
        {
            foreach (string sub in Directory.GetDirectories(dir))
                if (HasLauncherMarker(sub)) nested.Add(sub);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        if (nested.Count > 0)
        {
            foreach (string sub in nested.OrderBy(item => item, StringComparer.OrdinalIgnoreCase))
                RegisterDirectory(sub, appsDir, index, options, reader, results);
            return;
        }
        results.Add(Reject(dir, "这个目录里没有 launcher.json、start 脚本或 .lnk，看不出怎么启动"));
    }

    private static void RegisterPath(string file, string appsDir, RegistryIndex index, RegisterOptions options,
        IShortcutReader? reader, List<RegisterResult> results)
    {
        string ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext == ".json")
        {
            RegisterManifestFile(file, appsDir, index, options, results);
            return;
        }
        if (ext == ".lnk")
        {
            if (reader is null)
            {
                results.Add(Reject(file, "当前平台不支持读取 .lnk 快捷方式"));
                return;
            }
            ShortcutInfo? info = reader.ReadLink(file);
            if (info is null)
            {
                results.Add(Reject(file, "无法解析快捷方式目标"));
                return;
            }
            RegisterFromShortcut(info, appsDir, index, options, results, "shortcut", RegisterKind.AppShortcut);
            return;
        }
        if (ext is ".cmd" or ".bat" or ".ps1" or ".exe" or ".com")
        {
            string workDir = Directory.GetParent(file)?.FullName ?? string.Empty;
            ShortcutInfo info = new()
            {
                LinkPath = file,
                Name = Path.GetFileNameWithoutExtension(file),
                TargetPath = file,
                WorkingDirectory = workDir,
            };
            RegisterFromShortcut(info, appsDir, index, options, results, "file",
                ext is ".cmd" or ".bat" or ".ps1" ? RegisterKind.ScriptDir : RegisterKind.AppShortcut);
            return;
        }
        results.Add(Reject(file, "只支持 .lnk / .cmd / .bat / .ps1 / .exe / .json（拖文件夹也可以）"));
    }

    private static void RegisterManifestFile(string file, string appsDir, RegistryIndex index, RegisterOptions options,
        List<RegisterResult> results)
    {
        AppManifest? manifest = null;
        List<string> errors = new();
        string dir = Path.GetDirectoryName(file) ?? string.Empty;
        if (dir.Length > 0)
        {
            ManifestRepository repository = new(dir);
            AppCatalogSnapshot snapshot = repository.Load();
            manifest = snapshot.Apps.FirstOrDefault(app =>
                string.Equals(Path.GetFullPath(app.ManifestPath), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase));
            if (manifest is null)
            {
                errors.AddRange(snapshot.Issues
                    .Where(issue => issue.Level == ManifestIssueLevel.Error &&
                                    string.Equals(Path.GetFullPath(issue.ManifestPath), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))
                    .Select(issue => issue.Message));
            }
        }
        if (manifest is null)
        {
            RegisterResult bad = Reject(file, errors.Count > 0 ? string.Join("；", errors.Distinct()) : "无法读取清单文件");
            bad.Kind = RegisterKind.Manifest;
            results.Add(bad);
            return;
        }

        AppManifest copy = manifest.Clone();
        copy.Source = new SourceInfo { Kind = "manifest", Path = file };
        Finish(copy, file, appsDir, index, options, results, RegisterKind.Manifest, "已导入清单");
    }

    private static void RegisterFromShortcut(ShortcutInfo info, string appsDir, RegistryIndex index, RegisterOptions options,
        List<RegisterResult> results, string sourceKind, RegisterKind kind)
    {
        ScanCandidate candidate;
        try { candidate = ShortcutScanner.Draft(info); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            results.Add(Reject(info.LinkPath, "推断失败: " + ex.Message));
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            results.Add(Reject(info.LinkPath, "推断失败: " + ex.Message));
            return;
        }

        if (candidate.Draft is null)
        {
            results.Add(Reject(info.LinkPath, "无法推断启动命令"));
            return;
        }
        AppManifest manifest = candidate.Draft;
        manifest.Source = new SourceInfo
        {
            Kind = sourceKind,
            Path = Directory.Exists(info.LinkPath) ? Path.GetFullPath(info.LinkPath) : Path.GetFullPath(info.LinkPath),
        };
        if (string.IsNullOrWhiteSpace(manifest.Name))
            manifest.Name = FirstName(info);
        Finish(manifest, info.LinkPath, appsDir, index, options, results, kind, null, candidate.Notes);
    }

    private static void Finish(AppManifest manifest, string input, string appsDir, RegistryIndex index, RegisterOptions options,
        List<RegisterResult> results, RegisterKind kind, string? initialNote, IEnumerable<string>? extraNotes = null)
    {
        string? id = index.FindSameSource(manifest);
        bool overwriteThis = id is not null && options.Overwrite;
        if (id is not null && !options.Overwrite)
        {
            RegisterResult skipped = new()
            {
                Input = input,
                Id = id,
                Name = manifest.Name,
                Kind = kind,
                Skipped = true,
                Reason = "已存在同名来源的应用 " + id + "，勾选覆盖可替换",
                Manifest = manifest,
            };
            if (extraNotes is not null) skipped.Notes.AddRange(extraNotes);
            skipped.Notes.AddRange(manifest.Name == string.Empty ? Array.Empty<string>() : Array.Empty<string>());
            results.Add(skipped);
            return;
        }

        string desiredId = manifest.Id;
        if (!IdRules.IsValid(desiredId)) desiredId = IdRules.Slug(manifest.Name);
        if (!overwriteThis && index.ContainsId(desiredId)) desiredId = index.NextId(desiredId);
        if (overwriteThis && id is not null) desiredId = id;
        manifest.Id = desiredId;
        if (string.IsNullOrWhiteSpace(manifest.Name)) manifest.Name = desiredId;
        if (string.IsNullOrWhiteSpace(manifest.Group)) manifest.Group = "未分组";
        if (!string.IsNullOrWhiteSpace(options.Group)) manifest.Group = options.Group!;
        if (options.Order > 0) manifest.Order = options.Order;
        else if (manifest.Order <= 0 || manifest.Order == 100) manifest.Order = index.NextOrder();

        string plannedPath = Path.Combine(appsDir, manifest.Id + ".json");
        manifest.ManifestPath = plannedPath;
        List<ManifestIssue> issues = new(ManifestRepository.ValidateManifest(manifest, plannedPath));
        List<string> errors = issues.Where(issue => issue.Level == ManifestIssueLevel.Error).Select(issue => issue.Message).ToList();
        RegisterResult result = new()
        {
            Input = input,
            Id = manifest.Id,
            Name = manifest.Name,
            Kind = kind,
            Manifest = manifest,
            SavedPath = plannedPath,
        };
        if (!string.IsNullOrWhiteSpace(initialNote)) result.Notes.Add(initialNote!);
        if (extraNotes is not null) result.Notes.AddRange(extraNotes);
        foreach (ManifestIssue issue in issues) result.Notes.Add(issue.Message);
        if (errors.Count > 0)
        {
            result.Reason = "清单校验失败：" + string.Join("；", errors.Distinct());
            results.Add(result);
            return;
        }

        if (options.DryRun)
        {
            result.Registered = true;
            result.Reason = "预览通过，确认后写入 " + plannedPath;
            results.Add(result);
            return;
        }

        try
        {
            Directory.CreateDirectory(appsDir);
            ManifestEditor.Save(manifest, plannedPath);
            result.Registered = true;
            result.Reason = overwriteThis ? "已覆盖现有应用" : "已写入清单";
            index.Add(manifest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            result.Reason = "写入失败: " + ex.Message;
        }
        results.Add(result);
    }

    private static RegisterResult Reject(string input, string reason) => new()
    {
        Input = input,
        Kind = RegisterKind.Rejected,
        Reason = reason,
    };

    private static bool HasLauncherMarker(string dir) =>
        File.Exists(Path.Combine(dir, "launcher.json")) ||
        File.Exists(Path.Combine(dir, "start.cmd")) ||
        File.Exists(Path.Combine(dir, "start.ps1")) ||
        File.Exists(Path.Combine(dir, "start.bat")) ||
        Directory.Exists(Path.Combine(dir, "scripts"));

    private static string NameForDirectory(string dir)
    {
        string name = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(name) ? "应用" : name;
    }

    private static string FirstName(ShortcutInfo info) =>
        !string.IsNullOrWhiteSpace(info.Name) ? info.Name :
        !string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(info.LinkPath)) ? Path.GetFileNameWithoutExtension(info.LinkPath) :
        Path.GetFileNameWithoutExtension(info.TargetPath);

    private sealed class RegistryIndex
    {
        private readonly List<AppManifest> _apps;
        private readonly HashSet<string> _ids = new(StringComparer.OrdinalIgnoreCase);

        public RegistryIndex(IEnumerable<AppManifest> apps, string appsDirectory)
        {
            _apps = apps.Select(app => app.Clone()).ToList();
            foreach (AppManifest app in _apps) _ids.Add(app.Id);
        }

        public bool ContainsId(string id) => _ids.Contains(id);

        public void Add(AppManifest app)
        {
            AppManifest? existing = _apps.FirstOrDefault(item => string.Equals(item.Id, app.Id, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) _apps.Remove(existing);
            _apps.Add(app.Clone());
            _ids.Add(app.Id);
        }

        public string NextId(string baseId)
        {
            string stem = baseId;
            for (int i = 2; i < 10000; i++)
            {
                string candidate = stem + "-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (IdRules.IsValid(candidate) && !_ids.Contains(candidate)) return candidate;
            }
            return stem + "-" + Guid.NewGuid().ToString("N")[..6];
        }

        public int NextOrder()
        {
            int max = _apps.Count == 0 ? 90 : _apps.Max(app => app.Order);
            return Math.Max(100, max + 10);
        }

        public string? FindSameSource(AppManifest manifest)
        {
            string sourcePath = manifest.Source?.Path ?? manifest.ManifestPath;
            string sourceDir = SafeDirectory(sourcePath);
            foreach (AppManifest existing in _apps)
            {
                if (string.Equals(existing.Id, manifest.Id, StringComparison.OrdinalIgnoreCase))
                    return existing.Id;
                string existingSource = existing.Source?.Path ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(existingSource) &&
                    string.Equals(SafeFull(existingSource), SafeFull(sourcePath), StringComparison.OrdinalIgnoreCase))
                    return existing.Id;
                if (!string.IsNullOrWhiteSpace(sourceDir) &&
                    string.Equals(SafeFull(existing.EffectiveDirectory), sourceDir, StringComparison.OrdinalIgnoreCase))
                    return existing.Id;
                if (!string.IsNullOrWhiteSpace(manifest.WorkingDirectory) &&
                    string.Equals(SafeFull(existing.EffectiveDirectory), SafeFull(manifest.WorkingDirectory), StringComparison.OrdinalIgnoreCase))
                    return existing.Id;
            }
            return null;
        }

        private static string SafeFull(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try { return Path.GetFullPath(path); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
        }

        private static string SafeDirectory(string? path)
        {
            string full = SafeFull(path);
            if (full.Length == 0) return string.Empty;
            try { return Directory.Exists(full) ? full : Path.GetDirectoryName(full) ?? string.Empty; }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return string.Empty; }
        }
    }
}
