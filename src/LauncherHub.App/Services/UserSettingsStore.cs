using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using LauncherHub.Core.IO;

namespace LauncherHub.App.Services;

public sealed class DesktopUserSettings
{
    /// <summary>Defaults to the Aurora dark theme; "System" and "Light" remain available.</summary>
    public string Theme { get; set; } = "Dark";

    public bool MinimizeToTrayOnClose { get; set; } = true;

    public bool CheckUpdateOnStartup { get; set; } = true;

    public bool NotifyOnUpdate { get; set; } = true;

    public bool AutoUpdate { get; set; } = true;

    /// <summary>Whether GitHub release downloads go through accelerator mirrors before direct.</summary>
    public bool UseUpdateMirrors { get; set; } = true;

    /// <summary>Mirror prefix list, one per line. Blank means the built-in defaults (gh-proxy.com, ghfast.top).</summary>
    public string UpdateMirrors { get; set; } = string.Empty;

    public string UpdateProxy { get; set; } = string.Empty;

    public string UpdateFeed { get; set; } = string.Empty;
}

/// <summary>Stores small cross-platform UI preferences separately from the legacy settings file.</summary>
public sealed class UserSettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;

    public UserSettingsStore(string path)
    {
        _path = path;
    }

    public string Path => _path;

    public DesktopUserSettings Load()
    {
        try
        {
            if (!File.Exists(_path)) return new DesktopUserSettings();
            DesktopUserSettings? settings = JsonSerializer.Deserialize<DesktopUserSettings>(
                File.ReadAllText(_path), SerializerOptions);
            DesktopUserSettings result = settings ?? new DesktopUserSettings();
            result.Theme = NormalizeTheme(result.Theme);
            result.UpdateFeed = (result.UpdateFeed ?? string.Empty).Trim();
            result.UpdateProxy = (result.UpdateProxy ?? string.Empty).Trim();
            result.UpdateMirrors = NormalizeMirrors(result.UpdateMirrors);
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLog.Warn("读取桌面设置失败，已使用默认值: " + ex.Message);
            return new DesktopUserSettings();
        }
    }

    public void Save(DesktopUserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Theme = NormalizeTheme(settings.Theme);
        settings.UpdateFeed = (settings.UpdateFeed ?? string.Empty).Trim();
        settings.UpdateProxy = (settings.UpdateProxy ?? string.Empty).Trim();
        settings.UpdateMirrors = NormalizeMirrors(settings.UpdateMirrors);
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(settings, SerializerOptions));
    }

    /// <summary>Keeps user-entered mirror lines but trims each line and drops blank ones.</summary>
    public static string NormalizeMirrors(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        IEnumerable<string> lines = value!
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0);
        return string.Join("\n", lines);
    }

    public static string NormalizeTheme(string? theme)
    {
        return theme switch
        {
            "System" => "System",
            "Light" => "Light",
            _ => "Dark",
        };
    }
}
