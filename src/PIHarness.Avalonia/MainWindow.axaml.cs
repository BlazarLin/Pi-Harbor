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
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Bitmap = Avalonia.Media.Imaging.Bitmap;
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
    private bool _shutdownComplete;
    private readonly LinuxShell? _shell = OperatingSystem.IsLinux() ? new LinuxShell() : null;
    private X11Attention? _attention;
    private X11Hotkey? _hotkey;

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
        var sessionRoot = ReadCommandLineOption("--session-root");
        _viewModel = sessionRoot is null
            ? new MainViewModel()
            : new MainViewModel(sessionRoot);
        InitializeComponent();
        DataContext = _viewModel;
        UpdateWindowTitle();
        Presentation.MessageTemplateSelector.WindowResources = this.Resources;
        InitializeConversationSurface();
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
            }
        };
        _spinnerTimer.Start();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.F && args.KeyModifiers == KeyModifiers.Control)
        {
            OpenFindBar();
            args.Handled = true;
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
        if (!OperatingSystem.IsLinux())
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

    private void OnOpenProjectFolderClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not MenuItem { Tag: string cwd } || string.IsNullOrWhiteSpace(cwd))
        {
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

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        await _viewModel.InitializeAsync();
        if (OperatingSystem.IsLinux())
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

    // ---- Sidebar interactions ----

    private async void OnNewSessionClick(object? sender, RoutedEventArgs args)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择 pi 项目文件夹",
            AllowMultiple = false,
        });
        if (folders.Count > 0)
        {
            await _viewModel.CreateSessionAsync(folders[0].Path.LocalPath);
            PromptBox.Focus();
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
        if (sender is Control { DataContext: SessionItemViewModel sessionItem } && _viewModel.CanSwitchSession)
        {
            await _viewModel.OpenSessionAsync(sessionItem.Session);
            PromptBox.Focus();
        }
    }

    private void OnToggleGroupClick(object? sender, PointerReleasedEventArgs args)
    {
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

    private async void OnArchiveSessionClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not MenuItem { Tag: SessionSummary session })
        {
            return;
        }

        await _viewModel.SetArchivedAsync([session], !_viewModel.IsArchived(session));
    }

    // ---- Image attachments & composer ----

    private async void OnPreviewImageClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: ImageAttachmentViewModel image })
        {
            return;
        }

        try
        {
            var preview = AvaloniaImageConversion.OpenPreview(image);
            var window = new Window
            {
                Title = image.Detail,
                Width = 900,
                Height = 650,
                Background = global::Avalonia.Media.Brushes.Black,
                Content = new Image { Source = preview, Stretch = Stretch.Uniform, Margin = new Thickness(12) },
            };
            window.KeyDown += (_, key) => { if (key.Key == Key.Escape) window.Close(); };
            await window.ShowDialog(this);
        }
        catch (Exception error) when (error is ArgumentException or IOException)
        {
            _viewModel.ReportRecoverableError($"打开图片预览失败：{error.Message}");
        }
    }

    private void OnRemoveImageClick(object? sender, RoutedEventArgs args)
    {
        if (_viewModel.CanEditComposer && sender is Button { Tag: ImageAttachmentViewModel image })
        {
            _viewModel.Attachments.Remove(image);
        }

        PromptBox.Focus();
    }

    private async void OnAttachImageClick(object? sender, RoutedEventArgs args)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "添加图片",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("图片")
            {
                Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.tif", "*.tiff"],
            }],
        });

        foreach (var file in files)
        {
            try
            {
                await using var stream = await file.OpenReadAsync();
                using var memory = new MemoryStream();
                await stream.CopyToAsync(memory);
                using var bitmap = new Bitmap(memory);
                using var scaled = ScaleBitmap(bitmap, 1600);
                using var encoded = new MemoryStream();
                #pragma warning disable CS0618
                scaled.Save(encoded);
                #pragma warning restore CS0618
                _viewModel.AddAttachment(ImageAttachmentViewModel.FromPngBytes(encoded.ToArray(), file.Name));
            }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException)
            {
                _viewModel.ReportRecoverableError($"无法添加 {file.Name}：{error.Message}");
            }
        }

        PromptBox.Focus();
    }

    private static Bitmap ScaleBitmap(Bitmap bitmap, int maxWidth)
    {
        if (bitmap.PixelSize.Width <= maxWidth)
        {
            return bitmap;
        }

        var height = (int)((double)bitmap.PixelSize.Height / bitmap.PixelSize.Width * maxWidth);
        var scaled = bitmap.CreateScaledBitmap(new global::Avalonia.PixelSize(maxWidth, Math.Max(1, height)));
        return scaled;
    }

    private async void OnPromptBoxKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter && args.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            args.Handled = true;
            await _viewModel.SendAsync();
        }
        else if (args.Key == Key.V && args.KeyModifiers == KeyModifiers.Control)
        {
            args.Handled = await TryPasteImageFromClipboardAsync();
        }
    }

    private async Task<bool> TryPasteImageFromClipboardAsync()
    {
        if (!_viewModel.CanEditComposer)
        {
            return false;
        }

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null)
            {
                return false;
            }

            using var data = await clipboard.TryGetDataAsync();
            if (data is null)
            {
                return false;
            }

            // Text wins so regular copy/paste keeps its default behavior.
            if (data.Contains(DataFormat.Text) && await data.TryGetValueAsync(DataFormat.Text) is { } text && text.Length > 0)
            {
                return false;
            }

            if (data.Contains(DataFormat.File))
            {
                var count = 0;
                foreach (var entry in data.Items)
                {
                    if (!entry.Formats.Contains(DataFormat.File))
                    {
                        continue;
                    }

                    if (await entry.TryGetValueAsync(DataFormat.File) is not IStorageItem item ||
                        item.TryGetLocalPath() is not { } path ||
                        Path.GetExtension(path) is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff"))
                    {
                        continue;
                    }

                    count++;
                    await using var stream = File.OpenRead(path);
                    using var bitmap = new Bitmap(stream);
                    using var scaled = ScaleBitmap(bitmap, 1600);
                    using var encoded = new MemoryStream();
                    #pragma warning disable CS0618
                    scaled.Save(encoded);
                    #pragma warning restore CS0618
                    _viewModel.AddAttachment(ImageAttachmentViewModel.FromPngBytes(encoded.ToArray(), Path.GetFileName(path)));
                }

                return count > 0;
            }

            // Screenshots arrive as a platform bitmap or raw PNG bytes.
            if (data.Contains(DataFormat.Bitmap) && await data.TryGetValueAsync(DataFormat.Bitmap) is { } clipBitmap)
            {
                using var encoded = new MemoryStream();
                #pragma warning disable CS0618
                clipBitmap.Save(encoded);
                #pragma warning restore CS0618
                _viewModel.AddAttachment(ImageAttachmentViewModel.FromPngBytes(encoded.ToArray(), $"粘贴图片 {_viewModel.Attachments.Count + 1}.png"));
                return true;
            }

            var pngFormat = DataFormat.CreateBytesPlatformFormat("PNG");
            if (data.Contains(pngFormat) && await data.TryGetValueAsync(pngFormat) is { } pngBytes)
            {
                _viewModel.AddAttachment(ImageAttachmentViewModel.FromPngBytes(pngBytes, $"粘贴图片 {_viewModel.Attachments.Count + 1}.png"));
                return true;
            }
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException)
        {
            _viewModel.ReportRecoverableError($"粘贴图片失败：{error.Message}");
            return true;
        }

        return false;
    }

    protected override void OnClosed(EventArgs args)
    {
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
