// Created: 2026-12-11
// Purpose: Conversation surface behavior for the Avalonia main window: ScrollViewer-aware
//          bottom following, model selector synchronization, in-conversation find via
//          ConversationFindCoordinator, tab clicks, message copy/quote, and Markdown export.

using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PIHarness.App.Presentation;
using PIHarness.App.ViewModels;
using PIHarness.Core.Models;

namespace PIHarness.Avalonia;

public partial class MainWindow
{
    private readonly HashSet<ChatItemViewModel> _subscribedMessages = [];
    private readonly ChatScrollCoordinator _scrollCoordinator = new(1);
    private readonly ConversationFindCoordinator _findCoordinator = new();
    private BulkObservableCollection<ChatItemViewModel>? _attachedMessages;
    private ScrollViewer? _messageScrollViewer;
    private bool _pendingScroll;
    private bool _isProgrammaticScroll;
    private DateTimeOffset _programmaticScrollUntilUtc = DateTimeOffset.MinValue;
    private bool _suppressModelSelectionChanged;

    private void InitializeConversationSurface()
    {
        MessageList.PointerWheelChanged += OnMessagePointerWheelChanged;
        MessageList.TemplateApplied += OnMessageListTemplateApplied;
        MessageList.Loaded += OnMessageListLoaded;
        AttachActiveMessages();
        EnsureMessageScrollViewer();
    }

    private void AttachActiveMessages()
    {
        if (_attachedMessages is not null)
        {
            _attachedMessages.CollectionChanged -= OnMessagesChanged;
        }

        foreach (var subscribed in _subscribedMessages)
        {
            subscribed.PropertyChanged -= OnMessagePropertyChanged;
        }

        _subscribedMessages.Clear();
        _attachedMessages = _viewModel.Messages;
        _attachedMessages.CollectionChanged += OnMessagesChanged;

        foreach (var item in _attachedMessages)
        {
            item.PropertyChanged += OnMessagePropertyChanged;
            _subscribedMessages.Add(item);
        }
    }

    private void OnActiveConversationChanged()
    {
        _suppressModelSelectionChanged = true;
        try
        {
            AttachActiveMessages();
            _scrollCoordinator.Reset();
            CancelPendingAutoScroll();
            UpdateReturnToLatestVisibility();
            CloseFindBar();
        }
        finally
        {
            _suppressModelSelectionChanged = false;
        }
    }

    private void OnMessageListTemplateApplied(object? sender, TemplateAppliedEventArgs args)
    {
        EnsureMessageScrollViewer();
    }

    private void OnMessageListLoaded(object? sender, RoutedEventArgs args)
    {
        EnsureMessageScrollViewer();
        ScrollToBottomIfNeeded();
    }

    private ScrollViewer? EnsureMessageScrollViewer()
    {
        var viewer = MessageList.FindDescendantOfType<ScrollViewer>();
        if (ReferenceEquals(viewer, _messageScrollViewer))
        {
            return _messageScrollViewer;
        }

        if (_messageScrollViewer is not null)
        {
            _messageScrollViewer.ScrollChanged -= OnMessageScrollChanged;
        }

        _messageScrollViewer = viewer;
        if (_messageScrollViewer is not null)
        {
            _messageScrollViewer.ScrollChanged += OnMessageScrollChanged;
        }

        return _messageScrollViewer;
    }

    private void OnMessagePointerWheelChanged(object? sender, PointerWheelEventArgs args)
    {
        _programmaticScrollUntilUtc = DateTimeOffset.MinValue;
        _scrollCoordinator.OnUserWheel((int)(args.Delta.Y * 120));
        if (args.Delta.Y > 0)
        {
            CancelPendingAutoScroll();
        }

        UpdateReturnToLatestVisibility();
    }

    private void OnMessageScrollChanged(object? sender, ScrollChangedEventArgs args)
    {
        if (_isProgrammaticScroll || sender is not ScrollViewer scrollViewer)
        {
            return;
        }

        var distanceFromBottom = Math.Max(0, scrollViewer.Extent.Height - scrollViewer.Viewport.Height - scrollViewer.Offset.Y);
        if (_scrollCoordinator.IsFollowingLatest && DateTimeOffset.UtcNow <= _programmaticScrollUntilUtc)
        {
            if (distanceFromBottom > 1.0)
            {
                ScrollToBottomIfNeeded();
            }

            return;
        }

        if (args.ExtentDelta.Y > 0 && args.OffsetDelta.Y >= -0.5)
        {
            if (_scrollCoordinator.ShouldFollowExtentChange)
            {
                ScrollToBottomIfNeeded();
            }
            else
            {
                UpdateReturnToLatestVisibility();
            }

            return;
        }

        if (args.ViewportDelta.Y != 0 && Math.Abs(args.OffsetDelta.Y) < 0.5 && _scrollCoordinator.ShouldFollowExtentChange)
        {
            ScrollToBottomIfNeeded();
            return;
        }

        _scrollCoordinator.OnViewportPositionChanged(distanceFromBottom);
        UpdateReturnToLatestVisibility();
    }

