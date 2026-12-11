// Created: 2026-12-11
// Purpose: Lock Phase 2 Avalonia UI contracts: App.axaml state styles, MarkdownStreamThrottle
//          coalescing/finalization, ScrollChanged bottom-following, and 960px responsive header.

using System.Globalization;
using System.Reflection;
using System.Xml.Linq;
using PIHarness.Avalonia.Presentation;

namespace PIHarness.Tests;

internal static class AvaloniaUiContractTests
{
    [TestCase("TEST-61A", "App.axaml 完整定义会话高亮、星标、活动标签、查找高亮与工具状态样式")]
    public static void AppAxamlDefinesInteractiveAndToolStateStyles()
    {
        var document = XDocument.Load(AvaloniaSourcePath("App.axaml"));
        var styles = document
            .Descendants()
            .Where(element => element.Name.LocalName == "Style")
            .ToArray();

        AssertStyleUsesBrush(styles, "Border.session-card:pointerover", "HoverBrush");
        AssertStyleUsesBrush(styles, "Border.session-card.starred", "StarBrush");
        AssertStyleUsesBrush(styles, "Border.session-card.current", "CurrentSessionBrush");
        AssertStyleUsesBrush(styles, "Border.session-card.current", "AccentBrush");
        AssertStyleUsesBrush(styles, "Border.session-card.current:pointerover", "CurrentSessionBrush");

        AssertStyleExists(styles, "Border.tab-chip");
        AssertStyleUsesBrush(styles, "Border.tab-chip.active", "CurrentSessionBrush");
        AssertStyleUsesBrush(styles, "Border.tab-chip.active", "AccentBrush");

        AssertStyleUsesBrush(styles, "Border.highlighted", "HighlightBrush");
        AssertStyleUsesBrush(styles, "Border.highlighted", "AccentBrush");

        AssertStyleExists(styles, "Border.tool-card");
        AssertStyleExists(styles, "Border.tool-card.tool-error");
        AssertStyleExists(styles, "TextBlock.tool-status-badge");
        AssertStyleExists(styles, "TextBlock.tool-status-badge.tool-error");

        var resourceKeys = document
            .Descendants()
            .Where(element => element.Name.LocalName == "SolidColorBrush")
            .Select(element => element.Attributes().FirstOrDefault(attr => attr.Name.LocalName == "Key")?.Value)
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .ToHashSet(StringComparer.Ordinal);

        string[] requiredBrushes = ["HoverBrush", "StarBrush", "CurrentSessionBrush", "AccentBrush", "HighlightBrush"];
        foreach (var brush in requiredBrushes)
        {
            AssertEx.True(resourceKeys.Contains(brush), $"App.axaml 必须定义主题画刷资源 {brush}");
        }
    }

