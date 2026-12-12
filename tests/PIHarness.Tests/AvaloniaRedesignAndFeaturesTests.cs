// Created: 2026-12-11
// Purpose: Regression tests for the Pi Harbor 2.0 Obsidian Command redesign, collapsible
//          right resource/duration inspector, output file detection & cross-platform Open With
//          launcher, and animated thinking controls.

using System.Globalization;
using System.Xml.Linq;
using PIHarness.App.Presentation;
using PIHarness.App.ViewModels;
using PIHarness.Avalonia.Presentation;
using PIHarness.Core.Models;
using PIHarness.Core.Sessions;

namespace PIHarness.Tests;

internal static class AvaloniaRedesignAndFeaturesTests
{
    [TestCase("TEST-65A", "OutputFileDetector 准确提取输出中的本地文件并拦截 UNC、远程链接与不存在路径")]
    public static void OutputFileDetectorExtractsExistingFilesAndBlocksUnsafePaths()
    {
        using var directory = new TemporaryDirectory();
        var srcDir = Path.Combine(directory.Path, "src");
        var notesDir = Path.Combine(directory.Path, "notes");
        Directory.CreateDirectory(srcDir);
        Directory.CreateDirectory(notesDir);

        var csFile = Path.Combine(srcDir, "CameraController.cs");
        var mdFile = Path.Combine(notesDir, "design spec.md");
        var pngFile = Path.Combine(notesDir, "preview.png");
        File.WriteAllText(csFile, "public class CameraController {}\n");
        File.WriteAllText(mdFile, "# Spec\n");
        File.WriteAllBytes(pngFile, [0x89, 0x50, 0x4E, 0x47]);

        var output = """
            已定位问题并修改以下文件：
            - 代码文件：`src/CameraController.cs:12-20`
            - 设计文档：[设计说明](<notes/design spec.md>)
            - 预览图片：![示意图](./notes/preview.png)
            - 不存在的路径：`src/NonExistent.cs`
            - 远程链接：[文档](https://example.com/guide.md)
            - 危险 UNC：`\\server\share\secret.txt` 与 [unc](%5c%5cserver%5cshare%5cx.txt) 与 [fileUnc](file://server/share/a.txt)
            - 脚本伪协议：[xss](javascript:alert(1))

            ```csharp
            // 代码块内的路径不应被提取
            var path = "src/CameraController.cs";
            ```
            """;

        var allDetected = OutputFileDetector.DetectFiles(output, directory.Path, includeImages: true);
        AssertEx.Equal(3, allDetected.Count, "应仅提取 3 个真实存在的本地文件（cs/md/png）");
        AssertEx.True(allDetected.Any(f => string.Equals(f.FullPath, Path.GetFullPath(csFile), StringComparison.OrdinalIgnoreCase)), "应提取带行号后缀的 CameraController.cs");
        AssertEx.True(allDetected.Any(f => string.Equals(f.FullPath, Path.GetFullPath(mdFile), StringComparison.OrdinalIgnoreCase)), "应提取带空格的 design spec.md");
        AssertEx.True(allDetected.Any(f => string.Equals(f.FullPath, Path.GetFullPath(pngFile), StringComparison.OrdinalIgnoreCase) && f.IsImage), "应识别 preview.png 为图片");

        var nonImages = OutputFileDetector.DetectFiles(output, directory.Path, includeImages: false);
        AssertEx.Equal(2, nonImages.Count, "includeImages=false 时应只返回非图片文件");
        AssertEx.Equal("代码", nonImages.First(f => f.DisplayName == "CameraController.cs").Category, ".cs 文件应归类为代码");
        AssertEx.Equal("CS", nonImages.First(f => f.DisplayName == "CameraController.cs").BadgeText, ".cs 徽标应为 CS");
        AssertEx.Equal("文档", nonImages.First(f => f.DisplayName == "design spec.md").Category, ".md 文件应归类为文档");
    }

