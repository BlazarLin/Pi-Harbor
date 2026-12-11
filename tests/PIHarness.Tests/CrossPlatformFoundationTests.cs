// Created: 2026-12-11
// Purpose: Verify Phase 1 cross-platform Core/ViewModels foundation contracts:
//          ToolSummaryFormatter, ConversationFindCoordinator, MainViewModel forwarding, and AsyncRelayCommand.

using System.Diagnostics;
using PIHarness.App.Presentation;
using PIHarness.App.ViewModels;
using PIHarness.Core.Models;

namespace PIHarness.Tests;

internal static class CrossPlatformFoundationTests
{
    [TestCase("TEST-60A", "ToolSummaryFormatter 提取 JSON 摘要、截断单行并格式化阶段与错误标题")]
    public static void ToolSummaryFormatterExtractsAndFormatsHeaders()
    {
        AssertEx.Equal(
            "src/Program.cs",
            ToolSummaryFormatter.ExtractSummaryArg("""{"path":"src/Program.cs","command":"echo ignored"}"""),
            "应优先提取 path 参数");
        AssertEx.Equal(
            "docs/guide.md",
            ToolSummaryFormatter.ExtractSummaryArg("""{"file_path":"docs/guide.md"}"""),
            "应支持提取 file_path 参数");
        AssertEx.Equal(
            "git status --short",
            ToolSummaryFormatter.ExtractSummaryArg("""{"command":"git status --short"}"""),
            "应支持提取 command 参数");
        AssertEx.Equal(
            "TODO|FIXME",
            ToolSummaryFormatter.ExtractSummaryArg("""{"pattern":"TODO|FIXME"}"""),
            "应支持提取 pattern 参数");
        AssertEx.Equal(
            "Avalonia ScrollViewer",
            ToolSummaryFormatter.ExtractSummaryArg("""{"query":"Avalonia ScrollViewer"}"""),
            "应支持提取 query 参数");
        AssertEx.Equal(
            "https://example.com/api",
            ToolSummaryFormatter.ExtractSummaryArg("""{"url":"https://example.com/api"}"""),
            "应支持提取 url 参数");

        AssertEx.Equal(string.Empty, ToolSummaryFormatter.ExtractSummaryArg(null), "null 参数应返回空字符串");
        AssertEx.Equal(string.Empty, ToolSummaryFormatter.ExtractSummaryArg("   "), "空白参数应返回空字符串");
        AssertEx.Equal(string.Empty, ToolSummaryFormatter.ExtractSummaryArg("{}"), "空 JSON 对象应返回空字符串");

        var fallback = ToolSummaryFormatter.ExtractSummaryArg("line1\r\n  line2\tline3");
        AssertEx.Equal("line1 line2 line3", fallback, "非 JSON 参数应归一化为单行摘要");

        var malformed = ToolSummaryFormatter.ExtractSummaryArg("{broken json\nsecond line");
        AssertEx.Equal(string.Empty, malformed, "损坏 JSON 不得抛出异常并应安全返回空摘要");

        var longArg = new string('x', 80);
        var truncated = ToolSummaryFormatter.ExtractSummaryArg($"{{\"command\":\"first line\\r\\n{longArg}\"}}");
        AssertEx.True(truncated.Length <= 48, $"摘要长度不得超过 48 字符，实际={truncated.Length}");
        AssertEx.False(truncated.Contains('\r') || truncated.Contains('\n'), "截断后的摘要不得包含换行符");

        var planned = ToolSummaryFormatter.FormatHeader("read", """{"path":"src/Program.cs"}""", ToolExecutionPhase.Planned);
        var running = ToolSummaryFormatter.FormatHeader("read", """{"path":"src/Program.cs"}""", ToolExecutionPhase.Running);
        var completed = ToolSummaryFormatter.FormatHeader("read", """{"path":"src/Program.cs"}""", ToolExecutionPhase.Completed, isError: false);
        var failed = ToolSummaryFormatter.FormatHeader("bash", """{"command":"git status"}""", ToolExecutionPhase.Completed, isError: true);
        var noArgs = ToolSummaryFormatter.FormatHeader("read", null, ToolExecutionPhase.Running);

        AssertEx.True(planned.Contains("read", StringComparison.Ordinal) && planned.Contains("src/Program.cs", StringComparison.Ordinal), "Planned 标题应包含工具名与摘要");
        AssertEx.True(running.Contains("read", StringComparison.Ordinal) && running.Contains("src/Program.cs", StringComparison.Ordinal), "Running 标题应包含工具名与摘要");
        AssertEx.True(completed.Contains("read", StringComparison.Ordinal) && completed.Contains("src/Program.cs", StringComparison.Ordinal), "Completed 标题应包含工具名与摘要");
        AssertEx.True(failed.Contains("bash", StringComparison.Ordinal) && failed.Contains("git status", StringComparison.Ordinal), "失败标题应包含工具名与摘要");
        AssertEx.False(string.Equals(planned, running, StringComparison.Ordinal), "Planned 与 Running 标题应区分阶段");
        AssertEx.False(string.Equals(running, completed, StringComparison.Ordinal), "Running 与 Completed 标题应区分阶段");
        AssertEx.True(completed.Contains('✓') && !completed.Contains('✕'), "成功完成标题应使用成功标记");
        AssertEx.True(failed.Contains('✕'), "失败完成标题应使用失败标记");
        AssertEx.True(noArgs.Contains("read", StringComparison.Ordinal) && !noArgs.TrimEnd().EndsWith('—'), "无参数时标题不得遗留多余分隔符");
    }