    [TestCase("TEST-61B", "MarkdownStreamThrottle 在流式窗口内合并刷新并在结束时立即定稿，且绑定到 SourceMarkdown")]
    public static void MarkdownStreamThrottleCoalescesAndFinalizes()
    {
        var throttle = new MarkdownStreamThrottle(TimeSpan.FromMilliseconds(80));
        var t0 = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

        AssertEx.False(throttle.HasPending, "初始状态不应存在挂起文本");
        AssertEx.True(throttle.PendingMarkdown is null, "初始 PendingMarkdown 应为 null");
        AssertEx.True(throttle.LastRenderedMarkdown is null, "初始 LastRenderedMarkdown 应为 null");
        AssertEx.True(throttle.Flush(t0) is null, "无挂起内容时 Flush 应返回 null");

        var first = throttle.Update("# 第一段", isStreaming: true, t0);
        AssertEx.Equal("# 第一段", first, "首个流式增量应立即输出");
        AssertEx.False(throttle.HasPending, "首帧输出后不应留存挂起标记");
        AssertEx.Equal("# 第一段", throttle.LastRenderedMarkdown, "应记录最近一次渲染文本");

        var withinWindow1 = throttle.Update("# 第一段\n增", isStreaming: true, t0.AddMilliseconds(25));
        AssertEx.True(withinWindow1 is null, "80ms 窗口内再次更新应合并延迟");
        AssertEx.True(throttle.HasPending, "合并期间 HasPending 应为 true");
        AssertEx.Equal("# 第一段\n增", throttle.PendingMarkdown, "PendingMarkdown 应保留中间态");

        var withinWindow2 = throttle.Update("# 第一段\n增量合并", isStreaming: true, t0.AddMilliseconds(60));
        AssertEx.True(withinWindow2 is null, "仍在 80ms 窗口内应继续合并为最新快照");
        AssertEx.Equal("# 第一段\n增量合并", throttle.PendingMarkdown, "PendingMarkdown 应覆盖为最新合并文本");
        AssertEx.Equal("# 第一段", throttle.LastRenderedMarkdown, "Flush 前 LastRenderedMarkdown 不应提前变化");

        var flushed = throttle.Flush(t0.AddMilliseconds(80));
        AssertEx.Equal("# 第一段\n增量合并", flushed, "窗口到期 Flush 应输出合并后的最新文本");
        AssertEx.False(throttle.HasPending, "Flush 后应清空 HasPending");
        AssertEx.True(throttle.PendingMarkdown is null, "Flush 后应清空 PendingMarkdown");
        AssertEx.Equal("# 第一段\n增量合并", throttle.LastRenderedMarkdown, "Flush 后应更新 LastRenderedMarkdown");
        AssertEx.True(throttle.Flush(t0.AddMilliseconds(90)) is null, "重复 Flush 不应再次输出");

        var pendingBeforeStop = throttle.Update("# 第一段\n增量合并\n尾句", isStreaming: true, t0.AddMilliseconds(100));
        AssertEx.True(pendingBeforeStop is null && throttle.HasPending, "下个窗口内增量应进入挂起状态");

        var finalized = throttle.Update("# 第一段\n增量合并\n尾句定稿", isStreaming: false, t0.AddMilliseconds(110));
        AssertEx.Equal("# 第一段\n增量合并\n尾句定稿", finalized, "IsStreaming=false 时必须忽略节流窗口立即同步定稿");
        AssertEx.False(throttle.HasPending, "定稿后必须清除挂起状态");
        AssertEx.True(throttle.PendingMarkdown is null, "定稿后必须清空 PendingMarkdown");
        AssertEx.Equal("# 第一段\n增量合并\n尾句定稿", throttle.LastRenderedMarkdown, "定稿文本必须写入 LastRenderedMarkdown");

        var history = throttle.Update("历史静态消息", isStreaming: false, t0.AddMilliseconds(115));
        AssertEx.Equal("历史静态消息", history, "非流式历史消息必须同步直出");

        throttle.Reset();
        AssertEx.False(throttle.HasPending, "Reset 后 HasPending 必须复位");
        AssertEx.True(throttle.PendingMarkdown is null, "Reset 后 PendingMarkdown 必须复位");
        AssertEx.True(throttle.LastRenderedMarkdown is null, "Reset 后 LastRenderedMarkdown 必须复位");

        var viewerType = typeof(HarborMarkdownScrollViewer);
        string[] expectedProperties =
        [
            nameof(HarborMarkdownScrollViewer.SourceMarkdownProperty),
            nameof(HarborMarkdownScrollViewer.IsStreamingProperty),
            nameof(HarborMarkdownScrollViewer.BaseDirectoryProperty),
            nameof(HarborMarkdownScrollViewer.StreamThrottleMillisecondsProperty),
        ];
        foreach (var fieldName in expectedProperties)
        {
            AssertEx.NotNull(
                viewerType.GetField(fieldName, BindingFlags.Public | BindingFlags.Static),
                $"HarborMarkdownScrollViewer 必须声明 StyledProperty {fieldName}");
        }

        var xaml = XDocument.Load(AvaloniaSourcePath("MainWindow.axaml"));
        var viewers = xaml.Descendants().Where(element => element.Name.LocalName == "HarborMarkdownScrollViewer").ToArray();
        AssertEx.True(viewers.Length >= 6, "MainWindow.axaml 消息模板应使用 HarborMarkdownScrollViewer");
        foreach (var viewer in viewers)
        {
            AssertEx.Equal("{Binding Text}", viewer.Attribute("SourceMarkdown")?.Value, "HarborMarkdownScrollViewer 必须绑定 SourceMarkdown");
            AssertEx.Equal("{Binding IsStreaming}", viewer.Attribute("IsStreaming")?.Value, "HarborMarkdownScrollViewer 必须绑定 IsStreaming");
            AssertEx.True(viewer.Attribute("Markdown") is null, "消息模板不得直接绑定基类 Markdown 属性绕过节流");
        }
    }

