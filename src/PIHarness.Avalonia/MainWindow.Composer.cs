// Created: 2026-12-11
// Purpose: Composer partial for MainWindow: @ file and / command/skill completion with
//          120ms debounce & cancellation, FileReferences chip management, dual IME
//          protection, Tunnel key interception, and image paste/picker attachments.

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Reactive;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PIHarness.App.Presentation;
using PIHarness.App.ViewModels;
using PIHarness.Avalonia.Presentation;
using Bitmap = Avalonia.Media.Imaging.Bitmap;

namespace PIHarness.Avalonia;

public partial class MainWindow
{
    private CancellationTokenSource? _completionCts;
    private ObservableCollection<ComposerSuggestion>? _subscribedSlashCommands;
    private IDisposable? _promptTextSubscription;
    private IDisposable? _promptCaretSubscription;
    private bool _acceptingCompletion;
    private bool _imeComposing;

    private void InitializeComposer()
    {
        _promptTextSubscription = PromptBox
            .GetObservable(TextBox.TextProperty)
            .Subscribe(new AnonymousObserver<string?>(_ => RefreshCompletion()));
        _promptCaretSubscription = PromptBox
            .GetObservable(TextBox.CaretIndexProperty)
            .Subscribe(new AnonymousObserver<int>(_ => RefreshCompletion()));

        PromptBox.AddHandler(InputElement.KeyDownEvent, OnPromptPreviewKeyDown, RoutingStrategies.Tunnel);
        PromptBox.AddHandler(InputElement.TextInputEvent, OnPromptTextInput, RoutingStrategies.Tunnel);
        PromptBox.AddHandler(InputElement.KeyUpEvent, OnPromptKeyUp, RoutingStrategies.Tunnel);
        PromptBox.LostFocus += (_, _) => _imeComposing = false;

        _viewModel.PropertyChanged += OnComposerContextChanged;
        AttachSlashCommands();
    }

    private void DisposeComposer()
    {
        _completionCts?.Cancel();
        _completionCts?.Dispose();
        _completionCts = null;

        _promptTextSubscription?.Dispose();
        _promptTextSubscription = null;
        _promptCaretSubscription?.Dispose();
        _promptCaretSubscription = null;

        if (_subscribedSlashCommands is not null)
        {
            _subscribedSlashCommands.CollectionChanged -= OnSlashCommandsChanged;
            _subscribedSlashCommands = null;
        }
    }

    private void AttachSlashCommands()
    {
        if (_subscribedSlashCommands is not null)
        {
            _subscribedSlashCommands.CollectionChanged -= OnSlashCommandsChanged;
        }

        _subscribedSlashCommands = _viewModel.SlashCommands;
        _subscribedSlashCommands.CollectionChanged += OnSlashCommandsChanged;
    }

    private void OnSlashCommandsChanged(object? sender, NotifyCollectionChangedEventArgs args) => RefreshCompletion();

