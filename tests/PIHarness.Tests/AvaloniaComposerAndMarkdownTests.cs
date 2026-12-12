// Created: 2026-12-11
// Purpose: Verify Phase 4 Avalonia composer completion/chips/IME contracts, inline message/code-block
//          copy & revoke, safe Markdown image sanitization, and window keyboard shortcuts.

using System.Xml.Linq;
using PIHarness.Avalonia.Presentation;

namespace PIHarness.Tests;

internal static class AvaloniaComposerAndMarkdownTests
{
    [TestCase("TEST-63A", "Composer 补全弹窗、文件引用芯片、附件横滚、输入禁用态、Tunnel 键位与双端 IME 保护完整")]
    public static void ComposerCompletionChipsAndImeGuardsAreWired()
    {
        var document = XDocument.Load(AvaloniaSourcePath("MainWindow.axaml"));

        var completionPanel = FindElementByName(document, "Border", "CompletionPanel");
        AssertEx.Equal("False", completionPanel.Attribute("IsVisible")?.Value, "CompletionPanel 初始必须隐藏");

        var completionList = FindElementByName(document, "ListBox", "CompletionList");
        AssertEx.Equal("280", completionList.Attribute("MaxHeight")?.Value, "CompletionList 最大高度应为 280");
        AssertEx.Equal("OnCompletionListPointerReleased", completionList.Attribute("PointerReleased")?.Value, "补全项必须支持鼠标点击插入");

        var fileReferencesList = FindElementByName(document, "ItemsControl", "FileReferencesList");
        AssertEx.Equal("{Binding FileReferences}", fileReferencesList.Attribute("ItemsSource")?.Value, "文件芯片必须绑定 FileReferences");
        AssertEx.Equal("{Binding CanEditComposer}", fileReferencesList.Attribute("IsEnabled")?.Value, "文件芯片区必须绑定 CanEditComposer");
        AssertEx.True(
            fileReferencesList.Descendants().Any(e => e.Name.LocalName == "Button" && e.Attribute("Click")?.Value == "OnRemoveFileReferenceClick"),
            "文件芯片必须提供 OnRemoveFileReferenceClick 移除按钮");

        var attachmentsControl = document.Descendants().Single(e =>
            e.Name.LocalName == "ItemsControl" &&
            e.Attribute("ItemsSource")?.Value == "{Binding Attachments}");
        AssertEx.Equal("ScrollViewer", attachmentsControl.Parent?.Name.LocalName, "Attachments 必须包裹在 ScrollViewer 中");
        AssertEx.Equal("Auto", attachmentsControl.Parent?.Attribute("HorizontalScrollBarVisibility")?.Value, "Attachments ScrollViewer 必须启用水平自动滚动");
        AssertEx.Equal("Disabled", attachmentsControl.Parent?.Attribute("VerticalScrollBarVisibility")?.Value, "Attachments ScrollViewer 应禁用垂直滚动");

        var promptBox = FindElementByName(document, "TextBox", "PromptBox");
        AssertEx.Equal("{Binding CanEditComposer}", promptBox.Attribute("IsEnabled")?.Value, "PromptBox 必须绑定 CanEditComposer 禁用态");

        var composerCode = File.ReadAllText(AvaloniaSourcePath("MainWindow.Composer.cs"));
        AssertEx.True(composerCode.Contains("GetObservable(TextBox.TextProperty)", StringComparison.Ordinal), "必须监听 TextBox.TextProperty");
        AssertEx.True(composerCode.Contains("GetObservable(TextBox.CaretIndexProperty)", StringComparison.Ordinal), "必须监听 TextBox.CaretIndexProperty");
        AssertEx.True(composerCode.Contains("AddHandler(InputElement.KeyDownEvent, OnPromptPreviewKeyDown, RoutingStrategies.Tunnel)", StringComparison.Ordinal),
            "必须在 Tunnel 阶段拦截 PromptBox 键盘事件以优先处理补全选择");
        AssertEx.True(composerCode.Contains("AddHandler(InputElement.TextInputEvent, OnPromptTextInput, RoutingStrategies.Tunnel)", StringComparison.Ordinal),
            "必须监听 TextInput 以复位 IME 状态");
        AssertEx.True(composerCode.Contains("Key.ImeProcessed", StringComparison.Ordinal) && composerCode.Contains("_imeComposing", StringComparison.Ordinal),
            "必须具备 Key.ImeProcessed 与 _imeComposing 双端 IME 保护");
        AssertEx.True(composerCode.Contains("ComposerCompletion.FindFiles", StringComparison.Ordinal), "必须调用 ComposerCompletion.FindFiles 进行 @/file 补全");
        AssertEx.True(composerCode.Contains("AddFileReference", StringComparison.Ordinal), "接受文件补全必须插入 FileReference 短芯片");
    }

