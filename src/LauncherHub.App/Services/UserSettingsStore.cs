using System;
using System.IO;
using System.Text.Json;
using LauncherHub.Core.IO;

namespace LauncherHub.App.Services;

public sealed class DesktopUserSettings
{
    public string Theme { get; set; } = "System";

    public bool MinimizeToTrayOnClose { get; set; } = true;

    public bool CheckUpdateOnStartup { get; set; } = true;

    public bool NotifyOnUpdate { get; set; } = true;

    public bool AutoUpdate { get; set; } = true;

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
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(settings, SerializerOptions));
    }

    public static string NormalizeTheme(string? theme)
    {
        return theme switch
        {
            "Light" => "Light",
            "Dark" => "Dark",
            _ => "System",
        };
    }
}
