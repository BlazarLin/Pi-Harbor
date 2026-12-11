// Created: 2026-12-11
// Purpose: Verify Phase 5 Avalonia QA automation (--qa-verify-dir), cross-platform API purity
//          across Core/ViewModels/Avalonia, and XAML StaticResource/DynamicResource key integrity.

using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PIHarness.Tests;

internal static class AvaloniaQaContractTests
{
    private static readonly Regex ResourceMarkupRegex = new(
        @"\{(?:StaticResource|DynamicResource)\s+(?<key>[^,\s\}]+)",
        RegexOptions.Compiled);

    [TestCase("TEST-64A", "Avalonia --qa-verify-dir 隔离数据、禁用托盘与 6 项端到端校验及报告契约完整")]
    public static void QaVerifyWorkflowCoversAllSixIsolatedChecks()
    {
        var mainCode = File.ReadAllText(AvaloniaSourcePath("MainWindow.axaml.cs"));
        var qaCode = File.ReadAllText(AvaloniaSourcePath("MainWindow.Qa.cs"));

        AssertEx.True(mainCode.Contains("ReadCommandLineOption(\"--qa-verify-dir\")", StringComparison.Ordinal),
            "MainWindow 必须支持 --qa-verify-dir 命令行参数");
        AssertEx.True(mainCode.Contains("ReadCommandLineOption(\"--names-dir\")", StringComparison.Ordinal),
            "MainWindow 必须支持 --names-dir 隔离状态目录");
        AssertEx.True(mainCode.Contains("CreateQaRpcClient", StringComparison.Ordinal),
            "QA 模式必须注入隔离的 CreateQaRpcClient，不依赖外部真实 pi");
        AssertEx.True(mainCode.Contains("WindowBoundsHelper.ShouldHideToTray(_viewModel.CloseToTrayEnabled, _isTrayAvailable, _qaMode)", StringComparison.Ordinal),
            "OnClosing 必须向 ShouldHideToTray 传入 _qaMode 防止 QA 被托盘拦截");
        AssertEx.True(mainCode.Contains("if (!_qaMode)", StringComparison.Ordinal),
            "QA 模式必须跳过真实窗口布局读取与写入");
        AssertEx.True(mainCode.Contains("await RunQaVerificationAsync(qaVerifyDir)", StringComparison.Ordinal) &&
                      mainCode.Contains("Environment.ExitCode = passed ? 0 : 1", StringComparison.Ordinal),
            "OnLoaded 必须执行 RunQaVerificationAsync 并设置进程退出码");

        string[] requiredCheckTitles =
        [
            "Check 1 (Overview & Usage)",
            "Check 2 (Sidebar Management & Compact Space)",
            "Check 3 (@// Completion & File Chips)",
            "Check 4 (Conversation Rendering, Tool Error, 960x640 Header)",
            "Check 5 (Find Highlight & Scroll-to-Latest Continuity)",
            "Check 6 (SettingsWindow & Clean Isolated Exit)",
        ];
        foreach (var check in requiredCheckTitles)
        {
            AssertEx.True(qaCode.Contains(check, StringComparison.Ordinal), $"MainWindow.Qa.cs 必须包含端到端校验项：{check}");
        }

        AssertEx.True(qaCode.Contains("qa-report.txt", StringComparison.Ordinal), "QA 校验必须写出 qa-report.txt 报告");
        AssertEx.True(qaCode.Contains("Width = 960;", StringComparison.Ordinal) && qaCode.Contains("Height = 640;", StringComparison.Ordinal),
            "Check 4 必须真实缩放到 960x640 最小窗口尺寸验证");
        AssertEx.True(qaCode.Contains("realUntouched", StringComparison.Ordinal),
            "Check 6 必须断言用户真实 LocalApplicationData 配置未被 QA 污染");
    }