    [TestCase("TEST-63B", "代码块归一化与幂等复制按钮、助手消息复制/引用及排队消息行内撤回契约完整")]
    public static void CodeBlockCopyAndInlineMessageActionsAreWired()
    {
        AssertEx.Equal(string.Empty, HarborMarkdownScrollViewer.NormalizeCodeText(null), "null 代码文本应归一化为空");
        AssertEx.Equal(string.Empty, HarborMarkdownScrollViewer.NormalizeCodeText(string.Empty), "空代码文本应归一化为空");
        AssertEx.Equal("line1\nline2", HarborMarkdownScrollViewer.NormalizeCodeText("line1\r\nline2\r\n\n"), "代码文本应统一为 LF 并去掉末尾空换行");
        AssertEx.Equal("var x = 1;", HarborMarkdownScrollViewer.NormalizeCodeText("var x = 1;\n"), "单行代码应去掉尾随换行");

        var viewerCode = File.ReadAllText(AvaloniaSourcePath(Path.Combine("Presentation", "HarborMarkdownScrollViewer.cs")));
        AssertEx.True(viewerCode.Contains("harbor-code-copy-host", StringComparison.Ordinal) &&
                      viewerCode.Contains("harbor-code-copy", StringComparison.Ordinal),
            "代码块复制按钮注入必须打标保持幂等");
        AssertEx.True(viewerCode.Contains("DataTransferItem.CreateText", StringComparison.Ordinal) &&
                      viewerCode.Contains("SetDataAsync", StringComparison.Ordinal),
            "代码块复制必须使用 Avalonia 12 非过时 DataTransfer/SetDataAsync 剪贴板 API");
        AssertEx.False(viewerCode.Contains("SetTextAsync", StringComparison.Ordinal), "不得调用已过时的 Clipboard.SetTextAsync");
        AssertEx.True(viewerCode.Contains("HarborSafePathResolver", StringComparison.Ordinal), "必须挂载 HarborSafePathResolver 阻止自动抓取外链资源");

        var xamlDocument = XDocument.Load(AvaloniaSourcePath("MainWindow.axaml"));
        var assistantTemplate = FindKeyedTemplate(xamlDocument, "DataTemplate", "AssistantMessageTemplate");
        AssertEx.True(
            assistantTemplate.Descendants().Any(e => e.Name.LocalName == "Button" && e.Attribute("Click")?.Value == "OnCopyMessageButtonClick"),
            "AssistantMessageTemplate 必须提供悬停复制按钮");
        AssertEx.False(
            assistantTemplate.Descendants().Any(e => e.Name.LocalName == "Button" && e.Attribute("Click")?.Value == "OnQuoteMessageButtonClick"),
            "AssistantMessageTemplate 不应保留每条消息底部固定占位的引用按钮");

        var queuedTemplate = FindKeyedTemplate(xamlDocument, "DataTemplate", "QueuedMessageTemplate");
        AssertEx.True(
            queuedTemplate.Descendants().Any(e => e.Name.LocalName == "Button" && e.Attribute("Click")?.Value == "OnRevokeQueuedButtonClick"),
            "QueuedMessageTemplate 必须提供行内 撤回 按钮");

        var mainCode = File.ReadAllText(AvaloniaSourcePath("MainWindow.axaml.cs"));
        AssertEx.True(mainCode.Contains("OnCopyMessageButtonClick", StringComparison.Ordinal) &&
                      mainCode.Contains("DataTransferItem.CreateText", StringComparison.Ordinal) &&
                      mainCode.Contains("SetDataAsync", StringComparison.Ordinal),
            "OnCopyMessageButtonClick 必须使用 DataTransfer/SetDataAsync 写入剪贴板");
        AssertEx.False(mainCode.Contains("SetTextAsync", StringComparison.Ordinal), "MainWindow.axaml.cs 不得调用已过时的 SetTextAsync");
        AssertEx.True(mainCode.Contains("QuoteSelectedTextToComposer", StringComparison.Ordinal) &&
                      mainCode.Contains("OnRemoveQuotedSnippetClick", StringComparison.Ordinal) &&
                      mainCode.Contains("OnRevokeQueuedButtonClick", StringComparison.Ordinal) &&
                      mainCode.Contains("_viewModel.RevokeQueuedMessage(item)", StringComparison.Ordinal),
            "MainWindow.axaml.cs 必须实现划选引用占位块与行内撤回处理器");
    }