    private void OnMessagesChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var subscribed in _subscribedMessages)
            {
                subscribed.PropertyChanged -= OnMessagePropertyChanged;
            }

            _subscribedMessages.Clear();
            _scrollCoordinator.Reset();
            UpdateReturnToLatestVisibility();
        }

        if (args.NewItems is not null)
        {
            foreach (ChatItemViewModel item in args.NewItems)
            {
                item.PropertyChanged += OnMessagePropertyChanged;
                _subscribedMessages.Add(item);
                if (item.Kind == ChatItemKind.User)
                {
                    _scrollCoordinator.ReturnToLatest();
                }
            }
        }

        if (args.OldItems is not null)
        {
            foreach (ChatItemViewModel item in args.OldItems)
            {
                item.PropertyChanged -= OnMessagePropertyChanged;
                _subscribedMessages.Remove(item);
            }
        }

        ScrollToBottomIfNeeded();
    }

    private void OnMessagePropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ChatItemViewModel.Text))
        {
            ScrollToBottomIfNeeded();
        }
    }

    private void CancelPendingAutoScroll() => _pendingScroll = false;

    private void ScrollToBottomIfNeeded()
    {
        if (!_scrollCoordinator.IsFollowingLatest || _viewModel.DisplayMessages.Count == 0)
        {
            return;
        }

        if (_pendingScroll)
        {
            return;
        }

        _pendingScroll = true;
        Dispatcher.UIThread.Post(() =>
        {
            _pendingScroll = false;
            if (!_scrollCoordinator.IsFollowingLatest || _viewModel.DisplayMessages.Count == 0)
            {
                return;
            }

            _isProgrammaticScroll = true;
            _programmaticScrollUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(350);
            try
            {
                MessageList.ScrollIntoView(_viewModel.DisplayMessages[^1]);
                var scrollViewer = EnsureMessageScrollViewer();
                scrollViewer?.ScrollToEnd();
            }
            finally
            {
                _isProgrammaticScroll = false;
                UpdateReturnToLatestVisibility();
            }
        }, DispatcherPriority.Background);
    }

    private void UpdateReturnToLatestVisibility() =>
        ReturnToLatestButton.IsVisible = !_scrollCoordinator.IsFollowingLatest;

    private void OnReturnToLatestClick(object? sender, RoutedEventArgs args)
    {
        _scrollCoordinator.ReturnToLatest();
        UpdateReturnToLatestVisibility();
        ScrollToBottomIfNeeded();
    }

    // ---- Model selector ----

    private async void OnModelSelectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (_suppressModelSelectionChanged ||
            args.AddedItems.Count != 1 ||
            args.AddedItems[0] is not ModelOptionViewModel model ||
            ReferenceEquals(model, _viewModel.SelectedModel))
        {
            return;
        }

        await _viewModel.SelectModelAsync(model);
    }

    // ---- Conversation tabs ----

    private void OnConversationTabClick(object? sender, PointerReleasedEventArgs args)
    {
        if (sender is Border { DataContext: ConversationViewModel conversation })
        {
            _viewModel.ActivateConversation(conversation);
            PromptBox.Focus();
        }
    }

    private async void OnCloseConversationClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: ConversationViewModel conversation })
        {
            return;
        }

        try
        {
            await _viewModel.CloseConversationAsync(conversation);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            _viewModel.ReportRecoverableError($"关闭会话失败：{error.Message}");
        }
    }

    // ---- Message actions & export ----

    private async void OnCopyMessageClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: ChatItemViewModel item })
        {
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
            }
            catch (Exception error)
            {
                _viewModel.ReportRecoverableError($"复制失败：{error.Message}");
            }
        }
    }

    private void OnQuoteMessageClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: ChatItemViewModel item })
        {
            var quoted = string.Join("\n", item.Text.Split('\n').Select(line => "> " + line)) + "\n\n";
            _viewModel.InputText = string.IsNullOrWhiteSpace(_viewModel.InputText)
                ? quoted
                : quoted + _viewModel.InputText;
            PromptBox.Focus();
            PromptBox.CaretIndex = PromptBox.Text?.Length ?? 0;
        }
    }

    private void OnRevokeQueuedClick(object? sender, RoutedEventArgs args)
    {
        if (sender is MenuItem { Tag: ChatItemViewModel item })
        {
            _viewModel.RevokeQueuedMessage(item);
        }
    }

    private async void OnExportConversationClick(object? sender, RoutedEventArgs args)
    {
        var markdown = _viewModel.ExportActiveConversationMarkdown();
        if (string.IsNullOrWhiteSpace(markdown))
        {
            _viewModel.ReportRecoverableError("当前会话还没有可导出的内容。");
            return;
        }

        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出会话为 Markdown",
            DefaultExtension = "md",
            FileTypeChoices = [new FilePickerFileType("Markdown") { Patterns = ["*.md"] }],
        });
        if (file is null)
        {
            return;
        }

        try
        {
            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            await writer.WriteAsync(markdown);
            _viewModel.ReportRecoverableError($"已导出到 {file.Name}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _viewModel.ReportRecoverableError($"导出失败：{error.Message}");
        }
    }

    // ---- In-conversation find (Ctrl+F) ----

    private void OnFindBarOpenClick(object? sender, RoutedEventArgs args) => OpenFindBar();

    private void OpenFindBar()
    {
        FindPanel.IsVisible = true;
        FindBox.Focus();
        FindBox.SelectAll();
        if (!string.IsNullOrEmpty(FindBox.Text))
        {
            RunFind();
        }
    }

    private void CloseFindBar()
    {
        FindPanel.IsVisible = false;
        _findCoordinator.Clear();
        FindCountText.Text = string.Empty;
    }

    private void OnFindTextChanged(object? sender, TextChangedEventArgs args) => RunFind();

    private void RunFind()
    {
        _findCoordinator.Search(_viewModel.DisplayMessages, FindBox.Text);
        UpdateFindMatchView();
    }

    private void OnFindNextClick(object? sender, RoutedEventArgs args) => MoveFind(1);

    private void OnFindPreviousClick(object? sender, RoutedEventArgs args) => MoveFind(-1);

    private void OnFindBarCloseClick(object? sender, RoutedEventArgs args) => CloseFindBar();

    private void OnFindBoxKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter)
        {
            MoveFind(args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            args.Handled = true;
        }
        else if (args.Key == Key.Escape)
        {
            CloseFindBar();
            args.Handled = true;
        }
        else if (args.Key == Key.F && args.KeyModifiers == KeyModifiers.Control)
        {
            OpenFindBar();
            args.Handled = true;
        }
    }

    private void MoveFind(int delta)
    {
        _findCoordinator.Move(delta);
        UpdateFindMatchView();
    }

    private void UpdateFindMatchView()
    {
        FindCountText.Text = _findCoordinator.CountText;
        var match = _findCoordinator.CurrentMatch;
        if (match is null)
        {
            return;
        }

        _scrollCoordinator.OnUserWheel(120);
        UpdateReturnToLatestVisibility();
        ScrollToFindMatch(match);
    }

    private void ScrollToFindMatch(ChatItemViewModel match)
    {
        var topLevelItem = FindOwningDisplayMessage(match) ?? match;
        MessageList.ScrollIntoView(topLevelItem);
        if (!ReferenceEquals(topLevelItem, match))
        {
            Dispatcher.UIThread.Post(() =>
            {
                var targetVisual = MessageList
                    .GetVisualDescendants()
                    .OfType<Control>()
                    .FirstOrDefault(control => ReferenceEquals(control.DataContext, match));
                targetVisual?.BringIntoView();
            }, DispatcherPriority.Loaded);
        }
    }

    private ChatItemViewModel? FindOwningDisplayMessage(ChatItemViewModel target)
    {
        foreach (var item in _viewModel.DisplayMessages)
        {
            if (ReferenceEquals(item, target))
            {
                return item;
            }

            if (item.Kind == ChatItemKind.ActivityGroup &&
                item.Children.Any(child => ReferenceEquals(child, target)))
            {
                return item;
            }
        }

        return null;
    }
}
