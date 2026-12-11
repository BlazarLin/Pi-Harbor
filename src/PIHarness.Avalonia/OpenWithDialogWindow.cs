// Created: 2026-12-11
// Purpose: Cross-platform "选择打开方式" dialog listing discovered local applications
//          and allowing the user to pick a custom executable on Windows or Ubuntu/Linux.

using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using PIHarness.App.Presentation;

namespace PIHarness.Avalonia;

public sealed class OpenWithDialogWindow : Window
{
    private readonly string _filePath;
    private readonly ListBox _appList;
    private readonly TextBox _customExecutableBox;

    public string? SelectedExecutable { get; private set; }

    public OpenWithDialogWindow(string filePath, IReadOnlyList<FileOpenAppOption> apps)
    {
        _filePath = filePath;
        Title = "选择打开方式";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Application.Current?.TryFindResource("WindowBrush", out var bg) == true && bg is IBrush bgBrush
            ? bgBrush
            : new SolidColorBrush(Color.Parse("#0D0F14"));
        Foreground = Application.Current?.TryFindResource("PrimaryTextBrush", out var fg) == true && fg is IBrush fgBrush
            ? fgBrush
            : new SolidColorBrush(Color.Parse("#EDF0F7"));
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI, Noto Sans CJK SC, Noto Sans SC, WenQuanYi Micro Hei, Inter");
        FontSize = 13;

        var fileName = Path.GetFileName(filePath);
        _appList = new ListBox
        {
            ItemsSource = apps,
            MaxHeight = 220,
            Background = new SolidColorBrush(Color.Parse("#161A23")),
            BorderBrush = new SolidColorBrush(Color.Parse("#252A36")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(4),
        };
        if (apps.Count > 0)
        {
            _appList.SelectedIndex = 0;
        }

        _appList.ItemTemplate = new FuncDataTemplate<FileOpenAppOption>((option, _) =>
        {
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Margin = new Thickness(6, 4),
            };
            var left = new StackPanel { Spacing = 2 };
            left.Children.Add(new TextBlock
            {
                Text = option?.DisplayName ?? string.Empty,
                FontWeight = FontWeight.SemiBold,
            });
            left.Children.Add(new TextBlock
            {
                Text = option?.ExecutablePath ?? string.Empty,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.Parse("#667085")),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var badge = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#242B49")),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = option?.Category ?? "应用",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.Parse("#8590FF")),
                },
            };
            Grid.SetColumn(badge, 1);
            grid.Children.Add(left);
            grid.Children.Add(badge);
            return grid;
        });

        _appList.DoubleTapped += (_, _) => ConfirmSelection();

        _customExecutableBox = new TextBox
        {
            PlaceholderText = OperatingSystem.IsWindows()
                ? "或输入/浏览可执行程序路径（如 Code.exe）…"
                : "或输入/浏览可执行程序路径（如 /usr/bin/code）…",
            Padding = new Thickness(9, 6),
        };
        _customExecutableBox.Classes.Add("harbor");

        var browseButton = new Button
        {
            Content = "浏览…",
            Padding = new Thickness(12, 6),
        };
        browseButton.Classes.Add("flat");
        browseButton.Click += OnBrowseExecutableClick;

        var customRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,8,Auto"),
        };
        customRow.Children.Add(_customExecutableBox);
        Grid.SetColumn(browseButton, 2);
        customRow.Children.Add(browseButton);

        var cancelButton = new Button
        {
            Content = "取消",
            Padding = new Thickness(14, 7),
        };
        cancelButton.Classes.Add("flat");
        cancelButton.Click += (_, _) => Close(false);

        var openButton = new Button
        {
            Content = "以此程序打开",
            Padding = new Thickness(16, 7),
        };
        openButton.Classes.Add("accent");
        openButton.Click += (_, _) => ConfirmSelection();

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 8, 0, 0),
            Children = { cancelButton, openButton },
        };

        var root = new StackPanel
        {
            Margin = new Thickness(20, 18),
            Spacing = 10,
            Children =
            {
                new TextBlock
                {
                    Text = $"打开文件：{fileName}",
                    FontSize = 15,
                    FontWeight = FontWeight.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                new TextBlock
                {
                    Text = _filePath,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.Parse("#98A2B3")),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                new TextBlock
                {
                    Text = apps.Count > 0 ? "已检测到的本机程序" : "未自动检测到常用编辑器，请在下方指定程序",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.Parse("#98A2B3")),
                    Margin = new Thickness(0, 4, 0, 0),
                },
                _appList,
                new TextBlock
                {
                    Text = "自定义程序",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.Parse("#98A2B3")),
                    Margin = new Thickness(0, 2, 0, 0),
                },
                customRow,
                buttonRow,
            },
        };

        Content = root;
    }

    private async void OnBrowseExecutableClick(object? sender, RoutedEventArgs args)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择用于打开文件的应用程序",
            AllowMultiple = false,
            FileTypeFilter = OperatingSystem.IsWindows()
                ? [new FilePickerFileType("可执行程序") { Patterns = ["*.exe", "*.cmd", "*.bat"] }, FilePickerFileTypes.All]
                : [FilePickerFileTypes.All],
        });
        if (files.Count > 0)
        {
            var path = files[0].TryGetLocalPath() ?? files[0].Path.LocalPath;
            if (!string.IsNullOrWhiteSpace(path))
            {
                _customExecutableBox.Text = path;
            }
        }
    }

    private void ConfirmSelection()
    {
        if (!string.IsNullOrWhiteSpace(_customExecutableBox.Text))
        {
            SelectedExecutable = _customExecutableBox.Text.Trim();
            Close(true);
            return;
        }

        if (_appList.SelectedItem is FileOpenAppOption option)
        {
            SelectedExecutable = option.ExecutablePath;
            Close(true);
        }
    }
}