    [TestCase("TEST-60B", "ConversationFindCoordinator 支持多类型查找、环绕跳转、互斥高亮、清空与自动展开分组")]
    public static void ConversationFindCoordinatorSearchesNavigatesAndExpandsGroups()
    {
        var userMatch = new ChatItemViewModel(ChatItemKind.User, "请检查 needle 配置");
        var userMiss = new ChatItemViewModel(ChatItemKind.User, "无关用户消息");
        var thinkingMatch = new ChatItemViewModel(ChatItemKind.Thinking, "分析 NEEDLE 路径") { IsExpanded = false };
        var toolMiss = new ChatItemViewModel(ChatItemKind.Tool, "无关工具输出") { IsExpanded = false };
        var toolMatch = new ChatItemViewModel(ChatItemKind.Tool, "读取 needle.json") { Title = "read — needle.json", IsExpanded = false };
        var activityGroup = new ChatItemViewModel(ChatItemKind.ActivityGroup, string.Empty) { IsExpanded = false };
        activityGroup.Children.Add(thinkingMatch);
        activityGroup.Children.Add(toolMiss);
        activityGroup.Children.Add(toolMatch);
        var assistantMatch = new ChatItemViewModel(ChatItemKind.Assistant, "已处理 Needle 问题");
        var metricsIgnored = new ChatItemViewModel(ChatItemKind.Metrics, "needle metrics 不应命中");

        ChatItemViewModel[] items = [userMatch, userMiss, activityGroup, assistantMatch, metricsIgnored];
        var coordinator = new ConversationFindCoordinator();

        coordinator.Search(items, "needle");
        AssertEx.Equal(4, coordinator.Matches.Count, "应跨 User/Thinking/Tool/Assistant 命中 4 项");
        AssertEx.Equal(0, coordinator.CurrentIndex, "首次检索应定位到第 0 项");
        AssertEx.True(ReferenceEquals(userMatch, coordinator.CurrentMatch), "CurrentMatch 应指向首项");
        AssertEx.Equal("1/4", coordinator.CountText, "命中计数文本应为 1/4");
        AssertEx.True(userMatch.IsHighlighted, "当前命中项必须高亮");
        AssertEx.False(thinkingMatch.IsHighlighted || toolMatch.IsHighlighted || assistantMatch.IsHighlighted, "非当前命中项不得高亮");

        var second = coordinator.Move(1);
        AssertEx.True(ReferenceEquals(thinkingMatch, second), "Move(+1) 应跳转到分组内的思考子项");
        AssertEx.Equal("2/4", coordinator.CountText, "跳转到第 2 项后计数应为 2/4");
        AssertEx.False(userMatch.IsHighlighted, "前一项高亮必须清除");
        AssertEx.True(thinkingMatch.IsHighlighted, "当前思考子项必须高亮");
        AssertEx.True(thinkingMatch.IsExpanded, "命中的思考子项必须自动展开");
        AssertEx.True(activityGroup.IsExpanded, "命中折叠分组内的子项时必须自动展开父分组");

        var third = coordinator.Move(1);
        AssertEx.True(ReferenceEquals(toolMatch, third), "Move(+1) 应跳转到分组内的工具子项");
        AssertEx.Equal("3/4", coordinator.CountText, "计数应为 3/4");
        AssertEx.False(thinkingMatch.IsHighlighted, "思考子项高亮应清除");
        AssertEx.True(toolMatch.IsHighlighted, "工具子项必须高亮");
        AssertEx.True(toolMatch.IsExpanded, "命中的工具子项必须自动展开");

        var fourth = coordinator.Move(1);
        AssertEx.True(ReferenceEquals(assistantMatch, fourth), "Move(+1) 应跳转到助手回复");
        AssertEx.Equal("4/4", coordinator.CountText, "计数应为 4/4");
        AssertEx.False(toolMatch.IsHighlighted, "工具子项高亮应清除");
        AssertEx.True(assistantMatch.IsHighlighted, "助手回复必须高亮");

        var wrappedForward = coordinator.Move(1);
        AssertEx.True(ReferenceEquals(userMatch, wrappedForward), "末尾 Move(+1) 应环绕回第 1 项");
        AssertEx.Equal("1/4", coordinator.CountText, "环绕回首项后计数应为 1/4");
        AssertEx.False(assistantMatch.IsHighlighted, "环绕前高亮必须清除");
        AssertEx.True(userMatch.IsHighlighted, "环绕后首项必须高亮");

        var wrappedBackward = coordinator.Move(-1);
        AssertEx.True(ReferenceEquals(assistantMatch, wrappedBackward), "首项 Move(-1) 应环绕到最后一项");
        AssertEx.Equal("4/4", coordinator.CountText, "反向环绕后计数应为 4/4");
        AssertEx.False(userMatch.IsHighlighted, "反向环绕前高亮必须清除");
        AssertEx.True(assistantMatch.IsHighlighted, "反向环绕后末项必须高亮");

        activityGroup.IsExpanded = false;
        coordinator.Search(items, "NEEDLE 路径");
        AssertEx.Equal("1/1", coordinator.CountText, "直接命中分组子项应显示 1/1");
        AssertEx.True(ReferenceEquals(thinkingMatch, coordinator.CurrentMatch), "应直接定位到思考子项");
        AssertEx.True(thinkingMatch.IsHighlighted, "直接命中子项必须高亮");
        AssertEx.True(activityGroup.IsExpanded, "Search 直接命中子项时也必须自动展开父分组");

        coordinator.Search(items, "不存在的检索词_xyz");
        AssertEx.Equal(0, coordinator.Matches.Count, "未命中时 Matches 应为空");
        AssertEx.True(coordinator.CurrentMatch is null, "未命中时 CurrentMatch 应为 null");
        AssertEx.Equal("无结果", coordinator.CountText, "未命中时 CountText 应为 无结果");
        AssertEx.True(coordinator.Move(1) is null, "无命中时 Move 应返回 null");
        AssertEx.False(thinkingMatch.IsHighlighted, "未命中后旧高亮必须清除");

        coordinator.Search(items, "needle");
        AssertEx.True(userMatch.IsHighlighted, "清空前应存在高亮项");
        coordinator.Clear();
        AssertEx.Equal(0, coordinator.Matches.Count, "Clear 后 Matches 应清空");
        AssertEx.True(coordinator.CurrentMatch is null, "Clear 后 CurrentMatch 应为 null");
        AssertEx.Equal(string.Empty, coordinator.CountText, "Clear 后 CountText 应为空字符串");
        AssertEx.False(userMatch.IsHighlighted, "Clear 后高亮必须全部清除");

        coordinator.Search(items, "   ");
        AssertEx.Equal(string.Empty, coordinator.CountText, "空白检索词 CountText 应为空字符串");

        var topThinking = new ChatItemViewModel(ChatItemKind.Thinking, "顶层 needle 思考") { IsExpanded = false };
        var topTool = new ChatItemViewModel(ChatItemKind.Tool, "顶层 needle 工具") { IsExpanded = false };
        coordinator.Search([topThinking, topTool], "needle");
        AssertEx.True(ReferenceEquals(topThinking, coordinator.CurrentMatch) && topThinking.IsExpanded,
            "顶层折叠 Thinking 命中时必须自动展开");
        coordinator.Move(1);
        AssertEx.True(ReferenceEquals(topTool, coordinator.CurrentMatch) && topTool.IsExpanded,
            "顶层折叠 Tool 命中时必须自动展开");
    }

