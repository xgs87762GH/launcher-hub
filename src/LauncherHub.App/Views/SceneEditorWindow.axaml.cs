using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LauncherHub.Core;
using LauncherHub.Core.Manifests;

namespace LauncherHub.App.Views;

public partial class SceneEditorWindow : Window
{
    private readonly AutomationScene _scene = new();
    private readonly List<AppManifest> _apps = new();
    private readonly List<AutomationScene> _existing = new();
    private readonly List<TargetRow> _rows = new();
    private readonly bool _isNew;

    public AutomationScene? SavedScene { get; private set; }

    public SceneEditorWindow()
    {
        InitializeComponent();
        AppTextRendering.Apply(this);
    }

    public SceneEditorWindow(AutomationScene? scene, IReadOnlyList<AppManifest> apps,
        IReadOnlyList<AutomationScene>? existingScenes = null) : this()
    {
        _apps.AddRange(apps.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase));
        if (existingScenes is not null) _existing.AddRange(existingScenes);
        if (scene is not null)
        {
            _scene = AutomationScene.FromMap(scene.ToMap());
            _isNew = false;
            TitleText.Text = "编辑场景";
            Title = "编辑场景 · " + _scene.Name;
        }
        else
        {
            _scene = new AutomationScene { Name = string.Empty };
            _isNew = true;
            TitleText.Text = "新建场景";
        }

        BuildTargets();
        NameBox.Text = _scene.Name;
        OrderBox.Text = _scene.Order.ToString(CultureInfo.InvariantCulture);
        EnabledBox.IsChecked = _scene.Enabled;
    }

    private void BuildTargets()
    {
        TargetPanel.Children.Clear();
        _rows.Clear();
        foreach (AppManifest app in _apps)
            AddRow(app.Id, app.Name + "  (" + app.Id + ")");

        foreach (SceneTarget target in _scene.Targets)
        {
            if (_rows.All(row => !string.Equals(row.Id, target.Target, StringComparison.OrdinalIgnoreCase)))
                AddRow(target.Target, target.Target + "  （未在当前应用目录中找到）");
        }
    }

    private void AddRow(string id, string label)
    {
        SceneTarget? target = _scene.Targets.FirstOrDefault(item =>
            string.Equals(item.Target, id, StringComparison.OrdinalIgnoreCase));
        CheckBox box = new()
        {
            Content = label,
            IsChecked = target is not null,
        };
        ComboBox desired = new()
        {
            ItemsSource = new[] { "运行 · running", "停止 · stopped" },
            SelectedIndex = target?.Desired == DesiredState.Stopped ? 1 : 0,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
        };
        Grid row = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,160"),
            ColumnSpacing = 10,
        };
        Grid.SetColumn(box, 0);
        Grid.SetColumn(desired, 1);
        row.Children.Add(box);
        row.Children.Add(desired);
        TargetPanel.Children.Add(row);
        _rows.Add(new TargetRow(id, box, desired));
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            AutomationScene edited = AutomationScene.FromMap(_scene.ToMap());
            edited.Name = (NameBox.Text ?? string.Empty).Trim();
            if (edited.Name.Length == 0) throw new FormatException("名称不能为空。");
            if (_isNew)
                edited.Id = AutomationRules.NewSceneId(edited.Name, _existing);
            edited.Enabled = EnabledBox.IsChecked == true;
            edited.Order = ParseInt(OrderBox.Text, "排序", 0, 100000);
            edited.Targets.Clear();
            foreach (TargetRow row in _rows)
            {
                if (row.Box.IsChecked != true) continue;
                edited.Targets.Add(new SceneTarget
                {
                    Target = row.Id,
                    Desired = row.Desired.SelectedIndex == 1 ? DesiredState.Stopped : DesiredState.Running,
                });
            }

            AutomationConfig candidate = new() { Enabled = true };
            candidate.Scenes.Add(edited);
            Dictionary<string, AppManifest> apps = _apps.ToDictionary(app => app.Id, StringComparer.OrdinalIgnoreCase);
            List<AutomationIssue> issues = AutomationStore.Validate(candidate, apps);
            string errors = string.Join("；", issues
                .Where(issue => issue.Severity == IssueSeverity.Error)
                .Select(issue => issue.Message));
            if (errors.Length > 0)
            {
                ShowError(errors);
                return;
            }

            SavedScene = edited;
            Close(true);
        }
        catch (FormatException ex)
        {
            ShowError(ex.Message);
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }

    private static int ParseInt(string? text, string label, int minimum, int maximum)
    {
        string value = (text ?? string.Empty).Trim();
        if (value.Length == 0)
            throw new FormatException(label + "不能为空。");
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ||
            number < minimum || number > maximum)
        {
            throw new FormatException(label + "必须是 " + minimum.ToString(CultureInfo.InvariantCulture) +
                                      " 到 " + maximum.ToString(CultureInfo.InvariantCulture) + " 之间的整数。");
        }
        return number;
    }

    private sealed record TargetRow(string Id, CheckBox Box, ComboBox Desired);
}