    [TestCase("TEST-65B", "FileOpenLauncher 在 Windows 与 Linux 分支下安全构造默认打开、定位与打开方式进程参数")]
    public static void FileOpenLauncherBuildsSafeCrossPlatformStartInfo()
    {
        using var directory = new TemporaryDirectory();
        var filePath = Path.Combine(directory.Path, "report final.md");
        File.WriteAllText(filePath, "# Report\n");
        var fullPath = Path.GetFullPath(filePath);

        var winDefault = FileOpenLauncher.CreateDefaultOpenStartInfo(filePath, isWindows: true);
        AssertEx.Equal(fullPath, winDefault.FileName, "Windows 默认打开应直接使用完整路径");
        AssertEx.True(winDefault.UseShellExecute, "Windows 默认打开应使用 ShellExecute");

        var linuxDefault = FileOpenLauncher.CreateDefaultOpenStartInfo(filePath, isWindows: false);
        AssertEx.Equal("xdg-open", linuxDefault.FileName, "Linux 默认打开应调用 xdg-open");
        AssertEx.False(linuxDefault.UseShellExecute, "Linux 默认打开不得启用 ShellExecute");
        AssertEx.Equal(1, linuxDefault.ArgumentList.Count, "Linux 默认打开必须通过 ArgumentList 传参");
        AssertEx.Equal(fullPath, linuxDefault.ArgumentList[0], "Linux 默认打开参数应为完整路径");

        var winReveal = FileOpenLauncher.CreateRevealInFolderStartInfo(filePath, isWindows: true);
        AssertEx.Equal("explorer.exe", winReveal.FileName, "Windows 定位文件应调用 explorer.exe");
        AssertEx.Equal("/select," + fullPath, winReveal.ArgumentList[0], "Windows 定位应携带 /select 参数");

        var linuxReveal = FileOpenLauncher.CreateRevealInFolderStartInfo(filePath, isWindows: false);
        AssertEx.Equal("xdg-open", linuxReveal.FileName, "Linux 定位文件应调用 xdg-open");
        AssertEx.Equal(Path.GetDirectoryName(fullPath), linuxReveal.ArgumentList[0], "Linux 定位应打开父目录");

        var winOpenAs = FileOpenLauncher.CreateSystemOpenWithStartInfo(filePath, isWindows: true);
        AssertEx.NotNull(winOpenAs, "Windows 应支持原生 OpenAs 对话框");
        AssertEx.Equal("rundll32.exe", winOpenAs!.FileName, "Windows OpenAs 应调用 rundll32.exe");
        AssertEx.Equal("shell32.dll,OpenAs_RunDLL", winOpenAs.ArgumentList[0], "Windows OpenAs 入口参数必须准确");
        AssertEx.Equal(fullPath, winOpenAs.ArgumentList[1], "Windows OpenAs 目标路径必须通过 ArgumentList 传入");

        AssertEx.True(FileOpenLauncher.CreateSystemOpenWithStartInfo(filePath, isWindows: false) is null,
            "Linux 不应返回 rundll32 OpenAs 启动信息");

        var customApp = FileOpenLauncher.CreateOpenWithAppStartInfo("/usr/bin/code", filePath);
        AssertEx.Equal("/usr/bin/code", customApp.FileName, "指定程序打开应使用目标可执行文件");
        AssertEx.False(customApp.UseShellExecute, "指定程序打开不得启用 ShellExecute");
        AssertEx.Equal(fullPath, customApp.ArgumentList[0], "指定程序打开必须通过 ArgumentList 传入文件路径");

        var uncRejected = false;
        try
        {
            _ = FileOpenLauncher.CreateDefaultOpenStartInfo(@"\\server\share\evil.exe", isWindows: true);
        }
        catch (ArgumentException)
        {
            uncRejected = true;
        }
        AssertEx.True(uncRejected, "UNC 路径必须被 FileOpenLauncher 拒绝");

        var linuxApps = FileOpenLauncher.DiscoverOpenWithApps(
            isWindows: false,
            fileExists: path => path is "/usr/bin/code" or "/usr/bin/gedit",
            findInPath: cmd => cmd switch
            {
                "code" => "/usr/bin/code",
                "gedit" => "/usr/bin/gedit",
                _ => null,
            });
        AssertEx.Equal(2, linuxApps.Count, "Linux 打开方式探测应返回存在的已安装程序");
        AssertEx.Equal("Visual Studio Code", linuxApps[0].DisplayName, "应识别 VS Code");
    }

