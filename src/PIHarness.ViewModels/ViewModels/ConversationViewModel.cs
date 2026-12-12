// Created: 2026-09-08
// Purpose: Own one conversation (RPC process, chat items, drafts, models and token usage) so several
//          sessions can stream in parallel while the user keeps another conversation in view.

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using PIHarness.App.Presentation;
using PIHarness.Core.Models;
using PIHarness.Core.Rpc;
using PIHarness.Core.Sessions;

namespace PIHarness.App.ViewModels;

public sealed partial class ConversationViewModel : ObservableObject, IAsyncDisposable
{
    private readonly Func<PiRpcClient> _rpcClientFactory;
    private readonly SynchronizationContext? _uiContext;
    private readonly Dictionary<int, ChatItemViewModel> _streamItems = new();
    private readonly Dictionary<string, ChatItemViewModel> _toolItems = new(StringComparer.Ordinal);
    private readonly Stopwatch _turnTimer = new();
    private PiRpcClient? _rpcClient;
    private string _inputText = string.Empty;
    private string _title;
    private string _cwd = string.Empty;
    private string _modelText = "";
    private string _statusText = "就绪";
    private ModelOptionViewModel? _selectedModel;
    private ChatSessionState _state = ChatSessionState.Idle;
    private bool _isLoadingHistory;
    private bool _disposed;
    private bool _hasActiveTurn;
    private TokenUsage _activeTurnUsage;
    private TokenUsage _totalUsage;
    private bool _isSending;
    private bool _hasUnread;
    private bool _isActive;
    private DateTimeOffset _lastActivityAt = DateTimeOffset.Now;
    private readonly List<(ChatItemViewModel Item, string Text, ImageAttachmentViewModel[] Images)> _pendingQueue = [];
    private bool _needsGeneratedTitle;

    public ConversationViewModel(string key, Func<PiRpcClient> rpcClientFactory, SynchronizationContext? uiContext, string title = "选择一个会话")
    {
        Key = key;
        _rpcClientFactory = rpcClientFactory;
        _uiContext = uiContext;
        _title = title;
        SendCommand = new AsyncRelayCommand(SendAsync, () => CanSend);
        StopCommand = new AsyncRelayCommand(StopAsync, () => State == ChatSessionState.Streaming);
        ReconnectCommand = new AsyncRelayCommand(ReconnectAsync, () => CanReconnect);
        ReloadCommand = new AsyncRelayCommand(ReloadAsync, () => CanReload);
        Messages.CollectionChanged += OnProjectionChanged;
    }

    /// <summary>Identity inside <see cref="MainViewModel"/>: the session file path, or "new:cwd" before pi persists one.</summary>
    public string Key { get; private set; }
    public string? SessionPath { get; private set; }

    public event EventHandler<(string OldKey, string NewKey)>? KeyChanged;

    /// <summary>Raised when a background turn settles or the pi process fails, so the shell can notify the user.</summary>
    public event Action<ConversationViewModel, string>? Attention;

    public BulkObservableCollection<ChatItemViewModel> Messages { get; } = [];
    public ObservableCollection<ImageAttachmentViewModel> Attachments { get; } = [];
    public ObservableCollection<FileReferenceViewModel> FileReferences { get; } = [];
    public ObservableCollection<QuotedSnippetViewModel> QuotedSnippets { get; } = [];
    public bool HasQuotedSnippets => QuotedSnippets.Count > 0;

    public QuotedSnippetViewModel? AddQuotedSnippet(string text)
    {
        var normalized = text.ReplaceLineEndings("\n").Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        var existing = QuotedSnippets.FirstOrDefault(item => string.Equals(item.FullText, normalized, StringComparison.Ordinal));
        if (existing is not null)
        {
            return existing;
        }

        var snippet = new QuotedSnippetViewModel(Guid.NewGuid().ToString("N"), normalized);
        QuotedSnippets.Add(snippet);
        OnPropertyChanged(nameof(HasQuotedSnippets));
        OnPropertyChanged(nameof(CanSend));
        SendCommand.RaiseCanExecuteChanged();
        return snippet;
    }

    public void RemoveQuotedSnippet(QuotedSnippetViewModel snippet)
    {
        if (QuotedSnippets.Remove(snippet))
        {
            OnPropertyChanged(nameof(HasQuotedSnippets));
            OnPropertyChanged(nameof(CanSend));
            SendCommand.RaiseCanExecuteChanged();
        }
    }

    public void ClearQuotedSnippets()
    {
        if (QuotedSnippets.Count == 0)
        {
            return;
        }

        QuotedSnippets.Clear();
        OnPropertyChanged(nameof(HasQuotedSnippets));
        OnPropertyChanged(nameof(CanSend));
        SendCommand.RaiseCanExecuteChanged();
    }

    public string ComposeMessageWithQuotes(string expandedInput)
    {
        if (QuotedSnippets.Count == 0)
        {
            return expandedInput;
        }

        var quoteBlocks = string.Join("\n\n", QuotedSnippets.Select(q => q.ToMarkdownQuote()));
        return string.IsNullOrWhiteSpace(expandedInput)
            ? quoteBlocks
            : $"{quoteBlocks}\n\n{expandedInput}";
    }
    private int _fileReferenceSequence;
    public string AddFileReference(string name, string originalText)
    {
        var reference = new FileReferenceViewModel($"〔文件{++_fileReferenceSequence}〕", name, originalText.TrimEnd());
        FileReferences.Add(reference);
        return reference.Token + " ";
    }

    public string ExpandFileReferences(string input) => System.Text.RegularExpressions.Regex.Replace(input, "〔文件[0-9]+〕",
        match => FileReferences.FirstOrDefault(reference => reference.Token == match.Value)?.OriginalText ?? match.Value);
    public ObservableCollection<ComposerSuggestion> SlashCommands { get; } = [];
    public ObservableCollection<ModelOptionViewModel> Models { get; } = [];
    public string CommandLoadStatus { get; private set; } = "选择会话后加载 Pi 命令与 skills";

    public AsyncRelayCommand SendCommand { get; }
    public AsyncRelayCommand StopCommand { get; }
    public AsyncRelayCommand ReconnectCommand { get; }
    public AsyncRelayCommand ReloadCommand { get; }

