using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LauncherHub.Core.Registration;

namespace LauncherHub.App.Views;

/// <summary>Shows inferred registration drafts and writes only after the user confirms the selection.</summary>
public sealed class RegistrationPreviewWindow : Window
{
    private readonly List<(RegisterResult Result, CheckBox Box)> _rows = new();
    private readonly CheckBox _overwrite;
    private readonly TextBlock _hint;

    public RegistrationPreviewWindow(IReadOnlyList<RegisterResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        Title = "确认导入";
        Width = 760;
        MinWidth = 560;
        Height = 600;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        int selectable = results.Count(result => !result.Fatal);
        StackPanel content = new() { Margin = new Avalonia.Thickness(22), Spacing = 14 };
        content.Children.Add(new TextBlock
        {
            Text = "发现 " + selectable + " 个可导入项",
            FontSize = 21,
            FontWeight = FontWeight.SemiBold,
        });
        content.Children.Add(new TextBlock
        {
            Text = "核对识别结果后确认写入应用清单；不会自动启动应用。",
            Opacity = 0.72,
            TextWrapping = TextWrapping.Wrap,
        });

        StackPanel list = new() { Spacing = 10 };
        foreach (RegisterResult result in results)
        {
            bool canSelect = !result.Fatal;
            CheckBox box = new()
            {
                IsChecked = canSelect,
                IsEnabled = canSelect,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Avalonia.Thickness(0, 2, 10, 0),
            };
            _rows.Add((result, box));

            StackPanel text = new() { Spacing = 3 };
            string title = string.IsNullOrWhiteSpace(result.Name) ? result.Input : result.Name;
            text.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });
            string meta = result.KindLabel + " · " + (string.IsNullOrWhiteSpace(result.Id) ? "未生成 ID" : result.Id) +
                          " · " + result.StatusText;
            text.Children.Add(new TextBlock { Text = meta, FontSize = 12, Opacity = 0.74, TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrWhiteSpace(result.Input))
                text.Children.Add(new TextBlock { Text = "来源：" + result.Input, FontSize = 11.5, Opacity = 0.62, TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrWhiteSpace(result.Reason))
                text.Children.Add(new TextBlock { Text = result.Reason, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            if (result.Manifest is not null)
            {
                string command = result.Manifest.Run.Start ?? "（未识别启动命令）";
                text.Children.Add(new TextBlock
                {
                    Text = "启动：" + command,
                    FontSize = 12,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            if (result.Notes.Count > 0)
            {
                text.Children.Add(new TextBlock
                {
                    Text = string.Join("；", result.Notes.Where(note => !string.IsNullOrWhiteSpace(note)).Distinct()),
                    FontSize = 11.5,
                    Opacity = 0.72,
                    TextWrapping = TextWrapping.Wrap,
                });
            }

            Grid row = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            row.Children.Add(box);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            Border card = new()
            {
                Child = row,
                Padding = new Avalonia.Thickness(14, 11),
                BorderThickness = new Avalonia.Thickness(1),
                BorderBrush = Brushes.Gray,
                CornerRadius = new Avalonia.CornerRadius(8),
            };
            list.Children.Add(card);
        }

        content.Children.Add(new ScrollViewer
        {
            Content = list,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            MaxHeight = 380,
        });
        _overwrite = new CheckBox
        {
            Content = "覆盖已存在同名应用",
            IsChecked = false,
        };
        content.Children.Add(_overwrite);
        _hint = new TextBlock { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
        content.Children.Add(_hint);

        StackPanel buttons = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
        };
        Button cancel = new() { Content = "取消", MinWidth = 88, IsCancel = true };
        Button confirm = new() { Content = "确认导入", MinWidth = 104, IsDefault = true };
        cancel.Click += (_, _) => Close(false);
        confirm.Click += (_, _) =>
        {
            if (SelectedPaths.Count == 0)
            {
                _hint.Text = "请至少勾选一个可导入项。";
                return;
            }
            Close(true);
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        content.Children.Add(buttons);
        Content = content;
    }

    public IReadOnlyList<string> SelectedPaths =>
        _rows.Where(row => row.Box.IsChecked == true && !row.Result.Fatal)
            .Select(row => row.Result.Input)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public bool Overwrite => _overwrite.IsChecked == true;
}