    [TestCase("TEST-65C", "ConversationViewModel 与 MainViewModel 正确汇总资源消耗占比、上一轮完成耗时与对话涉及文件")]
    public static async Task ConversationTelemetryTracksResourcesDurationAndOutputFilesAsync()
    {
        using var directory = new TemporaryDirectory();
        var projectDir = Path.Combine(directory.Path, "proj");
        Directory.CreateDirectory(projectDir);
        var targetFile = Path.Combine(projectDir, "result.md");
        File.WriteAllText(targetFile, "# Done\n");

        var sessionPath = Path.Combine(directory.Path, "telemetry.jsonl");
        var t0 = new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
        var lines = new[]
        {
            System.Text.Json.JsonSerializer.Serialize(new { type = "session", version = 3, id = "telemetry", cwd = projectDir, timestamp = t0 }),
            System.Text.Json.JsonSerializer.Serialize(new { type = "message", id = "u1", parentId = (string?)null, timestamp = t0.AddSeconds(1), message = new { role = "user", content = "分析并输出报告" } }),
            System.Text.Json.JsonSerializer.Serialize(new
            {
                type = "message",
                id = "a1",
                parentId = "u1",
                timestamp = t0.AddSeconds(16),
                message = new
                {
                    role = "assistant",
                    content = new object[]
                    {
                        new { type = "toolCall", id = "tc1", name = "read", arguments = new { path = "result.md" } },
                        new { type = "text", text = "分析完成，请查看 `result.md`。" },
                    },
                    usage = new { input = 600, output = 200, cacheRead = 200, cacheWrite = 0, reasoning = 50, totalTokens = 1050 },
                },
            }),
            System.Text.Json.JsonSerializer.Serialize(new
            {
                type = "message",
                id = "tr1",
                parentId = "a1",
                timestamp = t0.AddSeconds(17),
                message = new
                {
                    role = "toolResult",
                    toolCallId = "tc1",
                    toolName = "read",
                    isError = false,
                    content = new object[] { new { type = "text", text = "# Done" } },
                },
            }),
        };
        File.WriteAllLines(sessionPath, lines);

        await using var viewModel = MainViewModelTests.CreateViewModel(directory.Path, out _);
        await viewModel.InitializeAsync();
        var summary = viewModel.Projects.SelectMany(p => p.Sessions).Single().Session;
        await viewModel.OpenSessionAsync(summary);

        AssertEx.Equal("1,050", viewModel.TotalTokensValueText, "总 Tokens 格式化应正确");
        AssertEx.Equal("600", viewModel.InputTokensText, "输入 Tokens 应正确");
        AssertEx.Equal("200", viewModel.OutputTokensText, "输出 Tokens 应正确");
        AssertEx.Equal("200", viewModel.CacheReadTokensText, "缓存读取 Tokens 应正确");
        AssertEx.Equal("25%", viewModel.CacheHitRatioText, "缓存命中率应为 200 / (600 + 200) = 25%");
        AssertEx.True(Math.Abs(viewModel.InputBarRatio + viewModel.OutputBarRatio + viewModel.CacheBarRatio - 1.0) < 0.01,
            "三段资源占比条之和应接近 1.0");
        AssertEx.True(viewModel.LastTurnDuration.HasValue && viewModel.LastTurnDuration.Value.TotalSeconds >= 15,
            "历史会话最后一轮完成耗时必须正确恢复");
        AssertEx.Equal("16.0 秒", viewModel.LastTurnDurationText, "上一轮完成耗时展示文案应准确");
        AssertEx.Equal("1,050 tok", viewModel.LastTurnTokensText, "上一轮消耗文案应准确");
        AssertEx.True(viewModel.ToolCallCount >= 1 && viewModel.ToolErrorCount == 0, "工具计数与错误计数应准确");
        AssertEx.True(viewModel.HasDetectedOutputFiles, "应从会话输出中检测到本地文件");
        AssertEx.Equal("result.md", viewModel.DetectedOutputFiles[0].DisplayName, "检测到的文件应为 result.md");
    }

