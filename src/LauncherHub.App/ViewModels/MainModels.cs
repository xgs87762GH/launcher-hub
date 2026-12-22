using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using LauncherHub.Core.Manifests;

namespace LauncherHub.App.ViewModels;

public sealed class MetricItem
{
    public MetricItem(string label, string value, string hint)
    {
        Label = label;
        Value = value;
        Hint = hint;
    }

    public string Label { get; }

    public string Value { get; }

    public string Hint { get; }
}

public sealed class IssueItemViewModel
{
    private static readonly Geometry ErrorGeometry = StreamGeometry.Parse("M12 2 1 21h22L12 2zm1 15h-2v-2h2v2zm0-4h-2V9h2v4z");
    private static readonly Geometry WarningGeometry = StreamGeometry.Parse("M1 21h22L12 2 1 21zm12-3h-2v-2h2v2zm0-4h-2V9h2v5z");
    private static readonly Geometry InfoGeometry = StreamGeometry.Parse("M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm1 15h-2v-6h2v6zm0-8h-2V7h2v2z");

    public IssueItemViewModel(ManifestIssue issue)
    {
        Level = issue.Level;
        Message = issue.Message;
        ManifestPath = issue.ManifestPath;
        Geometry = issue.Level switch
        {
            ManifestIssueLevel.Error => ErrorGeometry,
            ManifestIssueLevel.Warning => WarningGeometry,
            _ => InfoGeometry,
        };
    }

    public ManifestIssueLevel Level { get; }

    public string Message { get; }

    public string ManifestPath { get; }

    public Geometry Geometry { get; }

    public bool IsError => Level == ManifestIssueLevel.Error;
}

public sealed class NavItem
{
    public NavItem(string title, ViewModelBase page, Geometry icon)
    {
        Title = title;
        Page = page;
        Icon = icon;
    }

    public string Title { get; }

    public ViewModelBase Page { get; }

    public Geometry Icon { get; }
}

public sealed partial class AppItemViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(IsDegraded))]
    [NotifyPropertyChangedFor(nameof(IsStopped))]
    private AppRunState _state = AppRunState.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateSummary))]
    private string _stateDetail = "尚未探测";

    public AppItemViewModel(AppManifest manifest)
    {
        Manifest = manifest;
    }

    public AppManifest Manifest { get; }

    public string StateText => State switch
    {
        AppRunState.Running => "运行中",
        AppRunState.Degraded => "异常",
        AppRunState.Stopped => "已停止",
        AppRunState.Starting => "启动中",
        AppRunState.Stopping => "停止中",
        AppRunState.Error => "错误",
        _ => "未知",
    };

    public bool IsRunning => State == AppRunState.Running;

    public bool IsDegraded => State == AppRunState.Degraded;

    public bool IsStopped => State == AppRunState.Stopped;

    public string StateSummary => StateDetail.Length == 0 ? StateText : StateText + " · " + StateDetail;

    public string Id => Manifest.Id;

    public string Name => Manifest.DisplayName;

    public string Group => string.IsNullOrWhiteSpace(Manifest.Group) ? "未分组" : Manifest.Group;

    public string Description => string.IsNullOrWhiteSpace(Manifest.Description) ? "没有填写说明" : Manifest.Description.Trim();

    public string Letter
    {
        get
        {
            string name = Name.Trim();
            return name.Length == 0 ? "?" : name.Substring(0, 1).ToUpperInvariant();
        }
    }

    public string ProfileText => Manifest.EffectiveProfile switch
    {
        AppProfile.Service => "服务",
        AppProfile.Process => "进程",
        _ => "动作",
    };

    public string ProfileKey => Manifest.EffectiveProfile switch
    {
        AppProfile.Service => "service",
        AppProfile.Process => "process",
        _ => "action",
    };

    public string PortsText => Manifest.AllPorts().Any()
        ? string.Join(", ", Manifest.AllPorts().Select(port => port.ToString(System.Globalization.CultureInfo.InvariantCulture)))
        : "—";

    public string Subtitle
    {
        get
        {
            List<string> parts = new() { ProfileText, Group };
            if (Manifest.AllPorts().Any()) parts.Add("端口 " + PortsText);
            return string.Join("  ·  ", parts);
        }
    }

    public string StateOrMeta => Manifest.Run.Start ?? "未配置启动命令";

    public string WorkingDirectory => Manifest.EffectiveDirectory;

    public string HomeUrl => string.IsNullOrWhiteSpace(Manifest.HomeUrl) ? "—" : Manifest.HomeUrl!;

    public bool HasHomeUrl => !string.IsNullOrWhiteSpace(Manifest.HomeUrl);

    public string ManifestPath => Manifest.ManifestPath;

    public string AutomationText =>
        (Manifest.Automation.AllowAutoStart ? "允许自动启动" : "禁止自动启动") + "， " +
        (Manifest.Automation.AllowAutoStop ? "允许自动停止" : "禁止自动停止");

    public string DependsOnText => Manifest.DependsOnText.Length == 0 ? "—" : Manifest.DependsOnText;

    public string SettingsText
    {
        get
        {
            List<string> parts = new();
            if (Manifest.Singleton) parts.Add("单实例");
            if (Manifest.Elevated) parts.Add("需要管理员");
            if (Manifest.DependsOn.Count > 0) parts.Add("依赖 " + Manifest.DependsOnText);
            return parts.Count == 0 ? "—" : string.Join(" · ", parts);
        }
    }

    public string CommandsText
    {
        get
        {
            List<string> lines = new();
            AppendCommand(lines, "启动", Manifest.Run.Start);
            AppendCommand(lines, "停止", Manifest.Run.Stop);
            AppendCommand(lines, "重启", Manifest.Run.Restart);
            AppendCommand(lines, "状态", Manifest.Run.Status);
            if (!string.IsNullOrWhiteSpace(Manifest.Run.Log))
                lines.Add("日志    " + Manifest.Run.Log);
            if (lines.Count == 0) lines.Add("未配置命令");
            return string.Join(Environment.NewLine, lines);
        }
    }

    private static void AppendCommand(List<string> lines, string label, string? command)
    {
        if (!string.IsNullOrWhiteSpace(command))
            lines.Add(label + "    " + command);
    }
}