    [TestCase("TEST-60C", "MainViewModel 在活动会话变化与切换会话时正确转发 CanReload/IsBusy/PendingCountText")]
    public static async Task MainViewModelForwardsReloadBusyAndPendingNotificationsAsync()
    {
        using var directory = new TemporaryDirectory();
        var firstSession = MainViewModelTests.WriteConversationSession(directory, "forward-first.jsonl");
        var secondSession = MainViewModelTests.WriteConversationSession(directory, "forward-second.jsonl");
        await using var viewModel = MainViewModelTests.CreateViewModel(directory.Path, out _, nPromptDelayMs: 600);

        var changedProperties = new List<string>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
            {
                changedProperties.Add(args.PropertyName);
            }
        };

        await viewModel.OpenSessionAsync(MainViewModelTests.CreateSummary(directory.Path, "会话一", firstSession));
        AssertEx.True(changedProperties.Contains(nameof(ConversationViewModel.CanReload)), "打开会话切换激活项时应转发 CanReload");
        AssertEx.True(changedProperties.Contains(nameof(MainViewModel.IsBusy)), "打开会话切换激活项时应转发 IsBusy");
        AssertEx.True(changedProperties.Contains(nameof(MainViewModel.PendingCountText)), "打开会话切换激活项时应转发 PendingCountText");
        AssertEx.False(viewModel.IsBusy, "就绪后 MainViewModel.IsBusy 应为 false");
        AssertEx.True(viewModel.Active.CanReload, "就绪后活动会话 CanReload 应为 true");
        AssertEx.Equal(string.Empty, viewModel.PendingCountText, "就绪后 PendingCountText 应为空");