    [TestCase("TEST-65D", "方案 A 界面结构、右侧可折叠状态栏、酷炫思考动画控件与输出文件右键菜单契约完整")]
    public static void ObsidianRedesignInspectorAndAnimationsAreWired()
    {
        var xaml = XDocument.Load(AvaloniaSourcePath("MainWindow.axaml"));

        foreach (var (elementType, name) in new[]
                 {
                     ("Button", "ChatNavButton"),
                     ("Button", "InspectorToggleButton"),
                     ("Border", "InspectorPanel"),
                     ("Border", "ThinkingLiveBanner"),
                     ("TextBlock", "ActiveTurnElapsedText"),
                     ("TextBlock", "InspectorLastDurationText"),
                     ("TextBlock", "InspectorTotalTokensText"),
                     ("ItemsControl", "InspectorOutputFilesList"),
                 })
        {
            AssertEx.True(
                xaml.Descendants().Any(e =>
                    e.Name.LocalName == elementType &&
                    string.Equals(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name")?.Value, name, StringComparison.Ordinal)),
                $"MainWindow.axaml 必须声明 {elementType}#{name}");
        }

        AssertEx.True(xaml.Descendants().Any(e => e.Name.LocalName == "ThinkingOrbControl"), "必须挂载 ThinkingOrbControl 轨道核心动画");
        AssertEx.True(xaml.Descendants().Any(e => e.Name.LocalName == "ThinkingWaveBarControl"), "必须挂载 ThinkingWaveBarControl 谐波声谱动画");
        AssertEx.True(xaml.Descendants().Any(e => e.Name.LocalName == "ThinkingShimmerRibbon"), "必须挂载 ThinkingShimmerRibbon 流光扫掠动画");

        var viewerCode = File.ReadAllText(AvaloniaSourcePath(Path.Combine("Presentation", "HarborMarkdownScrollViewer.cs")));
        AssertEx.True(viewerCode.Contains("harbor-file-strip", StringComparison.Ordinal) &&
                      viewerCode.Contains("output-file-card", StringComparison.Ordinal) &&
                      viewerCode.Contains("FileContextMenuFactory.CreateFileContextMenu", StringComparison.Ordinal),
            "HarborMarkdownScrollViewer 必须渲染输出文件卡片并挂载 FileContextMenuFactory 右键打开方式菜单");

        var mainCode = File.ReadAllText(AvaloniaSourcePath("MainWindow.axaml.cs"));
        AssertEx.True(mainCode.Contains("args.Key == Key.I && args.KeyModifiers == KeyModifiers.Control", StringComparison.Ordinal) &&
                      mainCode.Contains("ToggleInspectorPanel()", StringComparison.Ordinal),
            "MainWindow 必须支持 Ctrl+I 折叠/展开右侧状态栏");

        var converter = new RatioToWidthConverter();
        AssertEx.Equal(111d, (double)converter.Convert(0.5d, typeof(double), "222", CultureInfo.InvariantCulture)!, "RatioToWidthConverter 应按比例换算宽度");
        AssertEx.Equal(0d, (double)converter.Convert(-0.2d, typeof(double), "222", CultureInfo.InvariantCulture)!, "负比例应钳制为 0");
        AssertEx.Equal(222d, (double)converter.Convert(1.5d, typeof(double), "222", CultureInfo.InvariantCulture)!, "超过 1 的比例应钳制为上限");
    }

    [TestCase("TEST-66A", "MarkdownMathFormatter 准确渲染块级/行内 LaTeX 公式、保护代码块与普通货币金额")]
    public static void MarkdownMathFormatterRendersLatexAndProtectsCodeAndCurrency()
    {
        var input = """
            行频不变：
            $$f_{line} = \frac{v}{p} = \frac{3333.3}{0.1526} \approx 21839 \text{ 行/s}$$
            每秒帧数：
            $$N = \frac{f_{line}}{H} = \frac{21839}{4000} \approx 5.46 \text{ 帧/s}$$

            行内公式 $E = mc^2$ 与 \(\Delta t \le 10^{-3}\)，价格 $100 和 $200 不应改写。

            `$x = \frac{1}{2}$`

            ```latex
            $$\frac{a}{b}$$
            ```
            """;

        var formatted = MarkdownMathFormatter.Format(input);

        AssertEx.False(formatted.Contains(@"\frac", StringComparison.Ordinal) && !formatted.Contains("```latex", StringComparison.Ordinal), "正文中的 \\frac 必须展开");
        AssertEx.True(formatted.Contains(@"f\_line = v / p = 3333.3 / 0.1526 ≈ 21839 行/s", StringComparison.Ordinal), "第一个工程公式必须准确渲染并转义下划线");
        AssertEx.True(formatted.Contains(@"N = f\_line / H = 21839 / 4000 ≈ 5.46 帧/s", StringComparison.Ordinal), "第二个工程公式必须准确渲染");
        AssertEx.True(formatted.Contains("E = mc²", StringComparison.Ordinal), "行内上标公式应转换为 Unicode 上标");
        AssertEx.True(formatted.Contains("Δ t ≤ 10⁻³", StringComparison.Ordinal) || formatted.Contains("Δt ≤ 10⁻³", StringComparison.Ordinal), "行内 \\(...\\) 希腊字母与负上标应准确渲染");
        AssertEx.True(formatted.Contains("价格 $100 和 $200 不应改写", StringComparison.Ordinal), "普通货币金额不得被误判为公式");
        AssertEx.True(formatted.Contains(@"`$x = \frac{1}{2}$`", StringComparison.Ordinal), "行内代码中的 LaTeX 不得被改写");
        AssertEx.True(formatted.Contains(@"$$\frac{a}{b}$$", StringComparison.Ordinal), "围栏代码块中的 LaTeX 不得被改写");
    }

    [TestCase("TEST-66B", "Overview Token 默认以 M 格式化并按小时/天/月/年四档生成历史使用率统计曲线")]
    public static async Task OverviewFormatsMillionsAndBuildsFourGranularityTrendsAsync()
    {
        AssertEx.Equal("0 M", TokenUnitFormatter.FormatMillions(0), "0 应格式化为 0 M");
        AssertEx.Equal("0.0002 M", TokenUnitFormatter.FormatMillions(200), "极小数值应保留四位小数 M");
        AssertEx.Equal("0.01 M", TokenUnitFormatter.FormatMillions(10_210), "万级数值应保留两位小数 M");
        AssertEx.Equal("1.25 M", TokenUnitFormatter.FormatMillions(1_250_000), "百万级数值应格式化为 1.25 M");

        using var temp = new TemporaryDirectory();
        var now = new DateTimeOffset(2026, 12, 12, 8, 30, 0, TimeSpan.FromHours(8));
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        string MakeEntry(string id, DateTimeOffset ts, long tokens) =>
            System.Text.Json.JsonSerializer.Serialize(new
            {
                type = "message",
                id,
                timestamp = ts,
                message = new { role = "assistant", usage = new { totalTokens = tokens } },
            });

        var path = temp.WriteSession(
            "history.jsonl",
            string.Join('\n',
                System.Text.Json.JsonSerializer.Serialize(new { type = "session", version = 3, cwd = temp.Path, timestamp = now.AddYears(-1) }),
                MakeEntry("y1", now.AddYears(-1), 2_000_000),
                MakeEntry("m1", now.AddMonths(-2), 500_000),
                MakeEntry("h1", now.AddHours(-2), 1_000_000),
                MakeEntry("h2", now, 1_500_000)));

        var index = new SessionUsageIndex();
        var overview = await index.ReadAsync([path], today, now, CancellationToken.None);

        AssertEx.NotNull(overview.History, "UsageOverview 必须包含四档历史序列");
        AssertEx.Equal(24, overview.History!.Hourly.Count, "按小时统计应包含最近 24 小时");
        AssertEx.Equal(30, overview.History.Daily.Count, "按天统计应包含最近 30 天");
        AssertEx.Equal(12, overview.History.Monthly.Count, "按月统计应包含最近 12 个月");
        AssertEx.True(overview.History.Yearly.Count >= 5, "按年统计至少包含近 5 年");
        AssertEx.Equal(2_500_000L, overview.History.Hourly.Sum(b => b.Tokens), "24 小时汇总应匹配当日两笔记录");
        AssertEx.Equal(5_000_000L, overview.History.Yearly.Sum(b => b.Tokens), "历年汇总应覆盖跨年记录");

        await using var vm = MainViewModelTests.CreateViewModel(temp.Path, out _);
        await vm.InitializeAsync();
        await vm.RefreshOverviewAsync();

        vm.SelectedUsageGranularity = (int)UsageTrendGranularity.Hourly;
        AssertEx.Equal(24, vm.ActiveUsagePoints.Count, "切到小时档应输出 24 个数据点");
        vm.SelectedUsageGranularity = (int)UsageTrendGranularity.Daily;
        AssertEx.Equal(30, vm.ActiveUsagePoints.Count, "切到天档应输出 30 个数据点");
        vm.SelectedUsageGranularity = (int)UsageTrendGranularity.Monthly;
        AssertEx.Equal(12, vm.ActiveUsagePoints.Count, "切到月档应输出 12 个数据点");
        vm.SelectedUsageGranularity = (int)UsageTrendGranularity.Yearly;
        AssertEx.True(vm.ActiveUsagePoints.Count >= 5, "切到年档应输出历年数据点");
        AssertEx.True(vm.TrendTotalText.EndsWith(" M", StringComparison.Ordinal), "曲线总量指标应使用 M 单位");
    }

    [TestCase("TEST-66C", "单步思考分组自动展开子项以减少双层点击与空间浪费，且自定义紧凑折叠模板完整")]
    public static void CompactActivityGroupAutoExpandsSingleStepAndUsesCompactExpanderTemplates()
    {
        var conversation = new ConversationViewModel("compact", () => throw new InvalidOperationException(), null);
        conversation.Messages.Add(new ChatItemViewModel(ChatItemKind.User, "问题"));
        var thinking = new ChatItemViewModel(ChatItemKind.Thinking, "推导过程");
        conversation.Messages.Add(thinking);
        var group = conversation.DisplayMessages.Single(item => item.Kind == ChatItemKind.ActivityGroup);

        AssertEx.Equal(1, group.Children.Count, "单步过程应归入 ActivityGroup");
        AssertEx.True(thinking.IsExpanded, "单步子项默认展开，展开外层后无需二次点击");

        var appXaml = File.ReadAllText(AvaloniaSourcePath("App.axaml"));
        AssertEx.True(appXaml.Contains("Name=\"StepHdr\"", StringComparison.Ordinal) &&
                      appXaml.Contains("Name=\"ActHdr\"", StringComparison.Ordinal),
            "App.axaml 必须为 activity-expander 和 timeline-expander 提供紧凑自定义模板");
    }

    [TestCase("TEST-66D", "对话内容支持划选并右键引用到输入框，Overview 曲线与周期切换控件完整接线")]
    public static void SelectionRightClickQuoteAndOverviewChartContractsAreWired()
    {
        var viewerCode = File.ReadAllText(AvaloniaSourcePath(Path.Combine("Presentation", "HarborMarkdownScrollViewer.cs")));
        AssertEx.True(viewerCode.Contains("SelectionEnabled = true;", StringComparison.Ordinal),
            "HarborMarkdownScrollViewer 必须启用文本划选 SelectionEnabled");
        AssertEx.True(viewerCode.Contains("GetSelectedText()", StringComparison.Ordinal) &&
                      viewerCode.Contains("MarkdownMathFormatter.Format", StringComparison.Ordinal),
            "HarborMarkdownScrollViewer 必须提供选中文本提取并接入 LaTeX 公式格式化");

        var mainXaml = XDocument.Load(AvaloniaSourcePath("MainWindow.axaml"));
        var mainXamlText = File.ReadAllText(AvaloniaSourcePath("MainWindow.axaml"));
        AssertEx.True(mainXamlText.Contains("Header=\"引用选中内容到输入框\"", StringComparison.Ordinal),
            "消息右键菜单必须提供 引用选中内容到输入框");
        AssertEx.True(mainXamlText.Contains("Opening=\"OnMessageContextMenuOpening\"", StringComparison.Ordinal),
            "消息右键菜单必须在打开前检测选中文本");
        AssertEx.True(mainXaml.Descendants().Any(e => e.Name.LocalName == "UsageTrendChartControl"),
            "Overview 必须挂载 UsageTrendChartControl 历史使用率曲线控件");
        var granList = mainXaml.Descendants().Single(e =>
            e.Name.LocalName == "ListBox" &&
            string.Equals(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name")?.Value, "UsageGranularityList", StringComparison.Ordinal));
        var granLabels = granList.Elements().Where(e => e.Name.LocalName == "ListBoxItem").Select(e => e.Attribute("Content")?.Value).ToArray();
        AssertEx.Equal(4, granLabels.Length, "历史曲线必须提供 小时/天/月/年 4 个周期选项");
        AssertEx.Equal("小时", granLabels[0], "第 1 档应为 小时");
        AssertEx.Equal("天", granLabels[1], "第 2 档应为 天");
        AssertEx.Equal("月", granLabels[2], "第 3 档应为 月");
        AssertEx.Equal("年", granLabels[3], "第 4 档应为 年");

        var mainCode = File.ReadAllText(AvaloniaSourcePath("MainWindow.axaml.cs"));
        AssertEx.True(mainCode.Contains("OnMessageListPreviewPointerPressed", StringComparison.Ordinal) &&
                      mainCode.Contains("OnMessageListPointerReleased", StringComparison.Ordinal) &&
                      mainCode.Contains("QuoteSelectedTextToComposer", StringComparison.Ordinal),
            "MainWindow 必须在划选释放与右键按下阶段支持引用到输入框占位块");
    }

    [TestCase("TEST-66E", "划选引用在输入框以独立占位块展示（不污染输入正文），发送时自动合并为引用块并清空")]
    public static void ComposerQuotePlaceholderBlockComposesAndClearsCleanly()
    {
        var conversation = new ConversationViewModel("quote-test", () => throw new InvalidOperationException(), null);
        AssertEx.False(conversation.HasQuotedSnippets, "初始不应存在引用占位块");

        var added = conversation.AddQuotedSnippet("用块格式插入输入框\n第二行引用");
        AssertEx.NotNull(added, "合法选中文本应成功添加为引用占位块");
        AssertEx.True(conversation.HasQuotedSnippets, "添加后 HasQuotedSnippets 应为 true");
        AssertEx.Equal(string.Empty, conversation.InputText, "添加引用占位块不得污染 InputText 正文");

        // Duplicate identical selection should deduplicate cleanly
        _ = conversation.AddQuotedSnippet("用块格式插入输入框\n第二行引用");
        AssertEx.Equal(1, conversation.QuotedSnippets.Count, "相同选中文本不应重复叠加占位块");

        var composed = conversation.ComposeMessageWithQuotes("请基于这段继续优化");
        AssertEx.Equal("> 用块格式插入输入框\n> 第二行引用\n\n请基于这段继续优化", composed,
            "发送组合应将占位块转换为 Markdown 引用前缀并拼接正文");

        conversation.RemoveQuotedSnippet(added!);
        AssertEx.False(conversation.HasQuotedSnippets, "移除占位块后 HasQuotedSnippets 应回到 false");

        var mainXaml = XDocument.Load(AvaloniaSourcePath("MainWindow.axaml"));
        AssertEx.True(
            mainXaml.Descendants().Any(e =>
                e.Name.LocalName == "ItemsControl" &&
                string.Equals(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name")?.Value, "QuotedSnippetsList", StringComparison.Ordinal)),
            "MainWindow.axaml 输入框内必须声明 QuotedSnippetsList 独立引用占位区");
        AssertEx.True(
            mainXaml.Descendants().Any(e =>
                e.Name.LocalName == "Border" &&
                string.Equals(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name")?.Value, "SelectionQuoteFloatBar", StringComparison.Ordinal)),
            "MainWindow.axaml 必须声明划选浮现的 SelectionQuoteFloatBar 引用工具条");
    }

    private static string AvaloniaSourcePath(string relativePath) =>
        Path.Combine(Path.GetFullPath(Environment.CurrentDirectory), "src", "PIHarness.Avalonia", relativePath);
}