    [TestCase("TEST-63C", "Markdown 图片安全清洗：本地相对路径解析、UNC/编码/非位图/危险协议拦截、远程外链阻断与代码块保护")]
    public static void MarkdownSanitizerResolvesSafeLocalImagesAndBlocksUnsafeTargets()
    {
        using var directory = new TemporaryDirectory();
        var assetsDir = Path.Combine(directory.Path, "assets");
        Directory.CreateDirectory(assetsDir);
        var demoPng = Path.Combine(assetsDir, "demo.png");
        File.WriteAllBytes(demoPng, [0x89, 0x50, 0x4E, 0x47]);

        var markdown = """
            ![本地图](./assets/demo.png)
            ![UNC路径](\\server\share\x.png)
            ![编码UNC](%5c%5cserver%5cshare%5cx.png)
            ![非位图TXT](./assets/notes.txt)
            ![非位图SVG](./assets/logo.svg)
            ![危险脚本](javascript:alert(1).png)
            ![远程UNCFile](file://server/share/x.png)
            ![远程图](https://example.com/a.png)

            `![行内代码不改写](https://example.com/inline.png)`

            ```markdown
            ![代码块不改写](https://example.com/fenced.png)
            ![代码块本地不改写](./assets/demo.png)
            ```
            """;

        var result = HarborMarkdownScrollViewer.SanitizeMarkdownAndExtractImages(markdown, directory.Path);

        AssertEx.Equal(1, result.LocalImagePaths.Count, "仅合法位图本地图片应进入 LocalImagePaths");
        AssertEx.Equal(Path.GetFullPath(demoPng), Path.GetFullPath(result.LocalImagePaths[0]), "相对路径 ./assets/demo.png 必须解析到项目内真实路径");
        AssertEx.Equal(1, result.RemoteImageUrls.Count, "代码块与行内代码外的远程图片应提取到 RemoteImageUrls");
        AssertEx.Equal("https://example.com/a.png", result.RemoteImageUrls[0], "远程图片 URL 应准确提取");

        AssertEx.True(result.SanitizedMarkdown.Contains("[🖼 本地图片预览：本地图]", StringComparison.Ordinal), "合法本地图片应替换为安全预览占位");
        AssertEx.False(result.SanitizedMarkdown.Contains("![本地图]", StringComparison.Ordinal), "本地图片原始 Markdown 图片语法不应留给基类直接加载");
        AssertEx.False(result.SanitizedMarkdown.Contains("![远程图]", StringComparison.Ordinal), "远程图片不得保留 ![]() 防止静默请求");
        AssertEx.True(result.SanitizedMarkdown.Contains("https://example.com/a.png", StringComparison.Ordinal), "远程图片应保留可点击链接");
        AssertEx.True(result.SanitizedMarkdown.Contains("[已拦截图片：UNC路径]", StringComparison.Ordinal), "UNC 路径必须被拦截");
        AssertEx.True(result.SanitizedMarkdown.Contains("[已拦截图片：编码UNC]", StringComparison.Ordinal), "百分号编码 UNC 必须被拦截");
        AssertEx.True(result.SanitizedMarkdown.Contains("[已拦截图片：非位图TXT]", StringComparison.Ordinal), "非位图 .txt 必须被拦截");
        AssertEx.True(result.SanitizedMarkdown.Contains("[已拦截图片：非位图SVG]", StringComparison.Ordinal), "非位图 .svg 必须被拦截");
        AssertEx.True(result.SanitizedMarkdown.Contains("[已拦截图片：危险脚本]", StringComparison.Ordinal), "javascript: 伪协议必须被拦截");
        AssertEx.True(result.SanitizedMarkdown.Contains("[已拦截图片：远程UNCFile]", StringComparison.Ordinal), "UNC file:// 共享路径必须被拦截");

        AssertEx.True(result.SanitizedMarkdown.Contains("`![行内代码不改写](https://example.com/inline.png)`", StringComparison.Ordinal),
            "行内代码中的图片语法不得被改写");
        AssertEx.True(result.SanitizedMarkdown.Contains("![代码块不改写](https://example.com/fenced.png)", StringComparison.Ordinal),
            "围栏代码块中的图片语法不得被改写");

        var withoutBaseDir = HarborMarkdownScrollViewer.SanitizeMarkdownAndExtractImages("![相对](./assets/demo.png)", null);
        AssertEx.Equal(0, withoutBaseDir.LocalImagePaths.Count, "缺少 BaseDirectory 时相对路径图片不得解析");

        var xamlDocument = XDocument.Load(AvaloniaSourcePath("MainWindow.axaml"));
        var viewers = xamlDocument.Descendants().Where(e => e.Name.LocalName == "HarborMarkdownScrollViewer").ToArray();
        AssertEx.True(viewers.Length >= 6, "MainWindow.axaml 消息模板应使用 HarborMarkdownScrollViewer");
        foreach (var viewer in viewers)
        {
            AssertEx.Equal(
                "{Binding DataContext.CurrentCwd, RelativeSource={RelativeSource AncestorType=Window}}",
                viewer.Attribute("BaseDirectory")?.Value,
                "HarborMarkdownScrollViewer 必须绑定窗口 CurrentCwd 作为 BaseDirectory");
        }
    }