        changedProperties.Clear();
        viewModel.InputText = "触发状态转发";
        await viewModel.SendAsync();
        AssertEx.True(viewModel.IsBusy, "发送进入流式期间 MainViewModel.IsBusy 应为 true");
        AssertEx.False(viewModel.Active.CanReload, "流式期间 CanReload 应为 false");
        AssertEx.True(changedProperties.Contains(nameof(MainViewModel.IsBusy)), "活动会话进入处理中应转发 IsBusy 变更");
        AssertEx.True(changedProperties.Contains(nameof(ConversationViewModel.CanReload)), "活动会话进入处理中应转发 CanReload 变更");

        changedProperties.Clear();
        viewModel.InputText = "插队通知测试";
        await viewModel.SendAsync();
        AssertEx.Equal("排队 1", viewModel.PendingCountText, "排队后 MainViewModel.PendingCountText 应同步");
        AssertEx.True(changedProperties.Contains(nameof(MainViewModel.PendingCountText)), "活动会话排队时应转发 PendingCountText 变更");

        await WaitUntilAsync(
            () => viewModel.State == ChatSessionState.Ready && string.IsNullOrEmpty(viewModel.PendingCountText),
            TimeSpan.FromSeconds(10));
        AssertEx.False(viewModel.IsBusy, "轮次结束后 MainViewModel.IsBusy 应恢复 false");
        AssertEx.True(viewModel.Active.CanReload, "轮次结束后 CanReload 应恢复 true");
        AssertEx.Equal(string.Empty, viewModel.PendingCountText, "排队发送完成后 PendingCountText 应清空");

        changedProperties.Clear();
        await viewModel.OpenSessionAsync(MainViewModelTests.CreateSummary(directory.Path, "会话二", secondSession));
        AssertEx.True(changedProperties.Contains(nameof(ConversationViewModel.CanReload)), "切换到会话二时应转发 CanReload");
        AssertEx.True(changedProperties.Contains(nameof(MainViewModel.IsBusy)), "切换到会话二时应转发 IsBusy");
        AssertEx.True(changedProperties.Contains(nameof(MainViewModel.PendingCountText)), "切换到会话二时应转发 PendingCountText");