    public string InputText
    {
        get => _inputText;
        set
        {
            if (SetProperty(ref _inputText, value))
            {
                OnPropertyChanged(nameof(CanSend));
                SendCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public string Cwd
    {
        get => _cwd;
        private set
        {
            if (SetProperty(ref _cwd, value))
            {
                OnPropertyChanged(nameof(CurrentProjectName));
            }
        }
    }

    public string ModelText
    {
        get => _modelText;
        private set => SetProperty(ref _modelText, value);
    }

    public ModelOptionViewModel? SelectedModel
    {
        get => _selectedModel;
        set => SetProperty(ref _selectedModel, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public ChatSessionState State
    {
        get => _state;
        private set
        {
            if (!SetProperty(ref _state, value))
            {
                return;
            }

            StatusText = value switch
            {
                ChatSessionState.Idle => "就绪",
                ChatSessionState.Starting => "正在启动 pi…",
                ChatSessionState.Ready => "就绪",
                ChatSessionState.SwitchingModel => "正在切换模型…",
                ChatSessionState.Streaming => "pi 正在处理…",
                ChatSessionState.Stopping => "正在停止…",
                ChatSessionState.Faulted => "发生错误",
                _ => string.Empty,
            };
            OnPropertyChanged(nameof(CanSend));
            OnPropertyChanged(nameof(CanSwitchSession));
            OnPropertyChanged(nameof(CanChangeModel));
            OnPropertyChanged(nameof(IsStreaming));
            OnPropertyChanged(nameof(CanReconnect));
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(CanReload));
            ReloadCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(EmptyConversationText));
            SendCommand.RaiseCanExecuteChanged();
            StopCommand.RaiseCanExecuteChanged();
            ReconnectCommand.RaiseCanExecuteChanged();
        }
    }

    public bool CanSend =>
        !_isSending &&
        (!string.IsNullOrWhiteSpace(InputText) || Attachments.Count > 0 || QuotedSnippets.Count > 0) &&
        (State == ChatSessionState.Ready || (State == ChatSessionState.Streaming && CanEditComposer));

    /// <summary>Messages typed while the turn is streaming; they are sent automatically once it settles.</summary>
    public IReadOnlyList<ChatItemViewModel> PendingMessages => _pendingQueue.Select(entry => entry.Item).ToArray();
    public bool CanSwitchSession => !_isSending;
    public bool CanChangeModel => !_isSending && State == ChatSessionState.Ready && Models.Count > 0;
    public bool IsStreaming => State is ChatSessionState.Streaming or ChatSessionState.Stopping;
    public bool IsBusy => State is ChatSessionState.Streaming or ChatSessionState.Stopping or ChatSessionState.Starting or ChatSessionState.SwitchingModel;
    public bool CanReconnect => CanSwitchSession && State == ChatSessionState.Faulted && Directory.Exists(Cwd);
    public bool CanReload => !_isSending && !_hasActiveTurn && State == ChatSessionState.Ready && Directory.Exists(Cwd);
    public string EmptyConversationText => State switch
    {
        ChatSessionState.Ready => "在下方输入消息，开始这个对话",
        ChatSessionState.Starting => "正在准备对话…",
        _ => "选择左侧会话，或新建一个对话",
    };
    public string MessageCountText => Messages.Count == 0 ? "尚无消息" : $"{Messages.Count} 项";
    public bool HasNoMessages => Messages.Count == 0;

    /// <summary>Accumulated tokens of the loaded history plus every turn finished in this app run.</summary>
    public TokenUsage TotalUsage
    {
        get => _totalUsage;
        private set
        {
            if (SetProperty(ref _totalUsage, value))
            {
                NotifyUsageBreakdownChanged();
            }
        }
    }

    public string TotalTokensText => $"累计 Tokens {_totalUsage.TotalTokens:N0}";

    public bool HasUnread
    {
        get => _hasUnread;
        set => SetProperty(ref _hasUnread, value);
    }

    /// <summary>Whether this conversation is shown in the main chat surface (tab highlight).</summary>
    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    /// <summary>Last local interaction (send, queued message or pi event); drives idle recycling.</summary>
    public DateTimeOffset LastActivityAt => _lastActivityAt;

    private void TouchActivity() => _lastActivityAt = DateTimeOffset.Now;

    internal void SetLastActivityForTest(DateTimeOffset time) => _lastActivityAt = time;

    /// <summary>Render the whole conversation (active branch in memory) as a portable Markdown document.</summary>
    public string ExportMarkdown()
    {
        var builder = new StringBuilder();
        builder.AppendLine($"# {Title}");
        builder.AppendLine();
        if (!string.IsNullOrWhiteSpace(Cwd))
        {
            builder.AppendLine($"> 项目目录：`{Cwd}`");
            builder.AppendLine();
        }

        foreach (var item in Messages)
        {
            switch (item.Kind)
            {
                case ChatItemKind.User:
                    builder.AppendLine("### 🧑 用户").AppendLine().AppendLine(item.Text).AppendLine();
                    break;
                case ChatItemKind.Assistant:
                    builder.AppendLine("### 🤖 助手").AppendLine().AppendLine(item.Text).AppendLine();
                    break;
                case ChatItemKind.Thinking:
                    builder.AppendLine("<details><summary>思考过程</summary>").AppendLine().AppendLine(item.Text)
                        .AppendLine().AppendLine("</details>").AppendLine();
                    break;
                case ChatItemKind.Tool:
                    builder.AppendLine($"<details><summary>{item.Title}</summary>").AppendLine()
                        .AppendLine("```text").AppendLine(item.Text).AppendLine("```")
                        .AppendLine().AppendLine("</details>").AppendLine();
                    break;
                case ChatItemKind.Metrics:
                    builder.AppendLine($"*{item.Text}*").AppendLine();
                    break;
                case ChatItemKind.Error:
                    builder.AppendLine($"**⚠ 错误**：{item.Text}").AppendLine();
                    break;
            }
        }

        return builder.ToString();
    }

    public bool IsLoadingHistory
    {
        get => _isLoadingHistory;
        private set => SetProperty(ref _isLoadingHistory, value);
    }

    public async Task StartNewAsync(string cwd)
    {
        ThrowIfDisposed();
        if (!Directory.Exists(cwd))
        {
            StatusText = $"项目路径不存在：{cwd}";
            return;
        }

        await RunOnUiAsync(() =>
        {
            State = ChatSessionState.Starting;
            ClearPendingQueue();
            Messages.Clear();
            Title = "新对话";
            _needsGeneratedTitle = true;
            Cwd = Path.GetFullPath(cwd);
            ModelText = string.Empty;
            Models.Clear();
            SelectedModel = null;
            IsLoadingHistory = false;
            TotalUsage = default;
            LastTurnDuration = null;
            LastTurnUsage = default;
            DetectedOutputFiles.Clear();
            OnPropertyChanged(nameof(HasDetectedOutputFiles));
            ResetActiveTurn();
        }).ConfigureAwait(false);
        await StartRpcAsync(new PiStartOptions(Path.GetFullPath(cwd))).ConfigureAwait(false);
    }

    public async Task OpenAsync(SessionSummary session)
    {
        ArgumentNullException.ThrowIfNull(session);
        ThrowIfDisposed();
        if (!Directory.Exists(session.Cwd))
        {
            StatusText = $"项目路径不存在：{session.Cwd}";
            return;
        }

        await RunOnUiAsync(() =>
        {
            State = ChatSessionState.Starting;
            ClearPendingQueue();
            Messages.Clear();
            SessionPath = Path.GetFullPath(session.SessionPath);
            Title = session.Title;
            _needsGeneratedTitle = false;
            Cwd = session.Cwd;
            ModelText = string.Empty;
            Models.Clear();
            SelectedModel = null;
            IsLoadingHistory = true;
            TotalUsage = default;
            LastTurnDuration = null;
            LastTurnUsage = default;
            DetectedOutputFiles.Clear();
            OnPropertyChanged(nameof(HasDetectedOutputFiles));
            ResetActiveTurn();
        }).ConfigureAwait(false);
        var historyTask = SessionHistoryReader.ReadAsync(session.SessionPath, CancellationToken.None);
        await StartRpcAsync(new PiStartOptions(session.Cwd, session.SessionPath), historyTask).ConfigureAwait(false);
    }

    public async Task SendAsync()
    {
        ThrowIfDisposed();
        // Steering: a message typed while the turn is streaming is queued and sent when it settles.
        if (State == ChatSessionState.Streaming)
        {
            await EnqueuePendingAsync();
            return;
        }

        var client = _rpcClient;
        if (!CanSend || client is null)
        {
            return;
        }

        var expanded = ExpandFileReferences(InputText).Trim();
        if (expanded.Equals("/reload", StringComparison.OrdinalIgnoreCase) && Attachments.Count == 0 && QuotedSnippets.Count == 0)
        {
            InputText = string.Empty;
            await ReloadAsync();
            return;
        }
        var message = ComposeMessageWithQuotes(expanded);
        var images = Attachments.ToArray();
        if (message.Length == 0) message = "请分析这些图片。";
        await DispatchPromptAsync(client, message, images).ConfigureAwait(false);
    }

    private Task EnqueuePendingAsync()
    {
        var message = ComposeMessageWithQuotes(ExpandFileReferences(InputText).Trim());
        var images = Attachments.ToArray();
        if (message.Length == 0) message = "请分析这些图片。";
        var queuedItem = new ChatItemViewModel(ChatItemKind.Queued, message) { Images = images };
        _pendingQueue.Add((queuedItem, message, images));
        TouchActivity();
        return RunOnUiAsync(() =>
        {
            Messages.Add(queuedItem);
            InputText = string.Empty;
            Attachments.Clear();
            FileReferences.Clear();
            ClearQuotedSnippets();
            OnPropertyChanged(nameof(PendingCountText));
            StatusText = $"已排队 {_pendingQueue.Count} 条，当前回答结束后自动发送";
        });
    }

    public string PendingCountText => _pendingQueue.Count == 0 ? string.Empty : $"排队 {_pendingQueue.Count}";

    /// <summary>User withdrew a queued message before it was sent.</summary>
    public void RevokeQueued(ChatItemViewModel item)
    {
        var index = _pendingQueue.FindIndex(entry => ReferenceEquals(entry.Item, item));
        if (index < 0)
        {
            return;
        }

        _pendingQueue.RemoveAt(index);
        Messages.Remove(item);
        OnPropertyChanged(nameof(PendingCountText));
        StatusText = _pendingQueue.Count == 0 ? "已撤回排队消息" : $"已撤回；剩余排队 {_pendingQueue.Count} 条";
    }

    private async Task DrainPendingQueueAsync()
    {
        if (_pendingQueue.Count == 0 || State != ChatSessionState.Ready || _disposed)
        {
            return;
        }

        var (queuedItem, message, images) = _pendingQueue[0];
        _pendingQueue.RemoveAt(0);
        var client = _rpcClient;
        if (client is null)
        {
            return;
        }

        await RunOnUiAsync(() =>
        {
            Messages.Remove(queuedItem);
            OnPropertyChanged(nameof(PendingCountText));
        }).ConfigureAwait(false);
        await DispatchPromptAsync(client, message, images).ConfigureAwait(false);
    }

    /// <summary>Remove queued-but-unsent messages (stop, reload or process exit invalidates them).</summary>
    private void ClearPendingQueue()
    {
        if (_pendingQueue.Count == 0)
        {
            return;
        }

        var items = _pendingQueue.Select(entry => entry.Item).ToArray();
        _pendingQueue.Clear();
        OnPropertyChanged(nameof(PendingCountText));
        foreach (var item in items)
        {
            Messages.Remove(item);
        }
    }

    private async Task DispatchPromptAsync(PiRpcClient client, string message, ImageAttachmentViewModel[] images)
    {
        var sentItem = new ChatItemViewModel(ChatItemKind.User, message) { Images = images };
        await RunOnUiAsync(() =>
        {
            _isSending = true;
            OnPropertyChanged(nameof(CanEditComposer));
            OnPropertyChanged(nameof(CanSwitchSession));
            Messages.Add(sentItem);
            if (_needsGeneratedTitle || string.IsNullOrWhiteSpace(Title) || Title == "新对话" || Title == "选择一个会话")
                Title = message.ReplaceLineEndings(" ").Trim()[..Math.Min(60, message.ReplaceLineEndings(" ").Trim().Length)];
            _needsGeneratedTitle = false;
            _streamItems.Clear();
            _toolItems.Clear();
            _activeTurnUsage = default;
            _hasActiveTurn = true;
            _turnTimer.Restart();
            TouchActivity();
            State = ChatSessionState.Streaming;
        }).ConfigureAwait(false);

        try
        {
            await client.SendPromptAsync(message, images.Select(image => image.ToPromptImage()).ToArray(), CancellationToken.None).ConfigureAwait(false);
            await RunOnUiAsync(() =>
            {
                InputText = string.Empty;
                Attachments.Clear();
                FileReferences.Clear();
                ClearQuotedSnippets();
            }).ConfigureAwait(false);
            // An extension can handle a command without starting an agent turn.
            if (message.StartsWith('/'))
            {
                JsonElement state;
                try { state = await client.RequestAsync("get_state", CancellationToken.None).ConfigureAwait(false); }
                catch (Exception exception) when (exception is PiRpcException or IOException or ObjectDisposedException)
                {
                    await ShowErrorAsync($"命令已接受，但无法确认运行状态：{exception.Message}。请重新连接会话。").ConfigureAwait(false);
                    return;
                }
                await RunOnUiAsync(() =>
                {
                    if (state.TryGetProperty("data", out var data) &&
                        data.TryGetProperty("isStreaming", out var streaming) && !streaming.GetBoolean() && _hasActiveTurn)
                    {
                        ResetActiveTurn();
                        State = ChatSessionState.Ready;
                    }
                }).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is PiRpcException or IOException or ObjectDisposedException)
        {
            await RunOnUiAsync(() =>
            {
                ResetActiveTurn();
                if (!string.IsNullOrEmpty(InputText) || Attachments.Count > 0) Messages.Remove(sentItem);
                State = ChatSessionState.Faulted;
                StatusText = $"发送未确认：{exception.Message}。草稿已保留；重新连接会话核对历史后再发送。";
                Messages.Add(new ChatItemViewModel(ChatItemKind.Error, StatusText));
            }).ConfigureAwait(false);
        }
        finally
        {
            await RunOnUiAsync(() =>
            {
                _isSending = false;
                OnPropertyChanged(nameof(CanEditComposer));
                OnPropertyChanged(nameof(CanSend));
                OnPropertyChanged(nameof(CanSwitchSession));
                OnPropertyChanged(nameof(CanChangeModel));
                OnPropertyChanged(nameof(CanReconnect));
                OnPropertyChanged(nameof(CanReload));
                ReconnectCommand.RaiseCanExecuteChanged();
                ReloadCommand.RaiseCanExecuteChanged();
                SendCommand.RaiseCanExecuteChanged();
            }).ConfigureAwait(false);
        }
    }

    public async Task StopAsync()
    {
        ThrowIfDisposed();
        if (State != ChatSessionState.Streaming || _rpcClient is null)
        {
            return;
        }

        // Revoke queued steering messages first: the abort may settle the current turn,
        // which would otherwise auto-dispatch them.
        await RunOnUiAsync(() =>
        {
            ClearPendingQueue();
            State = ChatSessionState.Stopping;
            StatusText = "已停止生成，排队的消息已撤回。";
        }).ConfigureAwait(false);
        try
        {
            await _rpcClient.AbortAsync(CancellationToken.None).ConfigureAwait(false);
            await RunOnUiAsync(() => State = ChatSessionState.Ready).ConfigureAwait(false);
        }
        catch (PiRpcException exception)
        {
            await ShowErrorAsync($"停止生成失败：{exception.Message}").ConfigureAwait(false);
        }
    }

    public Task ReconnectAsync()
    {
        if (!CanReconnect) return Task.CompletedTask;
        return SessionPath is { } path
            ? OpenAsync(new SessionSummary(path, Cwd, Title, DateTimeOffset.Now, DateTimeOffset.Now))
            : StartNewAsync(Cwd);
    }

    /// <summary>RPC has no built-in reload command. Reopen the persisted session in a fresh Pi process.</summary>
    public async Task ReloadAsync()
    {
        if (!CanReload) return;
        var title = Title;
        var path = SessionPath is { } saved && File.Exists(saved) ? saved : null;
        if (SessionPath is not null && path is null && Messages.Any(message => message.Kind is ChatItemKind.User or ChatItemKind.Assistant))
        {
            ReportRecoverableError("会话文件不存在，无法安全重载。请先检查原文件。");
            return;
        }
        await StartRpcAsync(new PiStartOptions(Cwd, path)).ConfigureAwait(false);
        await RunOnUiAsync(() =>
        {
            Title = title;
            if (State == ChatSessionState.Ready) StatusText = "已重载模型配置、提示词与 skills（当前会话）";
        }).ConfigureAwait(false);
    }

    public async Task SelectModelAsync(ModelOptionViewModel? model)
    {
        ThrowIfDisposed();
        if (model is null || !CanChangeModel || _rpcClient is null ||
            string.Equals(model.Key, ModelText, StringComparison.Ordinal))
        {
            return;
        }

        var previous = SelectedModel;
        await RunOnUiAsync(() => State = ChatSessionState.SwitchingModel).ConfigureAwait(false);
        try
        {
            var response = await _rpcClient.RequestAsync(
                "set_model",
                new Dictionary<string, object?>
                {
                    ["provider"] = model.Provider,
                    ["modelId"] = model.Id,
                },
                TimeSpan.FromSeconds(30),
                CancellationToken.None).ConfigureAwait(false);
            await RunOnUiAsync(() =>
            {
                ApplySelectedModel(response, model);
                State = ChatSessionState.Ready;
            }).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is PiRpcException or IOException)
        {
            await RunOnUiAsync(() =>
            {
                SelectedModel = previous;
                State = ChatSessionState.Ready;
                StatusText = $"模型切换失败：{exception.Message}";
                Messages.Add(new ChatItemViewModel(ChatItemKind.Error, StatusText));
            }).ConfigureAwait(false);
        }
    }

    public bool CanEditComposer => !_isSending;

    public bool AddAttachment(ImageAttachmentViewModel image)
    {
        if (!CanEditComposer) return false;
        if (Attachments.Count >= ImageAttachmentViewModel.MaxImages)
        {
            ReportRecoverableError("每条消息最多添加 4 张图片，请移除后再添加。");
            return false;
        }
        Attachments.Add(image);
        return true;
    }

    public void ReportRecoverableError(string message)
    {
        StatusText = message;
    }

    /// <summary>A local rename overrides the title previously read from pi.</summary>
    internal void ApplySessionRename(string title)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            Title = title;
            _needsGeneratedTitle = false;
        }
    }

    // Synthetic presentation state for public documentation screenshots; never touches a pi process.
    internal void PrepareDocumentationDemo(string? cwd = null)
    {
        Title = "Pi Harbor 使用演示";
        Cwd = cwd ?? "示例对话 · 左侧真实项目名称与会话标题已遮挡";
        StatusText = "本地会话自动发现已开启";
        ModelText = "";
        var demoModel = new ModelOptionViewModel("demo", "model", "模型示例");
        Models.Add(demoModel);
        SelectedModel = demoModel;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await CloseRpcClientAsync().ConfigureAwait(false);
    }

    private async Task StartRpcAsync(
        PiStartOptions options,
        Task<SessionHistorySnapshot>? historyTask = null)
    {
        await RunOnUiAsync(() => State = ChatSessionState.Starting).ConfigureAwait(false);
        // Reconnects reuse this conversation; the previous process must be retired first.
        await CloseRpcClientAsync().ConfigureAwait(false);
        var client = _rpcClientFactory();
        client.EventReceived += OnRpcEventReceived;
        client.Exited += OnRpcExited;
        _rpcClient = client;

        try
        {
            await client.StartAsync(options, CancellationToken.None).ConfigureAwait(false);
            var stateTask = client.RequestAsync(
                "get_state",
                null,
                TimeSpan.FromMinutes(2),
                CancellationToken.None);
            var modelsTask = RequestAvailableModelsAsync(client);
            var commandsTask = RequestCommandsAsync(client);
            if (historyTask is not null)
            {
                await ApplyLocalHistoryAsync(historyTask).ConfigureAwait(false);
            }

            var stateResponse = await stateTask.ConfigureAwait(false);
            var modelsResponse = await modelsTask.ConfigureAwait(false);
            var commandsResponse = await commandsTask.ConfigureAwait(false);
            await RunOnUiAsync(() =>
            {
                ApplyStateResponse(stateResponse);
                ApplyAvailableModels(modelsResponse);
                ApplyCommands(commandsResponse);
                State = ChatSessionState.Ready;
            }).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is PiRpcException or IOException or UnauthorizedAccessException)
        {
            await RunOnUiAsync(() => IsLoadingHistory = false).ConfigureAwait(false);
            await ShowErrorAsync($"打开 pi 会话失败：{exception.Message}").ConfigureAwait(false);
        }
    }

    private async Task CloseRpcClientAsync()
    {
        var client = _rpcClient;
        _rpcClient = null;
        if (client is null)
        {
            return;
        }

        client.EventReceived -= OnRpcEventReceived;
        client.Exited -= OnRpcExited;
        await client.DisposeAsync().ConfigureAwait(false);
    }

    private void ApplyStateResponse(JsonElement response)
    {
        if (!response.TryGetProperty("data", out var data))
        {
            return;
        }

        if (data.TryGetProperty("sessionName", out var name) && name.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(name.GetString()) && (string.IsNullOrWhiteSpace(Title) || Title == "新对话"))
        {
            Title = name.GetString()!;
        }

        if (data.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.Object)
        {
            var provider = ReadString(model, "provider");
            var id = ReadString(model, "id");
            ModelText = string.IsNullOrWhiteSpace(provider) ? id : $"{provider}/{id}";
        }

        var sessionFile = ReadString(data, "sessionFile");
        if (!string.IsNullOrWhiteSpace(sessionFile))
        {
            var fullSessionFile = Path.GetFullPath(sessionFile);
            if (!string.Equals(SessionPath, fullSessionFile, StringComparison.OrdinalIgnoreCase))
            {
                var oldKey = Key;
                SessionPath = fullSessionFile;
                Key = fullSessionFile;
                KeyChanged?.Invoke(this, (oldKey, fullSessionFile));
            }
        }
    }

    private static async Task<JsonElement?> RequestCommandsAsync(PiRpcClient client)
    {
        try { return await client.RequestAsync("get_commands", null, TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false); }
        catch (Exception exception) when (exception is PiRpcException or IOException) { return null; }
    }

    private void ApplyCommands(JsonElement? response)
    {
        SlashCommands.Clear();
        SlashCommands.Add(new ComposerSuggestion("/reload", "重载当前会话的配置、提示词与 skills", "/reload"));
        SlashCommands.Add(new ComposerSuggestion("/file", "引用项目文件（也可输入 @）", "/file "));
        CommandLoadStatus = "当前 Pi 未提供命令；可继续输入文字";
        if (response is not { } value || !value.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("commands", out var commands) || commands.ValueKind != JsonValueKind.Array) return;
        foreach (var command in commands.EnumerateArray())
        {
            var name = ReadString(command, "name");
            if (string.IsNullOrWhiteSpace(name)) continue;
            var source = ReadString(command, "source");
            var category = source == "skill" ? "Skill" : source == "prompt" ? "提示模板" : "扩展命令";
            SlashCommands.Add(new ComposerSuggestion("/" + name, category + " · " + ReadString(command, "description"), "/" + name + " "));
        }
        CommandLoadStatus = SlashCommands.Count == 0 ? "当前会话没有可用的命令或 skills" : "未找到匹配的命令或 skill";
    }

    private static async Task<JsonElement?> RequestAvailableModelsAsync(PiRpcClient client)
    {
        try
        {
            return await client.RequestAsync(
                "get_available_models",
                null,
                TimeSpan.FromMinutes(2),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is PiRpcException or IOException)
        {
            return null;
        }
    }

    private void ApplyAvailableModels(JsonElement? response)
    {
        Models.Clear();
        if (response.HasValue && response.Value.TryGetProperty("data", out var data) &&
            data.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in models.EnumerateArray())
            {
                var provider = ReadString(item, "provider");
                var id = ReadString(item, "id");
                if (!string.IsNullOrWhiteSpace(provider) && !string.IsNullOrWhiteSpace(id))
                {
                    Models.Add(new ModelOptionViewModel(provider, id, ReadString(item, "name")));
                }
            }
        }

        var current = Models.FirstOrDefault(model => string.Equals(model.Key, ModelText, StringComparison.Ordinal));
        if (current is null && TrySplitModelKey(ModelText, out var fallbackProvider, out var fallbackId))
        {
            current = new ModelOptionViewModel(fallbackProvider, fallbackId, string.Empty);
            Models.Insert(0, current);
        }

        SelectedModel = current;
        OnPropertyChanged(nameof(CanChangeModel));
    }

    private void ApplySelectedModel(JsonElement response, ModelOptionViewModel fallback)
    {
        var selected = fallback;
        if (response.TryGetProperty("data", out var data))
        {
            var provider = ReadString(data, "provider");
            var id = ReadString(data, "id");
            if (!string.IsNullOrWhiteSpace(provider) && !string.IsNullOrWhiteSpace(id))
            {
                selected = Models.FirstOrDefault(model => model.Provider == provider && model.Id == id)
                    ?? new ModelOptionViewModel(provider, id, ReadString(data, "name"));
            }
        }

        SelectedModel = selected;
        ModelText = selected.Key;
    }

    private static bool TrySplitModelKey(string key, out string provider, out string id)
    {
        var separator = key.IndexOf('/');
        if (separator > 0 && separator < key.Length - 1)
        {
            provider = key[..separator];
            id = key[(separator + 1)..];
            return true;
        }

        provider = string.Empty;
        id = string.Empty;
        return false;
    }

    private async Task ApplyLocalHistoryAsync(Task<SessionHistorySnapshot> historyTask)
    {
        try
        {
            var snapshot = await historyTask.ConfigureAwait(false);
            var toolArgsByKey = new Dictionary<string, string>(StringComparer.Ordinal);
            var items = new ChatItemViewModel[snapshot.Items.Count];
            for (var index = 0; index < snapshot.Items.Count; index++)
            {
                items[index] = CreateHistoryViewModel(snapshot.Items[index], toolArgsByKey);
            }
            var total = new TokenUsage(
                snapshot.Items.Sum(item => item.Metrics?.Input ?? 0),
                snapshot.Items.Sum(item => item.Metrics?.Output ?? 0),
                snapshot.Items.Sum(item => item.Metrics?.CacheRead ?? 0),
                snapshot.Items.Sum(item => item.Metrics?.CacheWrite ?? 0),
                snapshot.Items.Sum(item => item.Metrics?.Reasoning ?? 0),
                snapshot.Items.Sum(item => item.Metrics?.TotalTokens ?? 0));
            var lastMetrics = snapshot.Items.LastOrDefault(item => item.Metrics is not null)?.Metrics;
            await RunOnUiAsync(() =>
            {
                Messages.ReplaceAll(items);
                TotalUsage = total;
                LastTurnDuration = lastMetrics?.Duration;
                LastTurnUsage = lastMetrics?.Usage ?? default;
                RecountTools();
                RefreshDetectedOutputFiles();
            }).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            await RunOnUiAsync(() => Messages.ReplaceAll(
                [new ChatItemViewModel(ChatItemKind.Error, $"读取本地历史失败：{exception.Message}")])).ConfigureAwait(false);
        }
        finally
        {
            await RunOnUiAsync(() => IsLoadingHistory = false).ConfigureAwait(false);
        }
    }

    private static ChatItemViewModel CreateHistoryViewModel(
        SessionHistoryItem item,
        IDictionary<string, string> toolArgsByKey)
    {
        var title = item.Title;
        string? summaryArg = null;
        if (item.Kind == ChatItemKind.Tool)
        {
            if (item.Title.StartsWith("工具：", StringComparison.Ordinal))
            {
                var toolName = item.Title["工具：".Length..];
                var extracted = ToolSummaryFormatter.ExtractSummaryArg(item.Text);
                if (!string.IsNullOrEmpty(extracted))
                {
                    summaryArg = extracted;
                    if (!string.IsNullOrWhiteSpace(item.Key))
                    {
                        toolArgsByKey[item.Key] = extracted;
                    }
                }

                title = ToolSummaryFormatter.FormatHeader(toolName, summaryArg, ToolExecutionPhase.Completed, item.IsError);
            }
            else if (item.Title.StartsWith("工具结果：", StringComparison.Ordinal))
            {
                var toolName = item.Title["工具结果：".Length..];
                if (!string.IsNullOrWhiteSpace(item.Key) && toolArgsByKey.TryGetValue(item.Key, out var pairedArg))
                {
                    summaryArg = pairedArg;
                }

                title = ToolSummaryFormatter.FormatHeader(toolName, summaryArg, ToolExecutionPhase.Completed, item.IsError);
            }
            else if (item.Title.StartsWith("命令：", StringComparison.Ordinal))
            {
                var command = item.Title["命令：".Length..];
                var extracted = ToolSummaryFormatter.ExtractSummaryArg(command);
                if (!string.IsNullOrEmpty(extracted))
                {
                    summaryArg = extracted;
                }

                title = ToolSummaryFormatter.FormatHeader("bash", summaryArg, ToolExecutionPhase.Completed, item.IsError);
            }
        }

        return new ChatItemViewModel(item.Kind, item.Text)
        {
            Title = title,
            Key = item.Key,
            IsError = item.IsError,
            IsCompleted = item.Kind == ChatItemKind.Tool,
            IsRunning = false,
            SummaryArg = summaryArg,
        };
    }

    private void OnRpcEventReceived(object? sender, PiRpcEvent rpcEvent)
    {
        _ = HandleRpcEventAsync(sender, rpcEvent);
    }

    private async Task HandleRpcEventAsync(object? sender, PiRpcEvent rpcEvent)
    {
        try
        {
            await RunOnUiAsync(() =>
            {
                if (!_disposed && ReferenceEquals(sender, _rpcClient)) ApplyRpcEvent(rpcEvent);
            }).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException)
        {
            await ShowErrorAsync($"处理 pi 事件失败：{exception.Message}").ConfigureAwait(false);
        }
    }

    private void ApplyRpcEvent(PiRpcEvent rpcEvent)
    {
        switch (rpcEvent.Type)
        {
            case "agent_start":
                UpdateThinkingPhase("模型正在思考…");
                State = ChatSessionState.Streaming;
                break;
            case "agent_settled":
                CompleteStreamItems();
                CompleteActiveTurn();
                State = ChatSessionState.Ready;
                _ = DrainPendingQueueAsync();
                break;
            case "message_start":
                if (rpcEvent.Payload.TryGetProperty("message", out var startMessage) && ReadString(startMessage, "role") == "assistant")
                {
                    _streamItems.Clear();
                }
                break;
            case "message_update":
                ApplyMessageUpdate(rpcEvent.Payload);
                break;
            case "message_end":
                ApplyMessageEnd(rpcEvent.Payload);
                break;
            case "tool_execution_start":
            case "tool_execution_update":
            case "tool_execution_end":
                ApplyToolEvent(rpcEvent.Type, rpcEvent.Payload);
                break;
            case "extension_error":
                Messages.Add(new ChatItemViewModel(ChatItemKind.Error, $"扩展错误：{rpcEvent.Payload}"));
                break;
        }
    }

    private void ApplyMessageUpdate(JsonElement payload)
    {
        if (!payload.TryGetProperty("assistantMessageEvent", out var deltaEvent))
        {
            return;
        }

        var eventType = ReadString(deltaEvent, "type");
        var contentIndex = deltaEvent.TryGetProperty("contentIndex", out var indexElement) && indexElement.TryGetInt32(out var nIndex)
            ? nIndex
            : -1;
        if (contentIndex < 0)
        {
            return;
        }

        switch (eventType)
        {
            case "text_start":
                UpdateThinkingPhase("正在生成回复…");
                GetOrCreateStreamItem(contentIndex, ChatItemKind.Assistant);
                break;
            case "text_delta":
                UpdateThinkingPhase("正在生成回复…");
                GetOrCreateStreamItem(contentIndex, ChatItemKind.Assistant).Append(ReadString(deltaEvent, "delta"));
                break;
            case "thinking_start":
                UpdateThinkingPhase("模型深度思考中…");
                GetOrCreateStreamItem(contentIndex, ChatItemKind.Thinking);
                break;
            case "thinking_delta":
                UpdateThinkingPhase("模型深度思考中…");
                GetOrCreateStreamItem(contentIndex, ChatItemKind.Thinking).Append(ReadString(deltaEvent, "delta"));
                break;
            case "toolcall_start":
            {
                UpdateThinkingPhase("正在准备工具调用…");
                var toolName = ReadString(deltaEvent, "toolName");
                var toolId = ReadString(deltaEvent, "id");
                var item = GetOrCreateStreamItem(contentIndex, ChatItemKind.Tool);
                var rawArgs = deltaEvent.TryGetProperty("arguments", out var arguments) ? arguments.ToString()
                    : deltaEvent.TryGetProperty("args", out var args) ? args.ToString()
                    : null;
                var summaryArg = ToolSummaryFormatter.ExtractSummaryArg(rawArgs);
                if (!string.IsNullOrEmpty(summaryArg))
                {
                    item.SummaryArg = summaryArg;
                }

                item.IsRunning = true;
                item.Title = ToolSummaryFormatter.FormatHeader(toolName, item.SummaryArg, ToolExecutionPhase.Planned);
                item.Key = toolId;
                if (!string.IsNullOrWhiteSpace(toolId))
                {
                    _toolItems[toolId] = item;
                }
                break;
            }
            case "toolcall_delta":
            {
                var item = GetOrCreateStreamItem(contentIndex, ChatItemKind.Tool);
                item.Append(ReadString(deltaEvent, "delta"));
                if (string.IsNullOrEmpty(item.SummaryArg))
                {
                    var summaryArg = ToolSummaryFormatter.ExtractSummaryArg(item.Text);
                    if (!string.IsNullOrEmpty(summaryArg))
                    {
                        item.SummaryArg = summaryArg;
                    }
                }
                break;
            }
        }
    }

    private void ApplyMessageEnd(JsonElement payload)
    {
        if (!payload.TryGetProperty("message", out var message))
        {
            return;
        }

        _activeTurnUsage += ReadUsage(message);
        if (ReadString(message, "role") != "assistant")
        {
            return;
        }

        var stopReason = ReadString(message, "stopReason");
        if (stopReason == "error")
        {
            CompleteStreamItems();
            ClearRunningTools();
            var errorMessage = ReadString(message, "errorMessage");
            Messages.Add(new ChatItemViewModel(
                ChatItemKind.Error,
                string.IsNullOrWhiteSpace(errorMessage) ? "模型返回未知错误。" : errorMessage));
            return;
        }

        if (stopReason == "aborted")
        {
            ClearRunningTools();
            Messages.Add(new ChatItemViewModel(ChatItemKind.System, "已停止生成。"));
        }

        if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            CompleteStreamItems();
            return;
        }

        var nIndex = 0;
        foreach (var part in content.EnumerateArray())
        {
            var type = ReadString(part, "type");
            if (type == "text")
            {
                GetOrCreateStreamItem(nIndex, ChatItemKind.Assistant).Text = ReadString(part, "text");
            }
            else if (type == "thinking")
            {
                GetOrCreateStreamItem(nIndex, ChatItemKind.Thinking).Text = ReadString(part, "thinking");
            }
            else if (type == "toolCall")
            {
                var item = GetOrCreateStreamItem(nIndex, ChatItemKind.Tool);
                var name = ReadString(part, "name");
                var id = ReadString(part, "id");
                var argumentsText = part.TryGetProperty("arguments", out var arguments) ? arguments.ToString() : string.Empty;
                if (string.IsNullOrEmpty(item.SummaryArg))
                {
                    var summaryArg = ToolSummaryFormatter.ExtractSummaryArg(argumentsText);
                    if (!string.IsNullOrEmpty(summaryArg))
                    {
                        item.SummaryArg = summaryArg;
                    }
                }

                item.Key = id;
                if (!item.IsCompleted)
                {
                    item.Text = argumentsText;
                    item.IsRunning = true;
                    item.Title = ToolSummaryFormatter.FormatHeader(name, item.SummaryArg, ToolExecutionPhase.Planned);
                }
                else
                {
                    item.IsRunning = false;
                    item.Title = ToolSummaryFormatter.FormatHeader(name, item.SummaryArg, ToolExecutionPhase.Completed, item.IsError);
                }
                if (!string.IsNullOrWhiteSpace(id))
                {
                    _toolItems[id] = item;
                }
            }

            nIndex++;
        }

        CompleteStreamItems();
    }

    private void ApplyToolEvent(string eventType, JsonElement payload)
    {
        var id = ReadString(payload, "toolCallId");
        var name = ReadString(payload, "toolName");
        if (!_toolItems.TryGetValue(id, out var item))
        {
            item = new ChatItemViewModel(ChatItemKind.Tool, string.Empty) { Key = id, IsStreaming = true, IsRunning = true };
            _toolItems[id] = item;
            Messages.Add(item);
        }

        if (eventType == "tool_execution_start")
        {
            UpdateThinkingPhase($"正在执行工具 {name}…");
            if (payload.TryGetProperty("args", out var args))
            {
                item.Text = args.ToString();
                var summaryArg = ToolSummaryFormatter.ExtractSummaryArg(item.Text);
                if (!string.IsNullOrEmpty(summaryArg))
                {
                    item.SummaryArg = summaryArg;
                }
            }

            item.IsRunning = true;
            item.IsCompleted = false;
            item.Title = ToolSummaryFormatter.FormatHeader(name, item.SummaryArg, ToolExecutionPhase.Running);
        }
        else if (eventType == "tool_execution_update")
        {
            if (payload.TryGetProperty("partialResult", out var partialResult))
            {
                item.Text = ReadResultText(partialResult);
            }

            item.IsRunning = true;
            item.Title = ToolSummaryFormatter.FormatHeader(name, item.SummaryArg, ToolExecutionPhase.Running);
        }
        else if (eventType == "tool_execution_end")
        {
            item.Text = payload.TryGetProperty("result", out var result) ? ReadResultText(result) : string.Empty;
            item.IsError = payload.TryGetProperty("isError", out var isError) && isError.ValueKind == JsonValueKind.True;
            item.IsCompleted = true;
            item.IsStreaming = false;
            item.IsRunning = false;
            item.Title = ToolSummaryFormatter.FormatHeader(name, item.SummaryArg, ToolExecutionPhase.Completed, item.IsError);
            RecountTools();
        }
    }

    private ChatItemViewModel GetOrCreateStreamItem(int nContentIndex, ChatItemKind kind)
    {
        if (_streamItems.TryGetValue(nContentIndex, out var item))
        {
            return item;
        }

        item = new ChatItemViewModel(kind, string.Empty) { IsStreaming = true };
        _streamItems[nContentIndex] = item;
        Messages.Add(item);
        return item;
    }

    private void CompleteStreamItems()
    {
        foreach (var item in _streamItems.Values)
        {
            item.IsStreaming = false;
        }
    }

    private void ClearRunningTools()
    {
        foreach (var toolItem in _toolItems.Values)
        {
            toolItem.IsRunning = false;
            toolItem.IsStreaming = false;
        }
    }

    private void CompleteActiveTurn()
    {
        if (!_hasActiveTurn)
        {
            return;
        }

        _turnTimer.Stop();
        ClearRunningTools();
        var metrics = new TurnMetrics(_activeTurnUsage, _turnTimer.Elapsed);
        Messages.Add(new ChatItemViewModel(ChatItemKind.Metrics, metrics.ToDisplayText()));
        LastTurnDuration = _turnTimer.Elapsed;
        LastTurnUsage = _activeTurnUsage;
        TotalUsage += _activeTurnUsage;
        _hasActiveTurn = false;
        _activityGroup?.CompleteActivity();
        RecountTools();
        RefreshDetectedOutputFiles();
        // With queued steering messages the next turn starts immediately; only notify when truly done.
        if (_pendingQueue.Count == 0)
        {
            Attention?.Invoke(this, "settled");
        }
    }

    private void ResetActiveTurn()
    {
        _turnTimer.Reset();
        _activeTurnUsage = default;
        _hasActiveTurn = false;
    }

    private void OnRpcExited(object? sender, int exitCode)
    {
        if (_disposed || State == ChatSessionState.Idle || !ReferenceEquals(sender, _rpcClient))
        {
            return;
        }

        _ = RunOnUiAsync(() =>
        {
            if (_disposed || !ReferenceEquals(sender, _rpcClient)) return;
            ClearPendingQueue();
            ClearRunningTools();
            State = ChatSessionState.Faulted;
            StatusText = $"pi RPC 进程已退出，退出码：{exitCode}。";
            Messages.Add(new ChatItemViewModel(ChatItemKind.Error, StatusText));
            Attention?.Invoke(this, "failed");
        }).ConfigureAwait(false);
    }

    private async Task ShowErrorAsync(string message)
    {
        await RunOnUiAsync(() =>
        {
            Messages.Add(new ChatItemViewModel(ChatItemKind.Error, message));
            State = ChatSessionState.Faulted;
            StatusText = message;
        }).ConfigureAwait(false);
    }

    private Task RunOnUiAsync(Action action)
    {
        if (_uiContext is null || SynchronizationContext.Current == _uiContext)
        {
            action();
            return Task.CompletedTask;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _uiContext.Post(_ =>
        {
            try
            {
                action();
                completion.SetResult();
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        }, null);
        return completion.Task;
    }

    private static string ReadResultText(JsonElement result) => ReadContentText(result);

    private static string ReadContentText(JsonElement container)
    {
        if (!container.TryGetProperty("content", out var content))
        {
            return string.Empty;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString() ?? string.Empty;
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return content.ToString();
        }

        return string.Join(
            Environment.NewLine,
            content.EnumerateArray()
                .Where(part => ReadString(part, "type") == "text")
                .Select(part => ReadString(part, "text"))
                .Where(text => !string.IsNullOrEmpty(text)));
    }

    private static string ReadString(JsonElement element, string propertyName)
    {
        return element.ValueKind == JsonValueKind.Object &&
               element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;
    }

    private static TokenUsage ReadUsage(JsonElement message)
    {
        if (!message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return default;
        }

        return new TokenUsage(
            ReadInt64(usage, "input"),
            ReadInt64(usage, "output"),
            ReadInt64(usage, "cacheRead"),
            ReadInt64(usage, "cacheWrite"),
            ReadInt64(usage, "reasoning"),
            ReadInt64(usage, "totalTokens"));
    }

    private static long ReadInt64(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var result)
            ? result
            : 0;

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