    [TestCase("TEST-61C", "MainWindow 接入 ScrollChanged 滚底连续性并绑定工具错误与高亮样式类")]
    public static void MainWindowHooksScrollChangedAndStatusClasses()
    {
        var mainWindowXaml = XDocument.Load(AvaloniaSourcePath("MainWindow.axaml"));
        var templates = mainWindowXaml
            .Descendants()
            .Where(element =>
                element.Name.LocalName == "DataTemplate" &&
                element.Attributes().Any(attr => attr.Name.LocalName == "Key"))
            .ToDictionary(
                element => element.Attributes().First(attr => attr.Name.LocalName == "Key").Value,
                element => element,
                StringComparer.Ordinal);

        string[] highlightedTemplateKeys =
        [
            "UserMessageTemplate",
            "QueuedMessageTemplate",
            "AssistantMessageTemplate",
            "SystemMessageTemplate",
            "ErrorMessageTemplate",
            "ThinkingMessageTemplate",
            "ToolMessageTemplate",
        ];
        foreach (var key in highlightedTemplateKeys)
        {
            AssertEx.True(templates.TryGetValue(key, out var template), $"MainWindow.axaml 缺少模板 {key}");
            var hasHighlightedBinding = template!.Descendants()
                .Any(element => string.Equals(element.Attribute("Classes.highlighted")?.Value, "{Binding IsHighlighted}", StringComparison.Ordinal));
            AssertEx.True(hasHighlightedBinding, $"模板 {key} 必须绑定 Classes.highlighted=\"{{Binding IsHighlighted}}\"");
        }

        var toolTemplate = templates["ToolMessageTemplate"];
        var hasToolCardError = toolTemplate.Descendants().Any(element =>
            element.Name.LocalName == "Border" &&
            (element.Attribute("Classes")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("tool-card") ?? false) &&
            string.Equals(element.Attribute("Classes.tool-error")?.Value, "{Binding IsError}", StringComparison.Ordinal));
        AssertEx.True(hasToolCardError, "ToolMessageTemplate 卡片必须绑定 Classes.tool-error=\"{Binding IsError}\"");

        var hasBadgeError = toolTemplate.Descendants().Any(element =>
            element.Name.LocalName == "TextBlock" &&
            (element.Attribute("Classes")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("tool-status-badge") ?? false) &&
            string.Equals(element.Attribute("Classes.tool-error")?.Value, "{Binding IsError}", StringComparison.Ordinal));
        AssertEx.True(hasBadgeError, "ToolMessageTemplate 状态徽标必须绑定 Classes.tool-error=\"{Binding IsError}\"");

        var conversationCode = File.ReadAllText(AvaloniaSourcePath("MainWindow.Conversation.cs"));
        AssertEx.True(conversationCode.Contains("ScrollChanged += OnMessageScrollChanged", StringComparison.Ordinal), "必须订阅内部 ScrollViewer.ScrollChanged");
        AssertEx.True(conversationCode.Contains("ScrollChanged -= OnMessageScrollChanged", StringComparison.Ordinal), "更换 ScrollViewer 时必须退订旧事件");
        AssertEx.True(conversationCode.Contains("_scrollCoordinator.OnViewportPositionChanged", StringComparison.Ordinal), "ScrollChanged 必须同步视口距底距离到 ChatScrollCoordinator");
        AssertEx.True(conversationCode.Contains("_scrollCoordinator.ShouldFollowExtentChange", StringComparison.Ordinal), "Extent 增长时必须尊重 ShouldFollowExtentChange 决定是否自动滚底");
        AssertEx.True(conversationCode.Contains("if (!string.IsNullOrEmpty(FindBox.Text))", StringComparison.Ordinal) &&
                      conversationCode.Contains("RunFind();", StringComparison.Ordinal),
            "OpenFindBar 在 FindBox.Text 非空时必须重新执行 RunFind 刷新匹配结果");
    }

