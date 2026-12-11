// Created: 2026-12-11
// Purpose: Management and shell lifecycle partial for MainWindow: Overview dashboard,
//          sidebar filters/archiving/unread/folder actions, new-session submenu,
//          SettingsWindow integration, WindowLayout persistence, and TrayIcon lifecycle.

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using PIHarness.App.Presentation;
using PIHarness.App.ViewModels;
using PIHarness.Avalonia.Presentation;
using PIHarness.Avalonia.Shell;
using PIHarness.Core.Models;
using PIHarness.Core.Sessions;

namespace PIHarness.Avalonia;

public partial class MainWindow
{
    private TrayIcon? _trayIcon;
    private bool _isTrayAvailable;
    private bool _forceExit;
    private bool _shutdownStarted;

    private async Task InitializeTrayAsync()
    {
        if (IsQaMode)
        {
            _isTrayAvailable = false;
            return;
        }

        _isTrayAvailable = OperatingSystem.IsLinux()
            ? await LinuxShell.IsTrayAvailableAsync()
            : true;

        if (!_isTrayAvailable)
        {
            if (Application.Current is App appWithoutTray)
            {
                appWithoutTray.SetTrayShutdownMode(false);
            }

            return;
        }

        var showItem = new NativeMenuItem("打开主窗口");
        showItem.Click += (_, _) => ShowMainWindow();
        var exitItem = new NativeMenuItem("退出");
        exitItem.Click += (_, _) => ExitFromTray();

        var menu = new NativeMenu();
        menu.Items.Add(showItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new TrayIcon
        {
            ToolTipText = "Pi Harbor — Pi Session Desk",
            Icon = LoadAppWindowIcon(),
            Menu = menu,
            IsVisible = true,
        };
        _trayIcon.Clicked += (_, _) => ShowMainWindow();

        if (Application.Current is App app)
        {
            TrayIcon.SetIcons(app, [_trayIcon]);
            app.SetTrayShutdownMode(true);
        }
    }

    private void ReleaseTray()
    {
        if (Application.Current is App app)
        {
            TrayIcon.SetIcons(app, null);
        }

        if (_trayIcon is not null)
        {
            _trayIcon.IsVisible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
    }

    private static WindowIcon? LoadAppWindowIcon()
    {
        try
        {
            var uri = new Uri("avares://Pi-Harbor-Avalonia/Assets/Pi-Harbor.ico");
            if (!AssetLoader.Exists(uri))
            {
                return null;
            }

            using var stream = AssetLoader.Open(uri);
            return new WindowIcon(stream);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or ArgumentException)
        {
            return null;
        }
    }

    private void ShowMainWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    private void ExitFromTray()
    {
        _forceExit = true;
        Close();
    }

    private void RestoreWindowLayout()
    {
        var layout = _viewModel.WindowLayout;
        if (layout is null)
        {
            return;
        }

        WindowBoundsHelper.ApplyRestoredLayout(this, layout);

        if (layout.SidebarWidth is > 100 and < 900 && RootGrid.ColumnDefinitions.Count > 0)
        {
            var sidebarColumn = RootGrid.ColumnDefinitions[0];
            var minSidebar = double.IsFinite(sidebarColumn.MinWidth) ? sidebarColumn.MinWidth : 240;
            var maxSidebar = double.IsFinite(sidebarColumn.MaxWidth) ? sidebarColumn.MaxWidth : 420;
            sidebarColumn.Width = new GridLength(Math.Clamp(layout.SidebarWidth, minSidebar, maxSidebar));
        }
    }

    private WindowLayoutData CaptureWindowLayout()
    {
        var sidebarWidth = RootGrid.ColumnDefinitions.Count > 0
            ? RootGrid.ColumnDefinitions[0].Width.Value
            : 300;
        return WindowBoundsHelper.CaptureLayout(this, sidebarWidth);
    }

    // ---- Overview & Settings ----

    private async void OnOverviewClick(object? sender, RoutedEventArgs args)
    {
        _viewModel.IsOverviewVisible = true;
        await _viewModel.RefreshOverviewAsync();
    }

    private void OnCloseOverviewClick(object? sender, RoutedEventArgs args)
    {
        _viewModel.IsOverviewVisible = false;
        _viewModel.MarkActiveRead();
        PromptBox.Focus();
    }

    private async void OnRecentSessionClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: SessionSummary session } && _viewModel.CanSwitchSession)
        {
            await _viewModel.OpenSessionAsync(session);
            PromptBox.Focus();
        }
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs args)
    {
        await OpenSettingsDialogAsync();
    }

    internal async Task OpenSettingsDialogAsync()
    {
        var dialog = new SettingsWindow(_viewModel, () =>
        {
            ApplyGlobalHotkey();
            UpdateShellBadge();
        });
        await dialog.ShowDialog<bool?>(this);
    }

    // ---- New session menu & project folders ----

    private void OnNewSessionClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
            menu.Open(button);
        }
    }

    private async void OnNewDefaultSessionClick(object? sender, RoutedEventArgs args)
    {
        try
        {
            await _viewModel.CreateDefaultSessionAsync();
            PromptBox.Focus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _viewModel.ReportRecoverableError($"创建默认工作目录失败：{error.Message}");
        }
    }

    private async void OnChooseSessionFolderClick(object? sender, RoutedEventArgs args)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择本次对话的工作目录",
            AllowMultiple = false,
        });
        if (folders.Count > 0)
        {
            var directory = folders[0].TryGetLocalPath() ?? folders[0].Path.LocalPath;
            if (!string.IsNullOrWhiteSpace(directory))
            {
                await _viewModel.CreateSessionAsync(directory);
                PromptBox.Focus();
            }
        }
    }

    private async void OnSetDefaultFolderClick(object? sender, RoutedEventArgs args)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "设置新对话的默认工作目录",
            AllowMultiple = false,
        });
        if (folders.Count == 0)
        {
            return;
        }

        var directory = folders[0].TryGetLocalPath() ?? folders[0].Path.LocalPath;
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        try
        {
            await _viewModel.SetDefaultWorkingDirectoryAsync(directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            _viewModel.ReportRecoverableError($"保存默认目录失败：{error.Message}");
        }
    }

    private async void OnNewProjectSessionClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Control { Tag: string cwd } && !string.IsNullOrWhiteSpace(cwd) && _viewModel.CanSwitchSession)
        {
            args.Handled = true;
            await _viewModel.CreateSessionAsync(cwd);
            PromptBox.Focus();
        }
    }

    private void OnOpenProjectFolderClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not MenuItem { Tag: string cwd } || string.IsNullOrWhiteSpace(cwd))
        {
            return;
        }

        if (!Directory.Exists(cwd))
        {
            _viewModel.ReportRecoverableError($"项目路径不存在：{cwd}");
            return;
        }

        try
        {
            Process.Start(FolderLauncher.CreateStartInfo(cwd));
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
        {
            _viewModel.ReportRecoverableError($"打开目录失败：{error.Message}");
        }
    }

    // ---- Sidebar tree, search & session management ----

    private void OnClearSearchClick(object? sender, RoutedEventArgs args)
    {
        _viewModel.SearchText = "";
        GlobalSearchBox.Focus();
    }

    private void OnGlobalSearchKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            _viewModel.SearchText = "";
            args.Handled = true;
        }
        else if (args.Key == Key.Enter)
        {
            args.Handled = true;
            _ = _viewModel.SearchNowAsync();
        }
    }

    private async void OnSessionItemClick(object? sender, PointerReleasedEventArgs args)
    {
        if (args.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        if (sender is Control { DataContext: SessionItemViewModel sessionItem } && _viewModel.CanSwitchSession)
        {
            await _viewModel.OpenSessionAsync(sessionItem.Session);
            PromptBox.Focus();
        }
    }

    private void OnToggleGroupClick(object? sender, PointerReleasedEventArgs args)
    {
        if (args.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        if (args.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if (sender is Control { DataContext: ProjectGroupViewModel group })
        {
            group.IsExpanded = !group.IsExpanded;
        }
        else if (sender is Control { DataContext: RecentSessionsGroupViewModel recent })
        {
            recent.IsExpanded = !recent.IsExpanded;
        }
    }

    private async void OnSearchResultSelected(object? sender, SelectionChangedEventArgs args)
    {
        if (args.AddedItems.Count > 0 && args.AddedItems[0] is SessionSearchItemViewModel result && _viewModel.CanSwitchSession)
        {
            await _viewModel.OpenSessionAsync(result.Session);
            PromptBox.Focus();
        }
    }

    private void OnSearchItemContextMenuOpening(object? sender, CancelEventArgs args)
    {
        if (sender is not ContextMenu { DataContext: SessionSearchItemViewModel item } menu)
        {
            return;
        }

        var isArchived = _viewModel.IsArchived(item.Session);
        var matchingItem = _viewModel.Projects
            .SelectMany(project => project.Sessions)
            .FirstOrDefault(candidate => string.Equals(
                Path.GetFullPath(candidate.SessionPath),
                Path.GetFullPath(item.Session.SessionPath),
                StringComparison.OrdinalIgnoreCase));

        foreach (var entry in menu.Items.OfType<MenuItem>())
        {
            var header = entry.Header?.ToString() ?? string.Empty;
            if (header.Contains("重点关注", StringComparison.Ordinal))
            {
                entry.Header = matchingItem?.StarMenuHeader ?? "★ 切换重点关注";
            }
            else if (header.Contains("归档", StringComparison.Ordinal) || header.Contains("恢复会话", StringComparison.Ordinal))
            {
                entry.Header = isArchived ? "恢复会话" : "归档会话";
            }
        }
    }

    private async void OnRenameSessionClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not MenuItem { Tag: SessionSummary session })
        {
            return;
        }

        var dialog = new RenameDialogWindow(session.Title);
        if (await dialog.ShowDialog<bool?>(this) == true)
        {
            try
            {
                await _viewModel.RenameSessionAsync(session, dialog.NewName);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _viewModel.ReportRecoverableError($"重命名失败：{error.Message}");
            }
        }
    }

    private async void OnToggleStarClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: SessionSummary session })
        {
            try
            {
                await _viewModel.ToggleStarAsync(session);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _viewModel.ReportRecoverableError($"保存重点关注标记失败：{error.Message}");
            }
        }
    }

    private async void OnMarkUnreadClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: SessionSummary session })
        {
            await _viewModel.MarkSessionUnreadAsync(session, true);
        }
    }

    private async void OnMarkReadClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: SessionSummary session })
        {
            await _viewModel.MarkSessionUnreadAsync(session, false);
        }
    }

    private async void OnArchiveSessionClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not MenuItem { Tag: SessionSummary session })
        {
            return;
        }

        if (!_viewModel.IsArchived(session) && _viewModel.IsSessionBusy(session))
        {
            _viewModel.ReportRecoverableError("此会话仍在处理中，请结束后再归档。");
            return;
        }

        await _viewModel.SetArchivedAsync([session], !_viewModel.IsArchived(session));
    }

    private async void OnArchiveOlderClick(object? sender, RoutedEventArgs args)
    {
        var candidates = _viewModel.GetArchiveCandidates(DateTimeOffset.Now);
        if (candidates.Length == 0)
        {
            _viewModel.ReportRecoverableError("没有可归档的旧会话：保留当前、未读、重点关注和处理中会话。");
            return;
        }

        var confirmed = await ShowConfirmDialogAsync(
            "整理旧会话",
            $"归档 {candidates.Length} 个超过 7 天未活动的会话？\n\n保留当前、未读、重点关注和处理中会话。\n归档不删除文件，可在“已归档”中恢复，全局搜索仍可找到。",
            "确认归档");
        if (!confirmed)
        {
            return;
        }

        var eligible = _viewModel.GetArchiveCandidates(DateTimeOffset.Now)
            .Select(session => session.SessionPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        await _viewModel.SetArchivedAsync(
            candidates.Where(session => eligible.Contains(session.SessionPath)),
            true);
    }

    private async Task<bool> ShowConfirmDialogAsync(string title, string message, string confirmText)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = this.FindResource("WindowBrush") as IBrush ?? Brushes.Black,
            Foreground = this.FindResource("PrimaryTextBrush") as IBrush ?? Brushes.White,
            FontFamily = FontFamily,
            FontSize = 13,
        };

        var cancelButton = new Button { Content = "取消", Padding = new Thickness(14, 7) };
        cancelButton.Classes.Add("flat");
        cancelButton.Click += (_, _) => dialog.Close(false);

        var confirmButton = new Button { Content = confirmText, Padding = new Thickness(16, 7) };
        confirmButton.Classes.Add("accent");
        confirmButton.Click += (_, _) => dialog.Close(true);

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(22, 18),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 10,
                    Children = { cancelButton, confirmButton },
                },
            },
        };

        dialog.KeyDown += (_, keyArgs) =>
        {
            if (keyArgs.Key == Key.Escape)
            {
                dialog.Close(false);
            }
        };

        return await dialog.ShowDialog<bool?>(this) == true;
    }
}
