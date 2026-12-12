// Created: 2026-09-12
// Purpose: Avalonia main window entry: ViewModel lifecycle, window-level shell/hotkey
//          coordination, sidebar tree/search interactions, composer image attachments, and QA probes.

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PIHarness.App.Presentation;
using PIHarness.App.ViewModels;
using PIHarness.Avalonia.Presentation;
using PIHarness.Avalonia.Shell;
using PIHarness.Core.Models;
using PIHarness.Core.Sessions;

namespace PIHarness.Avalonia;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _activityTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly DispatcherTimer _spinnerTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly string[] _spinnerFrames = ["⣾", "⣽", "⣻", "⢿", "⡿", "⣟", "⣯", "⣷"];
    private int _spinnerFrame;
    private bool _inspectorUserExpanded = true;
    private string _pendingSelectedQuoteText = string.Empty;
    private bool _shutdownComplete;
    private readonly bool _qaMode;
    private readonly LinuxShell? _shell = OperatingSystem.IsLinux() ? new LinuxShell() : null;
    private X11Attention? _attention;
    private X11Hotkey? _hotkey;

    private static bool IsQaMode => Environment.GetCommandLineArgs().Any(argument =>
        argument.StartsWith("--qa-", StringComparison.Ordinal) ||
        argument.StartsWith("--capture-", StringComparison.Ordinal));

    private static string? ReadCommandLineOption(string option)
    {
        var args = Environment.GetCommandLineArgs();
        for (var nIndex = 1; nIndex + 1 < args.Length; nIndex++)
        {
            if (string.Equals(args[nIndex], option, StringComparison.Ordinal))
            {
                return args[nIndex + 1];
            }
        }

        return null;
    }

    public MainWindow()
    {
        var qaVerifyDir = ReadCommandLineOption("--qa-verify-dir");
        var sessionRoot = ReadCommandLineOption("--session-root");
        var namesDir = ReadCommandLineOption("--names-dir");
        _qaMode = IsQaMode || !string.IsNullOrWhiteSpace(qaVerifyDir);

        if (!string.IsNullOrWhiteSpace(qaVerifyDir))
        {
            var fullQaDir = Path.GetFullPath(qaVerifyDir);
            sessionRoot ??= Path.Combine(fullQaDir, "sessions");
            namesDir ??= Path.Combine(fullQaDir, "names", "session-names");
            PrepareQaSeedData(fullQaDir, sessionRoot, namesDir);
        }

        _viewModel = sessionRoot is null && namesDir is null && string.IsNullOrWhiteSpace(qaVerifyDir)
            ? new MainViewModel()
            : new MainViewModel(
                sessionRoot,
                rpcClientFactory: !string.IsNullOrWhiteSpace(qaVerifyDir) ? CreateQaRpcClient : null,
                namesDirectory: namesDir);
        InitializeComponent();
        DataContext = _viewModel;
        UpdateWindowTitle();
        Presentation.MessageTemplateSelector.WindowResources = this.Resources;
        InitializeConversationSurface();
        InitializeComposer();
        MessageList.AddHandler(InputElement.PointerPressedEvent, OnMessageListPreviewPointerPressed, RoutingStrategies.Tunnel);
        MessageList.AddHandler(InputElement.PointerReleasedEvent, OnMessageListPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(InputElement.KeyDownEvent, OnWindowPreviewKeyDown, RoutingStrategies.Tunnel);
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.ConversationAttention += OnConversationAttention;
        Activated += (_, _) =>
        {
            _viewModel.IsWindowActive = true;
            _viewModel.MarkActiveRead();
            UpdateShellBadge();
        };
        Deactivated += (_, _) =>
        {
            _viewModel.IsWindowActive = false;
            UpdateShellBadge();
        };
        _activityTimer.Tick += (_, _) => _viewModel.RefreshRelativeActivityTimes(DateTimeOffset.Now);
        _activityTimer.Start();
        _spinnerTimer.Tick += (_, _) =>
        {
            if (_viewModel.IsStreaming)
            {
                ProcessingSpinner.Text = _spinnerFrames[_spinnerFrame++ % _spinnerFrames.Length];
                var elapsed = TurnMetrics.FormatDuration(_viewModel.ActiveTurnElapsed);
                ActiveTurnElapsedText.Text = elapsed;
                InspectorLiveElapsedText.Text = elapsed;
            }
        };
        _spinnerTimer.Start();
        SizeChanged += (_, _) => SyncResponsiveInspectorVisibility();
    }

    private void OnWindowPreviewKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Tab &&
            (args.KeyModifiers == KeyModifiers.Control || args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)))
        {
            if (CycleOpenConversationTab(args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1))
            {
                args.Handled = true;
            }
        }
    }

    private async void OnWindowKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.F && args.KeyModifiers == KeyModifiers.Control)
        {
            OpenFindBar();
            args.Handled = true;
        }
        else if (args.Key == Key.F && args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            GlobalSearchBox.Focus();
            GlobalSearchBox.SelectAll();
            args.Handled = true;
        }
        else if (args.Key == Key.N && args.KeyModifiers == KeyModifiers.Control)
        {
            if (_viewModel.CanSwitchSession)
            {
                args.Handled = true;
                await CreateDefaultSessionFromShortcutAsync();
            }
        }
        else if (args.Key == Key.W && args.KeyModifiers == KeyModifiers.Control)
        {
            if (_viewModel.OpenConversations.Contains(_viewModel.Active) && !_viewModel.Active.IsBusy)
            {
                args.Handled = true;
                await CloseActiveConversationFromShortcutAsync();
            }
        }
        else if (args.Key == Key.OemComma && args.KeyModifiers == KeyModifiers.Control)
        {
            args.Handled = true;
            await OpenSettingsFromShortcutAsync();
        }
        else if (args.Key == Key.I && args.KeyModifiers == KeyModifiers.Control)
        {
            args.Handled = true;
            ToggleInspectorPanel();
        }
        else if (args.Key == Key.F2 && args.KeyModifiers == KeyModifiers.None)
        {
            if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox &&
                _viewModel.SelectedSessionPath is not null)
            {
                args.Handled = true;
                await RenameActiveSessionFromShortcutAsync();
            }
        }
        else if (args.Key == Key.Tab &&
                 (args.KeyModifiers == KeyModifiers.Control || args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)))
        {
            if (CycleOpenConversationTab(args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1))
            {
                args.Handled = true;
            }
        }
        else if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
        {
            if (SelectionQuoteFloatBar.IsVisible)
            {
                HideSelectionFloatBar();
                args.Handled = true;
            }
            else if (CompletionPanel.IsVisible)
            {
                CloseCompletion();
                args.Handled = true;
            }
            else if (FindPanel.IsVisible)
            {
                CloseFindBar();
                args.Handled = true;
            }
            else if (_viewModel.IsOverviewVisible && _viewModel.HasOpenConversations)
            {
                _viewModel.IsOverviewVisible = false;
                _viewModel.MarkActiveRead();
                PromptBox.Focus();
                args.Handled = true;
            }
        }
    }

    private bool CycleOpenConversationTab(int delta)
    {
        if (_viewModel.OpenConversations.Count <= 1)
        {
            return false;
        }

        var currentIndex = _viewModel.OpenConversations.IndexOf(_viewModel.Active);
        var nextIndex = currentIndex < 0
            ? 0
            : (currentIndex + delta + _viewModel.OpenConversations.Count) % _viewModel.OpenConversations.Count;
        _viewModel.ActivateConversation(_viewModel.OpenConversations[nextIndex]);
        PromptBox.Focus();
        return true;
    }

    private async Task CreateDefaultSessionFromShortcutAsync()
    {
        try
        {
            await _viewModel.CreateDefaultSessionAsync();
            PromptBox.Focus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            _viewModel.ReportRecoverableError($"创建默认工作目录失败：{error.Message}");
        }
    }

    private async Task CloseActiveConversationFromShortcutAsync()
    {
        try
        {
            await _viewModel.CloseConversationAsync(_viewModel.Active);
            PromptBox.Focus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            _viewModel.ReportRecoverableError($"关闭会话失败：{error.Message}");
        }
    }

    private async Task OpenSettingsFromShortcutAsync()
    {
        try
        {
            await OpenSettingsDialogAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            _viewModel.ReportRecoverableError($"打开设置失败：{error.Message}");
        }
    }

    private async Task RenameActiveSessionFromShortcutAsync()
    {
        if (_viewModel.SelectedSessionPath is not { } selectedPath)
        {
            return;
        }

        var session = _viewModel.Projects
            .SelectMany(project => project.Sessions)
            .FirstOrDefault(item => string.Equals(
                Path.GetFullPath(item.SessionPath),
                Path.GetFullPath(selectedPath),
                StringComparison.OrdinalIgnoreCase))?.Session
            ?? new SessionSummary(
                selectedPath,
                _viewModel.CurrentCwd,
                _viewModel.CurrentTitle,
                _viewModel.Active.LastActivityAt,
                _viewModel.Active.LastActivityAt);

        var dialog = new RenameDialogWindow(session.Title);
        if (await dialog.ShowDialog<bool?>(this) != true)
        {
            return;
        }

        try
        {
            await _viewModel.RenameSessionAsync(session, dialog.NewName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or ObjectDisposedException)
        {
            _viewModel.ReportRecoverableError($"重命名失败：{error.Message}");
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainViewModel.Active))
        {
            OnActiveConversationChanged();
        }
        else if (args.PropertyName is nameof(MainViewModel.UnreadCount) or nameof(MainViewModel.BusyCount))
        {
            UpdateShellBadge();
            UpdateWindowTitle();
        }
        else if (args.PropertyName == nameof(MainViewModel.GlobalHotkeyEnabled))
        {
            ApplyGlobalHotkey();
        }
    }

    private void OnConversationAttention(ConversationViewModel conversation, string kind)
    {
        // X11 调用必须留在 UI 线程；事件正常由 ViewModel 的 UI 调度器触发，这里再兜底一次。
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnConversationAttention(conversation, kind));
            return;
        }

        if (!conversation.HasUnread)
        {
            return;
        }

        // Linux：Dock 角标 + 窗口紧急提示 + 系统通知，对应 WPF 的任务栏角标/闪烁/Toast。
        UpdateShellBadge();
        if (_viewModel.IsWindowActive)
        {
            return;
        }

        if (_viewModel.FlashWindowEnabled)
        {
            _attention?.RequestAttention(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        }

        if (_viewModel.ToastNotificationsEnabled)
        {
            _shell?.Notify(
                kind == "failed" ? "Pi 会话运行失败" : "Pi 会话已结束",
                $"『{conversation.Title}』有新结果，点击查看。",
                () => Dispatcher.UIThread.Post(async () =>
                {
                    if (_shutdownComplete)
                    {
                        return;
                    }

                    Show();
                    if (WindowState == WindowState.Minimized)
                    {
                        WindowState = WindowState.Normal;
                    }

                    Activate();
                    await _viewModel.OpenNotificationAsync(conversation.SessionPath ?? conversation.Key);
                }));
        }
    }

    /// <summary>未读数写进窗口标题：Dock 支持角标时用角标，不支持时仍能在悬停提示和概览里看到数量。</summary>
    private void UpdateWindowTitle()
    {
        var nUnread = _viewModel.UnreadCount;
        Title = nUnread > 0 ? $"({nUnread}) {_viewModel.WindowTitle}" : _viewModel.WindowTitle;
    }

    /// <summary>把未读数同步到 Dock 角标；窗口在前台时不算紧急。</summary>
    private void UpdateShellBadge()
    {
        var nUnread = _viewModel.UnreadCount;
        _shell?.SetUnread(nUnread, nUnread > 0 && !_viewModel.IsWindowActive);
    }

    /// <summary>全局热键 Ctrl+Alt+P：窗口在前台则隐藏，否则显示并激活。</summary>
    private void ApplyGlobalHotkey()
    {
        if (_qaMode || !OperatingSystem.IsLinux())
        {
            return;
        }

        if (_viewModel.GlobalHotkeyEnabled)
        {
            _hotkey ??= X11Hotkey.TryStart(ToggleWindowVisibility);
        }
        else if (_hotkey is not null)
        {
            _hotkey.Dispose();
            _hotkey = null;
        }
    }

    private void ToggleWindowVisibility()
    {
        if (IsActive)
        {
            Hide();
            return;
        }

        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        await _viewModel.InitializeAsync();
        if (!_qaMode)
        {
            RestoreWindowLayout();
            await InitializeTrayAsync();
        }
        if (!_qaMode && OperatingSystem.IsLinux())
        {
            _attention = X11Attention.TryOpen();
            ApplyGlobalHotkey();
            UpdateShellBadge();
        }
        var captureSessionPath = ReadCommandLineOption("--capture-session");
        if (!string.IsNullOrWhiteSpace(captureSessionPath))
        {
            var session = _viewModel.Projects
                .SelectMany(project => project.Sessions)
                .FirstOrDefault(item => string.Equals(
                    Path.GetFullPath(item.SessionPath),
                    Path.GetFullPath(captureSessionPath),
                    StringComparison.OrdinalIgnoreCase));
            if (session is not null)
            {
                await _viewModel.OpenSessionAsync(session.Session);
            }
            else if (File.Exists(captureSessionPath))
            {
                var parsed = await SessionParser.ParseAsync(captureSessionPath, CancellationToken.None);
                if (parsed.Session is not null)
                {
                    await _viewModel.OpenSessionAsync(parsed.Session);
                }
            }
        }

        if (Environment.GetCommandLineArgs().Contains("--qa-shell-probe", StringComparer.Ordinal))
        {
            await RunShellProbeAsync();
            await _viewModel.ShutdownAsync();
            _shutdownComplete = true;
            Close();
            return;
        }

        var qaVerifyDir = ReadCommandLineOption("--qa-verify-dir");
        if (!string.IsNullOrWhiteSpace(qaVerifyDir))
        {
            try
            {
                var passed = await RunQaVerificationAsync(qaVerifyDir);
                Environment.ExitCode = passed ? 0 : 1;
            }
            catch (Exception error)
            {
                Environment.ExitCode = 1;
                try
                {
                    await File.WriteAllTextAsync(
                        Path.Combine(Path.GetFullPath(qaVerifyDir), "qa-report.txt"),
                        $"FAIL | QA runner unhandled exception: {error}{Environment.NewLine}",
                        new System.Text.UTF8Encoding(false));
                }
                catch (IOException)
                {
                }
            }
            finally
            {
                await _viewModel.ShutdownAsync();
                _shutdownComplete = true;
                Close();
            }

            return;
        }

        var capturePath = ReadCommandLineOption("--capture-ui");
        if (!string.IsNullOrWhiteSpace(capturePath))
        {
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                await Task.Delay(500);
                UpdateLayout();
                await CaptureWindowAsync(capturePath);
            });
            await _viewModel.ShutdownAsync();
            _shutdownComplete = true;
            Environment.ExitCode = 0;
            Close();
        }
    }

    /// <summary>Linux 桌面集成冒烟：通知、Dock 角标、紧急提示与热键注册各走一遍。</summary>
    private async Task RunShellProbeAsync()
    {
        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        Console.WriteLine($"platform-linux={OperatingSystem.IsLinux()} display={Environment.GetEnvironmentVariable("DISPLAY")} window=0x{handle:X}");
        Console.WriteLine($"notification-daemon={await QueryNotificationServerAsync()}");
        Console.WriteLine($"hotkey-registered={_hotkey is not null}");
        _shell?.Notify("Pi Harbor 冒烟检查", "通知链路正常，点击可打开会话。", () => Console.WriteLine("notification-clicked=true"));
        _shell?.SetUnread(2, true);
        // 窗口在前台时 WM 会忽略 DEMANDS_ATTENTION：冒烟脚本可指定一个未聚焦窗口验证。
        var attentionTarget = handle;
        if (ReadCommandLineOption("--qa-attention-target") is { } targetText &&
            long.TryParse(targetText, System.Globalization.NumberStyles.HexNumber, null, out var targetId))
        {
            attentionTarget = new IntPtr(targetId);
        }

        _attention?.RequestAttention(attentionTarget);
        await Task.Delay(600);
        Console.WriteLine($"window-state={await QueryWindowStateAsync(attentionTarget)}");
        await Task.Delay(900);
        _shell?.SetUnread(0, false);
        Console.WriteLine("shell-probe-done=true");
    }

    /// <summary>读取 _NET_WM_STATE，确认紧急提示真的下发给了窗口管理器。</summary>
    private static async Task<string> QueryWindowStateAsync(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return "no-handle";
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "xprop",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.ArgumentList.Add("-id");
            startInfo.ArgumentList.Add($"0x{handle:X}");
            startInfo.ArgumentList.Add("_NET_WM_STATE");
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return "unavailable";
            }

            var output = await process.StandardOutput.ReadToEndAsync();
            _ = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return output.Trim();
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            return "unavailable";
        }
    }

    private static async Task<string> QueryNotificationServerAsync()
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "gdbus",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in new[] { "call", "--session", "--dest", "org.freedesktop.Notifications", "--object-path", "/org/freedesktop/Notifications", "--method", "org.freedesktop.Notifications.GetServerInformation" })
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return "unavailable";
            }

            var output = await process.StandardOutput.ReadToEndAsync();
            _ = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return process.ExitCode == 0 ? output.Trim() : "unavailable";
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            return "unavailable";
        }
    }

    private async Task CaptureWindowAsync(string outputPath)
    {
        var width = (int)Math.Ceiling(Width);
        var height = (int)Math.Ceiling(Height);
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var bitmap = new RenderTargetBitmap(new global::Avalonia.PixelSize(width, height));
        bitmap.Render(this);
        await using var stream = File.Create(outputPath);
        #pragma warning disable CS0618
        bitmap.Save(stream);
        #pragma warning restore CS0618
    }

    // ---- Inline message actions ----

    private async void OnCopyMessageButtonClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: ChatItemViewModel item } button)
        {
            return;
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(item.Text));
                await clipboard.SetDataAsync(transfer);
            }

            _viewModel.ReportRecoverableError("已复制该条消息全文。");
            button.Content = "已复制";
            await Task.Delay(1500);
            button.Content = "复制";
        }
        catch (Exception error)
        {
            button.Content = "复制";
            _viewModel.ReportRecoverableError($"复制失败：{error.Message}");
        }
    }

    private void OnQuoteMessageButtonClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: ChatItemViewModel item })
        {
            return;
        }

        QuoteSelectedTextToComposer(item.Text);
    }

    private void OnMessageListPreviewPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (args.GetCurrentPoint(MessageList).Properties.IsRightButtonPressed)
        {
            _pendingSelectedQuoteText = ExtractSelectionFromRoot(MessageList);
            HideSelectionFloatBar();
            return;
        }

        if (args.GetCurrentPoint(MessageList).Properties.IsLeftButtonPressed)
        {
            HideSelectionFloatBar();
        }
    }

    private void OnMessageListPointerReleased(object? sender, PointerReleasedEventArgs args)
    {
        if (args.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        var pointerPos = args.GetPosition(SelectionOverlayCanvas);
        Dispatcher.UIThread.Post(() =>
        {
            var selected = ExtractSelectionFromRoot(MessageList);
            if (string.IsNullOrWhiteSpace(selected))
            {
                HideSelectionFloatBar();
                return;
            }

            _pendingSelectedQuoteText = selected;
            ShowSelectionFloatBar(pointerPos);
        }, DispatcherPriority.Input);
    }

    private void ShowSelectionFloatBar(Point pointerPos)
    {
        var canvasW = SelectionOverlayCanvas.Bounds.Width;
        var canvasH = SelectionOverlayCanvas.Bounds.Height;
        const double estimatedW = 132;
        const double estimatedH = 34;

        var left = Math.Clamp(pointerPos.X - estimatedW / 2.0, 12, Math.Max(12, canvasW - estimatedW - 12));
        var top = pointerPos.Y - estimatedH - 12;
        if (top < 8)
        {
            top = Math.Min(pointerPos.Y + 14, Math.Max(8, canvasH - estimatedH - 8));
        }

        Canvas.SetLeft(SelectionQuoteFloatBar, left);
        Canvas.SetTop(SelectionQuoteFloatBar, top);
        SelectionQuoteFloatBar.IsVisible = true;
    }

    internal void HideSelectionFloatBar()
    {
        SelectionQuoteFloatBar.IsVisible = false;
    }

    private void OnFloatQuoteSelectionClick(object? sender, RoutedEventArgs args)
    {
        var selected = string.IsNullOrWhiteSpace(_pendingSelectedQuoteText)
            ? ExtractSelectionFromRoot(MessageList)
            : _pendingSelectedQuoteText;
        HideSelectionFloatBar();
        if (!string.IsNullOrWhiteSpace(selected))
        {
            QuoteSelectedTextToComposer(selected);
        }
    }

    private async void OnFloatCopySelectionClick(object? sender, RoutedEventArgs args)
    {
        var selected = string.IsNullOrWhiteSpace(_pendingSelectedQuoteText)
            ? ExtractSelectionFromRoot(MessageList)
            : _pendingSelectedQuoteText;
        HideSelectionFloatBar();
        if (string.IsNullOrWhiteSpace(selected))
        {
            return;
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(selected));
                await clipboard.SetDataAsync(transfer);
            }
        }
        catch (Exception error)
        {
            _viewModel.ReportRecoverableError($"复制选中内容失败：{error.Message}");
        }
    }

    private void OnRemoveQuotedSnippetClick(object? sender, RoutedEventArgs args)
    {
        if (!_viewModel.CanEditComposer || sender is not Button { Tag: QuotedSnippetViewModel snippet })
        {
            return;
        }

        _viewModel.Active.RemoveQuotedSnippet(snippet);
        PromptBox.Focus();
    }

    private void OnMessageContextMenuOpening(object? sender, CancelEventArgs args)
    {
        if (sender is not ContextMenu menu)
        {
            return;
        }

        var currentSelection = ExtractSelectedMessageText(menu.PlacementTarget);
        if (!string.IsNullOrWhiteSpace(currentSelection))
        {
            _pendingSelectedQuoteText = currentSelection;
        }

        var hasSelection = !string.IsNullOrWhiteSpace(_pendingSelectedQuoteText);

        foreach (var item in menu.Items)
        {
            if (item is MenuItem menuItem &&
                (string.Equals(menuItem.Header?.ToString(), "引用选中内容到输入框", StringComparison.Ordinal) ||
                 string.Equals(menuItem.Header?.ToString(), "复制选中内容", StringComparison.Ordinal)))
            {
                menuItem.IsVisible = hasSelection;
            }
            else if (item is Separator separator)
            {
                separator.IsVisible = hasSelection;
            }
        }
    }

    private void OnQuoteSelectionClick(object? sender, RoutedEventArgs args)
    {
        var selected = string.IsNullOrWhiteSpace(_pendingSelectedQuoteText)
            ? ExtractSelectedMessageText(null)
            : _pendingSelectedQuoteText;
        if (!string.IsNullOrWhiteSpace(selected))
        {
            QuoteSelectedTextToComposer(selected);
        }
    }

    private async void OnCopySelectionClick(object? sender, RoutedEventArgs args)
    {
        var selected = string.IsNullOrWhiteSpace(_pendingSelectedQuoteText)
            ? ExtractSelectedMessageText(null)
            : _pendingSelectedQuoteText;
        if (string.IsNullOrWhiteSpace(selected))
        {
            return;
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateText(selected));
                await clipboard.SetDataAsync(transfer);
            }
        }
        catch (Exception error)
        {
            _viewModel.ReportRecoverableError($"复制选中内容失败：{error.Message}");
        }
    }

    internal void QuoteSelectedTextToComposer(string text)
    {
        HideSelectionFloatBar();
        if (_viewModel.Active.AddQuotedSnippet(text) is null)
        {
            return;
        }

        _pendingSelectedQuoteText = string.Empty;
        PromptBox.Focus();
        PromptBox.CaretIndex = PromptBox.Text?.Length ?? 0;
    }

    private string ExtractSelectedMessageText(Control? anchor)
    {
        if (anchor is not null)
        {
            var local = ExtractSelectionFromRoot(anchor);
            if (!string.IsNullOrWhiteSpace(local))
            {
                return local;
            }
        }

        return ExtractSelectionFromRoot(MessageList);
    }

    private static string ExtractSelectionFromRoot(Visual root)
    {
        var parts = new List<string>();
        foreach (var viewer in root.GetVisualDescendants().OfType<HarborMarkdownScrollViewer>())
        {
            var selected = viewer.GetSelectedText();
            if (!string.IsNullOrWhiteSpace(selected))
            {
                parts.Add(selected);
            }
        }

        if (parts.Count == 0)
        {
            foreach (var selectable in root.GetVisualDescendants().OfType<SelectableTextBlock>())
            {
                if (!string.IsNullOrWhiteSpace(selectable.SelectedText))
                {
                    parts.Add(selectable.SelectedText);
                }
            }
        }

        return string.Join("\n", parts).Trim();
    }

    private void OnRevokeQueuedButtonClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: ChatItemViewModel item })
        {
            _viewModel.RevokeQueuedMessage(item);
        }
    }

    protected override async void OnClosing(WindowClosingEventArgs args)
    {
        base.OnClosing(args);
        if (_shutdownComplete)
        {
            return;
        }

        if (!_forceExit &&
            args.CloseReason == WindowCloseReason.WindowClosing &&
            WindowBoundsHelper.ShouldHideToTray(_viewModel.CloseToTrayEnabled, _isTrayAvailable, _qaMode) &&
            !_shutdownStarted)
        {
            args.Cancel = true;
            Hide();
            return;
        }

        args.Cancel = true;
        if (_shutdownStarted)
        {
            return;
        }

        _shutdownStarted = true;
        _activityTimer.Stop();
        _spinnerTimer.Stop();

        if (!_qaMode)
        {
            var layout = CaptureWindowLayout();
            try
            {
                await _viewModel.SaveWindowLayoutAsync(layout);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        Hide();

        try
        {
            await _viewModel.ShutdownAsync();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            ReleaseTray();
            _shutdownComplete = true;
            if (Application.Current is App app)
            {
                app.SetTrayShutdownMode(false);
                Close();
                app.RequestShutdown();
            }
            else
            {
                Close();
            }
        }
    }

    protected override void OnClosed(EventArgs args)
    {
        DisposeComposer();
        ReleaseTray();
        _hotkey?.Dispose();
        _hotkey = null;
        _attention?.Dispose();
        _attention = null;
        _shell?.Dispose();
        if (!_shutdownComplete && !_viewModel.IsDisposed)
        {
            _ = ShutdownQuietlyAsync();
        }

        base.OnClosed(args);
    }

    internal void InsertDetectedFileReference(string fullPath)
    {
        if (!_viewModel.CanEditComposer || string.IsNullOrWhiteSpace(fullPath))
        {
            return;
        }

        var relative = OutputFileDetector.FormatRelativePath(fullPath, _viewModel.CurrentCwd);
        var formattedRef = relative.Contains(' ', StringComparison.Ordinal) ? $"@\"{relative}\"" : $"@{relative}";
        var token = _viewModel.Active.AddFileReference(relative, formattedRef);
        var existing = _viewModel.InputText ?? string.Empty;
        var prefix = existing.Length > 0 && !char.IsWhiteSpace(existing[^1]) ? " " : string.Empty;
        _viewModel.InputText = existing + prefix + token;
        PromptBox.CaretIndex = _viewModel.InputText.Length;
        PromptBox.Focus();
    }

    internal void ReportShellError(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            _viewModel.ReportRecoverableError(message);
        }
    }

    private void OnChatNavClick(object? sender, RoutedEventArgs args)
    {
        _viewModel.IsOverviewVisible = false;
        _viewModel.MarkActiveRead();
        PromptBox.Focus();
    }

    private void OnToggleInspectorClick(object? sender, RoutedEventArgs args) => ToggleInspectorPanel();

    internal void ToggleInspectorPanel()
    {
        _inspectorUserExpanded = !InspectorPanel.IsVisible;
        ApplyInspectorVisibility(_inspectorUserExpanded);
    }

    private void SyncResponsiveInspectorVisibility()
    {
        if (Bounds.Width <= 0)
        {
            return;
        }

        var shouldShow = _inspectorUserExpanded && Bounds.Width >= 1080;
        ApplyInspectorVisibility(shouldShow);
    }

    private void ApplyInspectorVisibility(bool visible)
    {
        InspectorPanel.IsVisible = visible;
        InspectorToggleButton.Classes.Set("active", visible);
    }

    private void OnInspectorFileClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: DetectedOutputFile file })
        {
            FileContextMenuFactory.OpenWithDefault(file.FullPath, ReportShellError);
        }
    }

    private void OnInspectorFilePointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (sender is not Button { Tag: DetectedOutputFile file } button)
        {
            return;
        }

        if (!args.GetCurrentPoint(button).Properties.IsRightButtonPressed)
        {
            return;
        }

        button.ContextMenu = FileContextMenuFactory.CreateFileContextMenu(
            file,
            button,
            onQuoteFile: InsertDetectedFileReference,
            onReportError: ReportShellError);
        button.ContextMenu.Open(button);
        args.Handled = true;
    }

    private void OnOpenCurrentCwdClick(object? sender, RoutedEventArgs args)
    {
        if (string.IsNullOrWhiteSpace(_viewModel.CurrentCwd) || !Directory.Exists(_viewModel.CurrentCwd))
        {
            return;
        }

        try
        {
            Process.Start(FolderLauncher.CreateStartInfo(_viewModel.CurrentCwd));
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            ReportShellError($"无法打开工作目录：{error.Message}");
        }
    }

    private async Task ShutdownQuietlyAsync()
    {
        try
        {
            await _viewModel.ShutdownAsync();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