    [TestCase("TEST-61D", "960px 最小窗口顶栏预算不溢出且侧栏与字体满足跨平台中文显示契约")]
    public static void MinimumWindowHeaderBudgetAndFontsAreSafe()
    {
        var document = XDocument.Load(AvaloniaSourcePath("MainWindow.axaml"));
        var window = document.Root!;

        var minWidth = double.Parse(window.Attribute("MinWidth")?.Value ?? "0", CultureInfo.InvariantCulture);
        var minHeight = double.Parse(window.Attribute("MinHeight")?.Value ?? "0", CultureInfo.InvariantCulture);
        AssertEx.Equal(960d, minWidth, "主窗口 MinWidth 必须保持 960");
        AssertEx.Equal(640d, minHeight, "主窗口 MinHeight 必须保持 640");

        var fontFamily = window.Attribute("FontFamily")?.Value ?? string.Empty;
        AssertEx.True(fontFamily.Contains("Noto Sans SC", StringComparison.Ordinal), "FontFamily 必须包含 Linux 中文回落字体 Noto Sans SC");
        AssertEx.True(fontFamily.Contains("WenQuanYi Micro Hei", StringComparison.Ordinal), "FontFamily 必须包含 WenQuanYi Micro Hei 回落字体");

        var rootGrid = document.Descendants().Single(element =>
            element.Name.LocalName == "Grid" &&
            string.Equals(element.Attributes().FirstOrDefault(attr => attr.Name.LocalName == "Name")?.Value, "RootGrid", StringComparison.Ordinal));
        var rootColumns = rootGrid.Descendants().First(element => element.Name.LocalName == "Grid.ColumnDefinitions")
            .Elements().ToArray();
        var sidebarWidth = double.Parse(rootColumns[0].Attribute("Width")?.Value ?? "0", CultureInfo.InvariantCulture);
        var splitterWidth = double.Parse(rootColumns[1].Attribute("Width")?.Value ?? "0", CultureInfo.InvariantCulture);
        var chatAreaMinWidth = minWidth - sidebarWidth - splitterWidth;

        var titleTextBlock = document.Descendants().Single(element =>
            element.Name.LocalName == "TextBlock" &&
            string.Equals(element.Attribute("Text")?.Value, "{Binding CurrentTitle}", StringComparison.Ordinal));
        AssertEx.Equal("CharacterEllipsis", titleTextBlock.Attribute("TextTrimming")?.Value, "顶栏标题必须支持省略号截断");
        AssertEx.Equal("{Binding CurrentTitle}", titleTextBlock.Attribute("ToolTip.Tip")?.Value, "顶栏标题截断时必须提供完整 ToolTip");

        var headerTitleColumn = titleTextBlock.Parent!.Parent!.Descendants()
            .First(element => element.Name.LocalName == "Grid.ColumnDefinitions")
            .Elements().First();
        var titleMinWidth = double.Parse(headerTitleColumn.Attribute("MinWidth")?.Value ?? "0", CultureInfo.InvariantCulture);
        AssertEx.True(titleMinWidth >= 140d, "顶栏标题列必须设置至少 140px MinWidth 防止被完全挤没");

        var modelSelector = document.Descendants().Single(element =>
            element.Name.LocalName == "ComboBox" &&
            string.Equals(element.Attributes().FirstOrDefault(attr => attr.Name.LocalName == "Name")?.Value, "ModelSelector", StringComparison.Ordinal));
        var modelMaxWidth = double.Parse(modelSelector.Attribute("MaxWidth")?.Value ?? "0", CultureInfo.InvariantCulture);
        AssertEx.True(modelMaxWidth is > 0 and <= 260d, "ModelSelector MaxWidth 必须限制在 260px 以内");
        AssertEx.Equal("{Binding SelectedModel, Mode=OneWay}", modelSelector.Attribute("SelectedItem")?.Value, "ModelSelector 必须使用 OneWay 绑定避免程序切会话回写触发 RPC");
        AssertEx.True(titleMinWidth + modelMaxWidth < chatAreaMinWidth, "标题最小宽度与模型框最大宽度之和必须适配 960px 最小窗口下的聊天区");

        var statusTextBlock = document.Descendants().Single(element =>
            element.Name.LocalName == "TextBlock" &&
            string.Equals(element.Attribute("Text")?.Value, "{Binding StatusText}", StringComparison.Ordinal));
        AssertEx.Equal("{Binding StatusText}", statusTextBlock.Attribute("ToolTip.Tip")?.Value, "侧栏 StatusText 必须提供 ToolTip.Tip");

        var modelTextBlock = document.Descendants().Single(element =>
            element.Name.LocalName == "TextBlock" &&
            string.Equals(element.Attribute("Text")?.Value, "{Binding ModelText}", StringComparison.Ordinal));
        AssertEx.Equal("{Binding ModelText}", modelTextBlock.Attribute("ToolTip.Tip")?.Value, "侧栏 ModelText 必须提供 ToolTip.Tip");
    }

    private static void AssertStyleExists(IEnumerable<XElement> styles, string selector)
    {
        AssertEx.True(
            styles.Any(style => string.Equals(style.Attribute("Selector")?.Value, selector, StringComparison.Ordinal)),
            $"App.axaml 必须定义样式选择器 {selector}");
    }

    private static void AssertStyleUsesBrush(IEnumerable<XElement> styles, string selector, string brushKey)
    {
        var matching = styles.Where(style => string.Equals(style.Attribute("Selector")?.Value, selector, StringComparison.Ordinal)).ToArray();
        AssertEx.True(matching.Length > 0, $"App.axaml 必须定义样式选择器 {selector}");

        var usesBrush = matching.SelectMany(style => style.Descendants().Where(element => element.Name.LocalName == "Setter"))
            .Any(setter => setter.Attribute("Value")?.Value.Contains(brushKey, StringComparison.Ordinal) ?? false);
        AssertEx.True(usesBrush, $"样式 {selector} 必须引用主题画刷 {brushKey}");
    }

    private static string AvaloniaSourcePath(string relativePath) =>
        Path.Combine(Path.GetFullPath(Environment.CurrentDirectory), "src", "PIHarness.Avalonia", relativePath);
}
