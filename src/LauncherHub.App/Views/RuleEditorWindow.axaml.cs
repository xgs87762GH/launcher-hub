using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LauncherHub.Core;
using LauncherHub.Core.Manifests;

namespace LauncherHub.App.Views;

public partial class RuleEditorWindow : Window
{
    private readonly AutomationRule _rule = new();
    private readonly List<AppManifest> _apps = new();
    private readonly List<AutomationRule> _existing = new();
    private readonly Dictionary<string, CheckBox> _targetBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool _isNew;

    public AutomationRule? SavedRule { get; private set; }

    public RuleEditorWindow()
    {
        InitializeComponent();
        AppTextRendering.Apply(this);
    }

    public RuleEditorWindow(AutomationRule? rule, IReadOnlyList<AppManifest> apps,
        IReadOnlyList<AutomationRule>? existingRules = null) : this()
    {
        _apps.AddRange(apps.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase));
        if (existingRules is not null) _existing.AddRange(existingRules);
        if (rule is not null)
        {
            _rule = AutomationRule.FromMap(rule.ToMap());
            _isNew = false;
            TitleText.Text = "编辑规则";
            Title = "编辑规则 · " + _rule.Name;
        }
        else
        {
            _rule = new AutomationRule { Name = string.Empty };
            _isNew = true;
            TitleText.Text = "新建规则";
        }

        BuildTargets();
        Populate();
    }

    private void BuildTargets()
    {
        TargetPanel.Children.Clear();
        _targetBoxes.Clear();
        foreach (AppManifest app in _apps)
            AddTargetRow(app.Id, app.Name + "  (" + app.Id + ")");

        foreach (string target in _rule.Then.Targets)
        {
            if (!_targetBoxes.ContainsKey(target))
                AddTargetRow(target, target + "  （未在当前应用目录中找到）");
        }
    }

    private void AddTargetRow(string id, string label)
    {
        CheckBox box = new()
        {
            Content = label,
            IsChecked = _rule.Then.Targets.Contains(id, StringComparer.OrdinalIgnoreCase),
            Tag = id,
        };
        _targetBoxes[id] = box;
        TargetPanel.Children.Add(box);
    }

    private void Populate()
    {
        NameBox.Text = _rule.Name;
        PriorityBox.Text = _rule.Priority.ToString(CultureInfo.InvariantCulture);
        TriggerBox.SelectedIndex = _rule.When.Kind switch
        {
            TriggerKind.Clock => 1,
            TriggerKind.Process => 2,
            TriggerKind.Idle => 3,
            TriggerKind.HubStart => 4,
            TriggerKind.Manual => 5,
            _ => 0,
        };
        EnabledBox.IsChecked = _rule.Enabled;
        DaysBox.Text = _rule.When.Days;
        StartBox.Text = _rule.When.Start;
        EndBox.Text = _rule.When.End;
        AtBox.Text = _rule.When.At;
        AfterBox.Text = _rule.When.AfterMinutes.ToString(CultureInfo.InvariantCulture);
        ImageBox.Text = _rule.When.Image;
        AppearBox.IsChecked = _rule.When.Appear;
        SceneBox.Text = _rule.When.Scene;
        DesiredBox.SelectedIndex = _rule.Then.Desired switch
        {
            DesiredState.Running => 1,
            DesiredState.Stopped => 2,
            _ => 0,
        };
        ActionBox.SelectedIndex = _rule.Then.Action switch
        {
            RuleActionKind.Start => 1,
            RuleActionKind.Stop => 2,
            RuleActionKind.Restart => 3,
            RuleActionKind.Run => 4,
            _ => 0,
        };
        ExitBox.SelectedIndex = _rule.OnExit == ExitPolicy.Stop ? 1 : 0;
        OnlyBox.SelectedIndex = string.Equals(_rule.Guards.OnlyIfStartedBy, "any", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        GraceBox.Text = _rule.Guards.GraceSeconds.ToString(CultureInfo.InvariantCulture);
        ConfirmBox.Text = _rule.Guards.ConfirmSeconds.ToString(CultureInfo.InvariantCulture);
        IdleBox.Text = _rule.Guards.OnlyIfIdleMinutes.ToString(CultureInfo.InvariantCulture);
        FailuresBox.Text = _rule.Limits.MaxFailures.ToString(CultureInfo.InvariantCulture);
        BackoffBox.Text = _rule.Limits.BackoffSeconds.ToString(CultureInfo.InvariantCulture);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            AutomationRule edited = AutomationRule.FromMap(_rule.ToMap());
            edited.Name = (NameBox.Text ?? string.Empty).Trim();
            if (edited.Name.Length == 0) throw new FormatException("名称不能为空。");
            if (_isNew)
                edited.Id = AutomationRules.NewId(edited.Name, _existing);

            edited.Enabled = EnabledBox.IsChecked == true;
            edited.Priority = ParseInt(PriorityBox.Text, "优先级", -10000, 10000);
            edited.When.Kind = TriggerBox.SelectedIndex switch
            {
                1 => TriggerKind.Clock,
                2 => TriggerKind.Process,
                3 => TriggerKind.Idle,
                4 => TriggerKind.HubStart,
                5 => TriggerKind.Manual,
                _ => TriggerKind.Window,
            };
            edited.When.Days = (DaysBox.Text ?? string.Empty).Trim();
            edited.When.Start = (StartBox.Text ?? string.Empty).Trim();
            edited.When.End = (EndBox.Text ?? string.Empty).Trim();
            edited.When.At = (AtBox.Text ?? string.Empty).Trim();
            edited.When.AfterMinutes = ParseInt(AfterBox.Text, "闲置分钟", 1, 1440);
            edited.When.Image = (ImageBox.Text ?? string.Empty).Trim();
            edited.When.Appear = AppearBox.IsChecked == true;
            edited.When.Scene = (SceneBox.Text ?? string.Empty).Trim();
            edited.Then.Desired = DesiredBox.SelectedIndex switch
            {
                1 => DesiredState.Running,
                2 => DesiredState.Stopped,
                _ => DesiredState.None,
            };
            edited.Then.Action = ActionBox.SelectedIndex switch
            {
                1 => RuleActionKind.Start,
                2 => RuleActionKind.Stop,
                3 => RuleActionKind.Restart,
                4 => RuleActionKind.Run,
                _ => RuleActionKind.None,
            };
            edited.OnExit = ExitBox.SelectedIndex == 1 ? ExitPolicy.Stop : ExitPolicy.Leave;
            edited.Guards.OnlyIfStartedBy = OnlyBox.SelectedIndex == 1 ? "any" : "automation";
            edited.Guards.GraceSeconds = ParseInt(GraceBox.Text, "宽限秒数", 0, 3600);
            edited.Guards.ConfirmSeconds = ParseInt(ConfirmBox.Text, "确认秒数", -1, 600);
            edited.Guards.OnlyIfIdleMinutes = ParseInt(IdleBox.Text, "空闲门槛", 0, 1440);
            edited.Limits.MaxFailures = ParseInt(FailuresBox.Text, "最大失败次数", 1, 100);
            edited.Limits.BackoffSeconds = ParseInt(BackoffBox.Text, "退避基数", 5, 3600);

            edited.Then.Targets.Clear();
            foreach (KeyValuePair<string, CheckBox> pair in _targetBoxes)
            {
                if (pair.Value.IsChecked == true) edited.Then.Targets.Add(pair.Key);
            }

            AutomationConfig candidate = new() { Enabled = true };
            candidate.Rules.Add(edited);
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

            SavedRule = edited;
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
}