    [TestCase("TEST-64B", "Core/ViewModels/Avalonia 不包含 Windows/WPF 专属命名空间或程序集依赖")]
    public static void CrossPlatformProjectsContainNoWpfOrWindowsOnlyApis()
    {
        string[] targetRoots =
        [
            RepoPath("src", "PIHarness.Core"),
            RepoPath("src", "PIHarness.ViewModels"),
            RepoPath("src", "PIHarness.Avalonia"),
        ];

        string[] forbiddenTokens =
        [
            "System.Windows.",
            "PresentationFramework",
            "PresentationCore",
            "WindowsBase",
            "Microsoft.Win32",
            "System.Drawing",
            "UseWPF",
        ];

        var violations = new List<string>();
        foreach (var root in targetRoots)
        {
            foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
            {
                if (IsBuildArtifactPath(file))
                {
                    continue;
                }

                var ext = Path.GetExtension(file);
                if (!ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var lines = File.ReadAllLines(file);
                for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
                {
                    var line = lines[lineIndex];
                    // Exempt cross-platform System.Windows.Input (ICommand).
                    var sanitizedLine = line.Replace("System.Windows.Input", string.Empty, StringComparison.Ordinal);
                    foreach (var token in forbiddenTokens)
                    {
                        if (sanitizedLine.Contains(token, StringComparison.Ordinal))
                        {
                            violations.Add($"{Path.GetRelativePath(RepoRoot(), file)}:{lineIndex + 1} -> {token}");
                        }
                    }
                }
            }
        }

        AssertEx.Equal(
            0,
            violations.Count,
            $"跨平台工程不得引入 WPF/Windows 专属 API：{string.Join("; ", violations)}");
    }

    [TestCase("TEST-64C", "Avalonia XAML 资源键引用完整（App/MainWindow/SettingsWindow/HarborMarkdownStyle 无悬空 StaticResource/DynamicResource）")]
    public static void AvaloniaXamlResourceReferencesResolveCleanly()
    {
        var appPath = AvaloniaSourcePath("App.axaml");
        var appDoc = XDocument.Load(appPath);
        var appKeys = CollectDefinedResourceKeys(appDoc);

        AssertEx.True(appKeys.Count > 0, "App.axaml 必须定义共享主题资源");

        string[] xamlFiles =
        [
            appPath,
            AvaloniaSourcePath("MainWindow.axaml"),
            AvaloniaSourcePath("SettingsWindow.axaml"),
            AvaloniaSourcePath(Path.Combine("Presentation", "HarborMarkdownStyle.axaml")),
        ];

        var danglingReferences = new List<string>();
        foreach (var file in xamlFiles)
        {
            var document = XDocument.Load(file);
            var localKeys = CollectDefinedResourceKeys(document);
            var availableKeys = new HashSet<string>(appKeys, StringComparer.Ordinal);
            availableKeys.UnionWith(localKeys);

            foreach (var element in document.Descendants())
            {
                foreach (var attribute in element.Attributes())
                {
                    foreach (Match match in ResourceMarkupRegex.Matches(attribute.Value))
                    {
                        var key = match.Groups["key"].Value;
                        if (!availableKeys.Contains(key))
                        {
                            danglingReferences.Add($"{Path.GetFileName(file)} -> {key} ({attribute.Name.LocalName})");
                        }
                    }
                }

                if (element.Name.LocalName is "StaticResource" or "DynamicResource")
                {
                    var keyAttr = element.Attribute("ResourceKey")?.Value;
                    if (!string.IsNullOrWhiteSpace(keyAttr) && !availableKeys.Contains(keyAttr))
                    {
                        danglingReferences.Add($"{Path.GetFileName(file)} -> {keyAttr} (<{element.Name.LocalName}>)");
                    }
                }
            }
        }

        AssertEx.Equal(
            0,
            danglingReferences.Count,
            $"存在未定义的 StaticResource/DynamicResource 引用：{string.Join("; ", danglingReferences)}");
    }

    private static HashSet<string> CollectDefinedResourceKeys(XDocument document)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in document.Descendants())
        {
            var key = element.Attributes().FirstOrDefault(attr => attr.Name.LocalName == "Key")?.Value;
            if (!string.IsNullOrWhiteSpace(key))
            {
                keys.Add(key);
            }
        }

        return keys;
    }

    private static bool IsBuildArtifactPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase);
    }

    private static string RepoRoot() => Path.GetFullPath(Environment.CurrentDirectory);

    private static string RepoPath(params string[] segments) =>
        Path.Combine([RepoRoot(), .. segments]);

    private static string AvaloniaSourcePath(string relativePath) =>
        RepoPath("src", "PIHarness.Avalonia", relativePath);
}