    [TestCase("TEST-63D", "MainWindow 全局快捷键路由覆盖 Ctrl+F/Ctrl+Shift+F/Ctrl+N/Ctrl+W/Ctrl+,/F2/Ctrl+Tab/Esc")]
    public static void WindowShortcutsCoverFullKeyboardWorkflow()
    {
        var mainCode = File.ReadAllText(AvaloniaSourcePath("MainWindow.axaml.cs"));

        AssertEx.True(mainCode.Contains("AddHandler(InputElement.KeyDownEvent, OnWindowPreviewKeyDown, RoutingStrategies.Tunnel)", StringComparison.Ordinal),
            "窗口必须在 Tunnel 阶段注册 Ctrl+Tab / Ctrl+Shift+Tab 标签切换");
        AssertEx.True(mainCode.Contains("args.Key == Key.F && args.KeyModifiers == KeyModifiers.Control", StringComparison.Ordinal) &&
                      mainCode.Contains("OpenFindBar()", StringComparison.Ordinal),
            "必须支持 Ctrl+F 打开会话内查找");
        AssertEx.True(mainCode.Contains("args.Key == Key.F && args.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)", StringComparison.Ordinal) &&
                      mainCode.Contains("GlobalSearchBox.Focus()", StringComparison.Ordinal),
            "必须支持 Ctrl+Shift+F 聚焦全局搜索");
        AssertEx.True(mainCode.Contains("args.Key == Key.N && args.KeyModifiers == KeyModifiers.Control", StringComparison.Ordinal) &&
                      mainCode.Contains("CreateDefaultSessionFromShortcutAsync", StringComparison.Ordinal),
            "必须支持 Ctrl+N 使用默认目录新建会话");
        AssertEx.True(mainCode.Contains("args.Key == Key.W && args.KeyModifiers == KeyModifiers.Control", StringComparison.Ordinal) &&
                      mainCode.Contains("CloseActiveConversationFromShortcutAsync", StringComparison.Ordinal),
            "必须支持 Ctrl+W 关闭非忙碌标签页");
        AssertEx.True(mainCode.Contains("args.Key == Key.OemComma && args.KeyModifiers == KeyModifiers.Control", StringComparison.Ordinal) &&
                      mainCode.Contains("OpenSettingsFromShortcutAsync", StringComparison.Ordinal),
            "必须支持 Ctrl+, 打开设置窗口");
        AssertEx.True(mainCode.Contains("args.Key == Key.F2 && args.KeyModifiers == KeyModifiers.None", StringComparison.Ordinal) &&
                      mainCode.Contains("RenameActiveSessionFromShortcutAsync", StringComparison.Ordinal),
            "必须支持 F2 重命名当前会话");
        AssertEx.True(mainCode.Contains("args.Key == Key.Tab", StringComparison.Ordinal) &&
                      mainCode.Contains("CycleOpenConversationTab", StringComparison.Ordinal),
            "必须支持 Ctrl+Tab / Ctrl+Shift+Tab 切换打开标签页");
        AssertEx.True(mainCode.Contains("args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None", StringComparison.Ordinal) &&
                      mainCode.Contains("CloseCompletion()", StringComparison.Ordinal) &&
                      mainCode.Contains("CloseFindBar()", StringComparison.Ordinal),
            "必须支持 Esc 分级关闭补全弹窗、查找栏与 Overview");
    }

