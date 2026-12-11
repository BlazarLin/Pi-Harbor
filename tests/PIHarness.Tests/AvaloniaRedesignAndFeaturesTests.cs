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

    private static string AvaloniaSourcePath(string relativePath) =>
        Path.Combine(Path.GetFullPath(Environment.CurrentDirectory), "src", "PIHarness.Avalonia", relativePath);
}
