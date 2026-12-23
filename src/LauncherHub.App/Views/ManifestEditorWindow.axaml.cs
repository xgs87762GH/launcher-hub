using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LauncherHub.Core.Manifests;

namespace LauncherHub.App.Views;

public partial class ManifestEditorWindow : Window
{
    private readonly AppManifest? _manifest;
    private readonly string _sourcePath = string.Empty;

    public string? SavedId { get; private set; }

    public ManifestEditorWindow()
    {
        InitializeComponent();
        AppTextRendering.Apply(this);
    }

    public ManifestEditorWindow(AppManifest manifest) : this()
    {
        ArgumentNullException.ThrowIfNull(manifest);
        _manifest = manifest.Clone();
        _sourcePath = manifest.ManifestPath;
        Populate(_manifest);
    }

    private void Populate(AppManifest app)
    {
        IdBox.Text = app.Id;
        NameBox.Text = app.Name;
        DescriptionBox.Text = app.Description ?? string.Empty;
        GroupBox.Text = app.Group;
        OrderBox.Text = app.Order.ToString(CultureInfo.InvariantCulture);
        ProfileBox.SelectedIndex = app.Profile?.Trim().ToLowerInvariant() switch
        {
            AppManifest.ProfileService => 1,
            AppManifest.ProfileProcess => 2,
            AppManifest.ProfileAction => 3,
            _ => 0,
        };
        WorkingDirectoryBox.Text = app.WorkingDirectory ?? string.Empty;
        ShellBox.SelectedIndex = app.Run.Shell switch
        {
            ShellKind.Cmd => 1,
            ShellKind.Direct => 2,
            _ => 0,
        };
        StartBox.Text = app.Run.Start ?? string.Empty;
        StopBox.Text = app.Run.Stop ?? string.Empty;
        RestartBox.Text = app.Run.Restart ?? string.Empty;
        StatusBox.Text = app.Run.Status ?? string.Empty;
        LogBox.Text = app.Run.Log ?? string.Empty;
        TimeoutBox.Text = app.Run.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        StatusJsonBox.IsChecked = app.Run.StatusJson;
        PortsBox.Text = string.Join(", ", app.Ports);
        HomeUrlBox.Text = app.HomeUrl ?? string.Empty;
        HealthKindBox.SelectedIndex = app.Health.Kind switch
        {
            ProbeSpec.KindHttp => 1,
            ProbeSpec.KindTcp => 2,
            ProbeSpec.KindPort => 3,
            _ => 0,
        };
        HealthUrlBox.Text = app.Health.Url ?? string.Empty;
        HealthHostBox.Text = app.Health.Host ?? string.Empty;
        HealthPortBox.Text = app.Health.Port > 0 ? app.Health.Port.ToString(CultureInfo.InvariantCulture) : string.Empty;
        HealthPortsBox.Text = string.Join(", ", app.Health.Ports);
        ProcessBox.Text = string.Join(Environment.NewLine, app.ExpectProcess);
        DependsOnBox.Text = string.Join(", ", app.DependsOn);
        AllowAutoStartBox.IsChecked = app.Automation.AllowAutoStart;
        AllowAutoStopBox.IsChecked = app.Automation.AllowAutoStop;
        GraceBox.Text = app.Automation.GraceSeconds.ToString(CultureInfo.InvariantCulture);
        ConfirmBox.Text = app.Automation.ConfirmSeconds.ToString(CultureInfo.InvariantCulture);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        if (_manifest is null) return;
        try
        {
            AppManifest edited = _manifest.Clone();
            edited.Id = (IdBox.Text ?? string.Empty).Trim();
            edited.Name = (NameBox.Text ?? string.Empty).Trim();
            edited.Description = BlankToNull(DescriptionBox.Text);
            edited.Group = BlankToNull(GroupBox.Text) ?? "未分组";
            edited.Order = ParseInt(OrderBox.Text, "排序", 0, 100000);
            edited.Profile = ProfileBox.SelectedIndex switch
            {
                1 => AppManifest.ProfileService,
                2 => AppManifest.ProfileProcess,
                3 => AppManifest.ProfileAction,
                _ => null,
            };
            edited.WorkingDirectory = BlankToNull(WorkingDirectoryBox.Text);
            edited.Run.Shell = ShellBox.SelectedIndex switch
            {
                1 => ShellKind.Cmd,
                2 => ShellKind.Direct,
                _ => ShellKind.PowerShell,
            };
            edited.Run.Start = BlankToNull(StartBox.Text);
            edited.Run.Stop = BlankToNull(StopBox.Text);
            edited.Run.Restart = BlankToNull(RestartBox.Text);
            edited.Run.Status = BlankToNull(StatusBox.Text);
            edited.Run.Log = BlankToNull(LogBox.Text);
            edited.Run.TimeoutSeconds = ParseInt(TimeoutBox.Text, "超时", 1, 3600);
            edited.Run.StatusJson = StatusJsonBox.IsChecked == true;

            int oldPrimaryPort = edited.Ports.Count > 0 ? edited.Ports[0] : 0;
            List<int> ports = ParsePorts(PortsBox.Text, "端口");
            int newPrimaryPort = ports.Count > 0 ? ports[0] : 0;
            edited.Ports.Clear();
            edited.Ports.AddRange(ports);
            edited.HomeUrl = BlankToNull(HomeUrlBox.Text);
            edited.Health.Url = BlankToNull(HealthUrlBox.Text);
            if (oldPrimaryPort > 0 && newPrimaryPort > 0)
            {
                edited.HomeUrl = ReplaceLocalPort(edited.HomeUrl, oldPrimaryPort, newPrimaryPort);
                edited.Health.Url = ReplaceLocalPort(edited.Health.Url, oldPrimaryPort, newPrimaryPort);
            }

            edited.Health.Kind = HealthKindBox.SelectedIndex switch
            {
                1 => ProbeSpec.KindHttp,
                2 => ProbeSpec.KindTcp,
                3 => ProbeSpec.KindPort,
                _ => ProbeSpec.KindNone,
            };
            edited.Health.Host = BlankToNull(HealthHostBox.Text);
            edited.Health.Port = string.IsNullOrWhiteSpace(HealthPortBox.Text)
                ? 0
                : ParseInt(HealthPortBox.Text, "检测端口", 1, 65535);
            List<int> healthPorts = ParsePorts(HealthPortsBox.Text, "检测端口列表");
            edited.Health.Ports.Clear();
            edited.Health.Ports.AddRange(healthPorts);
            // Keep the tcp health host/port and the top-level port list consistent when the user
            // only edits the obvious "端口" field; this is the common case for local web apps.
            if (edited.Health.Kind == ProbeSpec.KindTcp && string.IsNullOrWhiteSpace(edited.Health.Host))
                edited.Health.Host = "127.0.0.1";
            if (edited.Health.Kind == ProbeSpec.KindTcp && edited.Health.Port == 0 && newPrimaryPort > 0)
                edited.Health.Port = newPrimaryPort;

            List<string> processes = ParseTextList(ProcessBox.Text);
            edited.ExpectProcess.Clear();
            edited.ExpectProcess.AddRange(processes);
            List<string> dependencies = ParseTextList(DependsOnBox.Text);
            edited.DependsOn.Clear();
            edited.DependsOn.AddRange(dependencies);
            edited.Automation.AllowAutoStart = AllowAutoStartBox.IsChecked == true;
            edited.Automation.AllowAutoStop = AllowAutoStopBox.IsChecked == true;
            edited.Automation.GraceSeconds = ParseInt(GraceBox.Text, "宽限秒数", 0, 3600);
            edited.Automation.ConfirmSeconds = ParseInt(ConfirmBox.Text, "确认秒数", 0, 600);

            string directory = Path.GetDirectoryName(_sourcePath) ?? string.Empty;
            string targetPath = Path.Combine(directory, edited.Id + ".json");
            IReadOnlyList<ManifestIssue> issues = ManifestEditor.Validate(edited, targetPath);
            string errors = string.Join("；", issues
                .Where(issue => issue.Level == ManifestIssueLevel.Error)
                .Select(issue => issue.Message));
            if (errors.Length > 0)
            {
                ShowError(errors);
                return;
            }

            ManifestEditor.Save(edited, targetPath, _sourcePath);
            SavedId = edited.Id;
            Close(true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or
                                       ArgumentException or FormatException)
        {
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }

    private static string? BlankToNull(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static int ParseInt(string? text, string label, int minimum, int maximum)
    {
        string value = (text ?? string.Empty).Trim();
        if (value.Length == 0)
            throw new FormatException(label + "不能为空。");
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ||
            number < minimum || number > maximum)
        {
            throw new FormatException(label + "必须是 " + minimum.ToString(CultureInfo.InvariantCulture) + " 到 " +
                                      maximum.ToString(CultureInfo.InvariantCulture) + " 之间的整数。");
        }

        return number;
    }

    private static List<int> ParsePorts(string? text, string label)
    {
        List<int> result = new();
        foreach (string token in (text ?? string.Empty)
                     .Split([',', ';', ' ', '\t', '\r', '\n', '，', '；'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) ||
                port is < 1 or > 65535)
                throw new FormatException(label + "中的端口无效: " + token);
            if (!result.Contains(port)) result.Add(port);
        }

        return result;
    }

    private static List<string> ParseTextList(string? text)
    {
        return (text ?? string.Empty)
            .Split([',', ';', '\r', '\n', '，', '；'], StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim())
            .Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string? ReplaceLocalPort(string? url, int oldPort, int newPort)
    {
        if (string.IsNullOrWhiteSpace(url) || oldPort <= 0 || newPort <= 0) return url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return url;
        if (!uri.IsLoopback && !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)) return url;
        if (uri.Port != oldPort) return url;
        UriBuilder builder = new(uri) { Port = newPort };
        return builder.Uri.ToString();
    }
}