    [TestCase("TEST-63E", "Markdown 清洗器抵御尖括号越狱、多行图片、深层嵌套括号、4 空格伪围栏与带 info 闭合围栏")]
    public static void MarkdownSanitizerResistsAdversarialBypassPatterns()
    {
        using var directory = new TemporaryDirectory();

        var breakout = HarborMarkdownScrollViewer.SanitizeMarkdownAndExtractImages(
            "![breakout](<https://attacker.example/foo)![evil](https://attacker.example/leak.png>)",
            directory.Path);
        AssertEx.False(breakout.SanitizedMarkdown.Contains("![", StringComparison.Ordinal),
            "尖括号 URL 内的右括号不得导致后续恶意图片语法逃逸");

        var multiline = HarborMarkdownScrollViewer.SanitizeMarkdownAndExtractImages(
            "![alt\n](https://attacker.example/multiline.png)\n\n![alt](\nhttps://attacker.example/multiline2.png\n)",
            directory.Path);
        AssertEx.False(multiline.SanitizedMarkdown.Contains("![", StringComparison.Ordinal),
            "跨行 Markdown 图片语法必须被完整清洗，不得残留 ![]()");
        AssertEx.True(multiline.RemoteImageUrls.Contains("https://attacker.example/multiline.png"),
            "跨行远程图片 URL 应被识别并降级为链接");

        var nested = HarborMarkdownScrollViewer.SanitizeMarkdownAndExtractImages(
            "![nested](https://attacker.example/a(b(c)).png)",
            directory.Path);
        AssertEx.False(nested.SanitizedMarkdown.Contains("![", StringComparison.Ordinal),
            "嵌套两层以上括号的 URL 不得绕过图片清洗");
        AssertEx.True(nested.RemoteImageUrls.Contains("https://attacker.example/a(b(c)).png"),
            "嵌套括号远程图片 URL 应完整提取并清洗");

        var indentedSpoof = HarborMarkdownScrollViewer.SanitizeMarkdownAndExtractImages(
            "    ```\n![indented](https://attacker.example/x.png)",
            directory.Path);
        AssertEx.False(indentedSpoof.SanitizedMarkdown.Contains("![", StringComparison.Ordinal),
            "4 空格缩进不是 CommonMark 围栏，后续图片必须被清洗");
        AssertEx.True(indentedSpoof.RemoteImageUrls.Contains("https://attacker.example/x.png"),
            "4 空格伪围栏后的远程图片应被识别并降级");

        var closingInfoFence = HarborMarkdownScrollViewer.SanitizeMarkdownAndExtractImages(
            "~~~~\ncode\n~~~~info\n![after](https://attacker.example/y.png)\n~~~~",
            directory.Path);
        AssertEx.True(closingInfoFence.SanitizedMarkdown.Contains("![after](https://attacker.example/y.png)", StringComparison.Ordinal),
            "带 info 字符串的 ~~~~info 不得提前闭合围栏，围栏内代码应原样保留");
        AssertEx.Equal(0, closingInfoFence.RemoteImageUrls.Count,
            "围栏内部的图片示例不得被当成真实远程图片提取");
    }

    private static XElement FindElementByName(XDocument document, string localName, string name) =>
        document.Descendants().Single(element =>
            element.Name.LocalName == localName &&
            string.Equals(element.Attributes().FirstOrDefault(attr => attr.Name.LocalName == "Name")?.Value, name, StringComparison.Ordinal));

    private static XElement FindKeyedTemplate(XDocument document, string localName, string key) =>
        document.Descendants().Single(element =>
            element.Name.LocalName == localName &&
            string.Equals(element.Attributes().FirstOrDefault(attr => attr.Name.LocalName == "Key")?.Value, key, StringComparison.Ordinal));

    private static string AvaloniaSourcePath(string relativePath) =>
        Path.Combine(Path.GetFullPath(Environment.CurrentDirectory), "src", "PIHarness.Avalonia", relativePath);
}