        changedProperties.Clear();
        await viewModel.OpenSessionAsync(MainViewModelTests.CreateSummary(directory.Path, "会话一", firstSession));
        AssertEx.True(changedProperties.Contains(nameof(ConversationViewModel.CanReload)), "切回会话一时应转发 CanReload");
        AssertEx.True(changedProperties.Contains(nameof(MainViewModel.IsBusy)), "切回会话一时应转发 IsBusy");
        AssertEx.True(changedProperties.Contains(nameof(MainViewModel.PendingCountText)), "切回会话一时应转发 PendingCountText");
    }

    [TestCase("TEST-60D", "AsyncRelayCommand 隔离非取消异常、忽略取消异常并释放重入锁")]
    public static async Task AsyncRelayCommandIsolatesExceptionsAndReleasesReentrancyGuardAsync()
    {
        var faultTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? capturedError = null;
        var executionCount = 0;

        var faultCommand = new AsyncRelayCommand(
            async () =>
            {
                executionCount++;
                await faultTcs.Task.ConfigureAwait(false);
            },
            onError: error => capturedError = error);

        AssertEx.True(faultCommand.CanExecute(null), "初始状态应可执行");
        faultCommand.Execute(null);
        AssertEx.False(faultCommand.CanExecute(null), "异步执行期间 CanExecute 必须返回 false 防止重入");
        faultCommand.Execute(null);
        AssertEx.Equal(1, executionCount, "执行中再次调用 Execute 必须被重入锁拦截");

        faultTcs.SetException(new InvalidOperationException("boom"));
        await WaitUntilAsync(() => capturedError is not null && faultCommand.CanExecute(null), TimeSpan.FromSeconds(3));
        AssertEx.True(capturedError is InvalidOperationException, "非取消异常应通过 onError 回调捕获");
        AssertEx.Equal("boom", capturedError!.Message, "回调应收到原始异常信息");
        AssertEx.True(faultCommand.CanExecute(null), "异常后 finally 必须释放重入锁");

        capturedError = null;
        var cancelTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelCommandRunCount = 0;
        var shouldThrowCancel = true;
        var cancelCommand = new AsyncRelayCommand(
            async () =>
            {
                cancelCommandRunCount++;
                if (shouldThrowCancel)
                {
                    await cancelTcs.Task.ConfigureAwait(false);
                }
            },
            onError: error => capturedError = error);

        cancelCommand.Execute(null);
        AssertEx.False(cancelCommand.CanExecute(null), "执行期间应锁定 CanExecute");
        cancelTcs.SetException(new OperationCanceledException("cancelled"));
        await WaitUntilAsync(() => cancelCommand.CanExecute(null), TimeSpan.FromSeconds(3));
        AssertEx.True(capturedError is null, "OperationCanceledException 应被静默忽略，不得触发 onError");

        shouldThrowCancel = false;
        cancelCommand.Execute(null);
        await WaitUntilAsync(() => cancelCommandRunCount == 2 && cancelCommand.CanExecute(null), TimeSpan.FromSeconds(3));
        AssertEx.Equal(2, cancelCommandRunCount, "释放重入锁后后续 Execute 必须可以再次运行");

        var fallbackAttempts = 0;
        var defaultHandlerCommand = new AsyncRelayCommand(async () =>
        {
            fallbackAttempts++;
            await Task.Yield();
            if (fallbackAttempts == 1)
            {
                throw new InvalidOperationException("unhandled-fallback");
            }
        });

        defaultHandlerCommand.Execute(null);
        await WaitUntilAsync(() => fallbackAttempts == 1 && defaultHandlerCommand.CanExecute(null), TimeSpan.FromSeconds(3));
        defaultHandlerCommand.Execute(null);
        await WaitUntilAsync(() => fallbackAttempts == 2 && defaultHandlerCommand.CanExecute(null), TimeSpan.FromSeconds(3));
        AssertEx.Equal(2, fallbackAttempts, "未传 onError 时也应安全隔离异常并恢复后续执行");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            if (timer.Elapsed >= timeout)
            {
                throw new TimeoutException("等待条件超时");
            }

            await Task.Delay(15).ConfigureAwait(false);
        }
    }
}