    private void OnComposerContextChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainViewModel.Active))
        {
            AttachSlashCommands();
            CloseCompletion();
        }

        if (args.PropertyName is nameof(MainViewModel.CurrentCwd) or nameof(MainViewModel.State) or nameof(MainViewModel.Active))
        {
            RefreshCompletion();
        }

        if (args.PropertyName == nameof(MainViewModel.CanEditComposer) && _viewModel.CanEditComposer)
        {
            Dispatcher.UIThread.Post(() => PromptBox.Focus(), DispatcherPriority.Input);
        }
    }

    private void CloseCompletion()
    {
        _completionCts?.Cancel();
        CompletionPanel.IsVisible = false;
    }

    private async void RefreshCompletion()
    {
        if (CompletionPanel is null || _acceptingCompletion)
        {
            return;
        }

        _completionCts?.Cancel();
        _completionCts?.Dispose();
        _completionCts = new CancellationTokenSource();
        var token = _completionCts.Token;

        var text = PromptBox.Text ?? string.Empty;
        var caret = Math.Clamp(PromptBox.CaretIndex, 0, text.Length);
        var hasSelection = PromptBox.SelectionStart != PromptBox.SelectionEnd;
        var query = ComposerCompletion.GetQuery(text, caret);
        if (query is null || hasSelection || _viewModel.State == ChatSessionState.Starting)
        {
            CompletionPanel.IsVisible = false;
            return;
        }

        CompletionPanel.IsVisible = true;
        CompletionList.ItemsSource = null;
        CompletionHint.Text = "正在查找…";

        try
        {
            IReadOnlyList<ComposerSuggestion> suggestions;
            if (query.Trigger == '@')
            {
                var cwd = _viewModel.CurrentCwd;
                await Task.Delay(120, token);
                suggestions = await Task.Run(() => ComposerCompletion.FindFiles(cwd, query.Filter, token), token);
            }
            else
            {
                suggestions = _viewModel.SlashCommands
                    .Where(item =>
                        item.Label.Contains(query.Filter, StringComparison.OrdinalIgnoreCase) ||
                        item.Description.Contains(query.Filter, StringComparison.OrdinalIgnoreCase))
                    .Take(40)
                    .ToArray();
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            CompletionList.ItemsSource = suggestions;
            CompletionList.SelectedIndex = suggestions.Count > 0 ? 0 : -1;
            CompletionHint.Text = suggestions.Count > 0
                ? (query.Trigger == '@' ? $"项目文件（最多 {ComposerCompletion.MaxFileResults} 项，文本优先）" : "Pi 命令与 skills") + " · ↑↓ 选择 · Tab / Enter 插入 · Esc 关闭"
                : query.Trigger == '@'
                    ? "未找到文件；请缩小关键词或确认已选择项目（跳过构建目录，限时搜索）"
                    : _viewModel.CommandLoadStatus;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnPromptTextInput(object? sender, TextInputEventArgs args)
    {
        _imeComposing = false;
    }

    private void OnPromptKeyUp(object? sender, KeyEventArgs args)
    {
        if (args.Key is Key.Enter or Key.Escape)
        {
            _imeComposing = false;
        }
    }

    private async void OnPromptPreviewKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.ImeProcessed)
        {
            _imeComposing = true;
            if (args.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                args.Handled = true;
            }

            return;
        }

        if (_imeComposing)
        {
            if (args.Key == Key.Enter && args.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                args.Handled = true;
            }

            return;
        }

        if (args.Key == Key.Enter && args.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            args.Handled = true;
            await _viewModel.SendAsync();
            return;
        }

        if (args.Key == Key.V && args.KeyModifiers == KeyModifiers.Control)
        {
            if (await TryPasteImageFromClipboardAsync())
            {
                args.Handled = true;
            }

            return;
        }

        if (args.KeyModifiers != KeyModifiers.None || !CompletionPanel.IsVisible)
        {
            return;
        }

        if (args.Key == Key.Escape)
        {
            CloseCompletion();
            args.Handled = true;
        }
        else if (args.Key is Key.Up or Key.Down && CompletionList.ItemCount > 0)
        {
            var count = CompletionList.ItemCount;
            var current = CompletionList.SelectedIndex < 0 ? 0 : CompletionList.SelectedIndex;
            CompletionList.SelectedIndex = (current + (args.Key == Key.Down ? 1 : count - 1)) % count;
            if (CompletionList.SelectedItem is { } selected)
            {
                CompletionList.ScrollIntoView(selected);
            }

            args.Handled = true;
        }
        else if (args.Key is Key.Tab or Key.Enter && CompletionList.SelectedItem is ComposerSuggestion)
        {
            AcceptCompletion();
            args.Handled = true;
        }
    }

    private void OnCompletionListPointerReleased(object? sender, PointerReleasedEventArgs args)
    {
        if (args.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        var item = (args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is not ComposerSuggestion suggestion)
        {
            return;
        }

        CompletionList.SelectedItem = suggestion;
        AcceptCompletion();
        args.Handled = true;
    }

    private void AcceptCompletion()
    {
        var text = PromptBox.Text ?? string.Empty;
        var caret = Math.Clamp(PromptBox.CaretIndex, 0, text.Length);
        var query = ComposerCompletion.GetQuery(text, caret);
        if (query is null || CompletionList.SelectedItem is not ComposerSuggestion suggestion)
        {
            return;
        }

        _completionCts?.Cancel();
        _acceptingCompletion = true;
        try
        {
            var insert = suggestion.IsFile
                ? _viewModel.Active.AddFileReference(suggestion.Label, suggestion.InsertText)
                : suggestion.InsertText;
            var updated = string.Concat(
                text.AsSpan(0, query.Start),
                insert,
                text.AsSpan(query.Start + query.Length));
            var nextCaret = query.Start + insert.Length;

            PromptBox.Text = updated;
            _viewModel.InputText = updated;
            PromptBox.CaretIndex = nextCaret;
            PromptBox.SelectionStart = nextCaret;
            PromptBox.SelectionEnd = nextCaret;
            CompletionPanel.IsVisible = false;
            PromptBox.Focus();
        }
        finally
        {
            _acceptingCompletion = false;
        }

        if (suggestion.Label == "/file")
        {
            RefreshCompletion();
        }
    }

    private void OnRemoveFileReferenceClick(object? sender, RoutedEventArgs args)
    {
        if (!_viewModel.CanEditComposer || sender is not Button { Tag: FileReferenceViewModel reference })
        {
            return;
        }

        var updated = _viewModel.InputText
            .Replace(reference.Token + " ", string.Empty, StringComparison.Ordinal)
            .Replace(reference.Token, string.Empty, StringComparison.Ordinal);
        _viewModel.InputText = updated;
        _viewModel.Active.FileReferences.Remove(reference);
        PromptBox.Focus();
    }

    // ---- Image attachments & preview ----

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
                Background = Brushes.Black,
                Content = new Image { Source = preview, Stretch = Stretch.Uniform, Margin = new Thickness(12) },
            };
            window.KeyDown += (_, key) =>
            {
                if (key.Key == Key.Escape)
                {
                    window.Close();
                }
            };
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
            FileTypeFilter =
            [
                new FilePickerFileType("图片")
                {
                    Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.tif", "*.tiff"],
                },
            ],
        });

        foreach (var file in files)
        {
            try
            {
                await using var stream = await file.OpenReadAsync();
                using var memory = new MemoryStream();
                await stream.CopyToAsync(memory);
                memory.Position = 0;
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
        return bitmap.CreateScaledBitmap(new PixelSize(maxWidth, Math.Max(1, height)));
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
                        Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff"))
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
}
